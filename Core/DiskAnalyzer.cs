// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;
using System.Security;

namespace Merno.Core;

/// <summary>Результат измерения одной папки на диске.</summary>
public sealed record DiskFolderInfo(string Path, string Label, long Bytes);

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
    /// Возвращает до <paramref name="maxResults"/> самых крупных подпапок внутри <paramref name="rootDir"/>,
    /// отсортированных по убыванию размера (только папки с <c>Bytes &gt; 0</c>).
    /// </summary>
    public static List<DiskFolderInfo> ScanTopFolders(string rootDir, int maxResults = 10, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(rootDir) || maxResults <= 0)
            return new List<DiskFolderInfo>();

        string normalizedInput = NormalizeInputRoot(rootDir);
        string fullRoot;
        try
        {
            fullRoot = Path.GetFullPath(normalizedInput);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            return new List<DiskFolderInfo>();
        }

        DirectoryInfo rootInfo;
        try
        {
            rootInfo = new DirectoryInfo(fullRoot);
            if (!rootInfo.Exists || IsReparsePoint(rootInfo))
                return new List<DiskFolderInfo>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return new List<DiskFolderInfo>();
        }

        List<(string Path, string Label)> candidates = CollectCandidates(rootInfo, ct);
        if (candidates.Count == 0)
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

    /// <summary>
    /// Быстро оценивает, сколько места на диске занимают системные файлы/папки и программы/игры.
    /// Остальное занятое место относится к пользовательским файлам и данным.
    /// </summary>
    public static DriveStorageBreakdown AnalyzeDriveBreakdown(string rootDir, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(rootDir))
            return new DriveStorageBreakdown(0, 0);

        string fullRoot;
        try
        {
            fullRoot = Path.GetFullPath(NormalizeInputRoot(rootDir));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            return new DriveStorageBreakdown(0, 0);
        }

        DirectoryInfo rootInfo;
        try
        {
            rootInfo = new DirectoryInfo(fullRoot);
            if (!rootInfo.Exists || IsReparsePoint(rootInfo))
                return new DriveStorageBreakdown(0, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return new DriveStorageBreakdown(0, 0);
        }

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
        int fileCounter = 0;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(rootInfo);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            DirectoryInfo current = stack.Pop();

            try
            {
                foreach (FileInfo file in current.EnumerateFiles("*", FlatDirectoryOptions))
                {
                    if ((++fileCounter & 0xFF) == 0)
                        ct.ThrowIfCancellationRequested();

                    try
                    {
                        if ((file.Attributes & FileAttributes.ReparsePoint) == 0)
                            totalBytes += file.Length;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                    {
                        // Пропускаем исчезнувшие или заблокированные файлы.
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Недоступный каталог — пропускаем молча.
            }

            try
            {
                foreach (DirectoryInfo subDir in current.EnumerateDirectories("*", FlatDirectoryOptions))
                {
                    ct.ThrowIfCancellationRequested();

                    try
                    {
                        if (!IsReparsePoint(subDir) && !IsSkippedDirectory(subDir))
                            stack.Push(subDir);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                    {
                        // Пропускаем недоступную подпапку.
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Недоступный каталог — пропускаем молча.
            }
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
