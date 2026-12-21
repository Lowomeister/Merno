// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace Merno.Core;

public class InstalledApp
{
    public string Name = "", Publisher = "", Version = "", Size = "", UninstallCmd = "", QuietUninstallCmd = "", Source = "";
    /// <summary>Полное имя пакета для приложений Windows; null — обычная программа.</summary>
    public string? AppxName;
    public string? RegistryPath;
    public RegistryHive RegistryHive;
    public RegistryView RegistryView;
    /// <summary>Откуда брать значок: exe/ico с номером или png-логотип пакета.</summary>
    public string? Icon;
    /// <summary>Имя пакета без версии (Microsoft.BingNews) — только для приложений Windows.</summary>
    public string? Pkg;
    /// <summary>Дата установки из реестра (InstallDate, yyyyMMdd); у приложений Windows — нет.</summary>
    public DateTime? InstallDate;
    public long Bytes;
    public bool System;   // защищено от удаления
    /// <summary>Запись из HKCU: её может написать любая программа пользователя — программу удаления запускаем без прав администратора.</summary>
    public bool PerUser;
    /// <summary>Папка программы (InstallLocation или папка её файла удаления/значка) — по ней считаем настоящий размер.</summary>
    public string? Dir;
}

/// <summary>Встроенное приложение Windows, которое можно удалить.</summary>
public class BuiltinApp
{
    public string[] Pkgs = Array.Empty<string>();
    public string Name = "", Desc = "";
    /// <summary>Удаляется готовой настройкой из Tweaks.cs (Edge, OneDrive) — только в расширенном режиме.</summary>
    public string? TweakId;
    /// <summary>Id пакета winget, которым приложение можно вернуть после удаления. null — вернуть можно только вручную.</summary>
    public string? RestoreWingetId;
    /// <summary>Id товара Microsoft Store для значка, когда пакет не установлен и локального логотипа нет.</summary>
    public string? IconStoreId;
    /// <summary>Сайт для запасного значка, если приложения нет в Microsoft Store (например, Edge).</summary>
    public string? IconUrl;
    /// <summary>Сильное предупреждение (красным) перед удалением.</summary>
    public string? Danger;
}

/// <summary>Список установленных программ и их удаление.</summary>
public static class Uninstall
{
    // Без этого Windows или сам Merno работают плохо — удалять не даём
    static readonly string[] Keep =
    {
        "Microsoft.WindowsStore", "Microsoft.DesktopAppInstaller", "Microsoft.VCLibs", "Microsoft.UI.Xaml", "Microsoft.NET", "Microsoft.Services.Store",
        "Microsoft.SecHealthUI", "Microsoft.Windows.ShellExperienceHost", "Microsoft.Windows.StartMenuExperienceHost", "MicrosoftWindows.Client",
        "Microsoft.WindowsAppRuntime", "Microsoft.WebpImageExtension", "Microsoft.HEIFImageExtension", "Microsoft.Winget", "Microsoft.StorePurchaseApp",
        "Microsoft.AAD.BrokerPlugin", "Microsoft.AccountsControl", "Microsoft.LockApp", "Microsoft.Windows.CloudExperienceHost", "Microsoft.Windows.Search",
        "windows.immersivecontrolpanel", "Microsoft.WindowsCalculator", "Microsoft.WindowsTerminal", "Microsoft.EdgeWebView2Runtime"
    };
    static bool IsKept(string s) => Keep.Any(k => s.StartsWith(k, StringComparison.OrdinalIgnoreCase));

    // Среды выполнения и драйверы — без них перестают работать игры и программы
    static readonly string[] KeepDesktop =
    {
        "Microsoft Visual C++", "Microsoft .NET", "Microsoft Windows Desktop Runtime", "Microsoft ASP.NET",
        "NVIDIA Graphics Driver", "NVIDIA PhysX", "Realtek", "Intel(R) Chipset", "AMD Chipset", "AMD Software"
    };
    static bool IsKeptDesktop(string s) => KeepDesktop.Any(k => s.Contains(k, StringComparison.OrdinalIgnoreCase));

    // Служебные пакеты Windows, которые не входят в Builtin и не показываются в каталоге Store,
    // но и удалять их обычному человеку нельзя: языковой пакет, компоненты ввода, среды WinAppRuntime,
    // зависимости Xbox/Store-игр и служебные расширения. Раньше они попадали в общий список «Удалить».
    static readonly string[] KeepAppx =
    {
        "Microsoft.LanguageExperiencePack", "Microsoft.Ink.Handwriting", "Microsoft.ApplicationCompatibilityEnhancements",
        "MicrosoftWindows.CrossDevice", "Microsoft.WinAppRuntime", "MicrosoftCorporationII.WinAppRuntime",
        "Microsoft.WidgetsPlatformRuntime", "Microsoft.XboxIdentityProvider", "Microsoft.Xbox.TCUI",
        "Microsoft.AVCEncoderVideoExtension", "Microsoft.HEVCVideoExtension"
    };
    internal static bool IsProtectedAppx(string s) => IsKept(s) || KeepAppx.Any(k => s.StartsWith(k, StringComparison.OrdinalIgnoreCase));

    public static string Size(long b) => b <= 0 ? "" : b >= 1L << 30 ? $"{b / (double)(1L << 30):0.#} ГБ" : $"{Math.Max(1, b >> 20)} МБ";

    // ---------- настоящий размер ----------
    // Размер в «Программах и компонентах» (EstimatedSize) пишет установщик, и часто он сильно меньше правды:
    // iRacing — «2 ГБ» при 50+ ГБ, Unity — без докачанных модулей. Поэтому считаем саму папку программы.

    /// <summary>Папка программы: InstallLocation, иначе папка значка или файла удаления. null — не нашли или она общая (опасно считать).</summary>
    static string? AppDir(string? loc, string? icon, string? uninstall)
    {
        foreach (var raw in new[] { loc, ExeDir(icon), ExeDir(uninstall) })
        {
            try
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var d = TrustedPaths.FromUser(raw.Trim().Trim('"'))?.TrimEnd('\\');
                if (d != null && Directory.Exists(d) && !SharedDir(d)) return d;   // путь из реестра: по сети и symlink не считаем
            }
            catch (Exception ex) { Log.Warn("Список приложений Windows: " + ex.Message); }
        }
        return null;
    }

    static string? ExeDir(string? cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd) || cmd.Contains("msiexec", StringComparison.OrdinalIgnoreCase)) return null;
        var s = cmd.Trim();
        string p;
        if (s.StartsWith('"')) { int q = s.IndexOf('"', 1); if (q < 0) return null; p = s[1..q]; }
        else { int x = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); if (x < 0) return null; p = s[..(x + 4)]; }
        p = p.Split(',')[0];
        return p.Length > 3 && p[1] == ':' ? Path.GetDirectoryName(p) : null;
    }

    static string? ResolveProgramIcon(string? rawIcon, string cmd, string? dir, string name)
    {
        if (!string.IsNullOrWhiteSpace(rawIcon))
        {
            var (f, _) = FileIcons.Parse(rawIcon);
            if (f != null && File.Exists(f)) return rawIcon;
        }
        var exe = FindAppExe(dir, name);
        if (exe != null) return exe;
        // MSI часто не пишет DisplayIcon в «Программы и компоненты», но Windows Installer помнит
        // значок продукта (ProductIcon): Node.js, Notepad++, Chrome, VirtualBox и другие.
        var msiIcon = MsiProductIcon(cmd);
        if (msiIcon != null) return msiIcon;
        // У части MSI нет и ProductIcon (например, GitHub CLI) — ищем папку с именем программы
        // в Program Files и берём значок её exe.
        var namedExe = FindInstallDirExe(name);
        if (namedExe != null) return namedExe;
        return cmd.Contains("MsiExec", StringComparison.OrdinalIgnoreCase) ? null : cmd;
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetProductInfoW(string productCode, string property, System.Text.StringBuilder valueBuf, ref uint cchValueBuf);

    /// <summary>Значок MSI-продукта из Windows Installer по коду продукта в команде удаления.</summary>
    static string? MsiProductIcon(string? cmd)
    {
        string? code = MsiProductCode(cmd);
        if (code == null) return null;
        try
        {
            uint length = 512;
            var sb = new System.Text.StringBuilder((int)length);
            uint rc = MsiGetProductInfoW(code, "ProductIcon", sb, ref length);
            if (rc == 234)   // ERROR_MORE_DATA: length — нужный размер вместе с завершающим нулём
            {
                sb = new System.Text.StringBuilder((int)length + 1);
                length = (uint)sb.Capacity;
                rc = MsiGetProductInfoW(code, "ProductIcon", sb, ref length);
            }
            if (rc != 0) return null;
            string icon = sb.ToString().Trim();
            if (icon.Length == 0) return null;
            icon = Environment.ExpandEnvironmentVariables(icon);
            var (file, _) = FileIcons.Parse(icon);
            return file != null && File.Exists(file) ? icon : null;
        }
        catch { return null; }
    }

    /// <summary>Код MSI-продукта из команды вида «MsiExec.exe /X{GUID}» или «MsiExec.exe /I{GUID}».</summary>
    internal static string? MsiProductCode(string? cmd)
    {
        if (string.IsNullOrEmpty(cmd) || !IsMsiExec(cmd)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(cmd,
            @"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}");
        return m.Success ? m.Value : null;
    }

    /// <summary>Ищет в Program Files папку с именем программы (например, «GitHub CLI» → gh.exe),
    /// когда ни DisplayIcon, ни ProductIcon не заданы.</summary>
    static string? FindInstallDirExe(string name)
    {
        static string Key(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        string key = Key(name ?? "");
        if (key.Length < 3) return null;
        var roots = new List<string>();
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string r = Environment.GetFolderPath(folder);
            if (!string.IsNullOrEmpty(r)) roots.Add(r);
        }
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local)) roots.Add(Path.Combine(local, "Programs"));
        var dirs = new List<(string Path, string Key)>();
        foreach (var root in roots)
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    string dirName = Key(Path.GetFileName(dir));
                    if (dirName.Length >= 3) dirs.Add((dir, dirName));
                }
            }
            catch { }
        }
        // Сначала точное имя папки: иначе «GitHub CLI» находит стоящую рядом папку «Git» и её git-bash.exe.
        foreach (var (dir, dirName) in dirs)
            if (string.Equals(dirName, key, StringComparison.Ordinal))
            {
                var exe = FindAppExe(dir, name ?? "");
                if (exe != null) return exe;
            }
        // Затем папка, имя которой — часть названия программы; exe сверяем по его версии,
        // чтобы не принять чужую программу из похожей папки.
        foreach (var (dir, dirName) in dirs)
        {
            if (dirName.Length < 5) continue;
            if (!dirName.StartsWith(key, StringComparison.Ordinal) && !key.StartsWith(dirName, StringComparison.Ordinal)) continue;
            var exe = FindAppExe(dir, name ?? "");
            if (exe != null && ExecutableMatchesName(exe, key)) return exe;
        }
        return null;
    }

    static bool ExecutableMatchesName(string exe, string key)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exe);
            foreach (var raw in new[] { info.ProductName, info.FileDescription, info.OriginalFilename })
            {
                string norm = new string((raw ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                if (norm.Length >= 3 && (norm == key || key.Contains(norm) || norm.Contains(key))) return true;
            }
        }
        catch { }
        return false;
    }

    sealed class LocalIconEntry
    {
        public required string DisplayName;
        public string? RawIcon;
        public required string Cmd;
        public string? InstallLocation;
        public string? Resolved;
        public bool IsResolved;
    }

    static readonly object IconIndexLock = new();
    static List<LocalIconEntry>? _iconIndex;
    static long _iconIndexTick;
    const long IconIndexTtlMs = 60_000;

    static long _mutationVersion;
    internal static long MutationVersion => Interlocked.Read(ref _mutationVersion);

    internal static void NotifyMutated()
    {
        Interlocked.Increment(ref _mutationVersion);
        lock (IconIndexLock)
        {
            _iconIndex = null;
            _iconIndexTick = 0;
        }
        lock (ListCacheLock)
        {
            _cachedList = null;
            _cachedListTick = 0;
        }
    }

    static List<LocalIconEntry> GetIconIndex()
    {
        lock (IconIndexLock)
        {
            long elapsed = Environment.TickCount64 - _iconIndexTick;
            if (_iconIndex != null && elapsed >= 0 && elapsed < IconIndexTtlMs)
                return _iconIndex;
        }

        var entries = new List<LocalIconEntry>(128);
        var keys = new (RegistryHive Hive, RegistryView View, string Sub)[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.CurrentUser, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.CurrentUser, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        };
        foreach (var k in keys)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(k.Hive, k.View);
                using var root = baseKey.OpenSubKey(k.Sub);
                if (root == null) continue;
                foreach (var subName in root.GetSubKeyNames())
                {
                    using var sub = root.OpenSubKey(subName);
                    var dn = (sub?.GetValue("DisplayName") as string)?.Trim();
                    if (string.IsNullOrEmpty(dn)) continue;
                    entries.Add(new LocalIconEntry
                    {
                        DisplayName = dn,
                        RawIcon = sub?.GetValue("DisplayIcon") as string,
                        Cmd = sub?.GetValue("UninstallString") as string ?? "",
                        InstallLocation = sub?.GetValue("InstallLocation") as string
                    });
                }
            }
            catch { }
        }

        lock (IconIndexLock)
        {
            _iconIndex = entries;
            _iconIndexTick = Environment.TickCount64;
        }
        return entries;
    }

    /// <summary>Быстрый поиск локального значка установленной программы по кэшированному реестру Uninstall (без PowerShell).</summary>
    internal static string? FindLocalIcon(string? name, string? match)
    {
        if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(match)) return null;
        foreach (var entry in GetIconIndex())
        {
            var dn = entry.DisplayName;
            bool matched = (!string.IsNullOrWhiteSpace(match) && dn.StartsWith(match, StringComparison.OrdinalIgnoreCase)) ||
                           (!string.IsNullOrWhiteSpace(name) && (string.Equals(dn, name, StringComparison.OrdinalIgnoreCase) ||
                                                                 dn.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase) ||
                                                                 dn.StartsWith(name + "-", StringComparison.OrdinalIgnoreCase)));
            if (!matched) continue;
            string? resolved = ResolveCachedIconEntry(entry);
            if (!string.IsNullOrWhiteSpace(resolved)) return resolved;
        }
        return null;
    }

    static string? ResolveCachedIconEntry(LocalIconEntry entry)
    {
        if (entry.IsResolved) return entry.Resolved;
        lock (entry)
        {
            if (entry.IsResolved) return entry.Resolved;
            var dir = AppDir(entry.InstallLocation, entry.RawIcon, entry.Cmd);
            entry.Resolved = ResolveProgramIcon(entry.RawIcon, entry.Cmd, dir, entry.DisplayName);
            entry.IsResolved = true;
            return entry.Resolved;
        }
    }

    static string? FindAppExe(string? dir, string name)
    {
        if (string.IsNullOrEmpty(dir) || !SafeFs.IsLocalNoLinks(dir)) return null;
        try
        {
            var words = name.Split(new[] { ' ', '-', '_', '.', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
                            .Where(w => w.Length >= 3).ToArray();
            var dirs = new List<string>
            {
                dir,
                Path.Combine(dir, "bin"),
                Path.Combine(dir, "bin64"),
                Path.Combine(dir, "current"),
                Path.Combine(dir, "Binaries", "Win64")
            };
            try
            {
                foreach (var appDir in Directory.EnumerateDirectories(dir, "app-*").OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).Take(4))
                    dirs.Add(appDir);
            }
            catch { }
            string? best = null;
            int bestScore = int.MaxValue;
            foreach (var d in dirs)
            {
                if (!Directory.Exists(d) || !SafeFs.IsLocalNoLinks(d)) continue;
                foreach (var f in Directory.EnumerateFiles(d, "*.exe").Take(24))
                {
                    if (!SafeFs.IsLocalNoLinks(f)) continue;
                    var fn = Path.GetFileNameWithoutExtension(f);
                    if (fn.StartsWith("unins", StringComparison.OrdinalIgnoreCase) ||
                        fn.Contains("uninstall", StringComparison.OrdinalIgnoreCase) ||
                        fn.StartsWith("setup", StringComparison.OrdinalIgnoreCase) ||
                        fn.Contains("updater", StringComparison.OrdinalIgnoreCase) ||
                        fn.Contains("crash", StringComparison.OrdinalIgnoreCase) ||
                        fn.StartsWith("vc_redist", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!FileIcons.HasOwnIcon(f)) continue;
                    int score = words.Any(w => fn.Contains(w, StringComparison.OrdinalIgnoreCase)) ? 0 : 10;
                    if (d != dir) score += 2;
                    if (score < bestScore) { bestScore = score; best = f; if (score == 0) return best; }
                }
            }
            return best;
        }
        catch { return null; }
    }

    /// <summary>Общие папки: корень диска, Program Files, Windows, профиль, кэши установщиков — их размер не программы.</summary>
    static bool SharedDir(string d)
    {
        if (d.Length <= 3) return true;
        string[] roots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        };
        foreach (var r in roots)
            if (!string.IsNullOrEmpty(r) && string.Equals(d, r.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return true;
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrEmpty(win) && d.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        // кэши установщиков и временные папки — по целому имени папки, чтобы не задеть «Tempest» и т. п.
        return d.Split('\\').Any(p => p.Equals("Package Cache", StringComparison.OrdinalIgnoreCase) || p.Equals("Installer", StringComparison.OrdinalIgnoreCase)
                                   || p.Equals("Temp", StringComparison.OrdinalIgnoreCase) || p.Equals("Tmp", StringComparison.OrdinalIgnoreCase));
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Bytes, DateTime At)> _dirCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Забыть посчитанные размеры — «Обновить список» и каждое открытие «Удалить» считают заново
    /// (пользователь почистил кэш программы и ждёт новую цифру).</summary>
    public static void ClearSizeCache() => _dirCache.Clear();

    /// <summary>Сколько на самом деле весит папка программы (ссылки на другие папки не учитываем). Кэш — 10 минут.</summary>
    public static long DirBytes(string dir)
    {
        if (string.IsNullOrEmpty(dir)) return 0;
        if (_dirCache.TryGetValue(dir, out var c) && DateTime.Now - c.At < TimeSpan.FromMinutes(10)) return c.Bytes;
        long sum = 0;
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opts)) { try { sum += f.Length; } catch { } }
        }
        catch (Exception ex) { Log.Warn("Список приложений Windows: " + ex.Message); }
        _dirCache[dir] = (sum, DateTime.Now);
        return sum;
    }

    static readonly object ListCacheLock = new();
    static List<InstalledApp>? _cachedList;
    static long _cachedListTick;
    static Task<List<InstalledApp>>? _listInFlight;
    const long ListCacheTtlMs = 30_000;

    /// <summary>Имя Appx для списка: из манифеста, если это обычная строка, иначе имя пакета без префикса.</summary>
    internal static string AppxDisplayName(string fallback, string? manifestDisplayName)
    {
        string dn = (manifestDisplayName ?? "").Trim();
        if (dn.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return fallback;
        return dn.Length > 0 ? dn : fallback;
    }

    /// <summary>Есть ли уже готовый список установленного в памяти (чтобы не запускать PowerShell ради пары значков).</summary>
    internal static List<InstalledApp>? TryGetCachedList()
    {
        lock (ListCacheLock)
            return _cachedList != null ? new List<InstalledApp>(_cachedList) : null;
    }

    public static List<InstalledApp> List() => List(force: false);

    public static List<InstalledApp> List(bool force)
    {
        Task<List<InstalledApp>> task;
        bool owner = false;
        lock (ListCacheLock)
        {
            if (!force && _cachedList != null)
            {
                long elapsed = Environment.TickCount64 - _cachedListTick;
                if (elapsed >= 0 && elapsed < ListCacheTtlMs)
                    return new List<InstalledApp>(_cachedList);
            }
            if (_listInFlight != null)
            {
                task = _listInFlight;
            }
            else
            {
                owner = true;
                task = _listInFlight = Task.Run(ListCore);
            }
        }
        try
        {
            var result = task.GetAwaiter().GetResult();
            return new List<InstalledApp>(result);
        }
        finally
        {
            if (owner)
            {
                lock (ListCacheLock)
                {
                    if (ReferenceEquals(_listInFlight, task))
                        _listInFlight = null;
                }
            }
        }
    }

    private static List<InstalledApp> ListCore()
    {
        var res = new List<InstalledApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 1. Обычные программы — как «Программы и компоненты»
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var un = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (un == null) continue;
                foreach (var sub in un.GetSubKeyNames())
                {
                    using var k = un.OpenSubKey(sub);
                    if (k == null) continue;
                    var name = k.GetValue("DisplayName") as string;
                    var cmd = (k.GetValue("UninstallString") as string) ?? "";
                    if (string.IsNullOrWhiteSpace(name) || cmd.Length == 0) continue;
                    if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    if (k.GetValue("ParentKeyName") != null || k.GetValue("ReleaseType") is string rt && rt.Contains("Update")) continue;
                    if (!seen.Add(name.Trim())) continue;
                    long bytes = k.GetValue("EstimatedSize") is int kb ? kb * 1024L : 0;
                    DateTime? date = DateTime.TryParseExact((k.GetValue("InstallDate") as string ?? "").Trim(), "yyyyMMdd",
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt) ? dt : null;
                    // некоторые установщики (Squirrel: Discord и др.) пишут дату с ошибкой, и она выходит в будущем: такую не показываем
                    if (date > DateTime.Today.AddDays(1)) date = null;
                    var rawIcon = k.GetValue("DisplayIcon") as string;
                    var dir = AppDir(k.GetValue("InstallLocation") as string, rawIcon, cmd);
                    res.Add(new InstalledApp
                    {
                        RegistryPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + sub, RegistryHive = hive, RegistryView = view,
                        Name = name.Trim(), Publisher = (k.GetValue("Publisher") as string ?? "").Trim(), Version = k.GetValue("DisplayVersion") as string ?? "",
                        UninstallCmd = cmd, QuietUninstallCmd = (k.GetValue("QuietUninstallString") as string) ?? "",
                        Bytes = bytes, Size = Size(bytes), Source = "Программа", InstallDate = date,
                        Icon = ResolveProgramIcon(rawIcon, cmd, dir, name.Trim()),
                        System = name.StartsWith("Merno", StringComparison.OrdinalIgnoreCase) || IsKept(name) || IsKeptDesktop(name),
                        PerUser = hive == RegistryHive.CurrentUser,
                        Dir = dir
                    });
                }
            }
            catch (Exception ex) { Log.Warn("Список приложений Windows: " + ex.Message); }
        }
        // 2. Приложения Windows (Store)
        try
        {
            var (code, o) = Sh.PS(@"Get-AppxPackage -ErrorAction Stop | Where-Object { -not $_.IsFramework -and $_.SignatureKind -ne 'System' -and -not $_.NonRemovable } |
  ForEach-Object { $logo = ''; $sq = ''; $appId = 'App'; $dn = ''
    try { $m = Join-Path $_.InstallLocation 'AppxManifest.xml'; if (Test-Path -LiteralPath $m) {
      $x = [xml][IO.File]::ReadAllText($m); $logo = [string]$x.Package.Properties.Logo; $dn = [string]$x.Package.Properties.DisplayName
      $app = $x.Package.Applications.Application | Where-Object { $_.VisualElements.AppListEntry -ne 'none' } | Select-Object -First 1
      if (-not $app) { $app = $x.Package.Applications.Application | Select-Object -First 1 }
      if ($app.Id) { $appId = [string]$app.Id }
      $sq = [string]$app.VisualElements.Square44x44Logo
      if (-not $sq) { $sq = [string]$app.VisualElements.Square150x150Logo }
      if (-not $sq) { $sq = [string]$app.VisualElements.Square30x30Logo }
    } } catch { }
    [pscustomobject]@{ Name = $_.Name; PackageFullName = $_.PackageFullName; Pfn = $_.PackageFamilyName; Publisher = $_.Publisher; Version = [string]$_.Version; Dir = $_.InstallLocation; Logo = $logo; Sq = $sq; AppId = $appId; DisplayName = $dn } } |
  ConvertTo-Json -Compress", 180_000);
            o = o.Trim();
            if (code != 0) Log.Warn("Список приложений Windows (PowerShell): " + (string.IsNullOrWhiteSpace(o) ? $"код {code}" : o));
            else if (o.StartsWith("[") || o.StartsWith("{"))
            {
                using var doc = JsonDocument.Parse(o);
                var arr = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
                foreach (var e in arr)
                {
                    string g(string p) => e.TryGetProperty(p, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";
                    var n = g("Name");
                    // имя пакета SpotifyAB.SpotifyMusic → SpotifyMusic; у Microsoft.* — без префикса.
                    // В манифесте бывает нормальное имя для меню «Пуск» (OpenAI.Codex → «ChatGPT»):
                    // по нему обновления winget и поиск находят значок установленного пакета.
                    var nice = AppxDisplayName(NiceAppxName(n), g("DisplayName"));
                    if (!seen.Add("appx:" + n)) continue;
                    var pub = g("Publisher"); var cn = Drivers.NiceVendor(System.Text.RegularExpressions.Regex.Match(pub, "CN=([^,]+)").Groups[1].Value.Trim('"'));
                    if (System.Text.RegularExpressions.Regex.IsMatch(pub, "CN=Microsoft", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) cn = "Microsoft";
                    else if (System.Text.RegularExpressions.Regex.IsMatch(cn, @"^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-|^[0-9A-Fa-f]{20,}$")) cn = "";
                    var dir = g("Dir");
                    var pfn = g("Pfn");
                    var appId = g("AppId");
                    var icon = FileIcons.AppxLogo(dir, g("Sq")) ?? FileIcons.AppxLogo(dir, g("Logo"));
                    if (icon == null && !string.IsNullOrEmpty(pfn) && !string.IsNullOrEmpty(appId))
                        icon = $"shell:AppsFolder\\{pfn}!{appId}";
                    res.Add(new InstalledApp { Name = nice, Publisher = cn, Version = "", AppxName = g("PackageFullName"), Pkg = n, Source = "Приложение Windows", System = IsProtectedAppx(n),
                                              Icon = icon });
                }
            }
        }
        catch (Exception ex) { Log.Warn("Список приложений Windows: " + ex.Message); }
        var sorted = res.OrderBy(a => a.System).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        lock (ListCacheLock)
        {
            _cachedList = sorted;
            _cachedListTick = Environment.TickCount64;
        }
        return sorted;
    }

    // Встроенные приложения, которые можно удалить без вреда для Windows. Только те, что есть в этом списке;
    // Магазин, App Installer, Калькулятор, Фотографии, Терминал, Блокнот, Ножницы, Параметры, Безопасность и фреймворки сюда не входят никогда.
    public static readonly BuiltinApp[] Builtin =
    {
        new() { Pkgs = new[] { "Microsoft.549981C3F5F10" }, IconStoreId = "9NFFX4SZZ23L", Name = "Cortana", Desc = "Устаревший голосовой помощник Microsoft; обычно больше не используется." },
        new() { Pkgs = new[] { "Microsoft.Copilot", "Microsoft.Windows.Ai.Copilot.Provider" }, Name = "Copilot", Desc = "Чат-помощник с ИИ от Microsoft." },
        new() { Pkgs = new[] { "Microsoft.GamingApp", "Microsoft.XboxApp" }, Name = "Xbox", Desc = "Приложение Xbox и Game Pass для компьютера (нужно для игр из Game Pass)." },
        new() { Pkgs = new[] { "Microsoft.XboxGamingOverlay", "Microsoft.XboxGameOverlay" }, Name = "Xbox Game Bar", Desc = "Панель по Win+G: запись экрана и счётчик кадров." },
        new() { Pkgs = new[] { "Microsoft.XboxSpeechToTextOverlay" }, IconStoreId = "9MV0B5HZVK9Z", Name = "Xbox: голос в текст", Desc = "Субтитры голосового чата в играх Xbox." },
        new() { Pkgs = new[] { "Microsoft.BingNews" }, Name = "Новости", Desc = "Лента новостей Microsoft Start." },
        new() { Pkgs = new[] { "Microsoft.BingWeather" }, Name = "Погода", Desc = "Прогноз погоды от MSN." },
        new() { Pkgs = new[] { "Microsoft.BingSearch" }, IconUrl = "https://www.bing.com", Name = "Поиск Bing", Desc = "Поиск Bing в меню «Пуск» и на панели задач." },
        new() { Pkgs = new[] { "Microsoft.Getstarted" }, IconStoreId = "9WZDNCRDTBJJ", Name = "Советы", Desc = "Подсказки «Начало работы» с Windows." },
        new() { Pkgs = new[] { "Microsoft.WindowsFeedbackHub" }, Name = "Центр отзывов", Desc = "Отправка отзывов и ошибок в Microsoft." },
        new() { Pkgs = new[] { "Microsoft.MixedReality.Portal" }, IconStoreId = "9NG1H8B3ZC7M", Name = "Портал смешанной реальности", Desc = "Нужен только для очков виртуальной реальности." },
        new() { Pkgs = new[] { "Microsoft.People" }, IconStoreId = "9NBLGGH10PG8", Name = "Люди", Desc = "Старая адресная книга Windows." },
        new() { Pkgs = new[] { "Microsoft.WindowsMaps" }, Name = "Карты", Desc = "Карты Microsoft с возможностью загрузки для работы без интернета." },
        new() { Pkgs = new[] { "Microsoft.MicrosoftSolitaireCollection" }, Name = "Пасьянсы", Desc = "Набор пасьянсов (Косынка, Паук, Свободная ячейка и другие); может показывать рекламу." },
        new() { Pkgs = new[] { "Clipchamp.Clipchamp" }, Name = "Clipchamp", Desc = "Видеоредактор Microsoft." },
        new() { Pkgs = new[] { "microsoft.windowscommunicationsapps" }, IconStoreId = "9WZDNCRFHVQM", Name = "Почта и Календарь", Desc = "Старые приложения «Почта» и «Календарь»." },
        new() { Pkgs = new[] { "Microsoft.SkypeApp" }, IconStoreId = "9WZDNCRFJ364", Name = "Skype", Desc = "Устаревший мессенджер Skype." },
        new() { Pkgs = new[] { "Microsoft.YourPhone" }, Name = "Связь с телефоном", Desc = "Звонки, сообщения и фото с телефона на компьютере." },
        new() { Pkgs = new[] { "Microsoft.Microsoft3DViewer" }, IconStoreId = "9NBLGGH42THS", Name = "Средство 3D-просмотра", Desc = "Просмотр 3D-моделей." },
        new() { Pkgs = new[] { "Microsoft.MSPaint" }, IconStoreId = "9NBLGGH5FV99", Name = "Paint 3D", Desc = "Редактор 3D-рисунков. Обычный Paint остаётся." },
        new() { Pkgs = new[] { "Microsoft.Office.OneNote" }, IconStoreId = "9WZDNCRFHVJL", Name = "OneNote для Windows 10", Desc = "Старая версия заметок OneNote." },
        new() { Pkgs = new[] { "MicrosoftTeams", "MSTeams" }, Name = "Teams", Desc = "Чат и звонки Microsoft Teams." },
        new() { Pkgs = new[] { "Microsoft.OutlookForWindows" }, Name = "Outlook (новый)", Desc = "Почтовый клиент Microsoft. Если вы пользуетесь почтой в браузере или другой программе, это приложение можно удалить." },
        new() { Pkgs = new[] { "Microsoft.Todos" }, Name = "Microsoft To Do", Desc = "Списки дел Microsoft." },
        new() { Pkgs = new[] { "Microsoft.MicrosoftStickyNotes" }, Name = "Записки", Desc = "Заметки-стикеры на рабочем столе." },
        new() { Pkgs = new[] { "Microsoft.WindowsAlarms" }, Name = "Часы", Desc = "Будильник, таймер и секундомер." },
        new() { Pkgs = new[] { "Microsoft.WindowsSoundRecorder" }, Name = "Звукозапись", Desc = "Запись звука с микрофона." },
        new() { Pkgs = new[] { "MicrosoftCorporationII.QuickAssist" }, Name = "Быстрая помощь", Desc = "Удалённая помощь: подключение к экрану другого человека. Предоставляйте доступ только тем, кому доверяете: удалённым доступом пользуются и мошенники." },
        new() { Pkgs = new[] { "Microsoft.GetHelp" }, Name = "Техническая поддержка", Desc = "Чат поддержки Microsoft." },
        new() { Pkgs = new[] { "MicrosoftCorporationII.MicrosoftFamily" }, IconStoreId = "9PDJDJS743XF", Name = "Семья Microsoft", Desc = "Родительский контроль через учётную запись Microsoft." },
        new() { Pkgs = new[] { "Microsoft.Windows.DevHome" }, IconStoreId = "9NZCC27PR6N6", Name = "Dev Home", Desc = "Панель для программистов." },
        new() { Pkgs = new[] { "Microsoft.MicrosoftJournal" }, Name = "Журнал Microsoft", Desc = "Рукописные заметки для пера." },
        new() { Pkgs = new[] { "Microsoft.BingFinance", "Microsoft.BingSports" }, IconStoreId = "9WZDNCRFHV4V", Name = "Финансы и Спорт", Desc = "Старые приложения MSN." },
        new() { Pkgs = new[] { "Microsoft.Wallet" }, IconStoreId = "9NBLGGGZLM1P", Name = "Кошелёк Microsoft", Desc = "Сервис платежей Microsoft (доступность зависит от региона)." },
        new() { Pkgs = new[] { "Microsoft.ZuneMusic" }, Name = "Groove / Медиаплеер", Desc = "Стандартный проигрыватель музыки и видео Windows. Файлы можно открывать и в другом плеере." },
        new() { Pkgs = new[] { "Microsoft.ZuneVideo" }, Name = "Кино и ТВ", Desc = "Старый видеоплеер Microsoft." },
        new() { Pkgs = new[] { "Microsoft.MicrosoftOfficeHub" }, Name = "Microsoft 365 (Office)", Desc = "Единое окно для запуска Word, Excel и других приложений Office. Сами установленные приложения Office останутся." },
        new() { Pkgs = new[] { "Microsoft.PowerAutomateDesktop" }, Name = "Power Automate", Desc = "Автоматизация повторяющихся задач в Windows (в основном для опытных пользователей)." },
        new() { TweakId = "edge_remove", RestoreWingetId = "Microsoft.Edge", IconUrl = "https://www.microsoft.com/edge", Name = "Microsoft Edge", Desc = "Браузер Microsoft. Пароли и закладки заранее перенесите в другой браузер.",
                Danger = "Могут перестать работать виджеты, новый Outlook и Teams. Сначала установите другой браузер. При необходимости Edge можно снова скачать на официальном сайте Microsoft." },
        new() { TweakId = "onedrive", RestoreWingetId = "Microsoft.OneDrive", IconStoreId = "9WZDNCRFJ1P3", Name = "OneDrive", Desc = "Облачное хранилище Microsoft.",
                Danger = "Файлы, которые лежат только в облаке, станут недоступны с этого компьютера. Сначала скачайте нужные." },
    };

    /// <summary>Имя пакета → название для человека: из списка встроенных, иначе «WindowsTerminal» → «Windows Terminal».</summary>
    public static string NiceAppxName(string pkg)
    {
        var b = Builtin.FirstOrDefault(x => x.Pkgs.Any(p => p.Equals(pkg, StringComparison.OrdinalIgnoreCase)));
        if (b != null) return b.Name;
        var s = pkg.Contains('.') ? pkg[(pkg.IndexOf('.') + 1)..].Replace('.', ' ') : pkg;
        s = System.Text.RegularExpressions.Regex.Replace(s, @"(?<=[a-z])(?=[A-Z])", " ");
        return s.Trim();
    }

    /// <summary>Установленные пакеты встроенного приложения (по списку из List()).</summary>
    public static List<InstalledApp> PackagesOf(BuiltinApp b, IEnumerable<InstalledApp> installed) =>
        installed.Where(a => a.AppxName != null && a.Pkg != null && !a.System && !IsKept(a.Pkg)
                             && b.Pkgs.Any(p => a.Pkg.Equals(p, StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>Короткие имена Appx-пакетов из match каталога: «appx:Microsoft.WindowsNotepad|…» → имена без префикса.</summary>
    internal static string[] AppxNamesFromMatch(string? match)
    {
        if (string.IsNullOrWhiteSpace(match)) return Array.Empty<string>();
        var value = match.Trim();
        if (!value.StartsWith("appx:", StringComparison.OrdinalIgnoreCase)) return Array.Empty<string>();
        return value[5..].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>Совпадает ли запись Appx с коротким именем пакета. PackageFullName = Name_Version_Architecture__PublisherId.</summary>
    internal static bool AppxPackageMatches(string packageName, string? pkg, string? packageFullName)
    {
        if (string.IsNullOrWhiteSpace(packageName)) return false;
        var name = packageName.Trim();
        if (!string.IsNullOrWhiteSpace(pkg) && pkg.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrWhiteSpace(packageFullName)) return false;
        return packageFullName.Equals(name, StringComparison.OrdinalIgnoreCase)
               || packageFullName.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Установлено ли приложение из каталога Store. match хранит имена с префиксом appx:,
    /// а список пакетов — без него, поэтому сравниваем короткие имена, а не строки целиком.
    /// knownNames — полный список Get-AppxPackage (включая защищённые и неудаляемые пакеты);
    /// removable — запасной список Uninstall.List, если полный получить не удалось.</summary>
    internal static bool StoreAppInstalled(AppItem? a, IEnumerable<InstalledApp> removable, IEnumerable<string>? knownNames = null)
    {
        if (a == null) return false;
        if (!string.IsNullOrWhiteSpace(a.match))
        {
            var names = AppxNamesFromMatch(a.match);
            if (names.Length > 0)
            {
                if (knownNames != null)
                {
                    var known = knownNames as HashSet<string>;
                    if (known == null || !known.Comparer.Equals(StringComparer.OrdinalIgnoreCase))
                        known = new HashSet<string>(knownNames, StringComparer.OrdinalIgnoreCase);
                    return names.Any(known.Contains);
                }
                return removable.Any(u => u.AppxName != null && names.Any(n => AppxPackageMatches(n, u.Pkg, u.AppxName)));
            }
            return removable.Any(u => u.AppxName != null &&
                ((u.Pkg ?? "").Contains(a.match, StringComparison.OrdinalIgnoreCase) ||
                 (u.AppxName ?? "").Contains(a.match, StringComparison.OrdinalIgnoreCase)));
        }
        return removable.Any(u => string.Equals(u.Name, a.name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Установлено ли встроенное приложение. Если известен полный список пакетов, он точнее отфильтрованного
    /// списка удаляемых приложений: иначе установленное, но защищённое приложение выглядело бы удалённым.</summary>
    internal static bool BuiltinInstalled(BuiltinApp b, IEnumerable<InstalledApp> removable, IEnumerable<string>? knownNames = null)
    {
        if (knownNames != null)
        {
            var known = knownNames as HashSet<string>;
            if (known == null || !known.Comparer.Equals(StringComparer.OrdinalIgnoreCase))
                known = new HashSet<string>(knownNames, StringComparer.OrdinalIgnoreCase);
            return b.Pkgs.Any(known.Contains);
        }
        return PackagesOf(b, removable).Count > 0;
    }

    /// <summary>Builds a non-admin elevation job for removing builtin Windows apps (tweaks and all Appx package names).</summary>
    internal static ElevatedJob BuildRemoveBuiltinJob(IEnumerable<BuiltinApp>? items, Func<string, bool>? needsRestorePoint = null)
    {
        var list = (items ?? Enumerable.Empty<BuiltinApp>()).ToList();
        return new ElevatedJob
        {
            RestorePoint = list.Any(b => b.TweakId != null && (needsRestorePoint?.Invoke(b.TweakId) ?? false)),
            Apply = list.Select(b => b.TweakId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            UninstallAppxPackages = list
                .Where(b => b.TweakId == null && b.Pkgs != null)
                .SelectMany(b => b.Pkgs)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    /// <summary>Задание повышенному helper-процессу: удалить программы и закрыть их запущенные процессы уже с правами
    /// администратора. UI вызывает его только после того, как человек подтвердил закрытие найденных программ.</summary>
    internal static ElevatedJob BuildUninstallJob(IEnumerable<string>? names) => new()
    {
        UninstallApps = (names ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).ToList(),
        CloseAppsBeforeUninstall = true
    };

    /// <summary>Удаляет встроенное приложение для текущего пользователя (все его пакеты).</summary>
    public static (bool Ok, string? Error) RemoveBuiltin(BuiltinApp b, IEnumerable<InstalledApp> installed) =>
        RemoveBuiltinPackages(PackagesOf(b, installed), a => Remove(a));

    /// <summary>Removes each resolved builtin package and invalidates the Appx cache when at least one succeeds.</summary>
    internal static (bool Ok, string? Error) RemoveBuiltinPackages(
        IEnumerable<InstalledApp>? packages,
        Func<InstalledApp, (bool Ok, string? Error)> remove,
        Action? invalidateCache = null)
    {
        var pk = (packages ?? Enumerable.Empty<InstalledApp>()).ToList();
        if (pk.Count == 0) return (false, "Приложение уже удалено.");
        string? err = null;
        bool anyRemoved = false;
        foreach (var a in pk)
        {
            var r = remove(a);
            if (r.Ok) anyRemoved = true;
            else err ??= r.Error;
        }
        if (anyRemoved) (invalidateCache ?? Apps.InvalidateAppxCache)();
        return err == null ? (true, null) : (false, err);
    }

    /// <summary>Запущенные процессы, которые мешают удалить программу. Пусто — программа не запущена.
    /// dir — папка установленной программы: процесс из неё считается её процессом, даже если имя exe
    /// не совпадает с названием (OBS → obs64, HWiNFO → HWiNFO64, CPU-Z → cpuz_x64 и т. п.).</summary>
    public static List<Process> RunningFor(string name, string? id = null, string? match = null, string? dir = null)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string s)
        {
            s = Norm(s);
            if (s.Length >= 4 && !GenericProcess.Contains(s)) tokens.Add(s);
        }
        Add(name);
        if (!string.IsNullOrEmpty(id))
            foreach (var part in id.Split(';', StringSplitOptions.RemoveEmptyEntries))
                Add(part.Contains('.') ? part[(part.LastIndexOf('.') + 1)..] : part);
        if (!string.IsNullOrEmpty(match) && !match.Contains(':'))
            foreach (var part in match.Split('|', StringSplitOptions.RemoveEmptyEntries)) Add(part);

        // у известных программ имя процесса не совпадает с названием
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tokens)
            if (ProcessAliasesNorm.TryGetValue(t, out var alias))
                foreach (var a in alias.Split('|', StringSplitOptions.RemoveEmptyEntries)) aliases.Add(Norm(a));

        string? dirPrefix = null;
        if (!string.IsNullOrWhiteSpace(dir))
        {
            try
            {
                string full = Path.GetFullPath(dir.Trim().TrimEnd('\\', '/'));
                if (full.Length > 3) dirPrefix = full.TrimEnd('\\') + "\\";
            }
            catch { }
        }
        if (tokens.Count == 0 && dirPrefix == null) return new();

        var res = new List<Process>();
        foreach (var p in Process.GetProcesses())
        {
            bool keep = false;
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                var n = Norm(p.ProcessName);
                if (n.Length < 3) continue;
                keep = aliases.Contains(n) || tokens.Any(t => n == t) || (dirPrefix != null && ProcessInsideDirectory(p, dirPrefix));
                if (keep) res.Add(p);
            }
            catch { }
            finally
            {
                if (!keep)
                    try { p.Dispose(); } catch { }
            }
        }
        return res.OrderBy(p => { try { return p.ProcessName; } catch { return ""; } }, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static bool ProcessInsideDirectory(Process p, string dirPrefix)
    {
        try
        {
            string? exe = p.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathFullyQualified(exe)) return false;
            return Path.GetFullPath(exe).StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }   // чужой/повышенный процесс может не отдавать MainModule — не наше дело
    }

    /// <summary>Закрывает процессы перед удалением. true — всё закрыто.</summary>
    public static bool CloseAll(IEnumerable<Process> processes)
    {
        bool ok = true;
        foreach (var p in processes ?? Enumerable.Empty<Process>())
        {
            try
            {
                if (p.HasExited) continue;
                // Есть окно: сначала просим закрыться по-хорошему. Не закрылась за 5 секунд
                // (сворачивается в трей, ждёт подтверждения, зависла) — человек уже нажал «Закрыть и продолжить»,
                // поэтому завершаем только сам процесс, без дочерних: иначе удаление снова упиралось бы в «не закрылась».
                if (p.CloseMainWindow() && p.WaitForExit(5_000)) continue;
                // Окна нет (программа в трее, например Everything): человек уже согласился «Закрыть и продолжить», завершаем.
                // Только сам процесс, без дочерних: из программы в трее могут быть запущены игры и документы.
                p.Kill();
                if (!p.WaitForExit(5000)) ok = false;
            }
            catch (Exception ex)
            {
                bool gone = false;
                try { gone = p.HasExited; } catch { }
                if (!gone) { ok = false; Log.Warn("Не удалось закрыть программу перед удалением: " + ex.Message); }
            }
            finally { try { p.Dispose(); } catch { } }
        }
        return ok;
    }

    /// <summary>Имена процессов без повторов — для сообщения человеку.</summary>
    internal static string ProcessNames(IEnumerable<Process> processes)
    {
        var names = new List<string>();
        foreach (var p in processes ?? Enumerable.Empty<Process>())
        {
            try
            {
                string n = p.ProcessName;
                if (!string.IsNullOrWhiteSpace(n) && !names.Contains(n, StringComparer.CurrentCultureIgnoreCase)) names.Add(n);
            }
            catch { }
        }
        return string.Join(", ", names);
    }

    /// <summary>Закрывает запущенные процессы программы перед удалением. Вызывается в повышенном helper-процессе:
    /// без прав администратора процессы, запущенные от имени администратора, закрыть нельзя.</summary>
    public static (bool Ok, string? Error) CloseRunning(InstalledApp a) =>
        a == null ? (true, null) : CloseRunning(RunningFor(a), a.Name);

    /// <summary>Закрывает запущенные процессы приложения каталога перед удалением (в повышенном helper-процессе).</summary>
    public static (bool Ok, string? Error) CloseRunning(AppItem a) =>
        a == null ? (true, null) : CloseRunning(RunningFor(a), a.name);

    private static (bool Ok, string? Error) CloseRunning(List<Process> running, string fallbackName)
    {
        if (running.Count == 0) return (true, null);
        string names = ProcessNames(running);
        if (CloseAll(running)) return (true, null);
        if (names.Length == 0) names = string.IsNullOrWhiteSpace(fallbackName) ? "программа" : fallbackName;
        return (false, $"Не удалось закрыть: {names}. Закройте программу вручную и повторите удаление.");
    }

    static string Norm(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            else if (c == '+') sb.Append("plus");   // Notepad++ и StartIsBack++ не должны совпадать с обычным notepad
        }
        return sb.ToString();
    }

    static readonly HashSet<string> GenericProcess = new(StringComparer.OrdinalIgnoreCase)
    { "app", "apps", "code", "desktop", "setup", "update", "updater", "runtime", "service", "services", "client", "microsoft", "windows", "program", "tools", "driver", "drivers", "java" };

    // название программы (без пробелов и знаков) → имя процесса (через «|» — несколько вариантов)
    static readonly Dictionary<string, string> ProcessAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["visualstudiocode"] = "Code",
        ["sublimetext"] = "sublime_text",
        ["notepad++"] = "notepad++",
        ["telegramdesktop"] = "Telegram",
        ["googlechrome"] = "chrome",
        ["mozillafirefox"] = "firefox",
        ["epicgameslauncher"] = "EpicGamesLauncher",
        ["eaapp"] = "EADesktop",
        ["battle.net"] = "Battle.net",
        ["ubisoftconnect"] = "UbisoftConnect|upc",
        ["vlcmediaplayer"] = "vlc",
        ["7-zip"] = "7zFM|7zG",
        ["dockerdesktop"] = "Docker Desktop",
        ["microsoftteams"] = "ms-teams|Teams",
        ["startallback"] = "StartAllBack",
        ["startisback++"] = "StartIsBack",
        ["spotify"] = "Spotify",
        ["steam"] = "steam",
        ["discord"] = "Discord",
        ["postman"] = "Postman",
        ["dbeaver"] = "dbeaver",
    };

    // ключи сравниваем в том же виде, что и имена процессов («Notepad++» → «notepadplusplus»)
    static readonly Dictionary<string, string> ProcessAliasesNorm =
        ProcessAliases.ToDictionary(kv => Norm(kv.Key), kv => kv.Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>Запущенные процессы программы из каталога Merno. Если список установленного уже есть в памяти,
    /// дополнительно сверяем процессы с папками подходящих установленных записей (OBS → obs64.exe и т. п.).</summary>
    public static List<Process> RunningFor(AppItem? a)
    {
        if (a == null) return new();
        var list = RunningFor(a.name, a.winget, a.match);
        try
        {
            var known = TryGetCachedList();
            if (known != null)
            {
                foreach (var u in known.Where(u => u.AppxName == null && !string.IsNullOrWhiteSpace(u.Dir) &&
                                                    Apps.UninstallRegistryMatches(a, u.Name, u.Version)))
                {
                    foreach (var p in RunningFor(a.name, a.winget, a.match, u.Dir))
                    {
                        if (list.Any(x => { try { return x.Id == p.Id; } catch { return false; } })) { p.Dispose(); continue; }
                        list.Add(p);
                    }
                }
            }
        }
        catch { }
        return list.OrderBy(p => { try { return p.ProcessName; } catch { return ""; } }, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Запущенные процессы установленной программы.</summary>
    public static List<Process> RunningFor(InstalledApp? a) => a == null ? new() : RunningFor(a.Name, a.Pkg, null, a.Dir);

    /// <summary>Идёт ли ещё программа удаления, запущенная после started: копии Inno (unins*), NSIS (Au_, Un_*), InstallShield (_iu14D2N).</summary>
    static bool UninstallerRunning(DateTime started)
    {
        foreach (var pr in Process.GetProcesses())
        {
            try
            {
                var n = pr.ProcessName;
                if (LooksLikeUninstaller(n) && pr.StartTime >= started.AddSeconds(-2)) return true;
            }
            catch (Exception ex) { Log.Warn("Список приложений Windows: " + ex.Message); }
            finally { pr.Dispose(); }
        }
        return false;
    }

    /// <summary>Имя файла/процесса похоже на штатный удалятор (unins000, uninstall, Au_, Un_, _iu14D2N).</summary>
    internal static bool LooksLikeUninstaller(string? nameOrProcess)
    {
        if (string.IsNullOrWhiteSpace(nameOrProcess)) return false;
        var n = Path.GetFileNameWithoutExtension(nameOrProcess.Trim());
        return n.StartsWith("unins", StringComparison.OrdinalIgnoreCase) || n.StartsWith("uninstall", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("Au_", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Un_", StringComparison.OrdinalIgnoreCase)
            || n.Equals("_iu14D2N", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Портативная программа winget (OCCT и т. п.): сначала winget (по полному пути — у программы с правами администратора
    /// короткое имя «winget» может не находиться), потом добиваем сами: процессы из её папки, ярлыки в WinGet\Links,
    /// саму папку пакета и запись в «Программах»: winget может ответить «готово», а программа останется.
    /// </summary>
    static (bool Ok, string? Error) RemovePortable(string name, string? productCode, bool perUser)
    {
        // «.» или «..» вместо кода вывели бы удаление на папку выше (вся WinGet\Packages или WinGet)
        if (!System.Text.RegularExpressions.Regex.IsMatch(productCode ?? "", @"^[A-Za-z0-9][\w.\-]*$") || productCode!.Contains(".."))
            return (false, $"Не удалось удалить «{name}»: запись программы повреждена или некорректна. Удалите её через «Параметры» → «Приложения».");
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string packages = Path.Combine(local, @"Microsoft\WinGet\Packages");
        string pkg = Path.Combine(packages, productCode);
        string links = Path.Combine(local, @"Microsoft\WinGet\Links");
        // запись из HKCU может написать любая программа пользователя: winget (от администратора) запускаем только
        // для пакета, который правда лежит в профиле, и только в области пользователя — иначе так удалили бы чужую программу
        if (perUser && !Directory.Exists(pkg))
            return (false, $"Не удалось удалить «{name}»: запись программы повреждена или некорректна. Удалите её через «Параметры» → «Приложения».");
        int wingetCode = -1;
        try
        {
            if (Apps.WingetAvailable())
                (wingetCode, _) = Sh.Run(Apps.Exe, $"uninstall --product-code {productCode}{(perUser ? " --scope user" : "")} --silent --accept-source-agreements --disable-interactivity", 600_000);
        }
        catch (Exception ex) { Log.Skip($"{name}: ошибка winget ({ex.Message})"); }
        try
        {
            if (perUser && Directory.Exists(pkg))
            {
                // запущенные из этой папки программы закрываем — иначе файлы не удалить
                foreach (var pr in Process.GetProcesses())
                {
                    try { if (pr.MainModule?.FileName?.StartsWith(pkg + "\\", StringComparison.OrdinalIgnoreCase) == true) { pr.Kill(true); pr.WaitForExit(5000); } }
                    catch (Exception ex) { Log.Warn("Список приложений Windows: " + ex.Message); }
                    finally { pr.Dispose(); }
                }
                // папки в профиле доступны пользователю — удаляем через SafeFs (защита от подмены ссылкой)
                string? linksRoot = Directory.Exists(links) ? SafeFs.RootFinal(links) : null;
                if (linksRoot != null)
                    foreach (var l in new DirectoryInfo(links).EnumerateFiles())
                        try { if (l.LinkTarget?.StartsWith(pkg + "\\", StringComparison.OrdinalIgnoreCase) == true) SafeFs.DeleteUnder(l.FullName, linksRoot); } catch { }
                string? pkgRoot = SafeFs.RootFinal(packages);
                if (pkgRoot != null) SafeFs.DeleteTree(pkg, pkgRoot, true);
            }
            if (perUser)
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", true);
                k?.DeleteSubKeyTree(productCode, false);
            }
        }
        catch (Exception ex) { Log.Warn($"{name}: {ex.Message}"); }

        if (perUser)
        {
            if (Directory.Exists(pkg)) return (false, $"Не удалось удалить {name}: файлы заняты. Закройте программу и повторите.");
            using var checkCu = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + productCode);
            if (checkCu != null) return (false, $"Не удалось удалить {name}: запись программы осталась в реестре.");
        }
        else
        {
            // Machine-scope portable package: verify HKLM uninstall entry is actually gone (and winget succeeded).
            bool stillInHklm = false;
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var checkLm = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + productCode);
                if (checkLm != null) { stillInHklm = true; break; }
            }
            if (stillInHklm || wingetCode != 0)
                return (false, $"Не удалось удалить {name}: программа осталась в системе. Попробуйте удалить через «Параметры» → «Приложения».");
        }
        NotifyMutated();
        Log.Ok($"Удалено: {name}");
        return (true, null);
    }

    /// <summary>Системная программа, которая выполняет чужие команды (powershell, cmd, rundll32…), или любой файл из папки Windows.
    /// Такие файлы подписаны Microsoft, поэтому проверка подписи их не отсекает.</summary>
    internal static bool IsHostExe(string exe)
    {
        try
        {
            string full = Path.GetFullPath(exe);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
            if (full.StartsWith(win, StringComparison.OrdinalIgnoreCase)) return true;
            string n = Path.GetFileNameWithoutExtension(full).ToLowerInvariant();
            return n is "powershell" or "pwsh" or "cmd" or "rundll32" or "mshta" or "wscript" or "cscript" or "regsvr32"
                     or "msiexec" or "conhost" or "explorer" or "schtasks" or "reg" or "wmic" or "bitsadmin" or "certutil" or "msbuild" or "installutil";
        }
        catch { return true; }
    }

    /// <summary>Строка удаления начинается с msiexec (в кавычках или без): «/I{GUID}» нужно заменить на «/X».</summary>
    internal static bool IsMsiExec(string cmd) => System.Text.RegularExpressions.Regex.IsMatch(cmd ?? "",
        @"^\s*(?:""[^""]*msiexec(?:\.exe)?""|msiexec(?:\.exe)?)\s", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    internal enum UninstallerFamily { Unknown, Msi, InnoSetup, Nsis, Squirrel }

    /// <summary>Семейство установщика по имени/метаданным файла. Нужно только для выбора тихих ключей.</summary>
    internal static UninstallerFamily DetectUninstallerFamily(string exe, string args)
    {
        try
        {
            var name = Path.GetFileName(exe);
            if (name.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
                return UninstallerFamily.Msi;
            if (name.Equals("Update.exe", StringComparison.OrdinalIgnoreCase) && (args ?? "").Contains("--uninstall", StringComparison.OrdinalIgnoreCase))
                return UninstallerFamily.Squirrel;

            var info = FileVersionInfo.GetVersionInfo(exe);
            var identity = string.Join(" ", info.CompanyName, info.ProductName, info.FileDescription, info.OriginalFilename, info.InternalName);
            if (identity.Contains("Inno Setup", StringComparison.OrdinalIgnoreCase) || identity.Contains("jrsoftware", StringComparison.OrdinalIgnoreCase))
                return UninstallerFamily.InnoSetup;
            var stem = Path.GetFileNameWithoutExtension(exe);
            // Inno Setup кладёт рядом unins000.dat; его же сигнатура есть в самом файле.
            // У NSIS в файле есть сигнатура Nullsoft/NSIS, а у самописного uninstall.exe (Spotify, StartAllBack)
            // её нет: дописывать ему чужие ключи (/S) нельзя — раньше семейство угадывалось по одному имени «uninstall.exe».
            if ((LooksLikeUninstaller(stem) && File.Exists(Path.ChangeExtension(exe, ".dat"))) ||
                ContainsInstallerMarker(exe, "Inno Setup", "InnoSetup", "jrsoftware"))
                return UninstallerFamily.InnoSetup;
            if (identity.Contains("NSIS", StringComparison.OrdinalIgnoreCase) || identity.Contains("Nullsoft", StringComparison.OrdinalIgnoreCase) ||
                ContainsInstallerMarker(exe, "Nullsoft", "NSIS"))
                return UninstallerFamily.Nsis;
            // Временные копии NSIS: Au_*.exe, Un_*.exe и _iu14D2N.tmp.
            if (stem.StartsWith("Au_", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("Un_", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("_iu14D2N", StringComparison.OrdinalIgnoreCase))
                return UninstallerFamily.Nsis;
        }
        catch { }
        return UninstallerFamily.Unknown;
    }

    /// <summary>Ищет сигнатуру установщика в первых 8 МБ файла (ASCII и UTF-16). Нужно только для выбора ключей.</summary>
    private static bool ContainsInstallerMarker(string exe, params string[] markers)
    {
        try
        {
            using var fs = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int size = (int)Math.Min(fs.Length, 8L * 1024 * 1024);
            if (size <= 0) return false;
            var buf = new byte[size];
            int read = 0;
            while (read < size)
            {
                int n = fs.Read(buf, read, size - read);
                if (n <= 0) break;
                read += n;
            }
            string ascii = System.Text.Encoding.ASCII.GetString(buf, 0, read);
            string wide = System.Text.Encoding.Unicode.GetString(buf, 0, read & ~1);
            foreach (var m in markers)
                if (ascii.Contains(m, StringComparison.OrdinalIgnoreCase) || wide.Contains(m, StringComparison.OrdinalIgnoreCase))
                    return true;
        }
        catch { }
        return false;
    }

    /// <summary>Дописывает тихие ключи для известного семейства. Уже заданные ключи не дублируются.</summary>
    internal static string AddSilentArguments(UninstallerFamily family, string args)
    {
        args = (args ?? "").Trim();
        string extra = "";
        switch (family)
        {
            case UninstallerFamily.Msi:
                if (!System.Text.RegularExpressions.Regex.IsMatch(args, @"(?:^|\s)/q(?:uiet|[nbfr])?(?=\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    extra += " /qn";
                if (!System.Text.RegularExpressions.Regex.IsMatch(args, @"(?:^|\s)/norestart(?=\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    extra += " /norestart";
                break;
            case UninstallerFamily.InnoSetup:
                // /SILENT у Inno всё ещё показывает окно хода установки; /VERYSILENT — полностью без окон.
                args = System.Text.RegularExpressions.Regex.Replace(args,
                    @"(?<!\S)/SILENT(?=\s|$)", "/VERYSILENT", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!System.Text.RegularExpressions.Regex.IsMatch(args, @"(?:^|\s)/VERYSILENT(?=\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    extra += " /VERYSILENT";
                if (!System.Text.RegularExpressions.Regex.IsMatch(args, @"(?:^|\s)/SUPPRESSMSGBOXES(?=\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    extra += " /SUPPRESSMSGBOXES";
                if (!System.Text.RegularExpressions.Regex.IsMatch(args, @"(?:^|\s)/NORESTART(?=\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    extra += " /NORESTART";
                break;
            case UninstallerFamily.Nsis:
                if (!System.Text.RegularExpressions.Regex.IsMatch(args, @"(?:^|\s)/S(?=\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    extra = " /S";
                break;
            case UninstallerFamily.Squirrel:
                if (!System.Text.RegularExpressions.Regex.IsMatch(args, @"(?:^|\s)(?:--silent|-s)(?=\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    extra = " --silent";
                break;
        }
        return extra.Length == 0 ? args : args + extra;
    }

    /// <summary>Ключ для дедупликации одной и той же записи удаления из 32/64-битных представлений реестра.</summary>
    internal static string UninstallEntryKey(InstalledApp a)
    {
        var command = (a.UninstallCmd ?? "").Trim();
        if (command.Length == 0) command = (a.QuietUninstallCmd ?? "").Trim();
        return System.Text.RegularExpressions.Regex.Replace(command, @"\s+", " ").ToLowerInvariant();
    }

    /// <summary>Удалятор из защищённой папки (Program Files, Windows, ProgramData): только такой можно запускать
    /// от администратора. Файл из папки пользователя — через Unelevated, иначе запись HKLM дала бы произвольный exe
    /// права администратора.</summary>
    internal static bool TrustedUninstaller(string exe)
    {
        foreach (var anchor in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        })
            if (!string.IsNullOrEmpty(anchor) && ProtectedCode.IsTrustedFile(exe, anchor)) return true;
        return false;
    }

    /// <summary>Итог удаления по тому, осталась ли программа: present — true (осталась), false (удалена), null (проверить не удалось).
    /// Успехом считается только «удалена».</summary>
    internal static (bool Ok, string? Error) ConfirmRemoval(bool? present) => present == false ? (true, null) :
        (false, present == true ? "Программа осталась установленной. Удаление отменено или не завершилось." : "Не удалось подтвердить удаление. Проверьте список приложений Windows.");

    /// <summary>Повторять ли удаление с обычным окном: только если тихий вариант отличался от обычного
    /// (QuietUninstallString или дописанные ключи) и программа после него осталась.</summary>
    internal static bool ShouldRetryInteractive(bool quiet, bool invocationChanged, bool removed) =>
        quiet && invocationChanged && !removed;

    /// <summary>У игр Steam в «Программах и компонентах» вместо удалятора ссылка steam://uninstall/ID:
    /// её обрабатывает уже запущенный клиент Steam, а не процесс steam.exe.</summary>
    internal static bool IsSteamUninstallArgs(string? args) =>
        System.Text.RegularExpressions.Regex.IsMatch((args ?? "").Trim(), @"^steam://uninstall/\d+$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Confirms Appx removal and invalidates the user Appx cache when removal succeeded.</summary>
    internal static (bool Ok, string? Error) ConfirmAppxRemoval(bool? present, Action? invalidateCache = null)
    {
        var removal = ConfirmRemoval(present);
        if (removal.Ok) (invalidateCache ?? Apps.InvalidateAppxCache)();
        return removal;
    }
    private static bool? StillInstalled(InstalledApp app)
    {
        try
        {
            if (app.AppxName != null)
            {
                var result = Sh.PS($"$ErrorActionPreference='Stop'; if(Get-AppxPackage -Name '{Sh.Esc(app.Pkg)}' -ErrorAction Stop) {{'PRESENT'}} else {{'ABSENT'}}", 30_000);
                return result.Code != 0 ? null : result.Output.Trim() switch { "PRESENT" => true, "ABSENT" => false, _ => null };
            }
            if (app.RegistryPath == null) return null;
            using var root = RegistryKey.OpenBaseKey(app.RegistryHive, app.RegistryView);
            using var entry = root.OpenSubKey(app.RegistryPath);
            return entry != null;
        }
        catch { return null; }
    }

    private readonly record struct Win32RemoveAttempt(bool Ok, string? Error, bool RetryInteractive);

    /// <summary>Запускает удаление. При quiet сначала используется QuietUninstallString и тихие ключи известных установщиков;
    /// если тихий способ неизвестен или не сработал (перед ним был другой вариант команды), открывается обычное окно удаления.</summary>
    public static (bool Ok, string? Error) Remove(InstalledApp a, bool quiet = true)
    {
        if (a.System) return (false, "Эта программа нужна Windows, играм или Merno. Удалять её нельзя.");
        using var operation = SystemOperation.Enter();
        if (operation == null) return (false, SystemOperation.BusyMessage);
        Log.Write($"Удаляю: {a.Name}");
        try
        {
            if (a.AppxName != null)
            {
                var (code, o) = Sh.PS($"try {{ Remove-AppxPackage -Package '{Sh.Esc(a.AppxName)}' -ErrorAction Stop; 'OK' }} catch {{ 'ERR:' + $_.Exception.Message }}", 300_000);
                if (o.Contains("ERR:"))
                {
                    // текст ошибки Windows бывает на английском: в журнал, человеку — понятное сообщение
                    Log.Warn($"{a.Name}: {o[(o.IndexOf("ERR:") + 4)..].Trim()}");
                    return (false, "Windows не разрешила удалить приложение. Попробуйте через «Параметры» → «Приложения».");
                }
                if (code != 0 || !o.Split('\n').Any(l => l.Trim() == "OK"))
                {
                    Log.Warn($"{a.Name}: код {code}: {o}");
                    return (false, "Windows не разрешила удалить приложение. Попробуйте через «Параметры» → «Приложения».");
                }
                return ConfirmAppxRemoval(StillInstalled(a));
            }
            var first = RemoveWin32(a, quiet);
            if (first.Ok) return (true, null);
            if (first.RetryInteractive)
            {
                // Тихий ключ мог не подойти конкретному самописному установщику (или /SUPPRESSMSGBOXES
                // молча нажал «Отмена»). Показываем обычное окно удаления — это последний шанс без ручного похода в Параметры.
                Log.Write($"{a.Name}: тихое удаление не сработало — открываю обычное окно удаления…");
                var second = RemoveWin32(a, false);
                return (second.Ok, second.Error);
            }
            return (false, first.Error);
        }
        catch (Exception ex)
        {
            // текст исключения бывает на английском: в журнал, человеку — понятное сообщение
            Log.Warn($"{a.Name}: {ex.Message}");
            return (false, "Не удалось запустить удаление. Удалите программу через «Параметры» → «Приложения».");
        }
    }

    private static Win32RemoveAttempt RemoveWin32(InstalledApp a, bool quiet)
    {
        string originalCommand = (a.UninstallCmd ?? "").Trim();
        string rawCommand = originalCommand;
        bool invocationChanged = false;
        if (quiet && !string.IsNullOrWhiteSpace(a.QuietUninstallCmd))
        {
            rawCommand = a.QuietUninstallCmd.Trim();
            invocationChanged = !string.Equals(rawCommand, originalCommand, StringComparison.Ordinal);
        }
        var cmd = a.PerUser ? TrustedPaths.ExpandUserText(rawCommand) : SystemVariables.Expand(rawCommand);
        if (string.IsNullOrEmpty(cmd)) return new(false, "У программы нет команды удаления. Удалите её через «Параметры» → «Приложения».", false);
        // «портативные» программы winget (например, OCCT): вместо программы удаления — команда winget
        var pc = System.Text.RegularExpressions.Regex.Match(cmd, @"^winget(\.exe)?\s+uninstall\s+--product-code\s+""?([\w.\-]+)""?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (pc.Success)
        {
            var portable = RemovePortable(a.Name, pc.Groups[2].Value, a.PerUser);
            return new(portable.Ok, portable.Error, false);
        }
        // MSI: «/I{GUID}» в строке удаления означает «изменить» — меняем на удаление.
        // MsiExec может быть и в кавычках: "C:\Windows\System32\msiexec.exe" /I{...}
        if (IsMsiExec(cmd))
            cmd = System.Text.RegularExpressions.Regex.Replace(cmd, @"/I(\{)", "/X$1", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        string? exe; string args;
        if (cmd.StartsWith("\"")) { int e = cmd.IndexOf('"', 1); exe = cmd[1..e]; args = cmd[(e + 1)..].Trim(); }
        else
        {
            int i = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (i > 0) { exe = cmd[..(i + 4)]; args = cmd[(i + 4)..].Trim(); }
            else { var sp = cmd.IndexOf(' '); exe = sp > 0 ? cmd[..sp] : cmd; args = sp > 0 ? cmd[(sp + 1)..] : ""; }
        }
        // до File.Exists/запуска: полный путь из HKCU/HKLM не должен вести в сеть (иначе повышенный процесс идёт по SMB)
        if (System.IO.Path.IsPathFullyQualified(exe) && !SafeFs.IsLocal(exe))
        {
            Log.Warn($"{a.Name}: файл удаления указан в сетевой папке ({CrashReport.Sanitize(exe, 200)})");
            return new(false, "Файл удаления программы находится в сетевой папке. Merno такие программы не запускает. Удалите программу через «Параметры» → «Приложения».", false);
        }
        exe = Sh.Resolve(exe);   // «MsiExec.exe» без пути → System32, а не файл с таким именем рядом с Merno
        // файла удаления нет на месте (программу уже стёрли вручную) или путь относительный: Sh.Resolve даёт null
        if (string.IsNullOrEmpty(exe))
        {
            Log.Warn($"{a.Name}: файл удаления не найден ({CrashReport.Sanitize(cmd, 200)})");
            return new(false, "Не найден файл удаления программы. Удалите её через «Параметры» → «Приложения».", false);
        }
        if (!SafeFs.IsLocal(exe))
        {
            Log.Warn($"{a.Name}: файл удаления не на локальном диске ({CrashReport.Sanitize(exe, 200)})");
            return new(false, "Файл удаления программы находится в сетевой папке. Merno такие программы не запускает.", false);
        }
        if (!SafeFs.IsLocalNoLinks(exe))
        {
            Log.Warn($"{a.Name}: файл удаления за символической ссылкой ({CrashReport.Sanitize(exe, 200)})");
            return new(false, "Файл удаления программы ведёт через символическую ссылку. Merno такие программы не запускает.", false);
        }
        if (IsSteamUninstallArgs(args))
        {
            // Steam.exe с такой ссылкой лишь передаёт команду уже работающему клиенту и сразу выходит.
            // Ждать его Exit и искать процессы uninstall-* бессмысленно: ждём, пока Steam уберёт запись игры.
            Log.Write($"{a.Name}: передаю удаление в Steam…");
            using (var starter = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true }))
            {
                if (starter == null) return new(false, "Не удалось передать удаление в Steam.", false);
                starter.WaitForExit(5000);
            }
            var steamDeadline = DateTime.UtcNow.AddMinutes(3);
            bool? present = null;
            while (DateTime.UtcNow < steamDeadline)
            {
                Thread.Sleep(1000);
                present = StillInstalled(a);
                if (present == false) break;
            }
            if (present == false)
            {
                Log.Write($"Удаление «{a.Name}» завершено (Steam)");
                NotifyMutated();
                return new(true, null, false);
            }
            return new(false, "Команда удаления передана в Steam. Если окно Steam запросит подтверждение, подтвердите его, затем нажмите «Обновить».", false);
        }
        if (quiet)
        {
            string before = args;
            args = AddSilentArguments(DetectUninstallerFamily(exe, args), args);
            if (!string.Equals(before, args, StringComparison.Ordinal)) invocationChanged = true;
        }
        var started = DateTime.Now;
        // HKCU-удалятор — всегда без повышения. Для HKLM: файл из защищённой папки (Program Files, Windows,
        // ProgramData) запускаем как раньше, а файл из папки пользователя — тоже без повышения: иначе запись из
        // реестра могла бы запустить произвольный exe от администратора.
        bool unelevated = a.PerUser || !TrustedUninstaller(exe);
        if (unelevated)
        {
            if (!Unelevated.RunAndWait(exe, args, 30 * 60_000, out int err))
            {
                Log.Warn($"{a.Name}: запуск без повышения не удался ({err}).");
                if (err == Unelevated.ErrorElevationRequired)
                    return new(false, "Установщик этой программы требует прав администратора, но находится в пользовательской папке — Merno не запускает такие файлы с повышенными правами. Удалите программу через «Параметры» → «Приложения».", false);
                return new(false, "Не удалось запустить удаление без прав администратора. Удалите программу через «Параметры» → «Приложения».", false);
            }
        }
        else
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true });
            if (p == null || !p.WaitForExit(60 * 60_000)) return new(false, "Окно удаления открыто больше часа. Закройте его и попробуйте ещё раз.", false);
        }
        // Программы удаления Inno Setup (unins000) и NSIS копируют себя во временную папку и сразу завершаются —
        // ждём и эту копию, иначе при удалении нескольких программ окна открываются все разом (MSI — ошибка 1618).
        // Нельзя прекращать ожидание, как только исчезла запись реестра: установщик может удалять запись в начале,
        // а файлы ещё дописывать в фоне — тогда следующий пункт очереди стартовал бы поверх него.
        var deadline = started.AddMinutes(30);
        while (DateTime.Now < deadline && UninstallerRunning(started)) Thread.Sleep(500);
        if (DateTime.Now >= deadline && UninstallerRunning(started))
            return new(false, $"Удаление «{a.Name}» идёт слишком долго. Закройте окно удаления и попробуйте ещё раз.", false);
        // Некоторые установщики (Squirrel, самописные лаунчеры) выходят сразу, а удаляют ещё пару секунд
        // в дочернем процессе с другим именем. Даём записи исчезнуть, прежде чем считать попытку неудачной.
        for (int i = 0; i < 6 && StillInstalled(a) == true; i++) Thread.Sleep(500);
        Log.Write($"Удаление «{a.Name}» завершено");
        var confirmed = ConfirmRemoval(StillInstalled(a));
        if (confirmed.Ok)
        {
            NotifyMutated();
            return new(true, null, false);
        }
        return new(false, confirmed.Error, ShouldRetryInteractive(quiet, invocationChanged, confirmed.Ok));
    }

    // ---------- Принудительное удаление (Revo-style) ----------

    /// <summary>Returns true when standard uninstall failed or is missing/broken and Forced Uninstall should be offered.</summary>
    internal static bool ShouldOfferForcedUninstall(bool removeOk, string? uninstallCmd, string? error)
    {
        if (removeOk) return false;
        if (string.IsNullOrWhiteSpace(uninstallCmd)) return true;
        if (string.IsNullOrWhiteSpace(error)) return true;
        return true;
    }

    /// <summary>Strict Russian notice shown when locked files were queued for deletion on reboot via MoveFileEx.</summary>
    public const string RebootRequiredNotice = "Требуется перезагрузка для завершения удаления";

    /// <summary>Collects all safe forced-uninstall candidates for an installed Win32 app without modifying the system.</summary>
    public static ForcedUninstallPlan BuildForcedUninstallPlan(InstalledApp app)
    {
        var items = new List<ForcedUninstallItem>();
        if (app == null || app.System || app.AppxName != null)
            return new ForcedUninstallPlan { AppName = app?.Name ?? "", Publisher = app?.Publisher, Items = items };

        string? validDir = null;
        string? dirPrefix = null;
        if (!string.IsNullOrWhiteSpace(app.Dir))
        {
            try
            {
                string d = Path.GetFullPath(app.Dir.Trim().Trim('"')).TrimEnd('\\');
                if (Directory.Exists(d) && SafeFs.IsValidPendingDeletePath(d))
                {
                    validDir = d;
                    dirPrefix = d + "\\";
                }
            }
            catch { }
        }

        // 1. Running processes whose executable resides inside the app's install folder.
        if (dirPrefix != null)
        {
            var seenPids = new HashSet<int>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == Environment.ProcessId) continue;
                    string? exe = p.MainModule?.FileName;
                    if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathFullyQualified(exe)) continue;
                    string fullExe = Path.GetFullPath(exe);
                    if (!fullExe.StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (seenPids.Add(p.Id))
                    {
                        items.Add(new ForcedUninstallItem
                        {
                            Kind = ForcedItemKind.Process,
                            Target = p.Id.ToString(),
                            DisplayName = $"{p.ProcessName} (PID {p.Id})",
                            Detail = fullExe,
                            MatchKind = ForcedMatchKind.Exact,
                            RequiresElevation = true
                        });
                    }
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }

        // 2. Non-system services whose executable resides inside the app's install folder.
        if (dirPrefix != null)
        {
            try
            {
                foreach (var svc in ServiceManager.Scan())
                {
                    if (svc.Origin != ServiceOrigin.ThirdParty || svc.Advice == ServiceAdviceKind.Critical || !svc.CanControl)
                        continue;
                    if (string.IsNullOrWhiteSpace(svc.ExecutablePath) || !Path.IsPathFullyQualified(svc.ExecutablePath))
                        continue;
                    string svcExe = Path.GetFullPath(svc.ExecutablePath);
                    if (!svcExe.StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    items.Add(new ForcedUninstallItem
                    {
                        Kind = ForcedItemKind.Service,
                        Target = svc.Name,
                        DisplayName = string.IsNullOrWhiteSpace(svc.DisplayName) ? svc.Name : $"{svc.DisplayName} ({svc.Name})",
                        Detail = svcExe,
                        MatchKind = ForcedMatchKind.Exact,
                        RequiresElevation = true
                    });
                }
            }
            catch (Exception ex) { Log.Warn("Принудительное удаление (службы): " + ex.Message); }
        }

        // 3. App install folder.
        if (validDir != null)
        {
            items.Add(new ForcedUninstallItem
            {
                Kind = ForcedItemKind.InstallDir,
                Target = validDir,
                DisplayName = validDir,
                Detail = "Папка программы",
                Bytes = DirBytes(validDir),
                MatchKind = ForcedMatchKind.Exact,
                RequiresElevation = true
            });
        }

        // 4. Uninstall registry entry.
        string? unHive = null;
        string? unPath = null;
        if (!string.IsNullOrWhiteSpace(app.RegistryPath))
        {
            string h = app.RegistryHive == RegistryHive.CurrentUser ? "HKCU" : "HKLM";
            if (Leftovers.IsAllowedUninstallKey(h, app.RegistryPath))
            {
                unHive = h;
                unPath = app.RegistryPath;
                items.Add(new ForcedUninstallItem
                {
                    Kind = ForcedItemKind.UninstallRegistry,
                    Target = $"{h}\\{app.RegistryPath}",
                    DisplayName = $"{h}\\{app.RegistryPath}",
                    Hive = h,
                    RegistryPath = app.RegistryPath,
                    Detail = "Запись в списке установленных программ",
                    MatchKind = ForcedMatchKind.Exact,
                    RequiresElevation = h == "HKLM"
                });
            }
        }

        // 5. Desktop and Start Menu shortcuts pointing inside the install folder.
        if (dirPrefix != null)
        {
            foreach (var lnk in FindShortcutsPointingToDir(dirPrefix))
            {
                bool common = lnk.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), StringComparison.OrdinalIgnoreCase) ||
                              lnk.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), StringComparison.OrdinalIgnoreCase);
                items.Add(new ForcedUninstallItem
                {
                    Kind = ForcedItemKind.Shortcut,
                    Target = lnk,
                    DisplayName = Path.GetFileNameWithoutExtension(lnk),
                    Detail = lnk,
                    MatchKind = ForcedMatchKind.Exact,
                    RequiresElevation = common
                });
            }
        }

        // 6. Startup entries and Scheduled Tasks referencing the install folder.
        if (dirPrefix != null)
        {
            var seenTasks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var st in Startup.List())
                {
                    bool hit = (!string.IsNullOrWhiteSpace(st.FilePath) && st.FilePath.StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase)) ||
                               (!string.IsNullOrWhiteSpace(st.Command) && st.Command.Contains(validDir!, StringComparison.OrdinalIgnoreCase));
                    if (!hit) continue;
                    if (st.Kind == StartKind.Task)
                    {
                        string tp = st.TaskPath ?? st.Name;
                        if (tp.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!seenTasks.Add(tp)) continue;
                        items.Add(new ForcedUninstallItem
                        {
                            Kind = ForcedItemKind.ScheduledTask,
                            Target = tp,
                            DisplayName = string.IsNullOrWhiteSpace(st.Title) ? st.Name : st.Title,
                            Detail = tp,
                            MatchKind = ForcedMatchKind.Exact,
                            RequiresElevation = true
                        });
                    }
                    else
                    {
                        items.Add(new ForcedUninstallItem
                        {
                            Kind = ForcedItemKind.StartupEntry,
                            Target = $"{st.Kind}|{st.Hive}|{st.RunKey}|{st.Name}|{st.Command}",
                            DisplayName = string.IsNullOrWhiteSpace(st.Title) ? st.Name : st.Title,
                            Hive = st.Hive,
                            RegistryPath = st.RunKey,
                            RegistryValueName = st.Name,
                            Detail = st.Command,
                            MatchKind = ForcedMatchKind.Exact,
                            RequiresElevation = string.Equals(st.Hive, "HKLM", StringComparison.OrdinalIgnoreCase)
                        });
                    }
                }
            }
            catch (Exception ex) { Log.Warn("Принудительное удаление (автозагрузка): " + ex.Message); }

            // Also scan Task Scheduler directly for non-Microsoft tasks pointing inside install folder.
            foreach (var taskPath in FindScheduledTasksPointingToDir(dirPrefix))
            {
                if (!seenTasks.Add(taskPath)) continue;
                items.Add(new ForcedUninstallItem
                {
                    Kind = ForcedItemKind.ScheduledTask,
                    Target = taskPath,
                    DisplayName = Path.GetFileName(taskPath),
                    Detail = taskPath,
                    MatchKind = ForcedMatchKind.Exact,
                    RequiresElevation = true
                });
            }
        }

        // 7. Safe deep leftover scan (AppData, ProgramData, HKCU/HKLM Software, App Paths, MUICache).
        items.AddRange(Leftovers.ScanDeepForApp(app.Name, app.Publisher, validDir));

        return new ForcedUninstallPlan
        {
            AppName = app.Name,
            Publisher = app.Publisher,
            InstallDir = validDir,
            UninstallRegistryHive = unHive,
            UninstallRegistryPath = unPath,
            Items = items
        };
    }

    /// <summary>Executes a validated forced-uninstall command inside the elevated helper process.</summary>
    public static ForcedUninstallResult ExecuteForcedUninstall(
        ForcedUninstallCommand cmd,
        Action<string>? progress = null,
        bool foreignSid = false)
    {
        var result = new ForcedUninstallResult();
        if (cmd == null)
        {
            result.Errors.Add("Пустое задание принудительного удаления.");
            return result;
        }

        string? installDir = null;
        string? installPrefix = null;
        if (!string.IsNullOrWhiteSpace(cmd.InstallDir))
        {
            try
            {
                string d = Path.GetFullPath(cmd.InstallDir.Trim().Trim('"')).TrimEnd('\\');
                string leaf = Path.GetFileName(d);
                if (SafeFs.IsValidPendingDeletePath(d) && !Leftovers.IsProtectedVendorRoot(leaf))
                {
                    bool verifiedAgainstLive = true;
                    if (!string.IsNullOrWhiteSpace(cmd.UninstallPath) || !string.IsNullOrWhiteSpace(cmd.AppName))
                    {
                        var liveApps = List();
                        var match = liveApps.FirstOrDefault(a =>
                            (!string.IsNullOrWhiteSpace(cmd.UninstallPath) &&
                             string.Equals(a.RegistryPath, cmd.UninstallPath, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrWhiteSpace(cmd.AppName) &&
                             string.Equals(a.Name, cmd.AppName, StringComparison.OrdinalIgnoreCase)));
                        if (match != null && !string.IsNullOrWhiteSpace(match.Dir))
                        {
                            string liveDir = Path.GetFullPath(match.Dir.Trim().Trim('"')).TrimEnd('\\');
                            if (!string.Equals(liveDir, d, StringComparison.OrdinalIgnoreCase))
                                verifiedAgainstLive = false;
                        }
                        else if (match == null && !string.IsNullOrWhiteSpace(cmd.UninstallPath))
                        {
                            // Uninstall entry no longer exists; still require non-system, non-vendor path.
                            verifiedAgainstLive = !SafeFs.IsProtectedSystemPath(d);
                        }
                    }

                    if (verifiedAgainstLive)
                    {
                        installDir = d;
                        installPrefix = d + "\\";
                    }
                    else
                    {
                        result.Errors.Add($"Папка программы не совпадает с записью установки: {d}");
                    }
                }
            }
            catch { }
        }

        // 1. Stop validated non-system services whose executable is inside installDir.
        if (installPrefix != null && cmd.ServiceNames.Count > 0)
        {
            var services = ServiceManager.Scan();
            foreach (var name in cmd.ServiceNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var svc = services.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
                if (svc == null) continue;
                if (svc.Origin != ServiceOrigin.ThirdParty || svc.Advice == ServiceAdviceKind.Critical || !svc.CanControl)
                {
                    result.Errors.Add($"Служба «{name}»: защищена системой");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(svc.ExecutablePath) ||
                    !Path.GetFullPath(svc.ExecutablePath).StartsWith(installPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    result.Errors.Add($"Служба «{name}»: путь вне папки программы");
                    continue;
                }
                progress?.Invoke($"Останавливаю службу {svc.Name}…");
                var (ok, err) = ServiceManager.StopService(svc.Name);
                if (ok) result.RemovedItems++;
                else result.Errors.Add($"Служба «{svc.Name}»: {err ?? "не удалось остановить"}");
            }
        }

        // 2. Terminate processes whose executable is strictly inside installDir.
        if (installPrefix != null && cmd.ProcessIds.Count > 0)
        {
            foreach (int pid in cmd.ProcessIds.Distinct())
            {
                if (pid <= 4 || pid == Environment.ProcessId) continue;
                try
                {
                    using var p = Process.GetProcessById(pid);
                    string? exe = p.MainModule?.FileName;
                    if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathFullyQualified(exe)) continue;
                    if (!Path.GetFullPath(exe).StartsWith(installPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    progress?.Invoke($"Завершаю процесс {p.ProcessName}…");
                    if (!p.CloseMainWindow() || !p.WaitForExit(3000))
                    {
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                    result.RemovedItems++;
                }
                catch { }
            }
        }

        // 3. Back up ALL target registry keys and values to Rollback ("Откат") before deleting anything.
        var regTargets = new List<ForcedUninstallRegistryTarget>();
        if (!string.IsNullOrWhiteSpace(cmd.UninstallHive) && !string.IsNullOrWhiteSpace(cmd.UninstallPath))
        {
            if (Leftovers.IsAllowedUninstallKey(cmd.UninstallHive, cmd.UninstallPath))
            {
                if (!(foreignSid && cmd.UninstallHive.Equals("HKCU", StringComparison.OrdinalIgnoreCase)))
                    regTargets.Add(new ForcedUninstallRegistryTarget { Hive = cmd.UninstallHive.ToUpperInvariant(), Path = cmd.UninstallPath });
            }
        }
        foreach (var rt in cmd.LeftoverRegistry)
        {
            if (rt == null || string.IsNullOrWhiteSpace(rt.Hive) || string.IsNullOrWhiteSpace(rt.Path)) continue;
            string hive = rt.Hive.Trim().ToUpperInvariant();
            if (foreignSid && hive == "HKCU") continue;
            if (!Leftovers.IsSafeDeepLeftoverRegistryPath(hive, rt.Path, rt.ValueName))
            {
                result.Errors.Add($"Реестр: небезопасный путь «{hive}\\{rt.Path}» отклонён");
                continue;
            }
            regTargets.Add(new ForcedUninstallRegistryTarget { Hive = hive, Path = rt.Path.Trim(), ValueName = rt.ValueName });
        }

        if (regTargets.Count > 0)
        {
            bool backupOk = false;
            try
            {
                using var session = Backup.Session();
                Backup.Current!.Title = "Принудительное удаление: " + (string.IsNullOrWhiteSpace(cmd.AppName) ? "программа" : cmd.AppName);
                foreach (var rt in regTargets)
                {
                    using var baseKey = Reg.Root(rt.Hive);
                    using var key = baseKey.OpenSubKey(rt.Path);
                    if (key == null) continue;
                    if (!string.IsNullOrEmpty(rt.ValueName))
                        Backup.Record(rt.Hive, rt.Path, rt.ValueName, key);
                    else
                        Leftovers.RecordKeyTree(rt.Hive, rt.Path, key);
                }
                Backup.Save();
                backupOk = true;
            }
            catch (Exception ex)
            {
                result.Errors.Add("Не удалось сохранить резервную копию реестра: " + ex.Message);
            }

            if (backupOk)
            {
                foreach (var rt in regTargets)
                {
                    progress?.Invoke($"Убираю ключ реестра: {rt.Path}…");
                    try
                    {
                        using var baseKey = Reg.Root(rt.Hive);
                        if (!string.IsNullOrEmpty(rt.ValueName))
                        {
                            using var key = baseKey.OpenSubKey(rt.Path, true);
                            key?.DeleteValue(rt.ValueName, false);
                        }
                        else
                        {
                            baseKey.DeleteSubKeyTree(rt.Path, false);
                        }
                        result.RemovedItems++;
                    }
                    catch (Exception ex) { result.Errors.Add($"{rt.Hive}\\{rt.Path}: {ex.Message}"); }
                }
            }
        }

        // 4. Remove matching Startup entries via Startup.Remove (re-verified against fresh Startup.List()) with Rollback backup.
        if (cmd.StartupEntries.Count > 0)
        {
            try
            {
                var fresh = Startup.List();
                using var session = Backup.Session();
                Backup.Current!.Title = "Автозагрузка (принудительное удаление): " + (string.IsNullOrWhiteSpace(cmd.AppName) ? "программа" : cmd.AppName);
                foreach (var sc in cmd.StartupEntries)
                {
                    if (foreignSid && (string.Equals(sc.Hive, "HKCU", StringComparison.OrdinalIgnoreCase) ||
                                       string.Equals(sc.Kind, "Folder", StringComparison.OrdinalIgnoreCase) ||
                                       string.Equals(sc.Kind, "Store", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    var it = fresh.FirstOrDefault(x =>
                        string.Equals(x.Kind.ToString(), sc.Kind, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.Name, sc.Name, StringComparison.Ordinal) &&
                        string.Equals(x.Hive ?? "", sc.Hive ?? "", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.RunKey ?? "", sc.RunKey ?? "", StringComparison.OrdinalIgnoreCase));
                    if (it != null && it.Removable && Startup.Remove(it))
                        result.RemovedItems++;
                }
                Backup.Save();
            }
            catch (Exception ex) { result.Errors.Add("Автозагрузка: " + ex.Message); }
        }

        // 5. Remove non-Microsoft scheduled tasks validated to reference installDir.
        if (installPrefix != null && cmd.TaskPaths.Count > 0)
        {
            var validTasks = FindScheduledTasksPointingToDir(installPrefix)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var tp in cmd.TaskPaths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (tp.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
                if (!validTasks.Contains(tp)) continue;
                progress?.Invoke($"Удаляю задачу планировщика: {Path.GetFileName(tp)}…");
                var (code, _) = Sh.Run("schtasks.exe", $"/Delete /TN \"{tp.Replace("\"", "")}\" /F", 15_000);
                if (code == 0) result.RemovedItems++;
                else result.Errors.Add($"Задача «{tp}»: не удалось удалить");
            }
        }

        // 6. Delete shortcuts (.lnk) re-verified against Desktop/Start Menu and installPrefix.
        if (installPrefix != null && cmd.ShortcutPaths.Count > 0)
        {
            var validShortcuts = FindShortcutsPointingToDir(installPrefix)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            string userProfilePrefix = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\') + "\\";
            foreach (var lnk in cmd.ShortcutPaths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!lnk.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
                if (!SafeFs.IsValidPendingDeletePath(lnk)) continue;
                if (!validShortcuts.Contains(lnk)) continue;
                if (foreignSid && userProfilePrefix.Length > 3 &&
                    Path.GetFullPath(lnk).StartsWith(userProfilePrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!File.Exists(lnk)) continue;
                try
                {
                    string? dir = Path.GetDirectoryName(lnk);
                    string? root = dir != null ? SafeFs.RootFinal(dir) : null;
                    if (root != null && SafeFs.DeleteUnder(lnk, root))
                        result.RemovedItems++;
                    else if (SafeFs.ScheduleDeleteOnReboot(lnk))
                    {
                        result.ScheduledForReboot++;
                        result.RebootRequired = true;
                    }
                }
                catch (Exception ex) { result.Errors.Add($"{Path.GetFileName(lnk)}: {ex.Message}"); }
            }
        }

        // 7. Delete install folder and leftover folders; schedule locked remainders via MoveFileEx.
        var dirsToDelete = new List<(string Dir, bool IsLeftover)>();
        if (cmd.DeleteInstallDir && installDir != null)
            dirsToDelete.Add((installDir, false));
        foreach (var ld in cmd.LeftoverDirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(ld)) continue;
            if (dirsToDelete.Any(x => string.Equals(x.Dir, ld, StringComparison.OrdinalIgnoreCase))) continue;
            dirsToDelete.Add((ld, true));
        }

        string userProfileRoot = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\') + "\\";
        foreach (var (dir, isLeftover) in dirsToDelete)
        {
            if (isLeftover)
            {
                if (!Leftovers.IsAllowedDeepLeftoverDir(dir))
                {
                    result.Errors.Add($"Остаток отклонён проверкой безопасности: {dir}");
                    continue;
                }
                if (foreignSid && userProfileRoot.Length > 3 &&
                    Path.GetFullPath(dir).StartsWith(userProfileRoot, StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            else if (!SafeFs.IsValidPendingDeletePath(dir) || Leftovers.IsProtectedVendorRoot(Path.GetFileName(dir.TrimEnd('\\'))))
            {
                result.Errors.Add($"Папка отклонена проверкой безопасности: {dir}");
                continue;
            }
            if (!Directory.Exists(dir)) continue;
            progress?.Invoke($"Удаляю папку: {Path.GetFileName(dir)}…");
            try
            {
                string? root = SafeFs.RootFinal(dir);
                if (root == null)
                {
                    result.Errors.Add($"Не удалось проверить папку: {dir}");
                    continue;
                }
                SafeFs.DeleteTree(dir, root, false);
                if (SafeFs.DeleteRoot(dir, root))
                {
                    result.RemovedItems++;
                }
                else
                {
                    int queued = SafeFs.ScheduleTreeDeleteOnReboot(dir, root);
                    if (queued > 0)
                    {
                        result.ScheduledForReboot += queued;
                        result.RebootRequired = true;
                        Log.Ok($"Отложенное удаление после перезагрузки: {dir} (элементов: {queued})");
                    }
                    else
                    {
                        result.Errors.Add($"Часть файлов занята и не может быть удалена: {dir}");
                    }
                }
            }
            catch (Exception ex) { result.Errors.Add($"{dir}: {ex.Message}"); }
        }

        NotifyMutated();
        return result;
    }

    static List<string> FindShortcutsPointingToDir(string dirPrefix)
    {
        var found = new List<string>();
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        }.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase);

        object? shell = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return found;
            shell = Activator.CreateInstance(shellType);
            if (shell == null) return found;

            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var root in roots)
            {
                foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", opts))
                {
                    try
                    {
                        dynamic shortcut = ((dynamic)shell).CreateShortcut(lnk);
                        string? target = shortcut.TargetPath as string;
                        if (!string.IsNullOrWhiteSpace(target) &&
                            Path.IsPathFullyQualified(target) &&
                            Path.GetFullPath(target).StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            found.Add(lnk);
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }
        finally
        {
            if (shell != null && Marshal.IsComObject(shell))
                try { Marshal.FinalReleaseComObject(shell); } catch { }
        }
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    static List<string> FindScheduledTasksPointingToDir(string dirPrefix)
    {
        var found = new List<string>();
        object? scheduler = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null) return found;
            scheduler = Activator.CreateInstance(type);
            if (scheduler == null) return found;
            dynamic svc = scheduler;
            svc.Connect();
            var rootFolder = svc.GetFolder("\\");
            EnumTasksRecursive(rootFolder, dirPrefix, found, 0);
        }
        catch { }
        finally
        {
            if (scheduler != null && Marshal.IsComObject(scheduler))
                try { Marshal.FinalReleaseComObject(scheduler); } catch { }
        }
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    static void EnumTasksRecursive(dynamic folder, string dirPrefix, List<string> found, int depth)
    {
        if (depth > 4) return;
        try
        {
            string folderPath = folder.Path as string ?? "\\";
            if (folderPath.StartsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase)) return;

            foreach (dynamic task in folder.GetTasks(1))
            {
                try
                {
                    string taskPath = task.Path as string ?? "";
                    if (taskPath.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
                    dynamic def = task.Definition;
                    foreach (dynamic action in def.Actions)
                    {
                        try
                        {
                            string? exec = action.Path as string;
                            if (string.IsNullOrWhiteSpace(exec)) continue;
                            string expanded = Environment.ExpandEnvironmentVariables(exec.Trim().Trim('"'));
                            if (Path.IsPathFullyQualified(expanded) &&
                                Path.GetFullPath(expanded).StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase))
                            {
                                found.Add(taskPath);
                                break;
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }

            foreach (dynamic sub in folder.GetFolders(0))
                EnumTasksRecursive(sub, dirPrefix, found, depth + 1);
        }
        catch { }
    }
}

public sealed class ForcedUninstallRegistryTarget
{
    public string Hive { get; set; } = "";
    public string Path { get; set; } = "";
    public string? ValueName { get; set; }
}

public sealed class ForcedUninstallCommand
{
    public string AppName { get; set; } = "";
    public string? InstallDir { get; set; }
    public bool DeleteInstallDir { get; set; }
    public string? UninstallHive { get; set; }
    public string? UninstallPath { get; set; }
    public List<int> ProcessIds { get; set; } = new();
    public List<string> ServiceNames { get; set; } = new();
    public List<string> ShortcutPaths { get; set; } = new();
    public List<StartupRemoveCommand> StartupEntries { get; set; } = new();
    public List<string> TaskPaths { get; set; } = new();
    public List<string> LeftoverDirs { get; set; } = new();
    public List<ForcedUninstallRegistryTarget> LeftoverRegistry { get; set; } = new();
}

public sealed class ForcedUninstallResult
{
    public int RemovedItems { get; set; }
    public int ScheduledForReboot { get; set; }
    public bool RebootRequired { get; set; }
    public List<string> Errors { get; set; } = new();
}
