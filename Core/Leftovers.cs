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
    public static (List<LeftoverEntry> Entries, List<string> Dirs) Scan()
    {
        var entries = new List<LeftoverEntry>();
        var installed = new List<string>();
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
                            else
                            {
                                installed.Add(name.Trim());
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }

        var dirs = new List<string>();
        string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programDataDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        foreach (var (rx, list) in Known)
        {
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

    /// <summary>Повторно читает запись и подтверждает, что она всё ещё является осиротевшей (для ElevatedJob).</summary>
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

    static long DirSize(string dir)
    {
        if (CleanupPaths.ApprovedRoot(dir, new[] { dir }) == null) return 0;
        long sum = 0;
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opts)) { try { sum += f.Length; } catch { } }
        }
        catch { }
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

    private static void RecordKeyTree(string hive, string path, Microsoft.Win32.RegistryKey key, int depth = 0)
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
}
