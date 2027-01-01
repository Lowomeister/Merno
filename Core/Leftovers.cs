// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Merno.Core;

/// <summary>Запись в списке «Установленные приложения», от которой не осталось файлов.</summary>
public class LeftoverEntry
{
    public string? Hive, Path, Name;
    public string? Publisher, UninstallString;
    public bool IsPerUser => string.Equals(Hive, "HKCU", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Confidence level for a forced-uninstall leftover match.</summary>
public enum ForcedMatchKind { Exact, Ambiguous }

/// <summary>Category of item collected for forced uninstall preview and execution.</summary>
public enum ForcedItemKind
{
    InstallDir,
    UninstallRegistry,
    Process,
    Service,
    Shortcut,
    StartupEntry,
    ScheduledTask,
    LeftoverDir,
    LeftoverRegistry
}

/// <summary>A single candidate item shown in the forced uninstall preview dialog.</summary>
public sealed class ForcedUninstallItem
{
    public ForcedItemKind Kind { get; init; }
    public string Target { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string? Hive { get; init; }
    public string? RegistryPath { get; init; }
    public string? RegistryValueName { get; init; }
    public string? Detail { get; init; }
    public long Bytes { get; init; }
    public ForcedMatchKind MatchKind { get; init; } = ForcedMatchKind.Exact;
    public bool SelectedByDefault => MatchKind == ForcedMatchKind.Exact;
    public bool RequiresElevation { get; init; }
}

/// <summary>Full forced uninstall plan gathered before confirmation and execution.</summary>
public sealed class ForcedUninstallPlan
{
    public string AppName { get; init; } = "";
    public string? Publisher { get; init; }
    public string? InstallDir { get; init; }
    public string? UninstallRegistryHive { get; init; }
    public string? UninstallRegistryPath { get; init; }
    public List<ForcedUninstallItem> Items { get; init; } = new();
    public bool HasItems => Items.Count > 0;
    public long TotalBytes => Items.Sum(i => i.Bytes);
}

/// <summary>Результат поиска остатков конкретной удалённой программы.</summary>
public sealed class AppLeftoverScanResult
{
    public string AppName { get; init; } = "";
    public List<string> Dirs { get; init; } = new();
    public List<LeftoverEntry> RegEntries { get; init; } = new();
    public long TotalBytes { get; init; }
    public bool HasAnything => Dirs.Count > 0 || RegEntries.Count > 0;
}

/// <summary>Снимок значений записи Uninstall для безопасной проверки без обращения к реестру.</summary>
internal sealed class UninstallCandidate
{
    public string? DisplayName { get; init; }
    public string? UninstallString { get; init; }
    public string? QuietUninstallString { get; init; }
    public string? InstallLocation { get; init; }
    public string? DisplayIcon { get; init; }
    public string? Publisher { get; init; }
    public int SystemComponent { get; init; }
    public int WindowsInstaller { get; init; }
    public string? ParentKeyName { get; init; }
    public string? ReleaseType { get; init; }
    public string? BundleVersion { get; init; }
    public string? BundleProviderKey { get; init; }
    public bool IsAppx { get; init; }
}

/// <summary>
/// Остатки удалённых программ — пункт «Очистки» и проверка после удаления.
///  1) Записи в списке программ Windows (раздел Uninstall), у которых нет ни программы удаления, ни папки программы.
///     Так бывает, если папку стёрли руками или удалили лаунчер раньше игры (Тарков): Windows продолжает «видеть» программу.
///     Перед удалением записи сохраняются в резервную копию — их можно вернуть в «Откате».
///  2) Папки с данными известных игр и лаунчеров, если самой программы на компьютере уже нет.
///  3) Точечный поиск папок в AppData/ProgramData и безопасных ключей реестра для только что удалённой программы.
/// Осторожно: записи MSI, системные, Store/Appx и записи на съёмных/сетевых дисках не трогаем.
/// </summary>
public static class Leftovers
{
    static readonly string[] Roots =
    {
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    };

    const string UninstallRoot64 = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\";
    const string UninstallRoot32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\";

    static readonly HashSet<string> HostCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "msiexec", "rundll32", "cmd", "powershell", "pwsh", "mshta", "wscript", "cscript",
        "regsvr32", "conhost", "explorer", "schtasks", "reg", "wmic", "winget", "control",
        "dllhost", "bitsadmin", "certutil", "msbuild", "installutil"
    };

    static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "apps", "application", "applications", "bin", "cache", "client", "common",
        "config", "data", "default", "desktop", "documents", "downloads", "drivers", "driver",
        "files", "game", "games", "google", "intel", "local", "locallow", "logs", "microsoft",
        "nvidia", "amd", "realtek", "packages", "program", "programs", "public", "roaming",
        "runtime", "settings", "shared", "software", "store", "system", "system32", "syswow64",
        "temp", "tmp", "tools", "update", "updater", "user", "users", "windows", "windowsapps",
        "classes", "policies", "registeredapplications", "clients", "wow6432node", "merno"
    };

    // Shared vendor root keys/folders that must never be deleted during deep leftover scanning.
    static readonly HashSet<string> ProtectedVendorRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "google", "windows", "apple", "adobe", "nvidia", "intel", "amd",
        "realtek", "oracle", "mozilla", "qualcomm", "broadcom", "hp", "dell", "lenovo",
        "asus", "acer", "msi", "samsung", "sony", "logitech", "razer", "corsair", "steelseries",
        "valve", "epic games", "electronic arts", "ubisoft", "meta", "amazon", "jetbrains",
        "common files", "windowsapps", "packages", "microsoft shared", "windows nt",
        "windows defender", "windows powershell", "internet explorer", "dotnet", "python",
        "nodejs", "docker", "github", "gitlab", "system", "system32", "syswow64",
        "software", "classes", "policies", "clients", "registeredapplications",
        "wow6432node", "merno"
    };

    const string AppPathsRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
    const string MuiCacheRoot = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";

    // программа (как её ищем в списке установленных) → её папки с данными
    static readonly (Regex Detect, string[] Dirs)[] Known =
    {
        (new Regex("Escape from Tarkov|BsgLauncher|Battlestate", RegexOptions.IgnoreCase | RegexOptions.Compiled), new[] { @"%APPDATA%\Battlestate Games", @"%LOCALAPPDATA%\Battlestate Games", @"%TEMP%\Battlestate Games" }),
        (new Regex(@"^Battle\.net", RegexOptions.IgnoreCase | RegexOptions.Compiled), new[] { @"%APPDATA%\Battle.net", @"%LOCALAPPDATA%\Battle.net", @"%ProgramData%\Battle.net" }),
        (new Regex("^Epic Games Launcher", RegexOptions.IgnoreCase | RegexOptions.Compiled), new[] { @"%LOCALAPPDATA%\EpicGamesLauncher" }),
        (new Regex("^EA app|^EA Desktop|^Origin$", RegexOptions.IgnoreCase | RegexOptions.Compiled), new[] { @"%LOCALAPPDATA%\Electronic Arts\EA Desktop", @"%ProgramData%\EA Desktop" }),
        (new Regex("^Ubisoft Connect|^Uplay", RegexOptions.IgnoreCase | RegexOptions.Compiled), new[] { @"%LOCALAPPDATA%\Ubisoft Game Launcher" }),
        (new Regex("^Discord$", RegexOptions.IgnoreCase | RegexOptions.Compiled), new[] { @"%APPDATA%\discord", @"%LOCALAPPDATA%\Discord" }),
    };

    /// <summary>Что найдено: записи без программы, папки удалённых программ.</summary>
    public static (List<LeftoverEntry> Entries, List<string> Dirs) Scan(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var entries = new List<LeftoverEntry>();
        var installed = new List<string>();
        bool incomplete = false;
        var fixedDrives = GetFixedDrives();
        foreach (var hive in new[] { "HKLM", "HKCU" })
            foreach (var root in Roots)
            {
                ct.ThrowIfCancellationRequested();
                if (hive == "HKCU" && root.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    using var b = Reg.Root(hive);
                    using var k = b.OpenSubKey(root);
                    if (k == null) continue;
                    foreach (var sub in k.GetSubKeyNames())
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            using var e = k.OpenSubKey(sub);
                            if (e == null || e.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)) continue;
                            var candidate = ReadCandidate(e);
                            if (IsOrphanCandidate(candidate, fixedDrives))
                            {
                                entries.Add(new LeftoverEntry
                                {
                                    Hive = hive,
                                    Path = root + "\\" + sub,
                                    Name = name.Trim(),
                                    Publisher = candidate.Publisher,
                                    UninstallString = candidate.UninstallString
                                });
                            }
                            else
                            {
                                installed.Add(name.Trim());
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                        {
                            incomplete = true;
                            Log.Skip($"Остатки программ: запись недоступна ({ex.GetType().Name}).");
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    incomplete = true;
                    Log.Skip($"Остатки программ: раздел недоступен ({ex.GetType().Name}).");
                }
            }

        var dirs = new List<string>();
        // При неполном списке установленных программ нельзя считать их папки остатками.
        ct.ThrowIfCancellationRequested();
        if (incomplete) return (entries, dirs);
        string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programDataDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        foreach (var (rx, list) in Known)
        {
            ct.ThrowIfCancellationRequested();
            if (installed.Any(n => rx.IsMatch(n))) continue;   // программа стоит — её данные нужны
            foreach (var d in list)
            {
                var p = CleanupPaths.Expand(d, CleanupPaths.Profile, windowsDir, programDataDir);
                if (CleanupPaths.ApprovedRoot(p, new[] { p }) != null) dirs.Add(p);
            }
        }
        return (entries, dirs);
    }

    /// <summary>Только осиротевшие записи в разделе Uninstall (для вкладки «Установленные»).</summary>
    public static List<LeftoverEntry> ScanOrphanEntries()
    {
        var entries = new List<LeftoverEntry>();
        var fixedDrives = GetFixedDrives();
        foreach (var hive in new[] { "HKLM", "HKCU" })
            foreach (var root in Roots)
            {
                if (hive == "HKCU" && root.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    using var b = Reg.Root(hive);
                    using var k = b.OpenSubKey(root);
                    if (k == null) continue;
                    foreach (var sub in k.GetSubKeyNames())
                    {
                        try
                        {
                            using var e = k.OpenSubKey(sub);
                            if (e == null || e.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)) continue;
                            var candidate = ReadCandidate(e);
                            if (IsOrphanCandidate(candidate, fixedDrives))
                            {
                                entries.Add(new LeftoverEntry
                                {
                                    Hive = hive,
                                    Path = root + "\\" + sub,
                                    Name = name.Trim(),
                                    Publisher = candidate.Publisher,
                                    UninstallString = candidate.UninstallString
                                });
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
        return entries.OrderBy(x => x.Name ?? "", StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Проверяет, что путь относится строго к прямому подразделу стандартного раздела Uninstall.</summary>
    internal static bool IsAllowedUninstallKey(string? hive, string? path)
    {
        if (string.IsNullOrWhiteSpace(hive) || string.IsNullOrWhiteSpace(path)) return false;
        if (!string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(hive, "HKCU", StringComparison.OrdinalIgnoreCase))
            return false;
        if (path.Contains('\0') || path.Contains('/')) return false;

        string? sub = null;
        if (path.StartsWith(UninstallRoot64, StringComparison.OrdinalIgnoreCase))
            sub = path[UninstallRoot64.Length..];
        else if (string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase) &&
                 path.StartsWith(UninstallRoot32, StringComparison.OrdinalIgnoreCase))
            sub = path[UninstallRoot32.Length..];

        if (string.IsNullOrWhiteSpace(sub)) return false;
        if (sub.Contains('\\') || sub == "." || sub == ".." || sub.Contains("..")) return false;
        return true;
    }

    /// <summary>Повторно читает запись и подтверждает, что она всё ещё является осиротевшей.</summary>
    internal static LeftoverEntry? TryReadOrphanEntry(string hive, string path)
    {
        if (!IsAllowedUninstallKey(hive, path)) return null;
        try
        {
            using var b = Reg.Root(hive);
            using var k = b.OpenSubKey(path);
            if (k == null) return null;
            var candidate = ReadCandidate(k);
            if (string.IsNullOrWhiteSpace(candidate.DisplayName)) return null;
            if (!IsOrphanCandidate(candidate, GetFixedDrives())) return null;
            return new LeftoverEntry
            {
                Hive = hive.ToUpperInvariant(),
                Path = path,
                Name = candidate.DisplayName!.Trim(),
                Publisher = candidate.Publisher,
                UninstallString = candidate.UninstallString
            };
        }
        catch { return null; }
    }

    /// <summary>Удаляет одну проверенную запись Uninstall с обязательной резервной копией перед удалением.</summary>
    public static (bool Ok, string? Error) RemoveOrphanEntry(LeftoverEntry entry)
    {
        if (entry == null || !IsAllowedUninstallKey(entry.Hive, entry.Path))
            return (false, "Недопустимый путь записи в реестре.");
        try
        {
            string hive = entry.Hive!.ToUpperInvariant();
            string path = entry.Path!;
            using (var b = Reg.Root(hive))
            using (var k = b.OpenSubKey(path))
            {
                if (k == null) return (true, null);
                using var backupSession = Backup.Session();
                Backup.Current!.Title = "Убрана осиротевшая запись: " + (entry.Name ?? path);
                RecordKeyTree(hive, path, k);
                Backup.Save();
            }
            using (var b = Reg.Root(hive))
                b.DeleteSubKeyTree(path, false);
            Uninstall.NotifyMutated();
            Log.Ok($"Убрана осиротевшая запись: {entry.Name ?? path}");
            return (true, null);
        }
        catch (Exception ex)
        {
            Log.Warn($"Осиротевшая запись «{entry.Name}»: {ex.Message}");
            return (false, "Не удалось убрать запись. Возможно, нужны права администратора.");
        }
    }

    static UninstallCandidate ReadCandidate(RegistryKey e) => new()
    {
        DisplayName = e.GetValue("DisplayName") as string,
        UninstallString = e.GetValue("UninstallString") as string,
        QuietUninstallString = e.GetValue("QuietUninstallString") as string,
        InstallLocation = e.GetValue("InstallLocation") as string,
        DisplayIcon = e.GetValue("DisplayIcon") as string,
        Publisher = (e.GetValue("Publisher") as string)?.Trim(),
        SystemComponent = e.GetValue("SystemComponent") is int sc ? sc : 0,
        WindowsInstaller = e.GetValue("WindowsInstaller") is int wi ? wi : 0,
        ParentKeyName = e.GetValue("ParentKeyName") as string,
        ReleaseType = e.GetValue("ReleaseType") as string,
        BundleVersion = e.GetValue("BundleVersion") as string,
        BundleProviderKey = e.GetValue("BundleProviderKey") as string,
        IsAppx = false
    };

    /// <summary>Извлекает путь к исполняемому файлу из команды удаления (с учётом кавычек, пробелов и переменных среды).</summary>
    internal static string? ExtractExecutablePath(string? cmd, Func<string, string>? expandEnv = null)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return null;
        try
        {
            string expanded = (expandEnv ?? TrustedPaths.ExpandUserText)(cmd.Trim());
            if (string.IsNullOrWhiteSpace(expanded)) return null;

            // URI-схемы (steam://uninstall/123 и т. п.) и команды winget не являются локальными путями к exe.
            if (Regex.IsMatch(expanded, @"^[A-Za-z][A-Za-z0-9+.-]*://")) return null;
            if (Regex.IsMatch(expanded, @"^winget(\.exe)?\s", RegexOptions.IgnoreCase)) return null;

            string candidate;
            if (expanded.StartsWith('"'))
            {
                int q = expanded.IndexOf('"', 1);
                if (q <= 1) return null;
                candidate = expanded[1..q].Trim();
            }
            else
            {
                int extIdx = IndexOfExecutableExtension(expanded);
                if (extIdx > 0)
                {
                    candidate = expanded[..extIdx].Trim();
                }
                else
                {
                    int sp = expanded.IndexOf(' ');
                    candidate = (sp > 0 ? expanded[..sp] : expanded).Trim();
                }
            }

            if (string.IsNullOrWhiteSpace(candidate)) return null;
            // Обрезаем индекс иконки (",0"), если он был передан вместе с путём.
            int comma = candidate.IndexOf(',');
            if (comma > 0) candidate = candidate[..comma].Trim();
            return string.IsNullOrWhiteSpace(candidate) ? null : candidate;
        }
        catch { return null; }
    }

    static int IndexOfExecutableExtension(string s)
    {
        int best = -1;
        foreach (var ext in new[] { ".exe", ".bat", ".cmd", ".com", ".msi" })
        {
            int idx = 0;
            while ((idx = s.IndexOf(ext, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int end = idx + ext.Length;
                if (end == s.Length || char.IsWhiteSpace(s[end]) || s[end] == ',' || s[end] == '"')
                {
                    if (best < 0 || end < best) best = end;
                    break;
                }
                idx = end;
            }
        }
        return best;
    }

    /// <summary>Системная/хост-команда (msiexec, rundll32, cmd, powershell, файл в папке Windows и т. д.).</summary>
    internal static bool IsSystemOrHostCommand(string? cmd, string? exePath)
    {
        if (!string.IsNullOrWhiteSpace(cmd))
        {
            string trimmed = cmd.Trim();
            if (trimmed.Contains("msiexec", StringComparison.OrdinalIgnoreCase)) return true;
            if (Regex.IsMatch(trimmed, @"^winget(\.exe)?\s", RegexOptions.IgnoreCase)) return true;
        }
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        string name = Path.GetFileNameWithoutExtension(exePath.Trim()).ToLowerInvariant();
        if (HostCommands.Contains(name)) return true;

        try
        {
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            if (!string.IsNullOrEmpty(winDir))
            {
                string full = exePath.Trim();
                if (full.Length >= 3 && full[1] == ':' && full[2] == '\\')
                {
                    if (full.StartsWith(winDir + "\\", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        catch { }

        return false;
    }

    /// <summary>Проверяет, что запись Uninstall действительно осиротевшая, с защитой от ложных срабатываний.</summary>
    internal static bool IsOrphanCandidate(
        UninstallCandidate c,
        HashSet<char> fixedDrives,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? dirExists = null,
        Func<string, string>? expandEnv = null,
        Func<string, bool>? isLocalNoLinks = null)
    {
        if (c == null) return false;
        if (c.IsAppx) return false;
        if (c.SystemComponent == 1) return false;
        if (c.WindowsInstaller == 1) return false;
        if (!string.IsNullOrWhiteSpace(c.ParentKeyName)) return false;
        if (!string.IsNullOrWhiteSpace(c.ReleaseType) && c.ReleaseType.Contains("Update", StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(c.BundleVersion) || !string.IsNullOrWhiteSpace(c.BundleProviderKey)) return false;
        if (string.IsNullOrWhiteSpace(c.DisplayName)) return false;

        string dn = c.DisplayName.Trim();
        if (dn.StartsWith("Microsoft Visual C++", StringComparison.OrdinalIgnoreCase) ||
            dn.StartsWith("Microsoft .NET", StringComparison.OrdinalIgnoreCase) ||
            dn.StartsWith("Merno", StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.IsNullOrWhiteSpace(c.UninstallString)) return false;
        if (c.UninstallString.Contains("msiexec", StringComparison.OrdinalIgnoreCase)) return false;
        if (c.UninstallString.Contains("Package Cache", StringComparison.OrdinalIgnoreCase)) return false;

        var expand = expandEnv ?? TrustedPaths.ExpandUserText;
        var existsFile = fileExists ?? File.Exists;
        var existsDir = dirExists ?? Directory.Exists;
        var checkNoLinks = isLocalNoLinks ?? SafeFs.IsLocalNoLinks;

        string? exe = ExtractExecutablePath(c.UninstallString, expand);
        if (exe == null) return false;
        if (IsSystemOrHostCommand(c.UninstallString, exe)) return false;
        if (!IsAbsoluteDrivePath(exe) || !OnFixedDrive(exe, fixedDrives)) return false;

        bool exeExists = existsFile(exe);
        if (exeExists) return false;
        if (!SafeFs.IsLocal(exe)) return false;

        // Если задан QuietUninstallString и он живой (или ведёт на хост-команду/непостоянный диск), не считаем запись осиротевшей.
        if (!string.IsNullOrWhiteSpace(c.QuietUninstallString))
        {
            if (c.QuietUninstallString.Contains("Package Cache", StringComparison.OrdinalIgnoreCase)) return false;
            string? qExe = ExtractExecutablePath(c.QuietUninstallString, expand);
            if (qExe != null)
            {
                if (IsSystemOrHostCommand(c.QuietUninstallString, qExe)) return false;
                if (!IsAbsoluteDrivePath(qExe) || !OnFixedDrive(qExe, fixedDrives)) return false;
                if (existsFile(qExe)) return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(c.InstallLocation))
        {
            string loc = expand(c.InstallLocation.Trim().Trim('"'));
            if (string.IsNullOrEmpty(loc) || !IsAbsoluteDrivePath(loc) || !SafeFs.IsLocal(loc) || !OnFixedDrive(loc, fixedDrives)) return false;
            if (existsDir(loc)) return false;
        }

        if (!string.IsNullOrWhiteSpace(c.DisplayIcon))
        {
            string? iconExe = ExtractExecutablePath(c.DisplayIcon.Split(',')[0], expand);
            if (iconExe != null && IsAbsoluteDrivePath(iconExe))
            {
                if (!OnFixedDrive(iconExe, fixedDrives)) return false;
                if (existsFile(iconExe)) return false;
            }
        }

        return true;
    }

    static bool IsAbsoluteDrivePath(string path) =>
        path.Length > 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    static HashSet<char> GetFixedDrives()
    {
        var set = new HashSet<char>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType == DriveType.Fixed && d.IsReady && d.Name.Length > 0)
                        set.Add(char.ToUpperInvariant(d.Name[0]));
                }
                catch { }
            }
        }
        catch { }
        return set;
    }

    /// <summary>Путь на подключённом постоянном диске (съёмный или сетевой мог просто отключиться — запись не трогаем).</summary>
    static bool OnFixedDrive(string path, HashSet<char> fixedDrives) =>
        path.Length >= 3 && path[1] == ':' && fixedDrives.Contains(char.ToUpperInvariant(path[0]));

    static long DirSize(string dir) => DirSize(dir, CancellationToken.None);

    internal static long DirSize(string dir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (CleanupPaths.ApprovedRoot(dir, new[] { dir }) == null) return 0;
        long sum = 0;
        int skipped = 0;
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                try { sum += f.Length; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Skip($"Остатки программ: обход папки прерван ({ex.GetType().Name}).");
        }
        if (skipped > 0) Log.Skip($"Остатки программ: недоступных файлов — {skipped}.");
        return sum;
    }

    /// <summary>Безопасно ли использовать имя папки для точечного поиска остатков конкретной программы.</summary>
    internal static bool IsSafeAppFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string s = name.Trim();
        if (s.Length < 3) return false;
        if (s.Contains('\\') || s.Contains('/') || s.Contains(':') || s.Contains("..") || s.Contains('\0')) return false;
        if (GenericNames.Contains(s)) return false;
        return s.Any(char.IsLetter);
    }

    /// <summary>Безопасно ли удалять подраздел в HKCU\Software для конкретной программы.</summary>
    internal static bool IsSafeAppRegistrySubKey(string? subKey)
    {
        if (string.IsNullOrWhiteSpace(subKey)) return false;
        string s = subKey.Trim().Trim('\\');
        if (s.Contains('\0') || s.Contains('/') || s.Contains("..")) return false;
        var parts = s.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2) return false;
        // Первый сегмент не должен быть системным или общим производителем вроде Microsoft/Google.
        if (GenericNames.Contains(parts[0])) return false;
        if (parts[^1].Length < 3 || GenericNames.Contains(parts[^1])) return false;
        return true;
    }

    /// <summary>
    /// Точечный поиск остатков только что удалённой программы в AppData, ProgramData и безопасных ключах HKCU\Software.
    /// Ничего не удаляет — возвращает список для предпросмотра пользователем.
    /// </summary>
    public static AppLeftoverScanResult ScanForApp(string appName, string? publisher = null, string? installLocation = null)
    {
        var dirs = new List<string>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var regEntries = new List<LeftoverEntry>();
        var seenReg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string cleanApp = CleanAppToken(appName);
        string cleanPub = CleanAppToken(publisher ?? "");

        var folderCandidates = new List<string>();
        if (IsSafeAppFolderName(appName?.Trim())) folderCandidates.Add(appName!.Trim());
        if (!string.Equals(cleanApp, appName?.Trim(), StringComparison.OrdinalIgnoreCase) && IsSafeAppFolderName(cleanApp))
            folderCandidates.Add(cleanApp);

        void TryAddDir(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
                if (!SafeFs.IsLocalNoLinks(path)) return;
                string? approved = CleanupPaths.ApprovedRoot(path, new[] { path });
                if (approved == null) return;
                if (seenDirs.Add(approved)) dirs.Add(approved);
            }
            catch { }
        }

        var safeRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        }.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var root in safeRoots)
        {
            foreach (var name in folderCandidates)
            {
                TryAddDir(Path.Combine(root, name));
                if (IsSafeAppFolderName(cleanPub))
                    TryAddDir(Path.Combine(root, cleanPub, name));
                if (!string.IsNullOrWhiteSpace(publisher) && IsSafeAppFolderName(publisher.Trim()))
                    TryAddDir(Path.Combine(root, publisher.Trim(), name));
            }
        }

        // Проверяем только известные шаблоны из Leftovers.Known, если имя программы подходит.
        string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programDataDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        foreach (var (rx, list) in Known)
        {
            if (!rx.IsMatch(appName ?? "")) continue;
            foreach (var d in list)
            {
                var p = CleanupPaths.Expand(d, CleanupPaths.Profile, windowsDir, programDataDir);
                TryAddDir(p);
            }
        }

        // Безопасные ключи HKCU\Software\<App> или HKCU\Software\<Publisher>\<App>.
        var regCandidates = new List<string>();
        foreach (var name in folderCandidates)
        {
            regCandidates.Add(name);
            if (IsSafeAppFolderName(cleanPub)) regCandidates.Add(cleanPub + "\\" + name);
            if (!string.IsNullOrWhiteSpace(publisher) && IsSafeAppFolderName(publisher.Trim()))
                regCandidates.Add(publisher.Trim() + "\\" + name);
        }
        foreach (var sub in regCandidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!IsSafeAppRegistrySubKey(sub)) continue;
            string fullPath = @"SOFTWARE\" + sub;
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(fullPath);
                if (k != null && seenReg.Add("HKCU\\" + fullPath))
                {
                    regEntries.Add(new LeftoverEntry
                    {
                        Hive = "HKCU",
                        Path = fullPath,
                        Name = appName
                    });
                }
            }
            catch { }
        }

        long totalBytes = 0;
        foreach (var d in dirs) totalBytes += DirSize(d);

        return new AppLeftoverScanResult
        {
            AppName = appName ?? "",
            Dirs = dirs,
            RegEntries = regEntries,
            TotalBytes = totalBytes
        };
    }

    internal static void RecordKeyTree(string hive, string path, Microsoft.Win32.RegistryKey key, int depth = 0)
    {
        if (depth > 8) return;
        foreach (var v in key.GetValueNames()) Backup.Record(hive, path, v, key);
        foreach (var sub in key.GetSubKeyNames())
        {
            try
            {
                using var child = key.OpenSubKey(sub);
                if (child != null) RecordKeyTree(hive, path + "\\" + sub, child, depth + 1);
            }
            catch { }
        }
    }

    private static string[] AllowedLeftoverRoots() => new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
    }.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();

    /// <summary>Удаляет только выбранные пользователем остатки (папки и безопасные ключи HKCU\Software).</summary>
    public static (int DeletedDirs, int DeletedReg, List<string> Errors) CleanForApp(
        IReadOnlyList<string> dirs,
        IReadOnlyList<LeftoverEntry> regEntries,
        Action<string>? progress = null)
    {
        int deletedDirs = 0, deletedReg = 0;
        var errors = new List<string>();

        if (regEntries != null && regEntries.Count > 0)
        {
            var validReg = regEntries.Where(IsSafeLeftoverRegistryEntry).ToList();
            if (validReg.Count > 0)
            {
                try
                {
                    using var backupSession = Backup.Session();
                    Backup.Current!.Title = "Удалены остатки программы в реестре";
                    foreach (var e in validReg)
                    {
                        using var b = Reg.Root(e.Hive!);
                        using var k = b.OpenSubKey(e.Path!);
                        if (k == null) continue;
                        RecordKeyTree(e.Hive!, e.Path!, k);
                    }
                    Backup.Save();
                }
                catch (Exception ex)
                {
                    errors.Add("Не удалось сохранить резервную копию реестра: " + ex.Message);
                    validReg.Clear();
                }

                foreach (var e in validReg)
                {
                    progress?.Invoke($"Убираю ключ реестра: {e.Path}…");
                    try
                    {
                        using var b = Reg.Root(e.Hive!);
                        b.DeleteSubKeyTree(e.Path!, false);
                        deletedReg++;
                        Log.Ok($"  Удалён остаточный ключ реестра: {e.Hive}\\{e.Path}");
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{e.Path}: {ex.Message}");
                    }
                }
            }
        }

        if (dirs != null)
        {
            var allowedRoots = AllowedLeftoverRoots()
                .Select(CleanupPaths.Normalize)
                .Where(r => !string.IsNullOrEmpty(r))
                .Select(r => r!.TrimEnd('\\') + "\\")
                .ToArray();
            foreach (var d in dirs)
            {
                progress?.Invoke($"Удаляю остатки: {Path.GetFileName(d)}…");
                string? normD = CleanupPaths.Normalize(d);
                if (normD == null || !allowedRoots.Any(b => normD.StartsWith(b, StringComparison.OrdinalIgnoreCase)))
                {
                    Log.Skip($"  {d}: пропущено (вне разрешённых папок)");
                    continue;
                }
                string? root = CleanupPaths.ApprovedRoot(d, new[] { d });
                if (root == null)
                {
                    Log.Skip($"  {d}: пропущено (ссылка или нет доступа)");
                    continue;
                }
                try
                {
                    SafeFs.DeleteTree(d, root, false);
                    if (SafeFs.DeleteRoot(d, root))
                    {
                        deletedDirs++;
                        Log.Ok($"  Удалена папка с остатками: {d}");
                    }
                    else
                    {
                        errors.Add($"{Path.GetFileName(d)}: удалено не всё (файлы заняты)");
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(d)}: {ex.Message}");
                }
            }
        }

        return (deletedDirs, deletedReg, errors);
    }

    static bool IsSafeLeftoverRegistryEntry(LeftoverEntry? e)
    {
        if (e == null || string.IsNullOrWhiteSpace(e.Hive) || string.IsNullOrWhiteSpace(e.Path)) return false;
        if (IsAllowedUninstallKey(e.Hive, e.Path)) return true;
        if (string.Equals(e.Hive, "HKCU", StringComparison.OrdinalIgnoreCase) &&
            e.Path.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase))
            return IsSafeAppRegistrySubKey(e.Path[@"SOFTWARE\".Length..]);
        return false;
    }

    static string CleanAppToken(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        // Убираем версию в конце ("App 2.1.0", "App (64-bit)")
        string t = Regex.Replace(s.Trim(), @"\s*\([^)]*\)\s*$", "");
        t = Regex.Replace(t, @"\s+v?\d+(\.\d+)*\s*$", "", RegexOptions.IgnoreCase);
        return t.Trim();
    }

    /// <summary>Сколько займут папки удалённых программ; count — сколько всего найдено (записи + папки).</summary>
    public static long Measure(out int count)
    {
        var (entries, dirs) = Scan();
        count = entries.Count + dirs.Count;
        return dirs.Sum(DirSize);
    }

    public static void Clean(Action<string> progress)
    {
        var (entries, dirs) = Scan();
        if (entries.Count > 0)
        {
            progress?.Invoke("Убираю записи удалённых программ…");
            var names = entries.Select(e => e.Name).Distinct().ToList();
            using var backupSession = Backup.Session();
            Backup.Current!.Title = "Убраны записи удалённых программ: " + string.Join(", ", names.Take(3)) + (names.Count > 3 ? " и др." : "");
            foreach (var e in entries)
            {
                try
                {
                    using var b = Reg.Root(e.Hive!);
                    using var k = b.OpenSubKey(e.Path!);
                    if (k == null) throw new IOException("Не удалось прочитать исходную запись программы.");
                    foreach (var v in k.GetValueNames()) Backup.Record(e.Hive!, e.Path!, v, k);
                }
                catch (Exception ex) { throw new IOException("Не удалось сохранить исходные записи программ; удаление отменено.", ex); }
            }
            try { Backup.Save(); }
            catch (Exception ex) { Log.Warn("Остатки программ: не удалось сохранить резервную копию, записи оставлены без изменений: " + ex.Message); Backup.End(); entries.Clear(); }
            Backup.End();
            foreach (var e in entries)
            {
                try
                {
                    using var b = Reg.Root(e.Hive!);
                    b.DeleteSubKeyTree(e.Path!, false);
                    Log.Ok($"  Убрана запись удалённой программы: {e.Name}");
                }
                catch (Exception ex) { Log.Warn($"  {e.Name}: {ex.Message}"); }
            }
        }
        foreach (var d in dirs)
        {
            progress?.Invoke($"Удаляю остатки: {Path.GetFileName(d)}…");
            // папку в ProgramData мог создать любой пользователь — удаляем через открытые файлы, не выходя за саму папку (SafeFs)
            string? root = CleanupPaths.ApprovedRoot(d, new[] { d });
            if (root == null) { Log.Skip($"  {d}: пропущено (это ссылка на другую папку или нет доступа)"); continue; }
            SafeFs.DeleteTree(d, root, false);
            if (SafeFs.DeleteRoot(d, root)) Log.Ok($"  Удалена папка с остатками программы: {d}");
            else Log.Warn($"  {d}: удалено не всё, часть файлов занята другими программами");
        }
    }

    /// <summary>Returns true if the name represents a shared vendor root that must never be touched.</summary>
    internal static bool IsProtectedVendorRoot(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        string s = name.Trim();
        if (GenericNames.Contains(s) || ProtectedVendorRoots.Contains(s)) return true;
        // Also catch suffixes/variants like "Microsoft Corporation" or "Google LLC".
        string firstWord = s.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return firstWord.Length > 0 && ProtectedVendorRoots.Contains(firstWord) &&
               (firstWord.Equals("microsoft", StringComparison.OrdinalIgnoreCase) ||
                firstWord.Equals("google", StringComparison.OrdinalIgnoreCase) ||
                firstWord.Equals("windows", StringComparison.OrdinalIgnoreCase) ||
                firstWord.Equals("apple", StringComparison.OrdinalIgnoreCase));
    }

    static string NormalizeToken(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        return new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    }

    /// <summary>
    /// Classifies whether a leftover folder/registry name is an exact match (checked by default)
    /// or an ambiguous/fuzzy match (unchecked by default for manual review).
    /// </summary>
    internal static ForcedMatchKind ClassifyLeftoverMatch(string? candidateName, string? appName, string? publisher = null)
    {
        string cand = NormalizeToken(candidateName);
        string app = NormalizeToken(appName);
        string cleanApp = NormalizeToken(CleanAppToken(appName ?? ""));
        if (cand.Length == 0 || (app.Length == 0 && cleanApp.Length == 0))
            return ForcedMatchKind.Ambiguous;

        if (cand == app || (cleanApp.Length >= 3 && cand == cleanApp))
            return ForcedMatchKind.Exact;

        string pub = NormalizeToken(CleanAppToken(publisher ?? ""));
        if (pub.Length >= 3 && cleanApp.Length >= 3 && cand == pub + cleanApp)
            return ForcedMatchKind.Exact;

        return ForcedMatchKind.Ambiguous;
    }

    static bool LooksFuzzyMatch(string candidateName, string cleanApp, string cleanPub)
    {
        if (IsProtectedVendorRoot(candidateName) || GenericNames.Contains(candidateName.Trim())) return false;
        string candNorm = NormalizeToken(candidateName);
        string appNorm = NormalizeToken(cleanApp);
        if (candNorm.Length < 4 || appNorm.Length < 4) return false;
        if (candNorm.Contains(appNorm, StringComparison.OrdinalIgnoreCase)) return true;
        if (candNorm.Length >= 5 && appNorm.Contains(candNorm, StringComparison.OrdinalIgnoreCase)) return true;
        // Token overlap for multi-word names (ignore short generic words).
        var appTokens = cleanApp.Split(new[] { ' ', '-', '_', '.', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 5 && !GenericNames.Contains(t) && !ProtectedVendorRoots.Contains(t))
            .ToArray();
        if (appTokens.Length > 0 && appTokens.All(t => candNorm.Contains(NormalizeToken(t), StringComparison.OrdinalIgnoreCase)))
            return true;
        _ = cleanPub;
        return false;
    }

    /// <summary>
    /// Validates a registry path/value targeted by forced uninstall deep cleanup.
    /// Never allows deleting shared vendor roots (Microsoft, Google, Windows, Apple, etc.).
    /// </summary>
    internal static bool IsSafeDeepLeftoverRegistryPath(string? hive, string? path, string? valueName = null)
    {
        if (string.IsNullOrWhiteSpace(hive) || string.IsNullOrWhiteSpace(path)) return false;
        string h = hive.Trim().ToUpperInvariant();
        if (h is not ("HKCU" or "HKLM")) return false;
        string p = path.Trim().Trim('\\');
        if (p.Contains('\0') || p.Contains('/') || p.Contains("..")) return false;

        // 1. Standard Uninstall direct subkey.
        if (IsAllowedUninstallKey(h, p)) return true;

        // 2. MUICache value deletion only (HKCU only, never delete the MuiCache key itself).
        if (string.Equals(p, MuiCacheRoot, StringComparison.OrdinalIgnoreCase))
            return h == "HKCU" && !string.IsNullOrWhiteSpace(valueName) && valueName.Contains('\\');

        // 3. App Paths single .exe subkey.
        string appPathsPrefix = AppPathsRoot + "\\";
        string appPathsWowPrefix = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\";
        if (p.StartsWith(appPathsPrefix, StringComparison.OrdinalIgnoreCase) ||
            (h == "HKLM" && p.StartsWith(appPathsWowPrefix, StringComparison.OrdinalIgnoreCase)))
        {
            string exeSub = p.StartsWith(appPathsPrefix, StringComparison.OrdinalIgnoreCase)
                ? p[appPathsPrefix.Length..]
                : p[appPathsWowPrefix.Length..];
            return !string.IsNullOrWhiteSpace(exeSub) &&
                   !exeSub.Contains('\\') &&
                   exeSub.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                   string.IsNullOrEmpty(valueName);
        }

        // 4. HKCU/HKLM\SOFTWARE\<App> or SOFTWARE\<Publisher>\<App> (plus WOW6432Node for HKLM).
        string? sub = null;
        if (p.StartsWith(@"SOFTWARE\WOW6432Node\", StringComparison.OrdinalIgnoreCase))
        {
            if (h != "HKLM") return false;
            sub = p[@"SOFTWARE\WOW6432Node\".Length..];
        }
        else if (p.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase))
        {
            sub = p[@"SOFTWARE\".Length..];
        }

        if (string.IsNullOrWhiteSpace(sub)) return false;
        var parts = sub.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2) return false;
        if (IsProtectedVendorRoot(parts[0])) return false;
        if (parts[^1].Length < 3 || IsProtectedVendorRoot(parts[^1])) return false;
        if (GenericNames.Contains(parts[0]) || GenericNames.Contains(parts[^1])) return false;
        return string.IsNullOrEmpty(valueName);
    }

    internal static bool IsAllowedDeepLeftoverDir(string path)
    {
        if (!SafeFs.IsValidPendingDeletePath(path)) return false;
        string? norm = CleanupPaths.Normalize(path);
        if (norm == null) return false;

        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow"),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        }.Where(r => !string.IsNullOrWhiteSpace(r))
         .Select(CleanupPaths.Normalize)
         .Where(r => !string.IsNullOrEmpty(r))
         .Select(r => r!.TrimEnd('\\') + "\\")
         .ToArray();

        if (!roots.Any(r => norm.StartsWith(r, StringComparison.OrdinalIgnoreCase))) return false;
        string leaf = Path.GetFileName(norm.TrimEnd('\\'));
        if (IsProtectedVendorRoot(leaf) || GenericNames.Contains(leaf)) return false;
        return true;
    }

    /// <summary>
    /// Deep safe leftover scan for forced uninstall:
    /// AppData (Roaming/Local/LocalLow), ProgramData, HKCU/HKLM\Software\<Publisher>\<App>, App Paths, MUICache.
    /// Exact matches are checked by default; ambiguous/fuzzy matches are left unchecked.
    /// </summary>
    public static List<ForcedUninstallItem> ScanDeepForApp(string appName, string? publisher = null, string? installLocation = null)
    {
        var items = new List<ForcedUninstallItem>();
        if (string.IsNullOrWhiteSpace(appName)) return items;

        string cleanApp = CleanAppToken(appName);
        string cleanPub = CleanAppToken(publisher ?? "");
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenReg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddDir(string dir, ForcedMatchKind matchKind, string detail)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                if (!IsAllowedDeepLeftoverDir(dir)) return;
                string full = Path.GetFullPath(dir).TrimEnd('\\');
                if (!seenDirs.Add(full)) return;
                long bytes = DirSize(full);
                items.Add(new ForcedUninstallItem
                {
                    Kind = ForcedItemKind.LeftoverDir,
                    Target = full,
                    DisplayName = full,
                    Detail = detail,
                    Bytes = bytes,
                    MatchKind = matchKind,
                    RequiresElevation = full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)
                });
            }
            catch { }
        }

        // 1. Folders in AppData (Roaming, Local, LocalLow) and ProgramData.
        var scanRoots = new (string Label, string Path)[]
        {
            ("AppData\\Roaming", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)),
            ("AppData\\Local", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
            ("AppData\\LocalLow", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow")),
            ("ProgramData", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData))
        };

        var exactNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (IsSafeAppFolderName(appName.Trim()) && !IsProtectedVendorRoot(appName.Trim())) exactNames.Add(appName.Trim());
        if (IsSafeAppFolderName(cleanApp) && !IsProtectedVendorRoot(cleanApp)) exactNames.Add(cleanApp);

        foreach (var (label, root) in scanRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            // Direct exact matches.
            foreach (var name in exactNames)
            {
                TryAddDir(Path.Combine(root, name), ForcedMatchKind.Exact, label);
                if (IsSafeAppFolderName(cleanPub) && !IsProtectedVendorRoot(cleanPub))
                    TryAddDir(Path.Combine(root, cleanPub, name), ForcedMatchKind.Exact, label);
                if (!string.IsNullOrWhiteSpace(publisher) && IsSafeAppFolderName(publisher.Trim()) && !IsProtectedVendorRoot(publisher.Trim()))
                    TryAddDir(Path.Combine(root, publisher.Trim(), name), ForcedMatchKind.Exact, label);
            }

            // Fuzzy/ambiguous top-level matches (unchecked by default).
            try
            {
                foreach (var subDir in Directory.EnumerateDirectories(root))
                {
                    string dirName = Path.GetFileName(subDir);
                    if (string.IsNullOrWhiteSpace(dirName) || exactNames.Contains(dirName)) continue;
                    if (IsProtectedVendorRoot(dirName) || GenericNames.Contains(dirName)) continue;
                    if (!LooksFuzzyMatch(dirName, cleanApp, cleanPub)) continue;
                    TryAddDir(subDir, ForcedMatchKind.Ambiguous, label + " (похожее имя)");
                }
            }
            catch { }
        }

        // Known game/launcher patterns from Leftovers.Known.
        string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programDataDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        foreach (var (rx, list) in Known)
        {
            if (!rx.IsMatch(appName)) continue;
            foreach (var d in list)
            {
                try
                {
                    var p = CleanupPaths.Expand(d, CleanupPaths.Profile, windowsDir, programDataDir);
                    TryAddDir(p, ForcedMatchKind.Exact, "Известный каталог данных");
                }
                catch { }
            }
        }

        void TryAddRegKey(string hive, string regPath, ForcedMatchKind matchKind, string detail)
        {
            if (!IsSafeDeepLeftoverRegistryPath(hive, regPath)) return;
            string id = $"{hive}\\{regPath}";
            if (!seenReg.Add(id)) return;
            items.Add(new ForcedUninstallItem
            {
                Kind = ForcedItemKind.LeftoverRegistry,
                Target = id,
                DisplayName = id,
                Hive = hive,
                RegistryPath = regPath,
                Detail = detail,
                MatchKind = matchKind,
                RequiresElevation = hive.Equals("HKLM", StringComparison.OrdinalIgnoreCase)
            });
        }

        // 2. HKCU / HKLM Software\<App> and Software\<Publisher>\<App> (plus WOW6432Node for HKLM).
        var softwareRoots = new (string Hive, string Root)[]
        {
            ("HKCU", @"SOFTWARE"),
            ("HKLM", @"SOFTWARE"),
            ("HKLM", @"SOFTWARE\WOW6432Node")
        };

        foreach (var (hive, swRoot) in softwareRoots)
        {
            try
            {
                using var baseKey = Reg.Root(hive);
                using var sw = baseKey.OpenSubKey(swRoot);
                if (sw == null) continue;

                // Direct exact matches.
                foreach (var name in exactNames)
                {
                    string direct = swRoot + "\\" + name;
                    if (IsSafeDeepLeftoverRegistryPath(hive, direct))
                    {
                        using var k = baseKey.OpenSubKey(direct);
                        if (k != null) TryAddRegKey(hive, direct, ForcedMatchKind.Exact, "Ключ программы в реестре");
                    }
                    foreach (var pub in new[] { cleanPub, publisher?.Trim() ?? "" }.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (!IsSafeAppFolderName(pub) || IsProtectedVendorRoot(pub)) continue;
                        string nested = swRoot + "\\" + pub + "\\" + name;
                        if (!IsSafeDeepLeftoverRegistryPath(hive, nested)) continue;
                        using var k = baseKey.OpenSubKey(nested);
                        if (k != null) TryAddRegKey(hive, nested, ForcedMatchKind.Exact, "Ключ программы в реестре");
                    }
                }

                // Fuzzy matches directly under Software (unchecked by default).
                foreach (var subName in sw.GetSubKeyNames())
                {
                    if (exactNames.Contains(subName)) continue;
                    if (IsProtectedVendorRoot(subName) || GenericNames.Contains(subName)) continue;
                    if (!LooksFuzzyMatch(subName, cleanApp, cleanPub)) continue;
                    string full = swRoot + "\\" + subName;
                    TryAddRegKey(hive, full, ForcedMatchKind.Ambiguous, "Похожее имя ключа");
                }
            }
            catch { }
        }

        // 3. App Paths entries pointing inside installLocation.
        string? installPrefix = null;
        if (!string.IsNullOrWhiteSpace(installLocation))
        {
            try
            {
                string full = Path.GetFullPath(installLocation.Trim().Trim('"')).TrimEnd('\\');
                if (full.Length > 3 && !SafeFs.IsProtectedSystemPath(full))
                    installPrefix = full + "\\";
            }
            catch { }
        }

        if (installPrefix != null)
        {
            foreach (var (hive, root) in new[] { ("HKCU", AppPathsRoot), ("HKLM", AppPathsRoot), ("HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths") })
            {
                try
                {
                    using var baseKey = Reg.Root(hive);
                    using var ap = baseKey.OpenSubKey(root);
                    if (ap == null) continue;
                    foreach (var exeKey in ap.GetSubKeyNames())
                    {
                        using var k = ap.OpenSubKey(exeKey);
                        if (k == null) continue;
                        string? def = k.GetValue("") as string;
                        string? p = k.GetValue("Path") as string;
                        bool matches = (!string.IsNullOrWhiteSpace(def) && def.Trim().Trim('"').StartsWith(installPrefix, StringComparison.OrdinalIgnoreCase)) ||
                                       (!string.IsNullOrWhiteSpace(p) && p.Trim().Trim('"').StartsWith(installPrefix.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                        if (!matches) continue;
                        TryAddRegKey(hive, root + "\\" + exeKey, ForcedMatchKind.Exact, "App Paths");
                    }
                }
                catch { }
            }

            // 4. HKCU MuiCache values pointing inside installLocation.
            try
            {
                using var mui = Registry.CurrentUser.OpenSubKey(MuiCacheRoot);
                if (mui != null)
                {
                    foreach (var valName in mui.GetValueNames())
                    {
                        if (string.IsNullOrWhiteSpace(valName)) continue;
                        if (!valName.StartsWith(installPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!IsSafeDeepLeftoverRegistryPath("HKCU", MuiCacheRoot, valName)) continue;
                        string id = $"HKCU\\{MuiCacheRoot} -> {valName}";
                        if (!seenReg.Add(id)) continue;
                        items.Add(new ForcedUninstallItem
                        {
                            Kind = ForcedItemKind.LeftoverRegistry,
                            Target = id,
                            DisplayName = valName,
                            Hive = "HKCU",
                            RegistryPath = MuiCacheRoot,
                            RegistryValueName = valName,
                            Detail = "MUICache",
                            MatchKind = ForcedMatchKind.Exact,
                            RequiresElevation = false
                        });
                    }
                }
            }
            catch { }
        }

        return items;
    }
}
