// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;

namespace Merno.Core;

internal sealed record UpdateListResult(
    bool WingetAvailable,
    List<Apps.WingetUpdate>? Updates,
    DateTime CheckedUtc,
    bool IsPartial = false,
    long Version = 0);

internal readonly record struct DescriptionFetchResult(bool Ok, string? Description)
{
    public static DescriptionFetchResult Success(string? description) => new(true, description);
    public static DescriptionFetchResult Failure() => new(false, null);
}

internal readonly record struct DescriptionLoadOutcome(bool Applied, string? Description, bool FromCache);

/// <summary>
/// Separates shared winget update-list checking from lazy per-package release-highlight loading.
/// Shares a single in-flight/cached update-list query between Home and Updates views,
/// gates descriptions on Updates view visibility, coalesces identical (Id, Version) requests,
/// caps concurrent winget show calls to 2 (aligned with WingetRequests), cancels and discards stale responses on page switch,
/// and caches only successful results so transient failures can be retried.
/// </summary>
internal sealed class WingetUpdateCoordinator : IDisposable
{
    public const int DefaultMaxDescriptionConcurrency = 2;

    private sealed class InFlightDescription
    {
        public int RefCount;
        public bool Completed;
        public bool CancelRequested;
        public Action? CancelAction;
        public Task<DescriptionFetchResult> Task = System.Threading.Tasks.Task.FromResult(DescriptionFetchResult.Failure());
    }

    private readonly Func<CancellationToken, Task<UpdateListResult>> _fetchUpdatesAsync;
    private readonly Func<string, string, CancellationToken, Task<DescriptionFetchResult>> _fetchDescriptionAsync;
    private readonly SemaphoreSlim _descriptionGate;

    private readonly object _listLock = new();
    private UpdateListResult? _cachedList;
    private Task<UpdateListResult>? _inFlightListTask;
    private bool _inFlightIsForce;
    private long _listVersion;

    private readonly object _viewLock = new();
    private bool _viewVisible;
    private long _viewGeneration;
    private CancellationTokenSource? _viewCts;
    private bool _disposed;

    private readonly object _descLock = new();
    private readonly ConcurrentDictionary<string, string?> _descriptionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, InFlightDescription> _inFlightDescriptions = new(StringComparer.OrdinalIgnoreCase);

    public WingetUpdateCoordinator(
        Func<CancellationToken, Task<UpdateListResult>>? fetchUpdatesAsync = null,
        Func<string, string, CancellationToken, Task<DescriptionFetchResult>>? fetchDescriptionAsync = null,
        int maxDescriptionConcurrency = DefaultMaxDescriptionConcurrency)
    {
        if (maxDescriptionConcurrency < 1)
            throw new ArgumentOutOfRangeException(nameof(maxDescriptionConcurrency));

        _fetchUpdatesAsync = fetchUpdatesAsync ?? DefaultFetchUpdatesAsync;
        _fetchDescriptionAsync = fetchDescriptionAsync ?? DefaultFetchDescriptionAsync;
        _descriptionGate = new SemaphoreSlim(maxDescriptionConcurrency, maxDescriptionConcurrency);
    }

    public bool IsListCheckInFlight
    {
        get
        {
            lock (_listLock)
                return _inFlightListTask != null && !_inFlightListTask.IsCompleted;
        }
    }

    public bool HasCachedUpdates
    {
        get
        {
            lock (_listLock)
                return _cachedList != null && _cachedList.Updates != null;
        }
    }

    public bool IsUpdatesViewVisible
    {
        get
        {
            lock (_viewLock) return _viewVisible && !_disposed;
        }
    }

    public long UpdatesViewSession
    {
        get
        {
            lock (_viewLock) return _viewGeneration;
        }
    }

    public static string BuildDescriptionKey(string wingetId, string? version) =>
        $"{(wingetId ?? "").Trim().ToLowerInvariant()}@{(version ?? "").Trim().ToLowerInvariant()}";

    public long ListVersion
    {
        get
        {
            lock (_listLock) return _listVersion;
        }
    }

    public bool IsListResultCurrent(UpdateListResult? result)
    {
        if (result == null) return false;
        lock (_listLock)
            return result.Version > 0 && result.Version == _listVersion;
    }

    public UpdateListResult? TryGetCachedList()
    {
        lock (_listLock) return _cachedList;
    }

    public void SetCachedUpdates(bool wingetAvailable, List<Apps.WingetUpdate>? updates, bool isPartial = false)
    {
        lock (_listLock)
        {
            _listVersion++;
            // Detach any in-flight list request so new readers never attach to a stale query.
            _inFlightListTask = null;
            _inFlightIsForce = false;
            _cachedList = updates != null || !wingetAvailable
                ? new UpdateListResult(
                    wingetAvailable,
                    updates == null ? null : new List<Apps.WingetUpdate>(updates),
                    DateTime.UtcNow,
                    isPartial,
                    _listVersion)
                : null;
        }
    }

    public void InvalidateUpdatesCache()
    {
        lock (_listLock)
        {
            _listVersion++;
            // Detach any in-flight list request so subsequent readers start a fresh query.
            _inFlightListTask = null;
            _inFlightIsForce = false;
            _cachedList = null;
        }
    }

    /// <summary>
    /// Returns cached update list, awaits an in-flight shared request, or starts a single new query.
    /// Does not request package descriptions.
    /// </summary>
    public Task<UpdateListResult> GetUpdatesAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        Task<UpdateListResult> taskToAwait;
        lock (_listLock)
        {
            if (!forceRefresh)
            {
                if (_inFlightListTask != null && !_inFlightListTask.IsCompleted)
                {
                    taskToAwait = _inFlightListTask;
                }
                else if (_cachedList != null && (_cachedList.Updates != null || !_cachedList.WingetAvailable))
                {
                    return Task.FromResult(_cachedList);
                }
                else
                {
                    long version = ++_listVersion;
                    _inFlightIsForce = false;
                    _inFlightListTask = RunListFetchAsync(version);
                    taskToAwait = _inFlightListTask;
                }
            }
            else
            {
                if (_inFlightListTask != null && !_inFlightListTask.IsCompleted && _inFlightIsForce)
                {
                    taskToAwait = _inFlightListTask;
                }
                else
                {
                    long version = ++_listVersion;
                    _inFlightIsForce = true;
                    _inFlightListTask = RunListFetchAsync(version);
                    taskToAwait = _inFlightListTask;
                }
            }
        }

        return ct.CanBeCanceled ? taskToAwait.WaitAsync(ct) : taskToAwait;
    }

    private async Task<UpdateListResult> RunListFetchAsync(long version)
    {
        UpdateListResult result;
        try
        {
            var fetched = await _fetchUpdatesAsync(CancellationToken.None).ConfigureAwait(false);
            result = fetched with { Version = version };
        }
        catch
        {
            result = new UpdateListResult(WingetAvailable: true, Updates: null, CheckedUtc: DateTime.UtcNow, Version: version);
        }

        lock (_listLock)
        {
            if (version == _listVersion)
            {
                // Cache successful responses and unavailable-winget state; transient failures (Updates == null while winget available) are not cached.
                _cachedList = result.Updates != null || !result.WingetAvailable ? result : null;
                _inFlightListTask = null;
                _inFlightIsForce = false;
            }
        }

        return result;
    }

    /// <summary>
    /// Tracks whether the Updates view is visible. Hiding the view cancels all pending description requests
    /// and advances the session generation so any late responses are discarded.
    /// </summary>
    public void SetUpdatesViewVisible(bool visible)
    {
        lock (_viewLock)
        {
            if (_disposed || _viewVisible == visible) return;
            _viewVisible = visible;
            _viewGeneration++;
            try { _viewCts?.Cancel(); } catch { }
            _viewCts?.Dispose();
            _viewCts = visible ? new CancellationTokenSource() : null;
        }
    }

    /// <summary>
    /// Starts a new visible session (e.g. after manual refresh), cancelling pending requests from previous rows.
    /// </summary>
    public void ResetUpdatesViewSession()
    {
        lock (_viewLock)
        {
            if (_disposed) return;
            _viewGeneration++;
            try { _viewCts?.Cancel(); } catch { }
            _viewCts?.Dispose();
            _viewCts = _viewVisible ? new CancellationTokenSource() : null;
        }
    }

    public bool TryGetCachedDescription(string? wingetId, string? version, out string? description)
    {
        description = null;
        if (string.IsNullOrWhiteSpace(wingetId)) return false;
        return _descriptionCache.TryGetValue(BuildDescriptionKey(wingetId, version), out description);
    }

    private CancellationTokenSource? TryCreateSessionCts(CancellationToken ct, out long session)
    {
        lock (_viewLock)
        {
            if (_disposed || !_viewVisible || _viewCts == null || ct.IsCancellationRequested)
            {
                session = 0;
                return null;
            }

            session = _viewGeneration;
            return CancellationTokenSource.CreateLinkedTokenSource(_viewCts.Token, ct);
        }
    }

    /// <summary>
    /// Requests a package description only while the Updates view is visible.
    /// Coalesces duplicate (Id, Version) requests, enforces concurrency <= 2,
    /// cancels when the view is hidden, discards stale responses, and caches only successful results.
    /// </summary>
    public async Task<DescriptionLoadOutcome> RequestDescriptionAsync(
        string? wingetId,
        string? version,
        Action<string>? onDescriptionReady = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(wingetId))
            return new DescriptionLoadOutcome(false, null, false);

        using var linkedCts = TryCreateSessionCts(ct, out long session);
        if (linkedCts == null)
            return new DescriptionLoadOutcome(false, null, false);

        string trimmedId = wingetId.Trim();
        string trimmedVer = (version ?? "").Trim();
        string key = BuildDescriptionKey(trimmedId, trimmedVer);

        if (_descriptionCache.TryGetValue(key, out var cached))
        {
            if (linkedCts.IsCancellationRequested || !IsSessionCurrent(session))
                return new DescriptionLoadOutcome(false, null, false);

            if (!string.IsNullOrWhiteSpace(cached))
                onDescriptionReady?.Invoke(cached);

            return new DescriptionLoadOutcome(true, cached, FromCache: true);
        }

        InFlightDescription entry;
        lock (_descLock)
        {
            if (_inFlightDescriptions.TryGetValue(key, out var existing) && !existing.Completed && !existing.CancelRequested)
            {
                existing.RefCount++;
                entry = existing;
            }
            else
            {
                entry = new InFlightDescription { RefCount = 1 };
                _inFlightDescriptions[key] = entry;
                entry.Task = FetchDescriptionCoalescedAsync(key, trimmedId, trimmedVer, entry);
            }
        }

        int callerReleased = 0;
        void ReleaseCaller()
        {
            if (Interlocked.Exchange(ref callerReleased, 1) != 0) return;
            Action? cancelAction = null;
            lock (_descLock)
            {
                entry.RefCount--;
                if (entry.RefCount <= 0 && !entry.Completed)
                {
                    entry.CancelRequested = true;
                    cancelAction = entry.CancelAction;
                    if (_inFlightDescriptions.TryGetValue(key, out var cur) && ReferenceEquals(cur, entry))
                        _inFlightDescriptions.Remove(key);
                }
            }
            cancelAction?.Invoke();
        }

        using var reg = linkedCts.Token.Register(ReleaseCaller);
        try
        {
            var result = await entry.Task.WaitAsync(linkedCts.Token);
            if (!result.Ok || linkedCts.IsCancellationRequested || !IsSessionCurrent(session))
                return new DescriptionLoadOutcome(false, null, false);

            if (!string.IsNullOrWhiteSpace(result.Description))
                onDescriptionReady?.Invoke(result.Description);

            return new DescriptionLoadOutcome(true, result.Description, FromCache: false);
        }
        catch (OperationCanceledException)
        {
            return new DescriptionLoadOutcome(false, null, false);
        }
        finally
        {
            ReleaseCaller();
        }
    }

    private bool IsSessionCurrent(long session)
    {
        lock (_viewLock)
            return !_disposed && _viewVisible && _viewGeneration == session;
    }

    private async Task<DescriptionFetchResult> FetchDescriptionCoalescedAsync(
        string key,
        string id,
        string version,
        InFlightDescription entry)
    {
        using var opCts = new CancellationTokenSource();
        bool cancelImmediately;
        lock (_descLock)
        {
            cancelImmediately = entry.CancelRequested;
            if (!cancelImmediately)
            {
                entry.CancelAction = () =>
                {
                    try { opCts.Cancel(); }
                    catch (ObjectDisposedException) { }
                };
            }
        }

        if (cancelImmediately)
        {
            lock (_descLock)
            {
                entry.Completed = true;
                entry.CancelAction = null;
                if (_inFlightDescriptions.TryGetValue(key, out var cur) && ReferenceEquals(cur, entry))
                    _inFlightDescriptions.Remove(key);
            }
            return DescriptionFetchResult.Failure();
        }

        bool acquired = false;
        try
        {
            await _descriptionGate.WaitAsync(opCts.Token).ConfigureAwait(false);
            acquired = true;
            opCts.Token.ThrowIfCancellationRequested();

            var result = await _fetchDescriptionAsync(id, version, opCts.Token).ConfigureAwait(false);
            if (opCts.Token.IsCancellationRequested)
                return DescriptionFetchResult.Failure();

            if (result.Ok)
                _descriptionCache[key] = result.Description;

            return result;
        }
        catch (OperationCanceledException)
        {
            return DescriptionFetchResult.Failure();
        }
        catch (ObjectDisposedException)
        {
            return DescriptionFetchResult.Failure();
        }
        catch
        {
            return DescriptionFetchResult.Failure();
        }
        finally
        {
            if (acquired)
            {
                try { _descriptionGate.Release(); }
                catch (ObjectDisposedException) { }
            }

            lock (_descLock)
            {
                entry.Completed = true;
                entry.CancelAction = null;
                if (_inFlightDescriptions.TryGetValue(key, out var cur) && ReferenceEquals(cur, entry))
                    _inFlightDescriptions.Remove(key);
            }
        }
    }

    private static Task<UpdateListResult> DefaultFetchUpdatesAsync(CancellationToken ct) =>
        Task.Run(() =>
        {
            bool wg = Apps.WingetAvailable();
            var scan = wg ? Apps.ScanUpdates() : null;
            return new UpdateListResult(wg, scan?.Updates, DateTime.UtcNow, scan?.IsPartial ?? false);
        }, ct);

    private static async Task<DescriptionFetchResult> DefaultFetchDescriptionAsync(string id, string version, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (ok, highlight) = await Task.Run(() => Apps.FetchReleaseHighlight(id, version, ct), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return ok ? DescriptionFetchResult.Success(highlight) : DescriptionFetchResult.Failure();
    }

    public void Dispose()
    {
        lock (_viewLock)
        {
            if (_disposed) return;
            _disposed = true;
            _viewVisible = false;
            _viewGeneration++;
            try { _viewCts?.Cancel(); } catch { }
            _viewCts?.Dispose();
            _viewCts = null;
        }
        _descriptionGate.Dispose();
    }
}

internal readonly record struct UpdateRowBounds(double Top, double Bottom, bool IsRowVisible);

internal sealed class UpdateDescriptionTarget
{
    internal sealed class PendingSlot
    {
        private readonly object _gate = new();
        private bool _cancelRequested;
        private bool _completed;
        private Action? _cancelAction;

        public bool IsCancelRequested
        {
            get { lock (_gate) return _cancelRequested; }
        }

        public bool AttachCancelAction(Action cancelAction)
        {
            lock (_gate)
            {
                if (_cancelRequested || _completed)
                    return false;
                _cancelAction = cancelAction;
                return true;
            }
        }

        public void Complete()
        {
            lock (_gate)
            {
                _completed = true;
                _cancelAction = null;
            }
        }

        public void Cancel()
        {
            Action? action;
            lock (_gate)
            {
                if (_cancelRequested) return;
                _cancelRequested = true;
                action = _completed ? null : _cancelAction;
                _cancelAction = null;
            }

            action?.Invoke();
        }
    }

    public UpdateDescriptionTarget(string id, string version, Action<string> applyDescription)
    {
        Id = (id ?? "").Trim();
        Version = (version ?? "").Trim();
        Key = WingetUpdateCoordinator.BuildDescriptionKey(Id, Version);
        ApplyDescription = applyDescription ?? throw new ArgumentNullException(nameof(applyDescription));
    }

    public string Id { get; }
    public string Version { get; }
    public string Key { get; }
    public Action<string> ApplyDescription { get; }
    internal bool Resolved { get; set; }
    internal PendingSlot? Slot { get; set; }
    internal Task? PendingTask { get; set; }
}

/// <summary>
/// Viewport-aware scheduler for winget release-highlight descriptions.
/// Requests descriptions only for rows inside the visible viewport plus a small scroll buffer,
/// cancels pending loads when rows leave the viewport or the tab is hidden,
/// applies cached entries immediately, and allows retries after transient failures.
/// </summary>
internal sealed class UpdateDescriptionViewportLoader
{
    public const double DefaultViewportBufferPx = 120.0;

    private readonly WingetUpdateCoordinator _coordinator;
    private readonly double _bufferPx;
    private readonly object _lock = new();
    private readonly List<UpdateDescriptionTarget> _targets = new();
    private long _generation;

    public UpdateDescriptionViewportLoader(
        WingetUpdateCoordinator coordinator,
        double bufferPx = DefaultViewportBufferPx)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _bufferPx = Math.Max(0, bufferPx);
    }

    public int TargetCount
    {
        get
        {
            lock (_lock) return _targets.Count;
        }
    }

    public static bool IsWithinViewport(
        UpdateRowBounds row,
        double viewportTop,
        double viewportHeight,
        double bufferPx = DefaultViewportBufferPx)
    {
        if (!row.IsRowVisible || viewportHeight <= 0 || row.Bottom <= row.Top)
            return false;
        double pad = Math.Max(0, bufferPx);
        return row.Bottom > viewportTop - pad && row.Top < viewportTop + viewportHeight + pad;
    }

    public void Reset(IEnumerable<UpdateDescriptionTarget>? targets = null)
    {
        List<UpdateDescriptionTarget.PendingSlot> slotsToCancel;
        lock (_lock)
        {
            slotsToCancel = DetachAllSlotsLocked();
            _targets.Clear();
            _generation++;
            if (targets != null)
                _targets.AddRange(targets);
        }

        foreach (var slot in slotsToCancel)
            slot.Cancel();
    }

    public void CancelAllPending()
    {
        List<UpdateDescriptionTarget.PendingSlot> slotsToCancel;
        lock (_lock)
            slotsToCancel = DetachAllSlotsLocked();

        foreach (var slot in slotsToCancel)
            slot.Cancel();
    }

    public IReadOnlyList<Task> SyncViewport(
        double viewportTop,
        double viewportHeight,
        Func<int, UpdateRowBounds> getRowBounds)
    {
        ArgumentNullException.ThrowIfNull(getRowBounds);
        var activeTasks = new List<Task>();

        if (!_coordinator.IsUpdatesViewVisible || viewportHeight <= 0)
        {
            CancelAllPending();
            return activeTasks;
        }

        UpdateDescriptionTarget[] snapshot;
        long gen;
        lock (_lock)
        {
            if (_targets.Count == 0) return activeTasks;
            snapshot = _targets.ToArray();
            gen = _generation;
        }

        long session = _coordinator.UpdatesViewSession;
        var slotsToCancel = new List<UpdateDescriptionTarget.PendingSlot>();
        var immediateApplies = new List<(Action<string> Apply, string Text)>();
        var toStart = new List<(UpdateDescriptionTarget Target, UpdateDescriptionTarget.PendingSlot Slot)>();

        for (int i = 0; i < snapshot.Length; i++)
        {
            var target = snapshot[i];
            var bounds = getRowBounds(i);
            bool inRange = IsWithinViewport(bounds, viewportTop, viewportHeight, _bufferPx);

            lock (_lock)
            {
                if (gen != _generation)
                    break;
                if (target.Resolved)
                    continue;

                if (!inRange)
                {
                    if (target.Slot != null)
                    {
                        slotsToCancel.Add(target.Slot);
                        target.Slot = null;
                        target.PendingTask = null;
                    }
                    continue;
                }

                if (_coordinator.TryGetCachedDescription(target.Id, target.Version, out var cached))
                {
                    if (target.Slot != null)
                    {
                        slotsToCancel.Add(target.Slot);
                        target.Slot = null;
                        target.PendingTask = null;
                    }
                    target.Resolved = true;
                    if (!string.IsNullOrWhiteSpace(cached))
                        immediateApplies.Add((target.ApplyDescription, cached));
                    continue;
                }

                if (target.PendingTask != null && !target.PendingTask.IsCompleted)
                {
                    activeTasks.Add(target.PendingTask);
                    continue;
                }

                var slot = new UpdateDescriptionTarget.PendingSlot();
                target.Slot = slot;
                toStart.Add((target, slot));
            }
        }

        foreach (var slot in slotsToCancel)
            slot.Cancel();

        foreach (var (apply, text) in immediateApplies)
        {
            if (_coordinator.IsUpdatesViewVisible && _coordinator.UpdatesViewSession == session && IsGenerationCurrent(gen))
                apply(text);
        }

        foreach (var (target, slot) in toStart)
        {
            var task = LoadTargetAsync(target, slot, gen, session);
            lock (_lock)
            {
                if (ReferenceEquals(target.Slot, slot))
                    target.PendingTask = task;
            }
            activeTasks.Add(task);
        }

        return activeTasks;
    }

    private bool IsGenerationCurrent(long expectedGen)
    {
        lock (_lock) return _generation == expectedGen;
    }

    private List<UpdateDescriptionTarget.PendingSlot> DetachAllSlotsLocked()
    {
        var slots = new List<UpdateDescriptionTarget.PendingSlot>();
        foreach (var t in _targets)
        {
            if (t.Slot != null)
            {
                slots.Add(t.Slot);
                t.Slot = null;
                t.PendingTask = null;
            }
        }
        return slots;
    }

    private async Task LoadTargetAsync(
        UpdateDescriptionTarget target,
        UpdateDescriptionTarget.PendingSlot slot,
        long expectedGen,
        long expectedSession)
    {
        using var cts = new CancellationTokenSource();
        if (!slot.AttachCancelAction(() =>
            {
                try { cts.Cancel(); }
                catch (ObjectDisposedException) { }
            }))
        {
            lock (_lock)
            {
                if (ReferenceEquals(target.Slot, slot))
                {
                    target.Slot = null;
                    target.PendingTask = null;
                }
            }
            return;
        }

        try
        {
            var outcome = await _coordinator.RequestDescriptionAsync(target.Id, target.Version, ct: cts.Token);
            if (slot.IsCancelRequested ||
                cts.IsCancellationRequested ||
                !_coordinator.IsUpdatesViewVisible ||
                _coordinator.UpdatesViewSession != expectedSession)
            {
                return;
            }

            if (outcome.Applied)
            {
                bool shouldApply = false;
                lock (_lock)
                {
                    if (_generation == expectedGen && !target.Resolved)
                    {
                        target.Resolved = true;
                        shouldApply = !string.IsNullOrWhiteSpace(outcome.Description);
                    }
                }
                if (shouldApply)
                    target.ApplyDescription(outcome.Description!);
            }
        }
        finally
        {
            slot.Complete();
            lock (_lock)
            {
                if (ReferenceEquals(target.Slot, slot))
                {
                    target.Slot = null;
                    target.PendingTask = null;
                }
            }
        }
    }
}

internal enum UpgradeItemOutcome
{
    VerifiedSucceeded,
    UnverifiedSucceeded,
    TimedOut,
    Failed,
    Stuck,
    NotStarted,
    Skipped,
    Cancelled,
    InstallerWaitCancelled
}

internal sealed record UpgradeItemResult(
    Apps.WingetUpdate Update,
    UpgradeItemOutcome Outcome,
    string DisplayLabel);

internal sealed record UpgradeBatchResult(
    IReadOnlyList<Apps.WingetUpdate> Ordered,
    IReadOnlyList<UpgradeItemResult> Items,
    IReadOnlyList<Apps.WingetUpdate> Started,
    IReadOnlyList<Apps.WingetUpdate> VerifiedSucceeded,
    IReadOnlyList<Apps.WingetUpdate> UnverifiedSucceeded,
    IReadOnlyList<Apps.WingetUpdate> Failed,
    IReadOnlyList<Apps.WingetUpdate> Stuck,
    IReadOnlyList<Apps.WingetUpdate> NotStarted,
    bool VerificationAvailable,
    bool IsFullSuccess,
    bool StuckMapChanged,
    List<Apps.WingetUpdate>? PostUpdates,
    string StatusText,
    bool IsErrorStatus,
    string LogSummary,
    bool InstallerMayBeRunning = false)
{
    public IReadOnlyList<Apps.WingetUpdate> AlreadyUpToDate { get; init; } = Array.Empty<Apps.WingetUpdate>();
    public int AlreadyUpToDateCount => AlreadyUpToDate.Count;
    public bool HasActualUpdates => VerifiedSucceeded.Count > 0;
    public bool HasNoErrors => IsFullSuccess;
}

/// <summary>
/// Deterministic upgrade batch execution and post-upgrade verification evaluator.
/// Tracks all packages strictly by case-insensitive Id, counts only actually started upgrades,
/// never marks unstarted/stopped packages as stuck, and flags unavailable verification honestly.
/// </summary>
internal static class UpgradeBatchRunner
{
    public const string AlreadyUpToDateText = "Уже актуально";

    public static (QState State, string? Note)? GetQueueRowUpdate(UpgradeItemResult item, bool installerMayBeRunning) =>
        item.Outcome switch
        {
            UpgradeItemOutcome.VerifiedSucceeded => (QState.Done, null),
            UpgradeItemOutcome.Stuck => (QState.Fail, $"версия осталась {item.Update.From}"),
            UpgradeItemOutcome.TimedOut => (QState.Unverified, "установщик не завершился за отведённое время"),
            UpgradeItemOutcome.InstallerWaitCancelled => (QState.Unverified, Sh.InstallerWaitCancelled),
            UpgradeItemOutcome.UnverifiedSucceeded => (QState.Unverified, "не удалось проверить версию"),
            UpgradeItemOutcome.Cancelled => (QState.Cancelled, "Отменено"),
            UpgradeItemOutcome.NotStarted when !installerMayBeRunning => (QState.Cancelled, "остановлено"),
            UpgradeItemOutcome.Skipped => (QState.Skipped, AlreadyUpToDateText),
            _ => null
        };
    public static List<Apps.WingetUpdate> PrepareBatch(IEnumerable<Apps.WingetUpdate>? requested)
    {
        var deduped = new List<Apps.WingetUpdate>();
        if (requested == null) return deduped;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var u in requested)
        {
            if (u == null || string.IsNullOrWhiteSpace(u.Id)) continue;
            if (seen.Add(u.Id.Trim()))
                deduped.Add(u);
        }

        // Update winget (App Installer) last because winget may briefly stop responding after self-update.
        return deduped.OrderBy(Apps.IsWingetItself).ToList();
    }

    public static UpgradeBatchResult Run(
        IEnumerable<Apps.WingetUpdate>? requested,
        Func<Apps.WingetUpdate, bool> upgradeOne,
        Func<bool> isStopRequested,
        Func<List<Apps.WingetUpdate>?> verifyPostUpdates,
        IDictionary<string, string>? stuckMap = null,
        Action<int, Apps.WingetUpdate>? onItemStarting = null,
        Action<int, Apps.WingetUpdate, bool>? onItemFinished = null,
        Action<int>? onVerifying = null)
    {
        ArgumentNullException.ThrowIfNull(upgradeOne);
        return RunItems(
            requested,
            upgradeItem: u => upgradeOne(u) ? QState.Done : QState.Fail,
            isStopRequested: isStopRequested,
            verifyPostUpdates: verifyPostUpdates,
            stuckMap: stuckMap,
            onItemStarting: onItemStarting,
            onItemState: (i, u, state, _) => onItemFinished?.Invoke(i, u, state is QState.Done or QState.Verifying or QState.Skipped),
            onVerifying: onVerifying);
    }

    public static UpgradeBatchResult RunItems(
        IEnumerable<Apps.WingetUpdate>? requested,
        Func<Apps.WingetUpdate, QState> upgradeItem,
        Func<bool> isStopRequested,
        Func<List<Apps.WingetUpdate>?> verifyPostUpdates,
        IDictionary<string, string>? stuckMap = null,
        Action<int, Apps.WingetUpdate>? onItemStarting = null,
        Action<int, Apps.WingetUpdate, QState, string?>? onItemState = null,
        Action<int>? onVerifying = null)
    {
        ArgumentNullException.ThrowIfNull(upgradeItem);
        ArgumentNullException.ThrowIfNull(isStopRequested);
        ArgumentNullException.ThrowIfNull(verifyPostUpdates);

        var ordered = PrepareBatch(requested);
        var started = new List<Apps.WingetUpdate>();
        var notStarted = new List<Apps.WingetUpdate>();
        var statesById = new Dictionary<string, QState>(StringComparer.OrdinalIgnoreCase);
        bool installerMayBeRunning = false;

        for (int i = 0; i < ordered.Count; i++)
        {
            if (installerMayBeRunning)
            {
                for (int j = i; j < ordered.Count; j++)
                {
                    notStarted.Add(ordered[j]);
                    onItemState?.Invoke(j, ordered[j], QState.Skipped, "Предыдущий установщик мог не завершиться");
                }
                break;
            }

            if (isStopRequested())
            {
                for (int j = i; j < ordered.Count; j++)
                    notStarted.Add(ordered[j]);
                break;
            }
            var u = ordered[i];
            onItemStarting?.Invoke(i, u);
            // Обновление интерфейса в onItemStarting могло обработать нажатие «Остановить».
            if (isStopRequested())
            {
                for (int j = i; j < ordered.Count; j++)
                {
                    notStarted.Add(ordered[j]);
                    onItemState?.Invoke(j, ordered[j], QState.Cancelled, "остановлено");
                }
                break;
            }

            started.Add(u);
            QState result;
            try { result = upgradeItem(u); }
            catch { result = QState.Fail; }

            if (result is QState.Unverified or QState.InstallerWaitCancelled)
                installerMayBeRunning = true;

            statesById[u.Id] = result;
            var uiState = result == QState.Done ? QState.Verifying : result;
            string? note = result switch
            {
                QState.Skipped => AlreadyUpToDateText,
                QState.Cancelled => "Отменено",
                QState.InstallerWaitCancelled => Sh.InstallerWaitCancelled,
                QState.Unverified => "Установщик не завершился за отведённое время",
                _ => null
            };
            onItemState?.Invoke(i, u, uiState, note);
        }

        List<Apps.WingetUpdate>? postUpdates = null;
        bool needsPostVerify = statesById.Values.Any(s => s is QState.Done or QState.Verifying);
        if (started.Count > 0 && needsPostVerify && !installerMayBeRunning)
        {
            onVerifying?.Invoke(started.Count);
            try { postUpdates = verifyPostUpdates(); }
            catch { postUpdates = null; }
        }

        return EvaluateStates(ordered, started, statesById, notStarted, postUpdates, stuckMap, installerMayBeRunning);
    }

    public static UpgradeBatchResult Evaluate(
        IReadOnlyList<Apps.WingetUpdate> ordered,
        IReadOnlyList<Apps.WingetUpdate> started,
        IReadOnlyDictionary<string, bool> upgradeOkById,
        IReadOnlyList<Apps.WingetUpdate> notStarted,
        List<Apps.WingetUpdate>? postUpdates,
        IDictionary<string, string>? stuckMap = null)
    {
        var statesById = new Dictionary<string, QState>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in upgradeOkById)
            statesById[kv.Key] = kv.Value ? QState.Done : QState.Fail;
        return EvaluateStates(ordered, started, statesById, notStarted, postUpdates, stuckMap, installerMayBeRunning: false);
    }

    public static UpgradeBatchResult EvaluateStates(
        IReadOnlyList<Apps.WingetUpdate> ordered,
        IReadOnlyList<Apps.WingetUpdate> started,
        IReadOnlyDictionary<string, QState> statesById,
        IReadOnlyList<Apps.WingetUpdate> notStarted,
        List<Apps.WingetUpdate>? postUpdates,
        IDictionary<string, string>? stuckMap = null,
        bool installerMayBeRunning = false)
    {
        var startedIds = new HashSet<string>(started.Select(u => u.Id), StringComparer.OrdinalIgnoreCase);
        var duplicateNames = ordered
            .GroupBy(u => (u.Name ?? "").Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        string LabelOf(Apps.WingetUpdate u)
        {
            string name = string.IsNullOrWhiteSpace(u.Name) ? u.Id : u.Name.Trim();
            return duplicateNames.Contains(name) ? $"{name} ({u.Id})" : name;
        }

        bool needsPostVerify = started.Any(u => statesById.TryGetValue(u.Id, out var st) && st is QState.Done or QState.Verifying);
        bool verificationAvailable = !needsPostVerify || postUpdates != null;
        var items = new List<UpgradeItemResult>(ordered.Count);
        var verifiedSucceeded = new List<Apps.WingetUpdate>();
        var unverifiedSucceeded = new List<Apps.WingetUpdate>();
        var failed = new List<Apps.WingetUpdate>();
        var stuck = new List<Apps.WingetUpdate>();
        var skipped = new List<Apps.WingetUpdate>();
        var cancelled = new List<Apps.WingetUpdate>();
        var actualNotStarted = new List<Apps.WingetUpdate>();
        bool stuckChanged = false;

        foreach (var u in ordered)
        {
            string label = LabelOf(u);
            if (!startedIds.Contains(u.Id))
            {
                actualNotStarted.Add(u);
                items.Add(new UpgradeItemResult(u, UpgradeItemOutcome.NotStarted, label));
                continue;
            }

            var st = statesById.TryGetValue(u.Id, out var res) ? res : QState.Fail;
            if (st == QState.Skipped)
            {
                skipped.Add(u);
                items.Add(new UpgradeItemResult(u, UpgradeItemOutcome.Skipped, label));
                if (stuckMap != null && RemoveStuckEntry(stuckMap, u.Id))
                    stuckChanged = true;
                continue;
            }

            if (st == QState.Cancelled)
            {
                cancelled.Add(u);
                items.Add(new UpgradeItemResult(u, UpgradeItemOutcome.Cancelled, label));
                continue;
            }

            if (st is QState.Unverified or QState.InstallerWaitCancelled)
            {
                items.Add(new UpgradeItemResult(u, st == QState.Unverified
                    ? UpgradeItemOutcome.TimedOut : UpgradeItemOutcome.InstallerWaitCancelled, label));
                continue;
            }

            if (st is not (QState.Done or QState.Verifying))
            {
                failed.Add(u);
                items.Add(new UpgradeItemResult(u, UpgradeItemOutcome.Failed, label));
                continue;
            }

            if (postUpdates == null)
            {
                unverifiedSucceeded.Add(u);
                items.Add(new UpgradeItemResult(u, UpgradeItemOutcome.UnverifiedSucceeded, label));
                continue;
            }

            bool stillSameVersion = postUpdates.Any(n =>
                n != null &&
                string.Equals(n.Id, u.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals((n.From ?? "").Trim(), (u.From ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

            if (stillSameVersion)
            {
                stuck.Add(u);
                items.Add(new UpgradeItemResult(u, UpgradeItemOutcome.Stuck, label));
                if (stuckMap != null && SetStuckEntry(stuckMap, u.Id, u.From))
                    stuckChanged = true;
            }
            else
            {
                verifiedSucceeded.Add(u);
                items.Add(new UpgradeItemResult(u, UpgradeItemOutcome.VerifiedSucceeded, label));
                if (stuckMap != null && RemoveStuckEntry(stuckMap, u.Id))
                    stuckChanged = true;
            }
        }

        var labelById = items.ToDictionary(x => x.Update.Id, x => x.DisplayLabel, StringComparer.OrdinalIgnoreCase);
        string JoinLabels(IEnumerable<Apps.WingetUpdate> list) => string.Join(", ", list.Select(u => labelById[u.Id]));

        bool isFullSuccess =
            ordered.Count > 0 &&
            !installerMayBeRunning &&
            verificationAvailable &&
            actualNotStarted.Count == 0 &&
            cancelled.Count == 0 &&
            failed.Count == 0 &&
            stuck.Count == 0 &&
            unverifiedSucceeded.Count == 0 &&
            verifiedSucceeded.Count + skipped.Count == ordered.Count;

        string statusText;
        bool isErrorStatus;
        string logSummary;

        if (ordered.Count == 0)
        {
            statusText = "Нет программ для обновления";
            isErrorStatus = false;
            logSummary = "Обновление программ: список пуст.";
        }
        else if (installerMayBeRunning)
        {
            var waitingCancelled = items.Any(x => x.Outcome == UpgradeItemOutcome.InstallerWaitCancelled);
            isErrorStatus = !waitingCancelled || failed.Count > 0;
            if (waitingCancelled)
                statusText = Sh.InstallerWaitCancelled;
            else
            {
                var timedOut = string.Join(", ", items.Where(x => x.Outcome == UpgradeItemOutcome.TimedOut).Select(x => x.DisplayLabel));
                statusText = actualNotStarted.Count > 0
                    ? $"Предыдущий установщик мог не завершиться ({timedOut}). Остальные пропущены: {JoinLabels(actualNotStarted)}"
                    : $"Установщик не завершился за отведённое время ({timedOut}). Проверь его перед новым запуском";
            }
            if (unverifiedSucceeded.Count > 0)
                statusText += $". Не проверены версии: {JoinLabels(unverifiedSucceeded)}";
            if (skipped.Count > 0)
                statusText += $". {AlreadyUpToDateText}: {JoinLabels(skipped)}";
            if (failed.Count > 0) statusText += $". Не получилось обновить: {JoinLabels(failed)}";
            logSummary = waitingCancelled
                ? $"Обновление программ: запущено {started.Count} из {ordered.Count}. {statusText}"
                : $"Обновление программ прервано по тайм-ауту: запущено {started.Count} из {ordered.Count}. {statusText}";
        }
        else if (started.Count == 0)
        {
            string rest = JoinLabels(actualNotStarted);
            statusText = $"Обновление остановлено (0 из {ordered.Count}). Остались: {rest}";
            isErrorStatus = false;
            logSummary = $"Обновление программ остановлено до запуска: запущено 0 из {ordered.Count}. Остались: {rest}.";
        }
        else if (!verificationAvailable)
        {
            isErrorStatus = failed.Count > 0;
            string skippedStatusPart = skipped.Count > 0 ? $". {AlreadyUpToDateText}: {JoinLabels(skipped)}" : "";
            string skippedLogPart = skipped.Count > 0 ? $", уже актуально {skipped.Count}: {JoinLabels(skipped)}" : "";
            if (failed.Count == 0 && actualNotStarted.Count == 0)
            {
                if (skipped.Count > 0)
                    statusText = $"Обновление завершено (не удалось проверить версию: {JoinLabels(unverifiedSucceeded)}). {AlreadyUpToDateText}: {JoinLabels(skipped)}";
                else
                    statusText = ordered.Count == 1
                        ? $"Обновление «{labelById[ordered[0].Id]}» завершено, но проверить версию не получилось"
                        : $"Обновление завершено ({unverifiedSucceeded.Count} из {ordered.Count}), но проверить версии не получилось";
            }
            else if (failed.Count == 0)
            {
                statusText = $"Обновление остановлено (запущено {started.Count} из {ordered.Count}), но проверить версии не получилось{skippedStatusPart}. Остались: {JoinLabels(actualNotStarted)}";
            }
            else if (actualNotStarted.Count == 0)
            {
                statusText = (unverifiedSucceeded.Count > 0
                    ? $"Не получилось обновить: {JoinLabels(failed)}. Для остальных ({unverifiedSucceeded.Count}) проверить версии не получилось"
                    : $"Не получилось обновить: {JoinLabels(failed)}. Проверить итоговые версии также не получилось") + skippedStatusPart;
            }
            else
            {
                statusText = $"Обновление остановлено: не получилось обновить {JoinLabels(failed)}, проверить версии не получилось{skippedStatusPart}. Остались: {JoinLabels(actualNotStarted)}";
            }

            logSummary = $"Обновление программ: запущено {started.Count} из {ordered.Count}, без проверки версий: {unverifiedSucceeded.Count}{skippedLogPart}, ошибок: {failed.Count}, не запущено: {actualNotStarted.Count}. Проверка версий недоступна.";
        }
        else if (isFullSuccess)
        {
            isErrorStatus = false;
            if (verifiedSucceeded.Count == 0)
            {
                statusText = ordered.Count == 1
                    ? $"{AlreadyUpToDateText}: {labelById[ordered[0].Id]}"
                    : $"{AlreadyUpToDateText} ({skipped.Count}): {JoinLabels(skipped)}";
                logSummary = $"Обновление программ завершено: уже актуально {skipped.Count} из {ordered.Count}: {JoinLabels(skipped)}.";
            }
            else if (skipped.Count > 0)
            {
                statusText = verifiedSucceeded.Count == 1
                    ? $"Обновлено: {JoinLabels(verifiedSucceeded)}. {AlreadyUpToDateText}: {JoinLabels(skipped)}"
                    : $"Обновлено: {verifiedSucceeded.Count}. {AlreadyUpToDateText}: {JoinLabels(skipped)}";
                logSummary = $"Обновление программ завершено: обновлено {verifiedSucceeded.Count} из {ordered.Count}, уже актуально {skipped.Count}: {JoinLabels(skipped)}.";
            }
            else
            {
                statusText = ordered.Count == 1
                    ? $"Обновлено: {labelById[ordered[0].Id]}"
                    : $"Программы обновлены ({verifiedSucceeded.Count})";
                logSummary = $"Обновление программ завершено: обновлено {verifiedSucceeded.Count} из {ordered.Count}.";
            }
        }
        else if (failed.Count == 0 && stuck.Count == 0)
        {
            if (cancelled.Count > 0 && verifiedSucceeded.Count == 0 && skipped.Count == 0 && actualNotStarted.Count == 0)
            {
                statusText = ordered.Count == 1
                    ? $"Обновление «{labelById[ordered[0].Id]}» отменено"
                    : $"Обновление отменено: {JoinLabels(cancelled)}";
                isErrorStatus = false;
                logSummary = $"Обновление программ отменено: {JoinLabels(cancelled)}.";
            }
            else if (cancelled.Count > 0)
            {
                var parts = new List<string>();
                if (verifiedSucceeded.Count > 0) parts.Add($"Обновлено: {verifiedSucceeded.Count}");
                if (skipped.Count > 0) parts.Add(parts.Count == 0 ? $"{AlreadyUpToDateText}: {JoinLabels(skipped)}" : $"уже актуально: {JoinLabels(skipped)}");
                parts.Add($"отменено: {JoinLabels(cancelled)}");
                if (actualNotStarted.Count > 0) parts.Add($"остались: {JoinLabels(actualNotStarted)}");
                statusText = string.Join(", ", parts);
                isErrorStatus = false;
                string summaryHead = verifiedSucceeded.Count == 0 && skipped.Count > 0
                    ? $"уже актуально {skipped.Count} из {ordered.Count}: {JoinLabels(skipped)}"
                    : $"обновлено {verifiedSucceeded.Count} из {ordered.Count}" + (skipped.Count > 0 ? $", уже актуально {skipped.Count}: {JoinLabels(skipped)}" : "");
                logSummary = $"Обновление программ: {summaryHead}, отменено: {JoinLabels(cancelled)}" +
                             (actualNotStarted.Count > 0 ? $", не запущено: {JoinLabels(actualNotStarted)}." : ".");
            }
            else
            {
                string rest = JoinLabels(actualNotStarted);
                isErrorStatus = false;
                if (skipped.Count > 0 && verifiedSucceeded.Count == 0)
                {
                    statusText = $"Остановлено: уже актуально {skipped.Count} из {ordered.Count}: {JoinLabels(skipped)}. Остались: {rest}";
                    logSummary = $"Обновление программ остановлено: уже актуально {skipped.Count} из {ordered.Count}: {JoinLabels(skipped)} (запущено {started.Count}). Остались: {rest}.";
                }
                else if (skipped.Count > 0)
                {
                    statusText = $"Остановлено: обновлено {verifiedSucceeded.Count} из {ordered.Count}, уже актуально {skipped.Count}: {JoinLabels(skipped)}. Остались: {rest}";
                    logSummary = $"Обновление программ остановлено: обновлено {verifiedSucceeded.Count} из {ordered.Count}, уже актуально {skipped.Count}: {JoinLabels(skipped)} (запущено {started.Count}). Остались: {rest}.";
                }
                else
                {
                    statusText = $"Остановлено: обновлено {verifiedSucceeded.Count} из {ordered.Count}. Остались: {rest}";
                    logSummary = $"Обновление программ остановлено: обновлено {verifiedSucceeded.Count} из {ordered.Count} (запущено {started.Count}). Остались: {rest}.";
                }
            }
        }
        else if (failed.Count == 0)
        {
            var parts = new List<string>();
            if (actualNotStarted.Count > 0) parts.Add("Остановлено.");
            if (verifiedSucceeded.Count > 0) parts.Add($"Обновлено: {verifiedSucceeded.Count}.");
            if (skipped.Count > 0) parts.Add($"{AlreadyUpToDateText}: {JoinLabels(skipped)}.");
            parts.Add($"{JoinLabels(stuck)}: обнови в самой программе.");
            if (cancelled.Count > 0) parts.Add($"Отменено: {JoinLabels(cancelled)}.");
            if (actualNotStarted.Count > 0) parts.Add($"Остались: {JoinLabels(actualNotStarted)}.");
            statusText = string.Join(" ", parts).TrimEnd('.');
            isErrorStatus = false;
            logSummary = $"Обновление программ: запущено {started.Count} из {ordered.Count}, обновлено {verifiedSucceeded.Count}" +
                         (skipped.Count > 0 ? $", уже актуально {skipped.Count}: {JoinLabels(skipped)}" : "") +
                         $", требуют ручного обновления: {JoinLabels(stuck)}" +
                         (cancelled.Count > 0 ? $", отменено: {JoinLabels(cancelled)}" : "") +
                         (actualNotStarted.Count > 0 ? $", не запущено: {JoinLabels(actualNotStarted)}." : ".");
        }
        else
        {
            var parts = new List<string> { "Не получилось обновить: " + JoinLabels(failed) };
            if (stuck.Count > 0) parts.Add("Обнови вручную: " + JoinLabels(stuck));
            if (skipped.Count > 0) parts.Add($"{AlreadyUpToDateText}: " + JoinLabels(skipped));
            if (cancelled.Count > 0) parts.Add("Отменено: " + JoinLabels(cancelled));
            if (actualNotStarted.Count > 0) parts.Add("Остались: " + JoinLabels(actualNotStarted));
            statusText = string.Join(". ", parts);
            isErrorStatus = true;
            logSummary = $"Обновление программ: запущено {started.Count} из {ordered.Count}, обновлено {verifiedSucceeded.Count}" +
                         (skipped.Count > 0 ? $", уже актуально {skipped.Count}: {JoinLabels(skipped)}" : "") +
                         $", ошибок: {JoinLabels(failed)}" +
                         (stuck.Count > 0 ? $", требуют ручного обновления: {JoinLabels(stuck)}" : "") +
                         (cancelled.Count > 0 ? $", отменено: {JoinLabels(cancelled)}" : "") +
                         (actualNotStarted.Count > 0 ? $", не запущено: {JoinLabels(actualNotStarted)}." : ".");
        }

        return new UpgradeBatchResult(
            Ordered: ordered,
            Items: items,
            Started: started,
            VerifiedSucceeded: verifiedSucceeded,
            UnverifiedSucceeded: unverifiedSucceeded,
            Failed: failed,
            Stuck: stuck,
            NotStarted: actualNotStarted,
            VerificationAvailable: verificationAvailable,
            IsFullSuccess: isFullSuccess,
            StuckMapChanged: stuckChanged,
            PostUpdates: postUpdates,
            StatusText: statusText,
            IsErrorStatus: isErrorStatus,
            LogSummary: logSummary,
            InstallerMayBeRunning: installerMayBeRunning)
        {
            AlreadyUpToDate = skipped
        };
    }

    private static bool SetStuckEntry(IDictionary<string, string> map, string id, string fromVersion)
    {
        bool changed = true;
        foreach (var existingKey in map.Keys.Where(k => string.Equals(k, id, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            if (string.Equals(existingKey, id, StringComparison.Ordinal) &&
                string.Equals(map[existingKey], fromVersion, StringComparison.Ordinal))
            {
                changed = false;
            }
            else
            {
                map.Remove(existingKey);
            }
        }
        if (changed) map[id] = fromVersion;
        return changed;
    }

    private static bool RemoveStuckEntry(IDictionary<string, string> map, string id)
    {
        var keys = map.Keys.Where(k => string.Equals(k, id, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var k in keys) map.Remove(k);
        return keys.Count > 0;
    }
}
