// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Globalization;
using System.IO;

namespace Merno.Core;

internal enum DiskAnalyzeLimitMode
{
    Top10 = 10,
    Top30 = 30,
    All = int.MaxValue
}

internal readonly record struct DiskFolderFilterResult(
    IReadOnlyList<DiskFolderInfo> Items,
    int HiddenTinyCount);

internal readonly record struct DiskPageSlice(
    int RenderCount,
    int Remaining,
    int NextBatch,
    bool HasMoreFooter,
    long ShownBytes);

/// <summary>
/// Pure view-model helpers for the Disk Analyzer pane: path normalization, parent clamping,
/// breadcrumbs, Top10/Top30/All + tiny-folder filtering, pagination slices, and capacity labels.
/// </summary>
internal static class DiskAnalyzerView
{
    internal const long NoiseThresholdBytes = 10L * 1024 * 1024;
    internal const int AnalyzeChunkSize = 50;
    internal const int DrillChunkSize = 25;

    internal static string GetLimitShortLabel(DiskAnalyzeLimitMode mode) => mode switch
    {
        DiskAnalyzeLimitMode.Top10 => "Топ 10",
        DiskAnalyzeLimitMode.Top30 => "Топ 30",
        _ => "Все"
    };

    internal static bool IsAtDriveRoot(string? currentFolderPath, string? selectedDrive) =>
        string.IsNullOrEmpty(currentFolderPath) ||
        string.Equals(NormalizeFolderPath(currentFolderPath), NormalizeDriveRoot(selectedDrive), StringComparison.OrdinalIgnoreCase);

    internal static DiskFolderFilterResult FilterFolders(
        IReadOnlyList<DiskFolderInfo> allItems,
        DiskAnalyzeLimitMode limit,
        bool includeTiny)
    {
        if (limit == DiskAnalyzeLimitMode.Top10)
            return new(allItems.Take(10).ToList(), 0);
        if (limit == DiskAnalyzeLimitMode.Top30)
            return new(allItems.Take(30).ToList(), 0);

        if (includeTiny || allItems.Count <= 30)
            return new(allItems, 0);

        var filtered = new List<DiskFolderInfo>(allItems.Count);
        int hiddenTinyCount = 0;
        for (int i = 0; i < allItems.Count; i++)
        {
            var item = allItems[i];
            if (i < 30 || item.Bytes >= NoiseThresholdBytes)
                filtered.Add(item);
            else
                hiddenTinyCount++;
        }

        return new(filtered, hiddenTinyCount);
    }

    internal static DiskPageSlice SliceRootPage(
        IReadOnlyList<DiskFolderInfo> filtered,
        DiskAnalyzeLimitMode limit,
        int allRenderCap,
        int hiddenTinyCount)
    {
        int cap = limit == DiskAnalyzeLimitMode.All ? Math.Max(0, allRenderCap) : filtered.Count;
        int renderCount = Math.Min(cap, filtered.Count);
        int remaining = Math.Max(0, filtered.Count - renderCount);
        int nextBatch = Math.Min(AnalyzeChunkSize, remaining);
        long shownBytes = 0;
        for (int i = 0; i < renderCount; i++)
            shownBytes += filtered[i].Bytes;
        bool hasMoreFooter = remaining > 0 || hiddenTinyCount > 0;
        return new(renderCount, remaining, nextBatch, hasMoreFooter, shownBytes);
    }

    internal static DiskPageSlice SliceDrillPage(IReadOnlyList<DiskFolderInfo> subfolders, int renderCap)
    {
        int renderCount = Math.Min(Math.Max(0, renderCap), subfolders.Count);
        int remaining = Math.Max(0, subfolders.Count - renderCount);
        int nextBatch = Math.Min(DrillChunkSize, remaining);
        long shownBytes = 0;
        for (int i = 0; i < renderCount; i++)
            shownBytes += subfolders[i].Bytes;
        return new(renderCount, remaining, nextBatch, remaining > 0, shownBytes);
    }

    internal static int NextChunkCap(int currentCount, int totalCount, int chunkSize) =>
        Math.Min(Math.Max(0, totalCount), Math.Max(0, currentCount) + Math.Max(1, chunkSize));

    internal static List<(string Label, string Path)> BuildBreadcrumbSegments(string driveRoot, string folderPath)
    {
        var segments = new List<(string Label, string Path)>();
        string normRoot = NormalizeDriveRoot(driveRoot);
        string normFolder = NormalizeFolderPath(folderPath);

        string baseRoot = normFolder.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase)
            ? normRoot
            : NormalizeDriveRoot(Path.GetPathRoot(normFolder) ?? normRoot);

        if (!string.IsNullOrEmpty(baseRoot))
            segments.Add((baseRoot, baseRoot));

        if (normFolder.Length <= baseRoot.Length)
            return segments;

        string relative = normFolder.StartsWith(baseRoot, StringComparison.OrdinalIgnoreCase)
            ? normFolder[baseRoot.Length..]
            : normFolder;

        string current = baseRoot;
        foreach (string part in relative.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            segments.Add((part, current));
        }

        return segments;
    }

    internal static string GetParentFolderPath(string folderPath, string driveRoot)
    {
        string normRoot = NormalizeDriveRoot(driveRoot);
        string normFolder = NormalizeFolderPath(folderPath);
        if (string.IsNullOrEmpty(normFolder) || string.Equals(normFolder, normRoot, StringComparison.OrdinalIgnoreCase))
            return normRoot;

        string? parent = Directory.GetParent(normFolder)?.FullName;
        if (string.IsNullOrEmpty(parent))
            return normRoot;

        string normParent = NormalizeFolderPath(parent);
        return normParent.Length <= normRoot.Length ? normRoot : normParent;
    }

    internal static string GetFolderDisplayName(string folderPath)
    {
        string norm = NormalizeFolderPath(folderPath);
        string name = Path.GetFileName(norm);
        return string.IsNullOrEmpty(name) ? norm : name;
    }

    internal static string NormalizeFolderPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string trimmed = NormalizeDriveRoot(path);
        try
        {
            string full = Path.GetFullPath(trimmed);
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) &&
                string.Equals(
                    full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
            {
                return NormalizeDriveRoot(root);
            }

            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    internal static string NormalizeDriveRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return "";
        string trimmed = root.Trim();
        if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
            return trimmed + @"\";
        return trimmed;
    }

    internal static string FormatRelativePath(string fullPath, string driveRoot, string label)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return "";
        string rel = fullPath.StartsWith(driveRoot, StringComparison.OrdinalIgnoreCase)
            ? fullPath[driveRoot.Length..]
            : fullPath;
        return string.IsNullOrWhiteSpace(rel) ? label : rel;
    }

    internal static string FormatDriveCapacity(long bytes)
    {
        const double Tb = 1024.0 * 1024 * 1024 * 1024;
        const double Gb = 1024.0 * 1024 * 1024;
        if (bytes >= Tb)
            return $"{(bytes / Tb).ToString("0.#", CultureInfo.GetCultureInfo("ru-RU"))} ТБ";
        return $"{Math.Round(bytes / Gb):0} ГБ";
    }
}
