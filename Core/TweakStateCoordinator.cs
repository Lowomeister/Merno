// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

internal readonly record struct TweakEntryState(bool Applicable, bool Applied);

internal readonly record struct TweakLoadData(
    IReadOnlyDictionary<string, TweakEntryState> Entries,
    bool TweaksChosen,
    bool HasSystemInfo);

internal readonly record struct TweakSubsetData(
    IReadOnlyDictionary<string, TweakEntryState> Updates,
    bool TweaksChosen);

internal sealed record TweakSnapshot(
    int Generation,
    IReadOnlyDictionary<string, TweakEntryState> Entries,
    bool TweaksChosen,
    bool HasSystemInfo)
{
    internal bool IsCompleteFor(IEnumerable<string> expectedIds)
    {
        foreach (var id in expectedIds)
            if (!Entries.ContainsKey(id)) return false;
        return true;
    }
}

internal enum TweakLoadStatus
{
    Ready,
    Failed,
    Cancelled
}

internal sealed record TweakLoadOutcome(
    TweakLoadStatus Status,
    TweakSnapshot? Snapshot,
    Exception? Error = null)
{
    internal bool IsReady => Status == TweakLoadStatus.Ready && Snapshot != null;
}

internal enum ExtraTweaksStatus
{
    Ready,
    IncompleteState
}

internal sealed record ExtraTweaksResult(
    ExtraTweaksStatus Status,
    IReadOnlyList<Tweak> Tweaks);

/// <summary>
/// Coordinates shared asynchronous loading, generation-tracked refreshes, subset merges,
/// cancellation on window close, and import completeness checks for Windows tweaks state.
/// </summary>
internal sealed class TweakStateCoordinator : IDisposable
{
    private sealed class ActiveLoad(int generation)
    {
        internal int Generation { get; } = generation;
        internal Action? CancelAction { get; set; }
        internal bool CancelRequested { get; set; }
        internal Task<TweakLoadOutcome> Task { get; set; } = System.Threading.Tasks.Task.FromResult(
            new TweakLoadOutcome(TweakLoadStatus.Cancelled, null));
    }

    private readonly object _gate = new();
    private int _generation;
    private bool _disposed;
    private TweakSnapshot? _current;
    private TweakLoadOutcome? _lastOutcome;
    private ActiveLoad? _active;

    internal TweakSnapshot? Current
    {
        get { lock (_gate) return _current; }
    }

    internal int Generation
    {
        get { lock (_gate) return _generation; }
    }

    internal bool IsDisposed
    {
        get { lock (_gate) return _disposed; }
    }

    internal async Task<TweakLoadOutcome> EnsureLoadedAsync(
        IReadOnlyCollection<string> expectedIds,
        Func<CancellationToken, Task<TweakLoadData>> loader)
    {
        while (true)
        {
            Task<TweakLoadOutcome> pending;
            int watchedGen;
            Action? toCancel = null;

            lock (_gate)
            {
                if (_disposed) return CancelledOutcome;
                if (_active != null)
                {
                    pending = _active.Task;
                    watchedGen = _active.Generation;
                }
                else if (_current != null && _current.IsCompleteFor(expectedIds))
                {
                    return new(TweakLoadStatus.Ready, _current);
                }
                else
                {
                    (var started, toCancel) = StartFullLoadLocked(loader);
                    pending = started.Task;
                    watchedGen = started.Generation;
                }
            }

            toCancel?.Invoke();
            var outcome = await pending.ConfigureAwait(false);

            lock (_gate)
            {
                if (_disposed) return CancelledOutcome;
                if (_generation != watchedGen)
                {
                    if (_active != null) continue;
                    if (_current != null && _current.IsCompleteFor(expectedIds))
                        return new(TweakLoadStatus.Ready, _current);
                    if (_lastOutcome is { Status: TweakLoadStatus.Failed } failed)
                        return failed;
                    continue;
                }
            }

            return outcome;
        }
    }

    internal Task<TweakLoadOutcome> RefreshAsync(Func<CancellationToken, Task<TweakLoadData>> loader)
    {
        ActiveLoad started;
        Action? toCancel;
        lock (_gate)
        {
            if (_disposed) return Task.FromResult(CancelledOutcome);
            (started, toCancel) = StartFullLoadLocked(loader);
        }

        toCancel?.Invoke();
        return started.Task;
    }

    internal Task<TweakLoadOutcome> RefreshSubsetAsync(
        IReadOnlyCollection<string> expectedIds,
        IReadOnlyCollection<string> subsetIds,
        Func<CancellationToken, Task<TweakSubsetData>> partialLoader,
        Func<CancellationToken, Task<TweakLoadData>> fullLoader)
    {
        ActiveLoad started;
        Action? toCancel;
        lock (_gate)
        {
            if (_disposed) return Task.FromResult(CancelledOutcome);
            if (subsetIds.Count == 0 || _current == null || !_current.IsCompleteFor(expectedIds))
            {
                (started, toCancel) = StartFullLoadLocked(fullLoader);
            }
            else
            {
                var baseSnapshot = _current;
                (started, toCancel) = StartLoadLocked(ct => RunSubsetLoadAsync(baseSnapshot, ct, partialLoader));
            }
        }

        toCancel?.Invoke();
        return started.Task;
    }

    internal TweakLoadOutcome PublishPrecomputed(
        IReadOnlyDictionary<string, TweakEntryState> entries,
        bool tweaksChosen,
        bool hasSystemInfo)
    {
        Action? toCancel;
        TweakLoadOutcome outcome;
        lock (_gate)
        {
            if (_disposed) return CancelledOutcome;
            int gen = ++_generation;
            toCancel = DetachActiveLocked();
            var snapshot = new TweakSnapshot(
                gen,
                new Dictionary<string, TweakEntryState>(entries, StringComparer.Ordinal),
                tweaksChosen,
                hasSystemInfo);
            _current = snapshot;
            outcome = new(TweakLoadStatus.Ready, snapshot);
            _lastOutcome = outcome;
        }

        toCancel?.Invoke();
        return outcome;
    }

    internal void Invalidate(bool onlyIfMissingSystemInfo = false)
    {
        Action? toCancel;
        lock (_gate)
        {
            if (_disposed) return;
            if (onlyIfMissingSystemInfo)
            {
                if (_current is { HasSystemInfo: true }) return;
                if (_current == null && _active == null) return;
            }

            _generation++;
            _current = null;
            _lastOutcome = null;
            toCancel = DetachActiveLocked();
        }

        toCancel?.Invoke();
    }

    public void Dispose()
    {
        Action? toCancel;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
            _current = null;
            _lastOutcome = null;
            toCancel = DetachActiveLocked();
        }

        toCancel?.Invoke();
    }

    internal static ExtraTweaksResult SelectExtraImportTweaks(
        IReadOnlyList<Tweak> catalog,
        IReadOnlySet<string> extraIds,
        TweakSnapshot? snapshot,
        IReadOnlySet<string> pendingSelection)
    {
        if (extraIds.Count == 0)
            return new(ExtraTweaksStatus.Ready, Array.Empty<Tweak>());

        if (snapshot == null || !snapshot.IsCompleteFor(catalog.Select(t => t.Id)))
            return new(ExtraTweaksStatus.IncompleteState, Array.Empty<Tweak>());

        var matched = new List<Tweak>();
        foreach (var tweak in catalog)
        {
            if (!tweak.CanRevert || tweak.Risk >= 2 || tweak.Confirm != null) continue;
            if (!extraIds.Contains(tweak.Id)) continue;
            if (!snapshot.Entries.TryGetValue(tweak.Id, out var st) || !st.Applicable || st.Applied) continue;
            if (pendingSelection.Contains(tweak.Id)) continue;
            matched.Add(tweak);
        }

        return new(ExtraTweaksStatus.Ready, matched);
    }

    private static readonly TweakLoadOutcome CancelledOutcome = new(TweakLoadStatus.Cancelled, null);

    private (ActiveLoad Active, Action? ToCancel) StartFullLoadLocked(
        Func<CancellationToken, Task<TweakLoadData>> loader) =>
        StartLoadLocked(ct => loader(ct));

    private (ActiveLoad Active, Action? ToCancel) StartLoadLocked(
        Func<CancellationToken, Task<TweakLoadData>> work)
    {
        int gen = ++_generation;
        var toCancel = DetachActiveLocked();
        var active = new ActiveLoad(gen);
        _active = active;
        _lastOutcome = null;
        active.Task = ExecuteLoadAsync(active, work);
        return (active, toCancel);
    }

    private async Task<TweakLoadData> RunSubsetLoadAsync(
        TweakSnapshot baseSnapshot,
        CancellationToken ct,
        Func<CancellationToken, Task<TweakSubsetData>> partialLoader)
    {
        var partial = await partialLoader(ct).ConfigureAwait(false);
        var merged = new Dictionary<string, TweakEntryState>(baseSnapshot.Entries, StringComparer.Ordinal);
        foreach (var (id, entry) in partial.Updates)
            merged[id] = entry;
        return new TweakLoadData(merged, partial.TweaksChosen, baseSnapshot.HasSystemInfo);
    }

    private async Task<TweakLoadOutcome> ExecuteLoadAsync(
        ActiveLoad active,
        Func<CancellationToken, Task<TweakLoadData>> work)
    {
        using var cts = new CancellationTokenSource();
        var ct = cts.Token;
        lock (_gate)
        {
            if (active.CancelRequested) cts.Cancel();
            else active.CancelAction = () => CancelSafe(cts);
        }

        try
        {
            var data = await work(ct).ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposed || active.Generation != _generation)
                    return CancelledOutcome;

                var snapshot = new TweakSnapshot(
                    active.Generation,
                    new Dictionary<string, TweakEntryState>(data.Entries, StringComparer.Ordinal),
                    data.TweaksChosen,
                    data.HasSystemInfo);
                _current = snapshot;
                if (ReferenceEquals(_active, active)) _active = null;
                var outcome = new TweakLoadOutcome(TweakLoadStatus.Ready, snapshot);
                _lastOutcome = outcome;
                return outcome;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_active, active)) _active = null;
            }
            return CancelledOutcome;
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (_disposed || active.Generation != _generation)
                    return CancelledOutcome;

                if (ReferenceEquals(_active, active)) _active = null;
                _current = null;
                var outcome = new TweakLoadOutcome(TweakLoadStatus.Failed, null, ex);
                _lastOutcome = outcome;
                return outcome;
            }
        }
        finally
        {
            lock (_gate)
            {
                active.CancelAction = null;
            }
        }
    }

    private Action? DetachActiveLocked()
    {
        var prev = _active;
        _active = null;
        if (prev == null) return null;
        prev.CancelRequested = true;
        return prev.CancelAction;
    }

    private static void CancelSafe(CancellationTokenSource? cts)
    {
        if (cts == null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
