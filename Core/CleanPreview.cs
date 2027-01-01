// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

public sealed record CleanPreviewItem(string Path, long Bytes, bool IsDirectory, string? Note = null);

public sealed record CleanPreviewResult(
    string TargetId,
    string TargetName,
    IReadOnlyList<CleanPreviewItem> Items,
    int TotalCount,
    long TotalBytes,
    bool Truncated,
    string? Note = null,
    bool ListTruncated = false,
    bool ScanTruncated = false);

internal readonly record struct CleanMeasureResult(long Bytes, int Count, bool ScanTruncated);

/// <summary>Read-only preview and cancellable size enumerator for disk cleanup categories (BleachBit-style).</summary>
public static class CleanPreview
{
    public const int DefaultMaxItems = 200;
    public const int DefaultMaxScanFiles = 20_000;

    internal const string ScanLimitNote = "неполная оценка (достигнут лимит 20 000 файлов)";
    internal const string ScanLimitToolTip = "Неполная оценка (достигнут лимит 20 000 файлов). При очистке обработаются все подходящие файлы.";

    // The heap root is the worst retained item, including the original order for exact ties.
    private readonly record struct Candidate(long Bytes, string Path, int Index) : IComparable<Candidate>
    {
        public int CompareTo(Candidate other)
        {
            int size = Bytes.CompareTo(other.Bytes);
            if (size != 0) return size;
            int path = StringComparer.OrdinalIgnoreCase.Compare(other.Path, Path);
            return path != 0 ? path : other.Index.CompareTo(Index);
        }
    }

    private sealed class LargestEntries(int maxItems)
    {
        private readonly int _cap = Math.Max(1, maxItems);
        private readonly PriorityQueue<CleanPreviewItem, Candidate> _heap = new();
        private long _total;
        public int Count { get; private set; }

        public void Add(string path, long bytes, CleanPreviewItem? existing = null)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            _total += Math.Max(0, bytes);
            var candidate = new Candidate(bytes, path, Count++);
            if (_heap.Count == _cap && _heap.TryPeek(out _, out var worst))
            {
                if (candidate.CompareTo(worst) <= 0) return;
                _heap.DequeueEnqueue(existing ?? new(path, bytes, false), candidate);
            }
            else _heap.Enqueue(existing ?? new(path, bytes, false), candidate);
        }

        public CleanPreviewResult Finish(string id, string name, string? note, bool scanTruncated = false)
        {
            var items = new CleanPreviewItem[_heap.Count];
            for (int i = items.Length - 1; i >= 0; --i) items[i] = _heap.Dequeue();
            bool listTruncated = Count > _cap;
            return new(
                id,
                name,
                items,
                Count,
                _total,
                scanTruncated || listTruncated,
                note,
                ListTruncated: listTruncated,
                ScanTruncated: scanTruncated);
        }
    }

    /// <summary>Single pass, retaining only the largest entries and the overall totals.</summary>
    public static CleanPreviewResult BuildFromEntries(
        string targetId,
        string targetName,
        IEnumerable<CleanPreviewItem> entries,
        int maxItems = DefaultMaxItems,
        string? note = null,
        bool scanTruncated = false)
    {
        var largest = new LargestEntries(maxItems);
        if (entries != null)
        {
            foreach (var item in entries)
                if (item != null) largest.Add(item.Path, item.Bytes, item);
        }
        return largest.Finish(targetId, targetName, note, scanTruncated);
    }

    /// <summary>Enumerates concrete files/folders for a cleanup category strictly read-only and respecting safe local path rules.</summary>
    public static CleanPreviewResult Preview(
        CleanTarget? requested,
        int maxItems = DefaultMaxItems,
        CancellationToken ct = default,
        int maxScanFiles = DefaultMaxScanFiles)
    {
        ct.ThrowIfCancellationRequested();
        int scanCap = Math.Max(1, maxScanFiles);

        var catalog = Cleaner.Targets();
        var target = Cleaner.CanonicalTarget(requested, catalog);
        if (target == null)
        {
            return new CleanPreviewResult(
                requested?.Id ?? "",
                requested?.Name ?? "",
                Array.Empty<CleanPreviewItem>(),
                0,
                0,
                false,
                "Категория очистки не найдена.");
        }

        if (target.Recycle)
        {
            ct.ThrowIfCancellationRequested();
            long rbBytes = Cleaner.MeasureRecycleBin();
            ct.ThrowIfCancellationRequested();
            string note = rbBytes > 0
                ? $"Содержимое корзины Windows ({Sh.Size(rbBytes)}). Просмотр отдельных файлов недоступен без прав оболочки; при очистке корзина будет полностью опустошена."
                : "Корзина Windows пуста.";
            var items = rbBytes > 0
                ? new[] { new CleanPreviewItem("Корзина Windows", rbBytes, true, "Все удалённые файлы") }
                : Array.Empty<CleanPreviewItem>();
            return BuildFromEntries(target.Id, target.Name, items, maxItems, note);
        }

        if (target.Leftovers)
        {
            ct.ThrowIfCancellationRequested();
            var (entries, dirs) = Leftovers.Scan(ct);
            ct.ThrowIfCancellationRequested();

            var items = new LargestEntries(maxItems);
            bool scanTruncated = false;

            foreach (var dir in dirs)
            {
                ct.ThrowIfCancellationRequested();
                if (items.Count >= scanCap)
                {
                    scanTruncated = true;
                    break;
                }
                var (dirBytes, dirTruncated) = SafeDirBytes(dir, scanCap, ct);
                if (dirTruncated) scanTruncated = true;
                items.Add(dir, dirBytes, new(dir, dirBytes, true));
            }

            if (!scanTruncated)
            {
                foreach (var reg in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (items.Count >= scanCap)
                    {
                        scanTruncated = true;
                        break;
                    }
                    string fullKey = string.IsNullOrWhiteSpace(reg.Hive) ? (reg.Path ?? "") : $"{reg.Hive}\\{reg.Path}";
                    items.Add(fullKey, 0, new(fullKey, 0, true, "Раздел реестра"));
                }
            }

            string? note = items.Count == 0 ? "Остатки удалённых программ не найдены." : null;
            return items.Finish(target.Id, target.Name, note, scanTruncated);
        }

        var allowedRoots = catalog.SelectMany(c => c.Paths).ToArray();
        return PreviewDirectories(target.Id, target.Name, target, allowedRoots, maxItems, scanCap, ct);
    }

    internal static CleanPreviewResult PreviewDirectories(
        string targetId,
        string targetName,
        CleanTarget target,
        IReadOnlyCollection<string> allowedRoots,
        int maxItems = DefaultMaxItems,
        int maxScanFiles = DefaultMaxScanFiles,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        int scanCap = Math.Max(1, maxScanFiles);
        var found = new LargestEntries(maxItems);
        bool scanTruncated = false;

        foreach (var dir in target.Paths)
        {
            ct.ThrowIfCancellationRequested();
            if (!Cleaner.Safe(dir, allowedRoots)) continue;

            foreach (var fi in EnumerateTargetFiles(dir, target, allowedRoots, ct, checkLock: false))
            {
                ct.ThrowIfCancellationRequested();
                long len;
                try { len = Math.Max(0, fi.Length); }
                catch { continue; }

                if (found.Count >= scanCap)
                {
                    scanTruncated = true;
                    break;
                }
                found.Add(fi.FullName, len);
            }
            if (scanTruncated) break;
        }
        ct.ThrowIfCancellationRequested();
        string? emptyNote = found.Count == 0 ? "Нет подходящих файлов для очистки." : null;
        return found.Finish(targetId, targetName, emptyNote, scanTruncated);
    }

    /// <summary>Cancellable read-only size measurement for a cleanup target with bounded file scan limit.</summary>
    internal static CleanMeasureResult MeasureTarget(
        CleanTarget requested,
        CancellationToken ct = default,
        int maxScanFiles = DefaultMaxScanFiles)
    {
        ct.ThrowIfCancellationRequested();
        var catalog = Cleaner.Targets();
        var target = Cleaner.CanonicalTarget(requested, catalog);
        if (target == null) return new CleanMeasureResult(0, 0, false);
        if (target.Dism) return new CleanMeasureResult(-1, 0, false);
        if (target.Recycle)
        {
            ct.ThrowIfCancellationRequested();
            long rb = Cleaner.MeasureRecycleBin();
            ct.ThrowIfCancellationRequested();
            return new CleanMeasureResult(rb, 0, false);
        }
        if (target.Leftovers)
        {
            ct.ThrowIfCancellationRequested();
            long s = Leftovers.Measure(out var count);
            ct.ThrowIfCancellationRequested();
            return new CleanMeasureResult(s, count, false);
        }

        var allowedRoots = catalog.SelectMany(c => c.Paths).ToArray();
        return MeasureDirectories(target, allowedRoots, ct, maxScanFiles);
    }

    internal static CleanMeasureResult MeasureDirectories(
        CleanTarget target,
        IReadOnlyCollection<string> allowedRoots,
        CancellationToken ct = default,
        int maxScanFiles = DefaultMaxScanFiles)
    {
        ct.ThrowIfCancellationRequested();
        int scanCap = Math.Max(1, maxScanFiles);
        long sum = 0;
        int seen = 0;
        bool scanTruncated = false;

        foreach (var dir in target.Paths)
        {
            ct.ThrowIfCancellationRequested();
            if (!Cleaner.Safe(dir, allowedRoots)) continue;

            foreach (var fi in EnumerateTargetFiles(dir, target, allowedRoots, ct, checkLock: false))
            {
                ct.ThrowIfCancellationRequested();
                long len;
                try { len = Math.Max(0, fi.Length); }
                catch { continue; }

                if (seen >= scanCap)
                {
                    scanTruncated = true;
                    break;
                }
                seen++;
                sum += len;
            }
            if (scanTruncated) break;
        }

        return new CleanMeasureResult(sum, seen, scanTruncated);
    }

    /// <summary>Cancellable read-only file enumeration obeying Cleaner's root-safety and busy/age filtering rules.</summary>
    internal static IEnumerable<FileInfo> EnumerateTargetFiles(
        string dir,
        CleanTarget target,
        IEnumerable<string> allowedRoots,
        CancellationToken ct = default,
        bool checkLock = false)
    {
        ct.ThrowIfCancellationRequested();
        if (!Cleaner.Safe(dir, allowedRoots)) yield break;

        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MatchType = MatchType.Simple
        };

        IEnumerator<FileInfo> it;
        try { it = new DirectoryInfo(dir).EnumerateFiles(target.Filter, opts).GetEnumerator(); }
        catch { yield break; }

        DateTime utcNow = DateTime.UtcNow;
        using (it)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                FileInfo fi;
                try
                {
                    if (!it.MoveNext()) break;
                    fi = it.Current;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    break;
                }

                ct.ThrowIfCancellationRequested();
                if (!Cleaner.Busy(fi, target, utcNow, checkLock))
                    yield return fi;
            }
        }
    }

    /// <summary>Formats preview header summary clearly distinguishing top-200 display cap from 20,000-file scan cap.</summary>
    internal static string FormatPreviewSummary(CleanPreviewResult result)
    {
        if (result == null) return "";

        bool listTruncated = result.ListTruncated || (!result.ScanTruncated && result.Truncated && result.TotalCount > result.Items.Count);
        bool scanTruncated = result.ScanTruncated;

        var parts = new List<string>(4);
        if (result.TotalCount > 0)
        {
            string countPrefix = scanTruncated ? "Проверено" : "Найдено";
            parts.Add($"{countPrefix}: {result.TotalCount} {PluralElement(result.TotalCount)}");
            if (result.TotalBytes > 0)
                parts.Add(scanTruncated ? $"от {Sh.Size(result.TotalBytes)}" : Sh.Size(result.TotalBytes));
        }

        if (listTruncated)
            parts.Add($"показаны {result.Items.Count} самых крупных");

        if (scanTruncated)
            parts.Add(ScanLimitNote);

        return string.Join(" · ", parts);
    }

    /// <summary>Formats row size label and tooltip, marking scan-truncated estimates as incomplete.</summary>
    internal static (string Text, string? ToolTip) FormatSizeLabel(long size, int count, bool scanTruncated)
    {
        if (size == -2) return ("…", null);
        if (size == -1) return ("неизвестно", "Размер заранее не узнать");
        if (scanTruncated)
        {
            string approx = size > 0 ? $"от {Sh.Size(size)}" : "от 0 КБ";
            return (approx, ScanLimitToolTip);
        }
        if (size == 0 && count > 0)
            return ($"{count} {PluralRecord(count)}", "Программы, которых уже нет, но Windows их показывает");
        if (size == 0)
            return ("Пусто", null);
        return (Sh.Size(size), null);
    }

    private static string PluralElement(int n)
    {
        int abs = Math.Abs(n) % 100;
        int mod10 = abs % 10;
        if (abs is >= 11 and <= 19) return "элементов";
        if (mod10 == 1) return "элемент";
        if (mod10 is >= 2 and <= 4) return "элемента";
        return "элементов";
    }

    private static string PluralRecord(int n)
    {
        int abs = Math.Abs(n) % 100;
        int mod10 = abs % 10;
        if (abs is >= 11 and <= 19) return "записей";
        if (mod10 == 1) return "запись";
        if (mod10 is >= 2 and <= 4) return "записи";
        return "записей";
    }

    private static (long Bytes, bool Truncated) SafeDirBytes(string dir, int maxScanFiles, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (!SafeFs.IsLocalNoLinks(dir) || !Directory.Exists(dir)) return (0, false);
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            long sum = 0;
            int seen = 0;
            bool truncated = false;
            foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                if (seen >= maxScanFiles)
                {
                    truncated = true;
                    break;
                }
                seen++;
                try { sum += Math.Max(0, fi.Length); } catch { }
            }
            return (sum, truncated);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return (0, false);
        }
    }
}

internal sealed class CleanSizeBatchTicket : IDisposable
{
    private readonly CleanScanCtsLease _lease;
    private int _disposed;

    internal CleanSizeBatchTicket(long sizeGeneration, long cacheGeneration, CleanScanCtsLease lease)
    {
        SizeGeneration = sizeGeneration;
        CacheGeneration = cacheGeneration;
        _lease = lease;
        Token = lease.Token;
    }

    public long SizeGeneration { get; }
    public long CacheGeneration { get; }
    public CancellationToken Token { get; }

    internal IDisposable? TryAcquireChildRef() => _lease.TryAddRef() ? new ChildRef(_lease) : null;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _lease.Release();
    }

    private sealed class ChildRef(CleanScanCtsLease lease) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                lease.Release();
        }
    }
}

internal sealed class CleanPreviewTicket : IDisposable
{
    private readonly CleanScanCtsLease _lease;
    private int _disposed;

    internal CleanPreviewTicket(string targetId, long targetGeneration, long cacheGeneration, long cancelEpoch, CleanScanCtsLease lease)
    {
        TargetId = targetId;
        TargetGeneration = targetGeneration;
        CacheGeneration = cacheGeneration;
        CancelEpoch = cancelEpoch;
        _lease = lease;
        Token = lease.Token;
    }

    public string TargetId { get; }
    public long TargetGeneration { get; }
    public long CacheGeneration { get; }
    public long CancelEpoch { get; }
    public CancellationToken Token { get; }

    internal IDisposable? TryAcquireChildRef() => _lease.TryAddRef() ? new ChildRef(_lease) : null;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _lease.Release();
    }

    private sealed class ChildRef(CleanScanCtsLease lease) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                lease.Release();
        }
    }
}

internal sealed class CleanScanCtsLease : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private int _refs = 1; // owned by coordinator until superseded or cancelled
    private int _ownerReleased;

    public CancellationToken Token => _cts.Token;

    public bool TryAddRef()
    {
        while (true)
        {
            int current = Volatile.Read(ref _refs);
            if (current <= 0) return false;
            if (Interlocked.CompareExchange(ref _refs, current + 1, current) == current)
                return true;
        }
    }

    public void CancelAndReleaseOwner()
    {
        if (Interlocked.Exchange(ref _ownerReleased, 1) != 0)
            return;
        try { _cts.Cancel(); }
        catch (ObjectDisposedException) { }
        Release();
    }

    public void Release()
    {
        if (Interlocked.Decrement(ref _refs) == 0)
            _cts.Dispose();
    }

    public void Dispose() => CancelAndReleaseOwner();
}

/// <summary>
/// Coordinates cleanup size scans and preview scans with a shared concurrency limit,
/// generation counters, cache-reset invalidation, and tab-switch cancellation.
/// </summary>
internal sealed class CleanScanCoordinator : IDisposable
{
    private readonly object _lock = new();
    private readonly SemaphoreSlim _concurrencyGate;
    private readonly Dictionary<string, long> _previewGen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CleanScanCtsLease> _previewLeases = new(StringComparer.OrdinalIgnoreCase);
    private CleanScanCtsLease? _sizeLease;
    private long _cacheGen;
    private long _sizeGen;
    private long _previewCancelEpoch;
    private bool _disposed;

    public CleanScanCoordinator(int? maxConcurrency = null)
    {
        int limit = maxConcurrency.HasValue
            ? Math.Max(1, maxConcurrency.Value)
            : Math.Min(4, Math.Max(1, Environment.ProcessorCount));
        MaxConcurrency = limit;
        _concurrencyGate = new SemaphoreSlim(limit, limit);
    }

    public int MaxConcurrency { get; }

    public long CacheGeneration
    {
        get { lock (_lock) return _cacheGen; }
    }

    public long SizeGeneration
    {
        get { lock (_lock) return _sizeGen; }
    }

    /// <summary>Starts a new size-measurement batch, cancelling any prior size batch (and optionally resetting caches).</summary>
    public CleanSizeBatchTicket BeginSizeBatch(bool resetCache = false)
    {
        CleanScanCtsLease? prevSize;
        List<CleanScanCtsLease>? prevPreviews = null;
        CleanScanCtsLease nextLease;
        long sizeGen;
        long cacheGen;

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            prevSize = _sizeLease;
            _sizeGen++;
            if (resetCache)
            {
                _cacheGen++;
                _previewCancelEpoch++;
                prevPreviews = DetachAllPreviewLeasesUnlocked();
            }

            nextLease = new CleanScanCtsLease();
            _sizeLease = nextLease;
            nextLease.TryAddRef();
            sizeGen = _sizeGen;
            cacheGen = _cacheGen;
        }

        prevSize?.CancelAndReleaseOwner();
        CancelLeases(prevPreviews);
        return new CleanSizeBatchTicket(sizeGen, cacheGen, nextLease);
    }

    /// <summary>Starts a new preview scan for <paramref name="targetId"/>, cancelling any prior preview scan for that category.</summary>
    public CleanPreviewTicket BeginPreview(string targetId)
    {
        string key = (targetId ?? "").Trim();
        CleanScanCtsLease? prevLease;
        CleanScanCtsLease nextLease;
        long targetGen;
        long cacheGen;
        long cancelEpoch;

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _previewLeases.TryGetValue(key, out prevLease);
            targetGen = _previewGen.TryGetValue(key, out var g) ? g + 1 : 1;
            _previewGen[key] = targetGen;
            cacheGen = _cacheGen;
            cancelEpoch = _previewCancelEpoch;

            nextLease = new CleanScanCtsLease();
            _previewLeases[key] = nextLease;
            nextLease.TryAddRef();
        }

        prevLease?.CancelAndReleaseOwner();
        return new CleanPreviewTicket(key, targetGen, cacheGen, cancelEpoch, nextLease);
    }

    /// <summary>Cancels any active preview scan for <paramref name="targetId"/> and bumps its generation.</summary>
    public void CancelPreview(string targetId)
    {
        string key = (targetId ?? "").Trim();
        CleanScanCtsLease? prevLease = null;
        lock (_lock)
        {
            _previewGen[key] = _previewGen.TryGetValue(key, out var g) ? g + 1 : 1;
            if (_previewLeases.TryGetValue(key, out prevLease))
                _previewLeases.Remove(key);
        }
        prevLease?.CancelAndReleaseOwner();
    }

    /// <summary>Invalidates preview cache entries for specific IDs (or all previews when null) and cancels in-flight scans.</summary>
    public void InvalidatePreview(IEnumerable<string>? ids = null)
    {
        List<CleanScanCtsLease>? toCancel = null;
        lock (_lock)
        {
            if (ids == null)
            {
                _previewCancelEpoch++;
                toCancel = DetachAllPreviewLeasesUnlocked();
            }
            else
            {
                foreach (var raw in ids)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string key = raw.Trim();
                    _previewGen[key] = _previewGen.TryGetValue(key, out var g) ? g + 1 : 1;
                    if (_previewLeases.TryGetValue(key, out var lease))
                    {
                        _previewLeases.Remove(key);
                        toCancel ??= new List<CleanScanCtsLease>();
                        toCancel.Add(lease);
                    }
                }
            }
        }
        CancelLeases(toCancel);
    }

    /// <summary>Resets cache generation, bumps scan generations, and cancels all active size and preview scans.</summary>
    public void ResetAllCaches()
    {
        CleanScanCtsLease? prevSize;
        List<CleanScanCtsLease>? prevPreviews;
        lock (_lock)
        {
            _cacheGen++;
            _sizeGen++;
            _previewCancelEpoch++;
            prevSize = _sizeLease;
            _sizeLease = null;
            prevPreviews = DetachAllPreviewLeasesUnlocked();
        }
        prevSize?.CancelAndReleaseOwner();
        CancelLeases(prevPreviews);
    }

    /// <summary>Cancels all active background scans (e.g. when switching away from PageClean or starting cleanup).</summary>
    public void CancelAll()
    {
        CleanScanCtsLease? prevSize;
        List<CleanScanCtsLease>? prevPreviews;
        lock (_lock)
        {
            _sizeGen++;
            _previewCancelEpoch++;
            prevSize = _sizeLease;
            _sizeLease = null;
            prevPreviews = DetachAllPreviewLeasesUnlocked();
        }
        prevSize?.CancelAndReleaseOwner();
        CancelLeases(prevPreviews);
    }

    public bool IsCurrentSizeBatch(CleanSizeBatchTicket ticket)
    {
        lock (_lock) return CanCommitSizeUnlocked(ticket);
    }

    public bool CanCommitPreview(CleanPreviewTicket ticket)
    {
        lock (_lock) return CanCommitPreviewUnlocked(ticket);
    }

    /// <summary>Atomically verifies token + generation before committing a size result.</summary>
    public bool TryCommitSize(CleanSizeBatchTicket ticket, Action commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        lock (_lock)
        {
            if (!CanCommitSizeUnlocked(ticket)) return false;
            commit();
            return true;
        }
    }

    /// <summary>Atomically verifies token + generation before committing a preview result.</summary>
    public bool TryCommitPreview(CleanPreviewTicket ticket, Action commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        lock (_lock)
        {
            if (!CanCommitPreviewUnlocked(ticket)) return false;
            commit();
            return true;
        }
    }

    public Task<T> RunSizeItemAsync<T>(CleanSizeBatchTicket ticket, Func<CancellationToken, T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return RunSizeItemAsync(ticket, ct => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return work(ct);
        }, ct));
    }

    public async Task<T> RunSizeItemAsync<T>(CleanSizeBatchTicket ticket, Func<CancellationToken, Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        using var childRef = ticket.TryAcquireChildRef();
        CancellationToken ct = ticket.Token;
        ct.ThrowIfCancellationRequested();

        await _concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsCurrentSizeBatch(ticket))
                throw new OperationCanceledException(ct);
            return await work(ct).ConfigureAwait(false);
        }
        finally
        {
            try { _concurrencyGate.Release(); }
            catch (ObjectDisposedException) { }
        }
    }

    public Task<T> RunPreviewAsync<T>(CleanPreviewTicket ticket, Func<CancellationToken, T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return RunPreviewAsync(ticket, ct => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return work(ct);
        }, ct));
    }

    public async Task<T> RunPreviewAsync<T>(CleanPreviewTicket ticket, Func<CancellationToken, Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        using var childRef = ticket.TryAcquireChildRef();
        CancellationToken ct = ticket.Token;
        ct.ThrowIfCancellationRequested();

        await _concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!CanCommitPreview(ticket))
                throw new OperationCanceledException(ct);
            return await work(ct).ConfigureAwait(false);
        }
        finally
        {
            try { _concurrencyGate.Release(); }
            catch (ObjectDisposedException) { }
        }
    }

    public void Dispose()
    {
        CleanScanCtsLease? prevSize;
        List<CleanScanCtsLease>? prevPreviews;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _cacheGen++;
            _sizeGen++;
            _previewCancelEpoch++;
            prevSize = _sizeLease;
            _sizeLease = null;
            prevPreviews = DetachAllPreviewLeasesUnlocked();
        }
        prevSize?.Dispose();
        CancelLeases(prevPreviews);
        _concurrencyGate.Dispose();
    }

    private bool CanCommitSizeUnlocked(CleanSizeBatchTicket ticket) =>
        !_disposed &&
        !ticket.Token.IsCancellationRequested &&
        ticket.SizeGeneration == _sizeGen &&
        ticket.CacheGeneration == _cacheGen;

    private bool CanCommitPreviewUnlocked(CleanPreviewTicket ticket) =>
        !_disposed &&
        !ticket.Token.IsCancellationRequested &&
        ticket.CacheGeneration == _cacheGen &&
        ticket.CancelEpoch == _previewCancelEpoch &&
        _previewGen.TryGetValue(ticket.TargetId, out var currentGen) &&
        currentGen == ticket.TargetGeneration;

    private List<CleanScanCtsLease>? DetachAllPreviewLeasesUnlocked()
    {
        if (_previewLeases.Count == 0) return null;
        var list = _previewLeases.Values.ToList();
        _previewLeases.Clear();
        return list;
    }

    private static void CancelLeases(List<CleanScanCtsLease>? leases)
    {
        if (leases == null) return;
        foreach (var lease in leases)
            lease.Dispose();
    }
}
