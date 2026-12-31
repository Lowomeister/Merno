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
    string? Note = null);

/// <summary>Read-only preview enumerator for disk cleanup categories (BleachBit-style).</summary>
public static class CleanPreview
{
    public const int DefaultMaxItems = 200;
    public const int DefaultMaxScanFiles = 20_000;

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

        public CleanPreviewResult Finish(string id, string name, string? note, bool truncated = false)
        {
            var items = new CleanPreviewItem[_heap.Count];
            for (int i = items.Length - 1; i >= 0; --i) items[i] = _heap.Dequeue();
            return new(id, name, items, Count, _total, truncated || Count > _cap, note);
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
        foreach (var item in entries)
            if (item != null) largest.Add(item.Path, item.Bytes, item);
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
            var (entries, dirs) = Leftovers.Scan(ct);
            var items = new LargestEntries(maxItems);
            foreach (var dir in dirs)
            {
                ct.ThrowIfCancellationRequested();
                long dirBytes = Leftovers.DirSize(dir, ct);
                items.Add(dir, dirBytes, new(dir, dirBytes, true));
            }
            foreach (var reg in entries)
            {
                ct.ThrowIfCancellationRequested();
                string fullKey = string.IsNullOrWhiteSpace(reg.Hive) ? (reg.Path ?? "") : $"{reg.Hive}\\{reg.Path}";
                items.Add(fullKey, 0, new(fullKey, 0, true, "Раздел реестра"));
            }
            string? note = items.Count == 0 ? "Остатки удалённых программ не найдены." : null;
            return items.Finish(target.Id, target.Name, note);
        }

        var found = new LargestEntries(maxItems);
        foreach (var (path, bytes) in Cleaner.MeasureFiles(target, ct))
        {
            if (found.Count >= maxScanFiles)
                return found.Finish(target.Id, target.Name, "Показаны данные по части файлов.", truncated: true);
            found.Add(path, bytes);
        }
        ct.ThrowIfCancellationRequested();
        string? emptyNote = found.Count == 0 ? "Нет подходящих файлов для очистки." : null;
        return found.Finish(target.Id, target.Name, emptyNote);
    }
}
