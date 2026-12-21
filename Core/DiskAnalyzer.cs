// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Security;

namespace Merno.Core;

/// <summary>Результат измерения одной папки на диске.</summary>
public sealed record DiskFolderInfo(string Path, string Label, long Bytes);

/// <summary>Result of inspecting a folder: direct files size and all non-empty subfolders.</summary>
public sealed record DiskFolderContents(
    string FolderPath,
    long DirectFilesBytes,
    IReadOnlyList<DiskFolderInfo> Subfolders);

/// <summary>Распределение занятого места на диске по крупным категориям.</summary>
public sealed record DriveStorageBreakdown(long SystemBytes, long AppsBytes);

/// <summary>
/// Безопасный анализ самых тяжёлых папок на диске или в выбранном каталоге.
/// Пропускает ссылки (reparse points), недоступные папки и системные каталоги вроде WinSxS.
/// </summary>
public static class DiskAnalyzer
{
    private static readonly HashSet<string> DriveContainers = new(StringComparer.OrdinalIgnoreCase)
    {
        "Users",
        "Program Files",
        "Program Files (x86)",
        "ProgramData",
        "Games"
    };

    private static readonly HashSet<string> SystemRootFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "pagefile.sys",
        "hiberfil.sys",
        "swapfile.sys",
        "DumpStack.log.tmp"
    };

    private static readonly HashSet<string> SystemRootFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows",
        "Recovery",
        "Boot",
        "MSOCache",
        "Config.Msi"
    };

    private static readonly HashSet<string> AppsAndGamesRootFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Program Files",
        "Program Files (x86)",
        "ProgramData",
        "WindowsApps",
        "WpSystem",
        "Games",
        "Steam",
        "SteamLibrary",
        "Epic Games",
        "GOG Galaxy",
        "XboxGames",
        "Riot Games",
        "Battle.net",
        "Ubisoft",
        "Ubisoft Game Launcher",
        "EA Games",
        "Origin Games",
        "Rockstar Games",
        "Wargaming.net",
        "Lesta",
        "VK Play",
        "MyGames",
        "Apps",
        "Programs",
        "Software",
        "Soft"
    };

    private static readonly Dictionary<string, string> UserFolderLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Downloads"] = "Загрузки",
        ["Desktop"] = "Рабочий стол",
        ["Documents"] = "Документы",
        ["Videos"] = "Видео",
        ["Pictures"] = "Изображения",
        ["Music"] = "Музыка"
    };

    private static readonly EnumerationOptions FlatDirectoryOptions = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        RecurseSubdirectories = false
    };

    /// <summary>
    /// Возвращает все непустые подпапки внутри <paramref name="rootDir"/>,
    /// отсортированные по убыванию размера (только папки с <c>Bytes &gt; 0</c>).
    /// </summary>
    public static List<DiskFolderInfo> ScanFolders(string rootDir, CancellationToken ct = default) =>
        ScanTopFolders(rootDir, int.MaxValue, ct);

    /// <summary>
    /// Возвращает до <paramref name="maxResults"/> самых крупных подпапок внутри <paramref name="rootDir"/>,
    /// отсортированных по убыванию размера (только папки с <c>Bytes &gt; 0</c>).
    /// </summary>
    public static List<DiskFolderInfo> ScanTopFolders(string rootDir, int maxResults = 10, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (maxResults <= 0 || !TryResolveValidDirectory(rootDir, checkSkipped: false, out DirectoryInfo? rootInfo))
            return new List<DiskFolderInfo>();

        List<(string Path, string Label)> candidates = CollectCandidates(rootInfo!, ct);
        return MeasureAndSortCandidates(candidates, maxResults, ct);
    }

    /// <summary>
    /// Safely scans all non-empty subfolders inside <paramref name="folderPath"/> (up to <paramref name="maxResults"/>),
    /// sorted by size descending. For Steam libraries (<c>steamapps\common</c>), promotes game folders to the top level.
    /// </summary>
    public static List<DiskFolderInfo> ScanSubfolders(string folderPath, int maxResults = int.MaxValue, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (maxResults <= 0 || !TryResolveValidDirectory(folderPath, checkSkipped: true, out DirectoryInfo? rootInfo))
            return new List<DiskFolderInfo>();

        List<(string Path, string Label)> candidates = CollectSubfolderCandidates(rootInfo!, ct);
        return MeasureAndSortCandidates(candidates, maxResults, ct);
    }

    /// <summary>
    /// Inspects <paramref name="folderPath"/> and returns the total size of direct files in that folder
    /// along with all non-empty subfolders sorted by size descending.
    /// </summary>
    public static DiskFolderContents ScanFolderContents(string folderPath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryResolveValidDirectory(folderPath, checkSkipped: true, out DirectoryInfo? rootInfo))
            return new DiskFolderContents(folderPath ?? string.Empty, 0, Array.Empty<DiskFolderInfo>());

        long directFilesBytes = MeasureDirectFiles(rootInfo!, ct);
        List<(string Path, string Label)> candidates = CollectSubfolderCandidates(rootInfo!, ct);
        List<DiskFolderInfo> subfolders = MeasureAndSortCandidates(candidates, int.MaxValue, ct);
        return new DiskFolderContents(rootInfo!.FullName, directFilesBytes, subfolders);
    }

    /// <summary>
    /// Safely sums sizes of direct non-reparse files inside <paramref name="folderPath"/> (excluding subfolders).
    /// </summary>
    public static long MeasureDirectFiles(string folderPath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryResolveValidDirectory(folderPath, checkSkipped: true, out DirectoryInfo? rootInfo))
            return 0;

        return MeasureDirectFiles(rootInfo!, ct);
    }

    private static List<DiskFolderInfo> MeasureAndSortCandidates(
        List<(string Path, string Label)> candidates,
        int maxResults,
        CancellationToken ct)
    {
        if (candidates.Count == 0 || maxResults <= 0)
            return new List<DiskFolderInfo>();

        var results = new ConcurrentBag<DiskFolderInfo>();
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(4, Math.Max(1, Environment.ProcessorCount)),
            CancellationToken = ct
        };

        Parallel.ForEach(candidates, parallelOptions, candidate =>
        {
            ct.ThrowIfCancellationRequested();
            long bytes = MeasureFolder(candidate.Path, ct);
            if (bytes > 0)
                results.Add(new DiskFolderInfo(candidate.Path, candidate.Label, bytes));
        });

        return results
            .OrderByDescending(item => item.Bytes)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .Take(maxResults)
            .ToList();
    }

    private static bool TryResolveValidDirectory(string path, bool checkSkipped, out DirectoryInfo? dirInfo)
    {
        dirInfo = null;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string normalized = NormalizeInputRoot(path);
        if (!SafeFs.IsLocal(normalized))
            return false;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(normalized);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            return false;
        }

        if (!SafeFs.IsLocal(fullPath))
            return false;

        try
        {
            var info = new DirectoryInfo(fullPath);
            if (!info.Exists || IsReparsePoint(info) || !SafeFs.IsLocalNoLinks(fullPath) || (checkSkipped && IsSkippedDirectory(info)))
                return false;

            dirInfo = info;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Быстро оценивает, сколько места на диске занимают системные файлы/папки и программы/игры.
    /// Остальное занятое место относится к пользовательским файлам и данным.
    /// </summary>
    public static DriveStorageBreakdown AnalyzeDriveBreakdown(string rootDir, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryResolveValidDirectory(rootDir, checkSkipped: false, out DirectoryInfo? resolvedRoot))
            return new DriveStorageBreakdown(0, 0);

        DirectoryInfo rootInfo = resolvedRoot!;

        long systemBytes = 0;
        try
        {
            foreach (FileInfo file in rootInfo.EnumerateFiles("*", FlatDirectoryOptions))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if ((file.Attributes & FileAttributes.ReparsePoint) == 0 && SystemRootFiles.Contains(file.Name))
                        systemBytes += file.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
        }

        var targets = new List<(string Path, bool IsSystem)>();
        foreach (DirectoryInfo topDir in EnumerateChildDirectoriesSafe(rootInfo, ct))
        {
            if (SystemRootFolders.Contains(topDir.Name))
            {
                targets.Add((topDir.FullName, true));
                continue;
            }

            if (AppsAndGamesRootFolders.Contains(topDir.Name) || HasSteamLibraryMarker(topDir))
                targets.Add((topDir.FullName, false));
        }

        if (targets.Count == 0)
            return new DriveStorageBreakdown(systemBytes, 0);

        long appsBytes = 0;
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(4, Math.Max(1, Environment.ProcessorCount)),
            CancellationToken = ct
        };

        Parallel.ForEach(targets, parallelOptions, target =>
        {
            ct.ThrowIfCancellationRequested();
            long bytes = MeasureFolder(target.Path, ct);
            if (bytes <= 0)
                return;

            if (target.IsSystem)
                Interlocked.Add(ref systemBytes, bytes);
            else
                Interlocked.Add(ref appsBytes, bytes);
        });

        return new DriveStorageBreakdown(systemBytes, appsBytes);
    }

    private static bool HasSteamLibraryMarker(DirectoryInfo dir)
    {
        try
        {
            return Directory.Exists(Path.Combine(dir.FullName, "steamapps"));
        }
        catch
        {
            return false;
        }
    }

    private static readonly EnumerationOptions RecursiveMeasureOptions = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        RecurseSubdirectories = true
    };

    /// <summary>
    /// Безопасно подсчитывает суммарный размер всех доступных файлов внутри <paramref name="path"/>,
    /// пропуская reparse points, WinSxS, корзину и System Volume Information.
    /// </summary>
    internal static long MeasureFolder(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(path))
            return 0;

        DirectoryInfo rootInfo;
        try
        {
            rootInfo = new DirectoryInfo(path);
            if (!rootInfo.Exists || IsReparsePoint(rootInfo) || IsSkippedDirectory(rootInfo))
                return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or SecurityException)
        {
            return 0;
        }

        long totalBytes = 0;
        int entryCounter = 0;
        try
        {
            var enumerable = new FileSystemEnumerable<long>(
                rootInfo.FullName,
                (ref FileSystemEntry entry) => entry.Length,
                RecursiveMeasureOptions)
            {
                ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                {
                    ct.ThrowIfCancellationRequested();
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        return false;
                    return !IsSkippedDirectoryName(entry.FileName, entry.Directory);
                },
                ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                {
                    if ((++entryCounter & 0xFF) == 0)
                        ct.ThrowIfCancellationRequested();
                    return !entry.IsDirectory && (entry.Attributes & FileAttributes.ReparsePoint) == 0;
                }
            };

            foreach (long length in enumerable)
                totalBytes += length;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Inaccessible directory - ignore silently.
        }

        return totalBytes;
    }

    private static long MeasureDirectFiles(DirectoryInfo dir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        long totalBytes = 0;
        int fileCounter = 0;

        try
        {
            var enumerable = new FileSystemEnumerable<long>(
                dir.FullName,
                (ref FileSystemEntry entry) => entry.Length,
                FlatDirectoryOptions)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                {
                    if ((++fileCounter & 0xFF) == 0)
                        ct.ThrowIfCancellationRequested();
                    return !entry.IsDirectory && (entry.Attributes & FileAttributes.ReparsePoint) == 0;
                }
            };

            foreach (long length in enumerable)
                totalBytes += length;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Inaccessible directory - ignore silently.
        }

        return totalBytes;
    }

    private static List<(string Path, string Label)> CollectCandidates(DirectoryInfo rootInfo, CancellationToken ct)
    {
        var candidates = new List<(string Path, string Label)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool driveRoot = IsDriveRoot(rootInfo.FullName);
        string? currentUserName = driveRoot ? TryGetCurrentUserFolderName() : null;

        void AddCandidate(string candidatePath, string label)
        {
            if (seen.Add(candidatePath))
                candidates.Add((candidatePath, label));
        }

        foreach (DirectoryInfo topDir in EnumerateChildDirectoriesSafe(rootInfo, ct))
        {
            if (!driveRoot)
            {
                AddCandidate(topDir.FullName, topDir.Name);
                continue;
            }

            if (string.Equals(topDir.Name, "Users", StringComparison.OrdinalIgnoreCase))
            {
                CollectUserCandidates(topDir, currentUserName, AddCandidate, ct);
                continue;
            }

            if (DriveContainers.Contains(topDir.Name))
            {
                foreach (DirectoryInfo containerChild in EnumerateChildDirectoriesSafe(topDir, ct))
                    AddCandidate(containerChild.FullName, $@"{topDir.Name}\{containerChild.Name}");
                continue;
            }

            AddCandidate(topDir.FullName, topDir.Name);
        }

        return candidates;
    }

    private static List<(string Path, string Label)> CollectSubfolderCandidates(DirectoryInfo rootInfo, CancellationToken ct)
    {
        var candidates = new List<(string Path, string Label)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string candidatePath, string label)
        {
            if (seen.Add(candidatePath))
                candidates.Add((candidatePath, label));
        }

        bool isSteamAppsRoot = string.Equals(rootInfo.Name, "steamapps", StringComparison.OrdinalIgnoreCase);

        foreach (DirectoryInfo subDir in EnumerateChildDirectoriesSafe(rootInfo, ct))
        {
            if (isSteamAppsRoot && string.Equals(subDir.Name, "common", StringComparison.OrdinalIgnoreCase))
            {
                foreach (DirectoryInfo gameDir in EnumerateChildDirectoriesSafe(subDir, ct))
                    AddCandidate(gameDir.FullName, gameDir.Name);
                continue;
            }

            if (string.Equals(subDir.Name, "steamapps", StringComparison.OrdinalIgnoreCase))
            {
                List<DirectoryInfo> steamAppsChildren = EnumerateChildDirectoriesSafe(subDir, ct).ToList();
                DirectoryInfo? commonDir = steamAppsChildren.FirstOrDefault(
                    d => string.Equals(d.Name, "common", StringComparison.OrdinalIgnoreCase));

                if (commonDir != null)
                {
                    foreach (DirectoryInfo gameDir in EnumerateChildDirectoriesSafe(commonDir, ct))
                        AddCandidate(gameDir.FullName, gameDir.Name);

                    foreach (DirectoryInfo otherSteamDir in steamAppsChildren)
                    {
                        if (!string.Equals(otherSteamDir.Name, "common", StringComparison.OrdinalIgnoreCase))
                            AddCandidate(otherSteamDir.FullName, $@"{subDir.Name}\{otherSteamDir.Name}");
                    }
                    continue;
                }
            }

            AddCandidate(subDir.FullName, subDir.Name);
        }

        return candidates;
    }

    private static void CollectUserCandidates(
        DirectoryInfo usersDir,
        string? currentUserName,
        Action<string, string> addCandidate,
        CancellationToken ct)
    {
        foreach (DirectoryInfo userDir in EnumerateChildDirectoriesSafe(usersDir, ct))
        {
            bool isCurrentUser = !string.IsNullOrEmpty(currentUserName)
                && string.Equals(userDir.Name, currentUserName, StringComparison.OrdinalIgnoreCase);

            foreach (DirectoryInfo child in EnumerateChildDirectoriesSafe(userDir, ct))
            {
                if (string.Equals(child.Name, "AppData", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (DirectoryInfo appDataChild in EnumerateChildDirectoriesSafe(child, ct))
                    {
                        string baseLabel = $@"AppData\{appDataChild.Name}";
                        string label = isCurrentUser ? baseLabel : $"{baseLabel} ({userDir.Name})";
                        addCandidate(appDataChild.FullName, label);
                    }
                    continue;
                }

                string friendlyName = UserFolderLabels.TryGetValue(child.Name, out string? localized)
                    ? localized
                    : child.Name;
                string candidateLabel = isCurrentUser ? friendlyName : $"{friendlyName} ({userDir.Name})";
                addCandidate(child.FullName, candidateLabel);
            }
        }
    }

    private static IEnumerable<DirectoryInfo> EnumerateChildDirectoriesSafe(DirectoryInfo parent, CancellationToken ct)
    {
        IEnumerable<DirectoryInfo> children;
        try
        {
            children = parent.EnumerateDirectories("*", FlatDirectoryOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            yield break;
        }

        using IEnumerator<DirectoryInfo> enumerator = children.GetEnumerator();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            bool hasNext;
            DirectoryInfo current;
            try
            {
                hasNext = enumerator.MoveNext();
                if (!hasNext)
                    yield break;
                current = enumerator.Current;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                yield break;
            }

            bool skip;
            try
            {
                skip = IsReparsePoint(current) || IsSkippedDirectory(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                skip = true;
            }

            if (!skip)
                yield return current;
        }
    }

    private static string NormalizeInputRoot(string rootDir)
    {
        string trimmed = rootDir.Trim();
        if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
            return trimmed + Path.DirectorySeparatorChar;
        return trimmed;
    }

    private static bool IsDriveRoot(string fullPath)
    {
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
            return false;

        return string.Equals(
            fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsReparsePoint(FileSystemInfo info) =>
        (info.Attributes & FileAttributes.ReparsePoint) != 0;

    private static bool IsSkippedDirectoryName(ReadOnlySpan<char> name, ReadOnlySpan<char> parentDir)
    {
        if (name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (name.Equals("WinSxS", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> trimmed = parentDir.TrimEnd("\\/".AsSpan());
            int sep = trimmed.LastIndexOfAny('\\', '/');
            ReadOnlySpan<char> parentName = sep >= 0 ? trimmed[(sep + 1)..] : trimmed;
            if (parentName.Equals("Windows", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool IsSkippedDirectory(DirectoryInfo dir)
    {
        string name = dir.Name;
        if (string.Equals(name, "$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "System Volume Information", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(name, "WinSxS", StringComparison.OrdinalIgnoreCase) &&
            dir.Parent is { } parent &&
            string.Equals(parent.Name, "Windows", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static string? TryGetCurrentUserFolderName()
    {
        try
        {
            string profile = CleanupPaths.Profile;
            string name = Path.GetFileName(profile.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return string.IsNullOrWhiteSpace(name) ? Environment.UserName : name;
        }
        catch
        {
            return Environment.UserName;
        }
    }
}
