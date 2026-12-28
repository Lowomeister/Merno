// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Merno.Core;

public sealed class DownloadsInstallerFinding
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Detail { get; set; } = "";
    public long Bytes { get; set; }
    public List<string> FilePaths { get; set; } = new();
    public bool IsDuplicate { get; set; }
    public int AgeDays { get; set; }
    public char DriveLetter { get; set; }
}

public sealed class WslVhdxFinding
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string DistroName { get; set; } = "";
    public string VhdxPath { get; set; } = "";
    public long Bytes { get; set; }
    public string Description { get; set; } = "";
    public string Detail { get; set; } = "";
    public bool RequiresAdmin { get; set; }
}

public sealed class DevCacheFinding
{
    public string Id { get; set; } = "";
    public string ToolName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Detail { get; set; } = "";
    public List<string> CacheDirs { get; set; } = new();
    public long Bytes { get; set; }
}

/// <summary>
/// Read-only diagnostics and safe cleanup/compaction actions for Smart Audit:
/// old and duplicate installers in Downloads, bloated WSL2/Docker virtual disks (VHDX),
/// and large developer tool package caches (without overlapping Cleaner.Targets).
/// </summary>
public static class DevDiskAudit
{
    internal const int OldInstallerMinAgeDays = 30;
    internal const long MinWslVhdxBytes = 1L * 1024 * 1024 * 1024;
    internal const long MinDevCacheBytes = 250L * 1024 * 1024;

    private const string LxssRegPath = @"Software\Microsoft\Windows\CurrentVersion\Lxss";

    private static readonly HashSet<string> DownloadsInstallerExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".msixbundle", ".iso"
    };

    private static readonly Regex CopySuffixRegex = new(
        @"(?:\s*\(\d+\)|\s*[-—–]\s*Copy(?:\s*\(\d+\))?|\s*[-—–]\s*копия(?:\s*\(\d+\))?|\s*\(копия(?:\s*\d+)?\))\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> WslDockerProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "vmmem", "vmmemWSL", "wsl", "wslhost", "Docker Desktop", "com.docker.backend"
    };

    private sealed record ScannedDownloadFile(
        string CanonicalPath,
        string FileName,
        string Extension,
        string NormalizedBaseName,
        bool IsCopyVariant,
        bool IsExcluded,
        long Length,
        DateTime LastWriteTimeUtc);

    // ===================================================== 1. OLD & DUPLICATE DOWNLOADS INSTALLERS

    /// <summary>
    /// Scans the current user's Downloads folder for duplicate copy installers (any age)
    /// and standalone installers/images older than 30 days.
    /// </summary>
    public static List<DownloadsInstallerFinding> ScanOldAndDuplicateDownloadsInstallers(
        ISet<string>? excludedCanonicalPaths,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string downloadsDir = Path.Combine(CleanupPaths.Profile, "Downloads");
        return ScanDownloadsInstallersInDirectory(downloadsDir, DateTime.UtcNow, excludedCanonicalPaths, ct);
    }

    internal static List<DownloadsInstallerFinding> ScanDownloadsInstallersInDirectory(
        string downloadsDir,
        DateTime utcNow,
        ISet<string>? excludedCanonicalPaths,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var findings = new List<DownloadsInstallerFinding>();

        if (!TryNormalizeSafeTraversalDir(downloadsDir, out string canonicalDownloads))
            return findings;

        var excludedSet = BuildCanonicalSet(excludedCanonicalPaths);
        var allFiles = new List<ScannedDownloadFile>();

        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (var fi in new DirectoryInfo(canonicalDownloads).EnumerateFiles("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;

                string ext = fi.Extension;
                if (string.IsNullOrEmpty(ext) || !DownloadsInstallerExtensions.Contains(ext))
                    continue;

                if (!TryNormalizeSafeExistingFile(fi.FullName, out string canonicalFile))
                    continue;

                long len;
                DateTime mtimeUtc;
                try
                {
                    len = fi.Length;
                    mtimeUtc = fi.LastWriteTimeUtc;
                }
                catch { continue; }

                if (len <= 0)
                    continue;

                string stem = Path.GetFileNameWithoutExtension(fi.Name);
                bool isCopy = TryParseDuplicateCopyBaseName(stem, out string normalizedBase);
                bool isExcluded = excludedSet.Contains(canonicalFile);

                allFiles.Add(new ScannedDownloadFile(
                    canonicalFile,
                    fi.Name,
                    ext,
                    normalizedBase,
                    isCopy,
                    isExcluded,
                    len,
                    mtimeUtc));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return findings;
        }

        if (allFiles.Count == 0)
            return findings;

        char driveLetter = char.ToUpperInvariant(canonicalDownloads[0]);
        var emittedAsDuplicate = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Group by normalized base name + extension to find numbered/copy duplicates with a sibling.
        var groups = allFiles.GroupBy(
            f => (BaseName: f.NormalizedBaseName.ToLowerInvariant(), Ext: f.Extension.ToLowerInvariant()));

        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            var members = group.ToList();
            if (members.Count < 2)
                continue;

            bool hasOriginal = members.Any(m => !m.IsCopyVariant);
            List<ScannedDownloadFile> duplicates;

            if (hasOriginal)
            {
                duplicates = members
                    .Where(m => m.IsCopyVariant && !m.IsExcluded)
                    .OrderByDescending(m => m.Length)
                    .ThenBy(m => m.FileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            else
            {
                // Only numbered/copy variants exist: keep the newest copy so the user never loses the last one.
                var newest = members
                    .OrderByDescending(m => m.LastWriteTimeUtc)
                    .ThenBy(m => m.FileName, StringComparer.OrdinalIgnoreCase)
                    .First();

                duplicates = members
                    .Where(m => !string.Equals(m.CanonicalPath, newest.CanonicalPath, StringComparison.OrdinalIgnoreCase) && !m.IsExcluded)
                    .OrderByDescending(m => m.Length)
                    .ThenBy(m => m.FileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            if (duplicates.Count == 0)
                continue;

            foreach (var d in duplicates)
                emittedAsDuplicate.Add(d.CanonicalPath);

            long totalBytes = duplicates.Sum(d => d.Length);
            int maxAgeDays = duplicates.Max(d => ComputeAgeDays(utcNow, d.LastWriteTimeUtc));
            string sampleExt = duplicates[0].Extension;
            string displayBase = members[0].NormalizedBaseName;

            string title = duplicates.Count == 1
                ? $"Удалить дубликат «{duplicates[0].FileName}»"
                : $"Удалить дубликаты «{displayBase}{sampleExt}» ({duplicates.Count} шт.)";

            string description = duplicates.Count == 1
                ? $"Повторная копия файла в «Загрузках» ({Sh.Size(totalBytes)}). Исходный файл сохранится, копия отправится в Корзину."
                : $"Повторные копии в «Загрузках» ({duplicates.Count} шт., {Sh.Size(totalBytes)}). Исходный файл сохранится, копии отправятся в Корзину.";

            var detailLines = new List<string>
            {
                $"Папка: {canonicalDownloads}",
                "Дубликаты к отправке в Корзину:"
            };
            foreach (var d in duplicates.Take(12))
            {
                int age = ComputeAgeDays(utcNow, d.LastWriteTimeUtc);
                detailLines.Add($"• {d.FileName} ({Sh.Size(d.Length)}, {age} дн.)");
            }
            if (duplicates.Count > 12)
                detailLines.Add($"• и ещё файлов: {duplicates.Count - 12}");
            detailLines.Add("Файлы отправляются в Корзину — при необходимости их можно восстановить.");

            findings.Add(new DownloadsInstallerFinding
            {
                Id = BuildItemId("dl-dup", canonicalDownloads + "|" + displayBase + sampleExt),
                Title = title,
                Description = description,
                Detail = string.Join("\n", detailLines),
                Bytes = totalBytes,
                FilePaths = duplicates.Select(d => d.CanonicalPath).ToList(),
                IsDuplicate = true,
                AgeDays = maxAgeDays,
                DriveLetter = driveLetter
            });
        }

        // 2. Standalone installers/images older than 30 days (not excluded and not already emitted as duplicates).
        foreach (var file in allFiles)
        {
            ct.ThrowIfCancellationRequested();
            if (file.IsExcluded || emittedAsDuplicate.Contains(file.CanonicalPath))
                continue;

            double ageDouble = (utcNow - file.LastWriteTimeUtc).TotalDays;
            if (ageDouble < OldInstallerMinAgeDays)
                continue;

            int ageDays = ComputeAgeDays(utcNow, file.LastWriteTimeUtc);
            bool isIso = file.Extension.Equals(".iso", StringComparison.OrdinalIgnoreCase);
            string kindWord = isIso ? "образ диска" : "установщик";

            findings.Add(new DownloadsInstallerFinding
            {
                Id = BuildItemId("dl-old", file.CanonicalPath),
                Title = $"Удалить старый {kindWord} «{file.FileName}»",
                Description = $"Хранится в «Загрузках» уже {ageDays} дн. ({Sh.Size(file.Length)}). Файл отправится в Корзину.",
                Detail =
                    $"Путь: {file.CanonicalPath}\n" +
                    $"Размер: {Sh.Size(file.Length)}\n" +
                    $"Последнее изменение: {file.LastWriteTimeUtc.ToLocalTime():dd.MM.yyyy} ({ageDays} дн. назад)\n" +
                    "Файл отправится в Корзину — при необходимости его можно восстановить.",
                Bytes = file.Length,
                FilePaths = new List<string> { file.CanonicalPath },
                IsDuplicate = false,
                AgeDays = ageDays,
                DriveLetter = driveLetter
            });
        }

        return findings
            .OrderByDescending(f => f.IsDuplicate)
            .ThenByDescending(f => f.Bytes)
            .ThenBy(f => f.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Detects copy suffixes such as " (1)", " (2)", " - Copy", " — копия" and returns the normalized base name.
    /// Returns true if at least one copy suffix was stripped.
    /// </summary>
    internal static bool TryParseDuplicateCopyBaseName(string fileNameWithoutExt, out string normalizedBaseName)
    {
        if (string.IsNullOrWhiteSpace(fileNameWithoutExt))
        {
            normalizedBaseName = "";
            return false;
        }

        string current = fileNameWithoutExt.Trim();
        bool stripped = false;

        for (int i = 0; i < 4; i++)
        {
            var match = CopySuffixRegex.Match(current);
            if (!match.Success || match.Index == 0)
                break;

            string candidate = current[..match.Index].TrimEnd();
            if (string.IsNullOrWhiteSpace(candidate))
                break;

            current = candidate;
            stripped = true;
        }

        normalizedBaseName = current;
        return stripped;
    }

    // ===================================================== 2. BLOATED WSL2 / DOCKER VHDX DISKS

    /// <summary>
    /// Scans HKCU Lxss registry entries, Store Packages LocalState, and Docker Desktop WSL folders
    /// for WSL2 virtual disks (>= 1 GB) that can be safely compacted.
    /// </summary>
    public static List<WslVhdxFinding> ScanWslDockerVhdx(
        IReadOnlyDictionary<string, string> envMap,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var candidates = new List<(string RawPath, string DistroName, string Label)>();
        string localAppData = Path.Combine(CleanupPaths.Profile, "AppData", "Local");

        // 1. Registered WSL2 distributions in HKCU\Software\Microsoft\Windows\CurrentVersion\Lxss.
        try
        {
            using var lxss = Registry.CurrentUser.OpenSubKey(LxssRegPath);
            if (lxss != null)
            {
                foreach (var subName in lxss.GetSubKeyNames())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using var distroKey = lxss.OpenSubKey(subName);
                        if (distroKey == null) continue;

                        int version = distroKey.GetValue("Version") is int v ? v : 0;
                        if (version != 2) continue;

                        string? rawBase = distroKey.GetValue("BasePath") as string;
                        string basePath = NormalizeLxssBasePath(rawBase);
                        if (string.IsNullOrEmpty(basePath)) continue;

                        string distroName = (distroKey.GetValue("DistributionName") as string)?.Trim() ?? "";
                        if (string.IsNullOrEmpty(distroName))
                            distroName = Path.GetFileName(basePath);

                        string vhdxPath = Path.Combine(basePath, "ext4.vhdx");
                        string label = FormatWslDistroLabel(distroName);
                        candidates.Add((vhdxPath, distroName, label));
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 2. Known Docker Desktop WSL2 data disk locations (new and legacy).
        var localAppDataRoots = new List<string> { localAppData };
        if (envMap != null && envMap.TryGetValue("LOCALAPPDATA", out string? envLocal) &&
            !string.IsNullOrWhiteSpace(envLocal) &&
            !string.Equals(envLocal.TrimEnd('\\'), localAppData.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            localAppDataRoots.Add(envLocal.Trim());
        }

        foreach (var root in localAppDataRoots)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryNormalizeSafeTraversalDir(root, out string canonicalLocal))
                continue;

            candidates.Add((
                Path.Combine(canonicalLocal, "Docker", "wsl", "disk", "docker_data.vhdx"),
                "docker-desktop-data",
                "Docker Desktop (docker_data.vhdx)"));

            candidates.Add((
                Path.Combine(canonicalLocal, "Docker", "wsl", "data", "ext4.vhdx"),
                "docker-desktop-data",
                "Docker Desktop (WSL2 data)"));

            // 3. Store-installed WSL distributions under %LOCALAPPDATA%\Packages\*\LocalState\ext4.vhdx.
            string packagesDir = Path.Combine(canonicalLocal, "Packages");
            if (TryNormalizeSafeTraversalDir(packagesDir, out string canonicalPackages))
            {
                try
                {
                    var opts = new EnumerationOptions
                    {
                        RecurseSubdirectories = false,
                        IgnoreInaccessible = true,
                        AttributesToSkip = FileAttributes.ReparsePoint
                    };
                    foreach (var pkgDir in Directory.EnumerateDirectories(canonicalPackages, "*", opts))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!SafeFs.IsLocalNoLinks(pkgDir)) continue;
                        string vhdx = Path.Combine(pkgDir, "LocalState", "ext4.vhdx");
                        if (!File.Exists(vhdx)) continue;

                        string pkgName = Path.GetFileName(pkgDir);
                        string distro = DeriveDistroNameFromPackageFolder(pkgName);
                        candidates.Add((vhdx, distro, $"WSL2: {distro}"));
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
        }

        var findings = new List<WslVhdxFinding>();
        var seenCanonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPhysical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool requiresAdmin = !Environment.IsPrivilegedProcess;
        bool activeWslOrDocker = IsWslOrDockerRunning();

        foreach (var (rawPath, distroName, label) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryNormalizeSafeExistingFile(rawPath, out string canonical))
                continue;

            if (!seenCanonical.Add(canonical))
                continue;

            string? physical = SafeFs.RootFinal(canonical);
            if (!string.IsNullOrEmpty(physical) && !seenPhysical.Add(physical))
                continue;

            long bytes = GetFileLengthSafe(canonical);
            if (bytes < MinWslVhdxBytes)
                continue;

            string activeNote = activeWslOrDocker
                ? "\nСейчас обнаружены активные процессы WSL или Docker Desktop — перед сжатием закройте Docker Desktop, иначе файл диска может остаться заблокированным."
                : "";

            string description =
                $"Виртуальный диск {label} занимает {Sh.Size(bytes)}. Сжатие (compact vdisk) освободит неиспользуемые блоки без удаления данных; перед сжатием WSL2 и контейнеры Docker будут остановлены.";

            string detail =
                $"Дистрибутив / назначение: {distroName}\n" +
                $"Файл диска: {canonical}\n" +
                $"Текущий размер файла: {Sh.Size(bytes)}\n" +
                "Перед сжатием выполнится команда «wsl --shutdown» (все запущенные WSL2-дистрибутивы и контейнеры Docker будут остановлены), затем «diskpart compact vdisk».\n" +
                "Фактически освобождённый объём зависит от количества пустых блоков внутри виртуального диска." +
                activeNote;

            findings.Add(new WslVhdxFinding
            {
                Id = BuildItemId("wsl-vhdx", canonical),
                Label = label,
                DistroName = distroName,
                VhdxPath = canonical,
                Bytes = bytes,
                Description = description,
                Detail = detail,
                RequiresAdmin = requiresAdmin
            });
        }

        return findings
            .OrderByDescending(f => f.Bytes)
            .ThenBy(f => f.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Normalizes a registry Lxss BasePath value (stripping the leading \\?\ prefix when present).
    /// Returns an empty string if the path is invalid or non-local.
    /// </summary>
    internal static string NormalizeLxssBasePath(string? rawBasePath)
    {
        if (string.IsNullOrWhiteSpace(rawBasePath))
            return "";

        string s = rawBasePath.Trim().Trim('"');
        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return "";

        if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
            s = s[4..];

        s = s.Replace('/', '\\').TrimEnd('\\');
        if (s.Length <= 3 || !char.IsAsciiLetter(s[0]) || s[1] != ':' || s[2] != '\\')
            return "";

        try
        {
            string full = Path.GetFullPath(s).TrimEnd('\\');
            return full.Length > 3 ? full : "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// Validates a VHDX path before passing it to diskpart: rejects quotes, control chars,
    /// non-.vhdx extensions, protected paths, reparse points, and missing files.
    /// </summary>
    internal static (bool Valid, string? FullPath, string? Error) ValidateVhdxPathForDiskpart(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return (false, null, "Не указан путь к виртуальному диску.");

        string candidate = rawPath.Trim();
        if (candidate.Contains('"') || candidate.Contains('\r') || candidate.Contains('\n') ||
            candidate.Contains('\0') || candidate.Any(char.IsControl))
            return (false, null, "Путь к виртуальному диску содержит недопустимые символы.");

        if (!candidate.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase))
            return (false, null, "Сжатие поддерживается только для файлов формата .vhdx.");

        if (!SafeFs.IsLocal(candidate))
            return (false, null, "Виртуальный диск должен находиться на локальном диске.");

        string full;
        try { full = Path.GetFullPath(candidate).TrimEnd('\\'); }
        catch { return (false, null, "Недопустимый путь к виртуальному диску."); }

        if (full.Length <= 3 || full.Contains('"') || full.Any(char.IsControl))
            return (false, null, "Недопустимый путь к виртуальному диску.");

        if (SafeFs.IsProtectedSystemPath(full))
            return (false, null, "Путь находится в защищённой системной папке.");

        if (!File.Exists(full))
            return (false, null, "Файл виртуального диска не найден.");

        if (!SafeFs.IsLocalNoLinks(full) || !SafeFs.IsPlainOrWofFile(full))
            return (false, null, "Файл виртуального диска является ссылкой или не прошёл проверку безопасности.");

        return (true, full, null);
    }

    /// <summary>Builds a diskpart script to attach the VHDX read-only, compact it, and detach it.</summary>
    internal static string BuildDiskpartCompactScript(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) ||
            fullPath.Contains('"') || fullPath.Contains('\r') || fullPath.Contains('\n') ||
            fullPath.Any(char.IsControl))
            throw new ArgumentException("Invalid VHDX path for diskpart script.", nameof(fullPath));

        return
            $"select vdisk file=\"{fullPath}\"\r\n" +
            "attach vdisk readonly\r\n" +
            "compact vdisk\r\n" +
            "detach vdisk\r\n";
    }

    /// <summary>
    /// Shuts down WSL2 and compacts the specified VHDX file using diskpart from a trusted ProgramData work directory.
    /// Requires administrator privileges.
    /// </summary>
    public static (bool Ok, long BytesFreed, string Message) CompactVhdx(string? vhdxPath)
    {
        if (!Environment.IsPrivilegedProcess)
            return (false, 0, "Для сжатия виртуального диска требуются права администратора.");

        var (valid, fullPath, validationErr) = ValidateVhdxPathForDiskpart(vhdxPath);
        if (!valid || string.IsNullOrEmpty(fullPath))
            return (false, 0, validationErr ?? "Недопустимый путь к виртуальному диску.");

        long beforeLen = GetFileLengthSafe(fullPath);
        if (beforeLen <= 0)
            return (false, 0, "Не удалось определить размер виртуального диска.");

        // 1. Gracefully shut down WSL2 so VHDX handles are released.
        string wslExe = Sh.Sys32("wsl.exe");
        if (File.Exists(wslExe))
            _ = Sh.Run(wslExe, "--shutdown", timeoutMs: 30_000, quiet: true);

        // Wait briefly for vmmem/WSL to release the file lock.
        if (!WaitForExclusiveFileAccess(fullPath, maxWaitMs: 3_500))
        {
            return (false, 0,
                "Виртуальный диск занят другой программой (возможно, запущен Docker Desktop или WSL). Закройте Docker Desktop и повторите попытку.");
        }

        // 2. Create diskpart script inside trusted admin-only ProgramData\Merno work directory (never %TEMP%).
        string? workDir = null;
        try
        {
            workDir = Log.NewWorkDir("vhdx-compact");
            string scriptPath = Path.Combine(workDir, "compact.txt");
            string scriptContent = BuildDiskpartCompactScript(fullPath);

            // diskpart reads ASCII cleanly and supports UTF-16 LE with BOM for non-ASCII (e.g. Cyrillic) user profile paths.
            bool asciiOnly = scriptContent.All(c => c <= 127);
            Encoding encoding = asciiOnly
                ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
                : new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
            File.WriteAllText(scriptPath, scriptContent, encoding);

            var (code, output) = Sh.Run(
                Sh.Sys32("diskpart.exe"),
                $"/s \"{scriptPath}\"",
                timeoutMs: 600_000,
                quiet: false);

            long afterLen = GetFileLengthSafe(fullPath);
            long freed = Math.Max(0, beforeLen - afterLen);

            if (code != 0)
            {
                if (!string.IsNullOrWhiteSpace(output))
                    Log.Warn($"diskpart compact vdisk ({Path.GetFileName(fullPath)}): код {code}: {output}");
                return (false, freed,
                    $"Не удалось сжать виртуальный диск (код {code}). Убедитесь, что Docker Desktop и WSL закрыты, и повторите попытку.");
            }

            if (freed > 0)
            {
                return (true, freed,
                    $"Виртуальный диск сжат: освобождено {Sh.Size(freed)} (было {Sh.Size(beforeLen)}, стало {Sh.Size(afterLen)}).");
            }

            return (true, 0,
                $"Сжатие завершено, но свободных блоков внутри диска не найдено (размер остался {Sh.Size(afterLen)}).");
        }
        catch (Exception ex)
        {
            Log.Warn("Сжатие VHDX: " + ex.Message);
            return (false, 0, $"Ошибка при сжатии виртуального диска: {ex.Message}");
        }
        finally
        {
            if (!string.IsNullOrEmpty(workDir))
            {
                try
                {
                    string? rootFinal = SafeFs.RootFinal(workDir);
                    if (!string.IsNullOrEmpty(rootFinal))
                    {
                        SafeFs.DeleteTree(workDir, rootFinal, withSelf: false);
                        SafeFs.DeleteRoot(workDir, rootFinal);
                    }
                }
                catch { }
            }
        }
    }

    // ===================================================== 3. LARGE DEV TOOL CACHES

    /// <summary>
    /// Scans known package/build caches of developer tools (npm, pip, NuGet, cargo, gradle, uv, pnpm)
    /// above 250 MB. Never overlaps Cleaner.Targets() and never touches binaries or user config files.
    /// </summary>
    public static List<DevCacheFinding> ScanLargeDevCaches(
        IReadOnlyDictionary<string, string> envMap,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var specs = BuildDevCacheSpecs(CleanupPaths.Profile, envMap);
        return ScanDevCachesFromSpecs(specs, MinDevCacheBytes, ct);
    }

    internal static List<(string ToolName, string DisplayLabel, IReadOnlyList<string> CandidateDirs)> BuildDevCacheSpecs(
        string profileDir,
        IReadOnlyDictionary<string, string> envMap)
    {
        string profile = profileDir.TrimEnd('\\');
        string localAppData = Path.Combine(profile, "AppData", "Local");
        string roamingAppData = Path.Combine(profile, "AppData", "Roaming");

        string? EnvDir(string name)
        {
            if (envMap == null || !envMap.TryGetValue(name, out string? raw) || string.IsNullOrWhiteSpace(raw))
                return null;
            string expanded = raw.Trim().Trim('"');
            if (expanded.Contains('%'))
                expanded = SmartAudit.ExpandEnvSoft(expanded, envMap);
            if (expanded.Contains('%'))
                return null;
            return expanded.TrimEnd('\\');
        }

        List<string> MakeList(params string?[] items) =>
            items.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!).ToList();

        // Cargo: strictly registry\cache and registry\src (never .cargo\bin or config.toml).
        var cargoDirs = new List<string>();
        string? cargoHome = EnvDir("CARGO_HOME");
        if (!string.IsNullOrEmpty(cargoHome))
        {
            cargoDirs.Add(Path.Combine(cargoHome, "registry", "cache"));
            cargoDirs.Add(Path.Combine(cargoHome, "registry", "src"));
        }
        string defaultCargo = Path.Combine(profile, ".cargo");
        cargoDirs.Add(Path.Combine(defaultCargo, "registry", "cache"));
        cargoDirs.Add(Path.Combine(defaultCargo, "registry", "src"));

        // Gradle: strictly caches subdir (never gradle.properties or init.d).
        var gradleDirs = new List<string>();
        string? gradleHome = EnvDir("GRADLE_USER_HOME");
        if (!string.IsNullOrEmpty(gradleHome))
            gradleDirs.Add(Path.Combine(gradleHome, "caches"));
        gradleDirs.Add(Path.Combine(profile, ".gradle", "caches"));

        return new List<(string ToolName, string DisplayLabel, IReadOnlyList<string> CandidateDirs)>
        {
            (
                "npm",
                "npm",
                MakeList(
                    EnvDir("NPM_CONFIG_CACHE"),
                    Path.Combine(localAppData, "npm-cache"),
                    Path.Combine(roamingAppData, "npm-cache"))
            ),
            (
                "pip",
                "pip",
                MakeList(
                    EnvDir("PIP_CACHE_DIR"),
                    Path.Combine(localAppData, "pip", "cache"))
            ),
            (
                "NuGet",
                "NuGet",
                MakeList(
                    EnvDir("NUGET_PACKAGES"),
                    Path.Combine(profile, ".nuget", "packages"),
                    Path.Combine(localAppData, "NuGet", "v3-cache"))
            ),
            (
                "cargo",
                "Cargo (Rust)",
                cargoDirs
            ),
            (
                "gradle",
                "Gradle",
                gradleDirs
            ),
            (
                "uv",
                "uv (Python)",
                MakeList(
                    EnvDir("UV_CACHE_DIR"),
                    Path.Combine(localAppData, "uv", "cache"))
            ),
            (
                "pnpm",
                "pnpm",
                MakeList(
                    EnvDir("PNPM_STORE_DIR"),
                    Path.Combine(localAppData, "pnpm", "store"),
                    Path.Combine(localAppData, "pnpm-store"))
            )
        };
    }

    internal static List<DevCacheFinding> ScanDevCachesFromSpecs(
        IEnumerable<(string ToolName, string DisplayLabel, IReadOnlyList<string> CandidateDirs)> specs,
        long minBytes,
        CancellationToken ct = default)
    {
        var findings = new List<DevCacheFinding>();
        var claimedGlobalDirs = new List<string>();

        foreach (var spec in specs)
        {
            ct.ThrowIfCancellationRequested();
            var uniqueDirs = DeduplicateCacheDirectories(spec.CandidateDirs, claimedGlobalDirs);
            if (uniqueDirs.Count == 0)
                continue;

            var measured = new List<(string Path, long Bytes)>();
            long totalBytes = 0;

            foreach (var dir in uniqueDirs)
            {
                ct.ThrowIfCancellationRequested();
                long bytes = DiskAnalyzer.MeasureFolder(dir, ct);
                if (bytes <= 0) continue;
                measured.Add((dir, bytes));
                totalBytes += bytes;
            }

            if (totalBytes < minBytes || measured.Count == 0)
                continue;

            foreach (var (dir, _) in measured)
                claimedGlobalDirs.Add(dir);

            string pathsBlock = measured.Count == 1
                ? $"Путь: {measured[0].Path}"
                : "Папки кэша:\n" + string.Join("\n", measured.Select(m => $"• {m.Path} ({Sh.Size(m.Bytes)})"));

            string detail =
                $"{pathsBlock}\n" +
                $"Суммарный размер: {Sh.Size(totalBytes)}\n" +
                "Удаляется только содержимое папок кэша (настройки и установленные инструменты не затрагиваются). При следующей сборке нужные пакеты скачаются снова.";

            findings.Add(new DevCacheFinding
            {
                Id = BuildItemId("dev-cache-" + spec.ToolName.ToLowerInvariant(), measured[0].Path),
                ToolName = spec.ToolName,
                Title = $"Очистить кэш {spec.DisplayLabel}",
                Description = $"Кэш пакетов {spec.DisplayLabel} занимает {Sh.Size(totalBytes)}. При следующей сборке нужные зависимости загрузятся заново.",
                Detail = detail,
                CacheDirs = measured.Select(m => m.Path).ToList(),
                Bytes = totalBytes
            });
        }

        return findings
            .OrderByDescending(f => f.Bytes)
            .ThenBy(f => f.ToolName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Safely deletes the contents of the given developer cache directories via SafeFs (leaving root dirs in place)
    /// and reports actual freed bytes.
    /// </summary>
    public static (bool Ok, long BytesFreed, string Message) ClearDevCache(
        IReadOnlyList<string>? cacheDirs,
        string title,
        CancellationToken ct = default)
    {
        if (cacheDirs == null || cacheDirs.Count == 0)
            return (false, 0, $"{title}: список папок кэша пуст.");

        long totalFreed = 0;
        int failedDirs = 0;
        bool canceled = false;

        foreach (var rawDir in cacheDirs)
        {
            if (ct.IsCancellationRequested)
            {
                canceled = true;
                break;
            }

            if (string.IsNullOrWhiteSpace(rawDir))
                continue;

            string fullDir;
            try { fullDir = Path.GetFullPath(rawDir).TrimEnd('\\'); }
            catch
            {
                failedDirs++;
                continue;
            }

            if (!SafeFs.IsLocal(fullDir) || SafeFs.IsProtectedSystemPath(fullDir))
            {
                failedDirs++;
                continue;
            }

            if (!Directory.Exists(fullDir))
                continue;

            if (!SafeFs.IsLocalNoLinks(fullDir))
            {
                failedDirs++;
                continue;
            }

            string? rootFinal = SafeFs.RootFinal(fullDir);
            if (string.IsNullOrEmpty(rootFinal))
            {
                failedDirs++;
                continue;
            }

            long before = DiskAnalyzer.MeasureFolder(fullDir, ct);
            try
            {
                SafeFs.DeleteTree(fullDir, rootFinal, withSelf: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Locked files are accounted for below.
            }

            long after = Directory.Exists(fullDir)
                ? DiskAnalyzer.MeasureFolder(fullDir, CancellationToken.None)
                : 0;
            totalFreed += Math.Max(0, before - after);

            if (DirectoryHasAnyFiles(fullDir))
                failedDirs++;
        }

        if (canceled)
        {
            return (false, totalFreed, totalFreed > 0
                ? $"{title}: отменено (успело освободиться {Sh.Size(totalFreed)})."
                : $"{title}: отменено.");
        }

        if (failedDirs == 0)
        {
            return (true, totalFreed, totalFreed > 0
                ? $"{title}: очищено ({Sh.Size(totalFreed)})."
                : $"{title}: кэш уже пуст.");
        }

        return (false, totalFreed, totalFreed > 0
            ? $"{title}: освобождено {Sh.Size(totalFreed)}, но часть файлов занята — закройте IDE или терминал и повторите."
            : $"{title}: не удалось очистить кэш (файлы заняты) — закройте IDE или терминал и повторите.");
    }

    // ===================================================== HELPERS

    private static List<string> DeduplicateCacheDirectories(
        IEnumerable<string> rawPaths,
        IReadOnlyList<string> alreadyClaimedGlobal)
    {
        var candidates = new List<(string Canonical, string? Physical)>();
        var seenCanonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPhysical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in rawPaths)
        {
            if (!TryNormalizeSafeExistingDir(raw, out string canonical))
                continue;
            if (!seenCanonical.Add(canonical))
                continue;

            string? physical = SafeFs.RootFinal(canonical);
            if (!string.IsNullOrEmpty(physical) && !seenPhysical.Add(physical))
                continue;

            candidates.Add((canonical, physical));
        }

        // Prefer parent directories when both parent and child are listed in the same cache spec to avoid double-counting.
        var result = new List<string>();
        foreach (var item in candidates.OrderBy(c => c.Canonical.Length))
        {
            bool overlapsLocal = result.Any(existing =>
                IsSameOrSubPath(item.Canonical, existing) || IsSameOrSubPath(existing, item.Canonical));
            if (overlapsLocal)
                continue;

            bool overlapsGlobal = alreadyClaimedGlobal.Any(existing =>
                IsSameOrSubPath(item.Canonical, existing) || IsSameOrSubPath(existing, item.Canonical));
            if (overlapsGlobal)
                continue;

            result.Add(item.Canonical);
        }

        return result;
    }

    private static HashSet<string> BuildCanonicalSet(ISet<string>? rawPaths)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (rawPaths == null)
            return set;

        foreach (var raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                string full = Path.GetFullPath(raw).TrimEnd('\\');
                if (full.Length > 3)
                    set.Add(full);
            }
            catch { }
        }
        return set;
    }

    private static bool TryNormalizeSafeTraversalDir(string? path, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!SafeFs.IsLocalNoLinks(path)) return false;
            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length <= 3 || !Directory.Exists(full)) return false;
            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) return false;
            canonical = full;
            return true;
        }
        catch { return false; }
    }

    private static bool TryNormalizeSafeExistingDir(string? path, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!SafeFs.IsLocalNoLinks(path) || SafeFs.IsProtectedSystemPath(path))
                return false;

            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length <= 3 || !SafeFs.IsLocalNoLinks(full) || SafeFs.IsProtectedSystemPath(full))
                return false;

            if (!Directory.Exists(full))
                return false;

            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                return false;

            canonical = full;
            return true;
        }
        catch { return false; }
    }

    private static bool TryNormalizeSafeExistingFile(string? path, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!SafeFs.IsLocalNoLinks(path) || SafeFs.IsProtectedSystemPath(path))
                return false;

            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length <= 3 || !SafeFs.IsLocalNoLinks(full) || SafeFs.IsProtectedSystemPath(full))
                return false;

            if (!File.Exists(full) || !SafeFs.IsPlainOrWofFile(full))
                return false;

            canonical = full;
            return true;
        }
        catch { return false; }
    }

    private static bool IsSameOrSubPath(string candidate, string root) =>
        string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase) ||
        candidate.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);

    private static int ComputeAgeDays(DateTime utcNow, DateTime lastWriteUtc) =>
        (int)Math.Max(0, Math.Floor((utcNow - lastWriteUtc).TotalDays));

    private static long GetFileLengthSafe(string filePath)
    {
        try { return new FileInfo(filePath).Length; }
        catch { return 0; }
    }

    private static bool DirectoryHasAnyFiles(string dir)
    {
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            return Directory.EnumerateFiles(dir, "*", opts).Any();
        }
        catch { return true; }
    }

    private static bool WaitForExclusiveFileAccess(string fullPath, int maxWaitMs)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (sw.ElapsedMilliseconds >= maxWaitMs)
                    return false;
                Thread.Sleep(300);
            }
        }
    }

    private static bool IsWslOrDockerRunning()
    {
        bool running = false;
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (!running && WslDockerProcessNames.Contains(proc.ProcessName))
                    running = true;
            }
            catch { }
            finally
            {
                try { proc.Dispose(); } catch { }
            }
        }
        return running;
    }

    private static string FormatWslDistroLabel(string distroName)
    {
        if (distroName.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
            return $"Docker Desktop ({distroName})";
        return $"WSL2: {distroName}";
    }

    private static string DeriveDistroNameFromPackageFolder(string packageFolderName)
    {
        if (string.IsNullOrWhiteSpace(packageFolderName))
            return "WSL2";

        string name = packageFolderName;
        int underscore = name.IndexOf('_');
        if (underscore > 0)
            name = name[..underscore];

        int dot = name.LastIndexOf('.');
        if (dot >= 0 && dot + 1 < name.Length)
            name = name[(dot + 1)..];

        return string.IsNullOrWhiteSpace(name) ? packageFolderName : name;
    }

    private static string BuildItemId(string prefix, string key)
    {
        uint hash = 2166136261u;
        foreach (char ch in key.ToLowerInvariant())
        {
            hash ^= ch;
            hash *= 16777619u;
        }
        return $"{prefix}-{hash:X8}";
    }
}
