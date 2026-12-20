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

    /// <summary>Pure sorting, totaling, and capping helper for preview items.</summary>
    public static CleanPreviewResult BuildFromEntries(
        string targetId,
        string targetName,
        IEnumerable<CleanPreviewItem> entries,
        int maxItems = DefaultMaxItems,
        string? note = null,
        bool scanTruncated = false)
    {
        int cap = Math.Max(1, maxItems);
        var list = entries
            .Where(e => e != null && !string.IsNullOrWhiteSpace(e.Path))
            .OrderByDescending(e => e.Bytes)
            .ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        long totalBytes = 0;
        foreach (var item in list)
            totalBytes += Math.Max(0, item.Bytes);

        int totalCount = list.Count;
        bool truncated = scanTruncated || totalCount > cap;
        var capped = totalCount > cap ? list.Take(cap).ToList() : list;

        return new CleanPreviewResult(
            targetId,
            targetName,
            capped,
            totalCount,
            totalBytes,
            truncated,
            note);
    }

    /// <summary>Enumerates concrete files/folders for a cleanup category strictly read-only and respecting safe local path rules.</summary>
    public static CleanPreviewResult Preview(
        CleanTarget? requested,
        int maxItems = DefaultMaxItems,
        CancellationToken ct = default)
    {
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
            var (entries, dirs) = Leftovers.Scan();
            var items = new List<CleanPreviewItem>(entries.Count + dirs.Count);
            foreach (var dir in dirs)
            {
                if (ct.IsCancellationRequested) break;
                long dirBytes = SafeDirBytes(dir, ct);
                items.Add(new CleanPreviewItem(dir, dirBytes, true));
            }
            foreach (var reg in entries)
            {
                if (ct.IsCancellationRequested) break;
                string fullKey = string.IsNullOrWhiteSpace(reg.Hive) ? (reg.Path ?? "") : $"{reg.Hive}\\{reg.Path}";
                items.Add(new CleanPreviewItem(fullKey, 0, true, "Раздел реестра"));
            }
            string? note = items.Count == 0 ? "Остатки удалённых программ не найдены." : null;
            return BuildFromEntries(target.Id, target.Name, items, maxItems, note);
        }

        var allowedRoots = catalog.SelectMany(c => c.Paths).ToArray();
        var found = new List<CleanPreviewItem>();
        bool scanTruncated = false;

        foreach (var dir in target.Paths)
        {
            if (ct.IsCancellationRequested) break;
            if (!Cleaner.Safe(dir, allowedRoots)) continue;

            foreach (var fi in Cleaner.Files(dir, target, allowedRoots, checkLock: false))
            {
                if (ct.IsCancellationRequested) break;
                long len;
                try { len = Math.Max(0, fi.Length); }
                catch { continue; }

                found.Add(new CleanPreviewItem(fi.FullName, len, false));
                if (found.Count >= DefaultMaxScanFiles)
                {
                    scanTruncated = true;
                    break;
                }
            }
            if (scanTruncated) break;
        }

        string? emptyNote = found.Count == 0 ? "Нет подходящих файлов для очистки." : null;
        return BuildFromEntries(target.Id, target.Name, found, maxItems, emptyNote, scanTruncated);
    }

    private static long SafeDirBytes(string dir, CancellationToken ct)
    {
        try
        {
            if (!SafeFs.IsLocalNoLinks(dir) || !Directory.Exists(dir)) return 0;
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            long sum = 0;
            int seen = 0;
            foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*", opts))
            {
                if (ct.IsCancellationRequested || ++seen > DefaultMaxScanFiles) break;
                try { sum += Math.Max(0, fi.Length); } catch { }
            }
            return sum;
        }
        catch
        {
            return 0;
        }
    }
}
