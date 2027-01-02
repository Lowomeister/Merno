// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

[Flags]
internal enum CleanScanScopes
{
    None = 0,
    DiskPreview = 1,
    DiskMeasure = 2,
    HomeCheck = 4,
    HomeAdvice = 8,
    Disk = DiskPreview | DiskMeasure,
    Home = HomeCheck | HomeAdvice,
    All = Disk | Home
}

/// <summary>Authoritative cached measurement for a cleanup category, tracking completeness and version.</summary>
internal sealed record CleanMeasurementSnapshot(
    long Bytes,
    int Count,
    bool IsComplete,
    DateTime MeasuredAt,
    long Version,
    CleanPreviewResult? Preview = null,
    bool SizeUnavailable = false);

/// <summary>
/// Thread-safe unified scan coordinator for Disk tab measurements/previews and Home/Tips scans.
/// Enforces one shared concurrency limit, scoped cancellation, version-based staleness checks,
/// and completeness protection (an incomplete estimate never overwrites a complete full size).
/// </summary>
internal sealed class CleanScanQueue(int concurrency) : IDisposable
{
    private readonly record struct RunKey(string Id, bool RequiresComplete);

    private sealed class Request : IDisposable
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CleanScanScopes Scopes;
        internal Task Completion => Done.Task;

        public void Dispose() => Stop.Dispose();
    }

    private sealed class RunKeyComparer : IEqualityComparer<RunKey>
    {
        internal static readonly RunKeyComparer Instance = new();
        public bool Equals(RunKey x, RunKey y) =>
            x.RequiresComplete == y.RequiresComplete &&
            StringComparer.OrdinalIgnoreCase.Equals(x.Id, y.Id);
        public int GetHashCode(RunKey obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Id), obj.RequiresComplete);
    }

    private readonly object _gate = new();
    private readonly Dictionary<RunKey, Request> _running = new(RunKeyComparer.Instance);
    private readonly Dictionary<string, long> _versions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CleanMeasurementSnapshot> _snapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _slots = new(Math.Max(1, concurrency));
    private long _versionSeq;
    private int _outstanding;
    private bool _disposed;

    public void Dispose()
    {
        List<Request>? toCancel = null;
        bool disposeSlotsNow = false;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_outstanding == 0)
            {
                disposeSlotsNow = true;
            }
            else if (_running.Count > 0)
            {
                toCancel = _running.Values.ToList();
                _running.Clear();
            }
        }

        if (toCancel != null)
        {
            foreach (var request in toCancel)
                CancelRequestSafe(request);
        }
        if (disposeSlotsNow)
            _slots.Dispose();
    }

    /// <summary>Returns the current invalidation version for <paramref name="id"/>.</summary>
    internal long GetVersion(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return 0;
        lock (_gate)
            return _versions.GetValueOrDefault(id);
    }

    /// <summary>Reads the current cached snapshot for <paramref name="id"/>, if any.</summary>
    internal bool TryGetSnapshot(string id, out CleanMeasurementSnapshot? snapshot)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            snapshot = null;
            return false;
        }
        lock (_gate)
            return _snapshots.TryGetValue(id, out snapshot);
    }

    /// <summary>
    /// Publishes a scan result if the category version still matches <paramref name="expectedVersion"/>
    /// and cancellation was not requested. Never replaces an existing complete full size with an
    /// incomplete estimate for the same version.
    /// </summary>
    internal bool TryPublish(
        string id,
        long expectedVersion,
        long bytes,
        int count,
        bool isComplete,
        CleanPreviewResult? preview,
        out CleanMeasurementSnapshot effective,
        CancellationToken ct = default,
        DateTime? measuredAt = null,
        bool sizeUnavailable = false)
    {
        effective = default!;
        if (string.IsNullOrWhiteSpace(id) || ct.IsCancellationRequested)
            return false;

        lock (_gate)
        {
            if (_disposed || ct.IsCancellationRequested)
                return false;

            long currentVersion = _versions.GetValueOrDefault(id);
            if (currentVersion != expectedVersion)
                return false;

            DateTime now = measuredAt ?? DateTime.Now;
            long normalizedBytes = sizeUnavailable ? -1 : bytes;

            if (_snapshots.TryGetValue(id, out var existing) &&
                existing.Version == currentVersion &&
                existing.IsComplete &&
                !existing.SizeUnavailable &&
                existing.Bytes >= 0 &&
                (!isComplete || sizeUnavailable))
            {
                // Preserve authoritative complete full size; attach preview list if provided.
                effective = preview != null
                    ? existing with { Preview = preview }
                    : existing;
                _snapshots[id] = effective;
                return true;
            }

            CleanPreviewResult? retainedPreview = preview;
            if (retainedPreview == null &&
                _snapshots.TryGetValue(id, out var prev) &&
                prev.Version == currentVersion &&
                prev.Preview != null &&
                !sizeUnavailable)
            {
                retainedPreview = prev.Preview;
            }

            effective = new CleanMeasurementSnapshot(
                Bytes: normalizedBytes,
                Count: Math.Max(0, count),
                IsComplete: isComplete && !sizeUnavailable,
                MeasuredAt: now,
                Version: currentVersion,
                Preview: retainedPreview,
                SizeUnavailable: sizeUnavailable);
            _snapshots[id] = effective;
            return true;
        }
    }

    /// <summary>
    /// Invalidates cached snapshots, bumps versions so late responses are discarded,
    /// and cancels active scans for the specified category IDs (or all categories when null).
    /// </summary>
    internal void Invalidate(IEnumerable<string>? ids = null)
    {
        List<Request> toCancel;
        lock (_gate)
        {
            if (ids == null)
            {
                long next = ++_versionSeq;
                var allIds = new HashSet<string>(_versions.Keys, StringComparer.OrdinalIgnoreCase);
                foreach (var k in _snapshots.Keys) allIds.Add(k);
                foreach (var k in _running.Keys) allIds.Add(k.Id);
                foreach (var id in allIds) _versions[id] = next;
                _snapshots.Clear();
                toCancel = _running.Values.ToList();
                _running.Clear();
            }
            else
            {
                var idSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in ids)
                {
                    if (!string.IsNullOrWhiteSpace(raw)) idSet.Add(raw);
                }
                if (idSet.Count == 0) return;

                long next = ++_versionSeq;
                foreach (var id in idSet)
                {
                    _versions[id] = next;
                    _snapshots.Remove(id);
                }

                toCancel = new List<Request>();
                foreach (var kv in _running.ToArray())
                {
                    if (!idSet.Contains(kv.Key.Id)) continue;
                    _running.Remove(kv.Key);
                    toCancel.Add(kv.Value);
                }
            }
        }

        foreach (var request in toCancel)
            CancelRequestSafe(request);
    }

    internal void InvalidateAll() => Invalidate(null);

    /// <summary>Schedules or coalesces a Disk tab scan (legacy signature preserved for compatibility).</summary>
    internal Task RunAsync(string id, bool measuring, Func<CancellationToken, Task> work) =>
        RunScopedAsync(id, measuring ? CleanScanScopes.DiskMeasure : CleanScanScopes.DiskPreview, requiresComplete: false, work);

    /// <summary>Schedules or coalesces a scan tagged with its caller scope under the shared concurrency limit.</summary>
    internal Task RunScopedAsync(
        string id,
        CleanScanScopes scope,
        bool requiresComplete,
        Func<CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var key = new RunKey(id, requiresComplete);
        Request request;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_running.TryGetValue(key, out var current))
            {
                current.Scopes |= scope;
                return current.Completion;
            }

            request = new Request { Scopes = scope };
            _running.Add(key, request);
            _outstanding++;
        }

        _ = ExecuteAsync(key, request, work);
        return request.Completion;
    }

    internal void Cancel(string id, bool previewOnly = false)
    {
        List<Request>? toCancel = null;
        lock (_gate)
        {
            foreach (var kv in _running.ToArray())
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(kv.Key.Id, id)) continue;
                var request = kv.Value;
                if (previewOnly)
                {
                    request.Scopes &= ~CleanScanScopes.DiskPreview;
                    if (request.Scopes != CleanScanScopes.None) continue;
                }
                _running.Remove(kv.Key);
                toCancel ??= new List<Request>();
                toCancel.Add(request);
            }
        }

        if (toCancel != null)
        {
            foreach (var request in toCancel)
                CancelRequestSafe(request);
        }
    }

    /// <summary>Cancels requests that belong only to <paramref name="scope"/> without disrupting other active scopes.</summary>
    internal void CancelScope(CleanScanScopes scope)
    {
        if (scope == CleanScanScopes.None) return;
        List<Request>? toCancel = null;
        lock (_gate)
        {
            foreach (var kv in _running.ToArray())
            {
                var request = kv.Value;
                if ((request.Scopes & scope) == CleanScanScopes.None) continue;
                request.Scopes &= ~scope;
                if (request.Scopes != CleanScanScopes.None) continue;
                _running.Remove(kv.Key);
                toCancel ??= new List<Request>();
                toCancel.Add(request);
            }
        }

        if (toCancel != null)
        {
            foreach (var request in toCancel)
                CancelRequestSafe(request);
        }
    }

    internal void CancelAll()
    {
        List<Request> toCancel;
        lock (_gate)
        {
            toCancel = _running.Values.ToList();
            _running.Clear();
        }

        foreach (var request in toCancel)
            CancelRequestSafe(request);
    }

    private static void CancelRequestSafe(Request request)
    {
        try { request.Stop.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task ExecuteAsync(RunKey key, Request request, Func<CancellationToken, Task> work)
    {
        var token = request.Stop.Token;
        Exception? failure = null;
        try
        {
            await _slots.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                await work(token).ConfigureAwait(false);
            }
            finally { _slots.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Obsolete scans never publish partial results.
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            bool disposeSlots = false;
            lock (_gate)
            {
                if (_running.TryGetValue(key, out var current) && ReferenceEquals(current, request))
                    _running.Remove(key);
                if (--_outstanding == 0 && _disposed)
                    disposeSlots = true;
            }
            request.Dispose();
            if (disposeSlots) _slots.Dispose();
            if (failure != null) request.Done.TrySetException(failure);
            else request.Done.TrySetResult();
        }
    }
}
