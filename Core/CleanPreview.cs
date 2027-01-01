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

