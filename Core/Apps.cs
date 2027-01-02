// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace Merno.Core;

public class AppItem
{
    public string name { get; set; } = "";
    public string? category { get; set; }
    public string? winget { get; set; }
    public string? url { get; set; }
    public string? desc { get; set; }
    public string? author { get; set; }
    /// <summary>Начало DisplayName в списке установленных программ Windows.</summary>
    public string? match { get; set; }
    public string? detectVersion { get; set; }
    /// <summary>"runtime" — вкладка «Компоненты»; пусто — «Программы».</summary>
    public string? tab { get; set; }
    /// <summary>Входит в «Установить всё нужное».</summary>
    public bool rec { get; set; }
    /// <summary>Источник winget: по умолчанию winget, для приложений Microsoft Store — msstore.</summary>
    public string? source { get; set; }
    /// <summary>Для результатов поиска: версия из winget.</summary>
    public string? version { get; set; }
    /// <summary>Проверено Merno — помечается звёздочкой в поиске.</summary>
    public bool trusted { get; set; }
    /// <summary>Показывать только с такой видеокартой: nvidia, amd, intel, igpu. Несколько — через «|».</summary>
    public string? forGpu { get; set; }
    /// <summary>Показывать только с таким процессором: amd, intel.</summary>
    public string? forCpu { get; set; }
    /// <summary>Минимум оперативной памяти, ГБ. 0 — без ограничения.</summary>
    public int minRam { get; set; }
    /// <summary>Скрывать на ноутбуках.</summary>
    public bool desktopOnly { get; set; }
    /// <summary>Инструмент для проверки или разгона, а не обязательная программа: показывается отдельно.</summary>
    public bool tuning { get; set; }
    /// <summary>Только для одной версии Windows: "10" или "11". Пусто — для обеих.</summary>
    public string? forOs { get; set; }
    /// <summary>Особый способ установки вместо winget. "spotify" — установщик LoaderSpot.</summary>
    public string? loader { get; set; }
}

/// <summary>Каталог полезных программ и установка через winget.</summary>
public static class Apps
{
    // winget — App Execution Alias; из повышенного процесса может не находиться по PATH.
    public static string? Exe => _exe ??= ResolveWinget();
    private static string? _exe;
    /// <summary>Пересчитать путь к winget (после того как Merno поставил его сам).</summary>
    public static void ResetWinget()
    {
        _exe = null;
        WingetSetup.ResetCache();
    }

    internal static readonly TimeSpan AppxCacheTtl = TimeSpan.FromSeconds(60);
    private static readonly object AppxCacheLock = new();
    private static HashSet<string>? _cachedUserAppx;
    private static long _cachedUserAppxTick;

    /// <summary>Сбрасывает кэш списка Appx-пакетов текущего пользователя (после установки или удаления).</summary>
    public static void InvalidateAppxCache()
    {
        lock (AppxCacheLock)
        {
            _cachedUserAppx = null;
            _cachedUserAppxTick = 0;
        }
        Merno.Core.Uninstall.NotifyMutated();
    }

    internal static HashSet<string> GetUserAppxPackages(
        bool force,
        out bool appxOk,
        Func<(int Code, string Output)>? queryAppx = null,
        Func<long>? nowMs = null)
    {
        nowMs ??= static () => Environment.TickCount64;
        if (!force)
        {
            lock (AppxCacheLock)
            {
                long elapsed = nowMs() - _cachedUserAppxTick;
                if (_cachedUserAppx != null && elapsed >= 0 && elapsed < (long)AppxCacheTtl.TotalMilliseconds)
                {
                    appxOk = true;
                    return _cachedUserAppx;
                }
            }
        }

        queryAppx ??= static () => Sh.PS("try { Get-AppxPackage -ErrorAction Stop | ForEach-Object { $_.Name }; 'MERNO_APPX_OK' } catch { 'MERNO_APPX_FAIL' }", 120_000);
        var (code, o) = queryAppx();
        var names = AppxNames(code, o, out appxOk);
        lock (AppxCacheLock)
        {
            if (appxOk)
            {
                _cachedUserAppx = names;
                _cachedUserAppxTick = nowMs();
            }
            else if (force)
            {
                _cachedUserAppx = null;
                _cachedUserAppxTick = 0;
            }
        }
        return names;
    }

    /// <summary>Версия пакета «Установщик приложений» из имени папки
    /// (Microsoft.DesktopAppInstaller_1.29.380.0_x64__8wekyb3d8bbwe). Сравнивать только как System.Version:
    /// по тексту «1.9» оказывается «новее» «1.29».</summary>
    internal static System.Version PackageVersion(string dir)
    {
        var m = Regex.Match(Path.GetFileName(dir ?? ""), @"DesktopAppInstaller_([\d.]+)_");
        return m.Success && System.Version.TryParse(m.Groups[1].Value, out var v) ? v : new System.Version(0, 0);
    }

    internal static string? ResolveWingetForPrivilege(bool isPrivileged, Func<string?> privilegedResolver, Func<string?> userAliasResolver)
    {
        if (isPrivileged) return privilegedResolver();
        string? alias = userAliasResolver();
        if (!string.IsNullOrEmpty(alias)) return alias;
        return privilegedResolver();
    }

    private static string? ResolveUserWingetAlias()
    {
        try
        {
            string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "winget.exe");
            return File.Exists(alias) ? alias : null;
        }
        catch { return null; }
    }

    private static string? ResolveWinget() =>
        ResolveWingetForPrivilege(Environment.IsPrivilegedProcess, ResolvePrivilegedWinget, ResolveUserWingetAlias);

    private static string? ResolvePrivilegedWinget()
    {
        // Сначала сам пакет «Установщик приложений» в Program Files\WindowsApps — туда пишет только система.
        // Ярлык в профиле (%LOCALAPPDATA%\Microsoft\WindowsApps) может заменить любая программа пользователя,
        // поэтому из повышенного процесса он никогда не используется.
        try
        {
            var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            // Проверяем каждый вариант: повреждённый старший пакет не скрывает рабочий.
            foreach (var file in Directory.GetDirectories(apps, "Microsoft.DesktopAppInstaller_*__8wekyb3d8bbwe")
                .OrderByDescending(PackageVersion).Select(d => Path.Combine(d, "winget.exe")))
                if (ProtectedCode.IsTrustedFile(file, apps)) return file;
        }
        catch (Exception ex) { Log.Skip("Не удалось перечислить папку winget в WindowsApps: " + ex.Message); }
        // Get-AppxPackage не требует перечислять защищённый корень WindowsApps.
        // Ответ команды сам по себе не даёт доверия: проверяем точный файл и ACL всех родителей.
        try
        {
            string scope = Environment.IsPrivilegedProcess ? "-AllUsers " : "";
            var (code, output) = Sh.PS($"Get-AppxPackage {scope}-Name Microsoft.DesktopAppInstaller -ErrorAction Stop | " +
                "Where-Object { $_.PackageFamilyName -eq 'Microsoft.DesktopAppInstaller_8wekyb3d8bbwe' -and -not $_.IsFramework } | " +
                "Sort-Object { [version]$_.Version } -Descending | ForEach-Object { $_.InstallLocation }", 30_000);
            if (code == 0)
            {
                var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
                foreach (var location in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var file = Path.Combine(location, "winget.exe");
                    if (ProtectedCode.IsTrustedFile(file, root)) return file;
                    Log.Skip("Пакет winget не прошёл проверку доверия: " + file);
                }
            }
        }
        catch (Exception ex) { Log.Skip("Не удалось найти пакет winget: " + ex.Message); }
        // Ни обычный файл, ни произвольная reparse point в профиле не доказывают доверие.
        // null — недоступен; Sh не запускает его и не подставляет выдуманный путь.
        return null;
    }

    private static readonly object CatalogCacheLock = new();
    private static AppItem[]? _catalogCache;
    private static HashSet<string>? _trustedIdsCache;

    static AppItem CloneItem(AppItem src) => new()
    {
        name = src.name,
        category = src.category,
        winget = src.winget,
        url = src.url,
        desc = src.desc,
        author = src.author,
        match = src.match,
        detectVersion = src.detectVersion,
        tab = src.tab,
        rec = src.rec,
        source = src.source,
        version = src.version,
        trusted = src.trusted,
        forGpu = src.forGpu,
        forCpu = src.forCpu,
        minRam = src.minRam,
        desktopOnly = src.desktopOnly,
        tuning = src.tuning,
        forOs = src.forOs,
        loader = src.loader
    };

    public static List<AppItem> Load()
    {
        AppItem[]? cached;
        lock (CatalogCacheLock) cached = _catalogCache;
        if (cached == null)
        {
            try
            {
                using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("apps.json");
                if (st == null) return new();
                using var rd = new StreamReader(st);
                var loaded = JsonSerializer.Deserialize<List<AppItem>>(rd.ReadToEnd());
                if (loaded == null) return new();
                cached = loaded.ToArray();
                lock (CatalogCacheLock) _catalogCache ??= cached;
            }
            catch (Exception ex) { Log.Warn("Список программ не загрузился: " + ex.Message); return new(); }
        }
        var copy = new List<AppItem>(cached.Length);
        for (int i = 0; i < cached.Length; i++) copy.Add(CloneItem(cached[i]));
        return copy;
    }

    /// <summary>winget есть и достаточно свежий (старый не понимает команды Merno — для него предлагаем обновить).</summary>
    public static bool WingetAvailable() => WingetSetup.Check() == WingetSetup.State.Ok;

    static bool Has(string? text, string what) => text != null && text.Contains(what, StringComparison.OrdinalIgnoreCase);

    /// <summary>Процессор AMD (Ryzen, Athlon, Threadripper, EPYC).</summary>
    public static bool AmdCpu(SysInfo? s) =>
        Has(s?.Cpu, "AMD") || Has(s?.Cpu, "Ryzen") || Has(s?.Cpu, "Threadripper") || Has(s?.Cpu, "Athlon");

    /// <summary>Какая видеокарта стоит: nvidia, amd, intel, igpu. Пусто — не определить.</summary>
    public static string? GpuKind(SysInfo? s)
    {
        if (s == null) return null;
        if (s.IsNvidia) return "nvidia";
        if (s.IsAmd) return "amd";
        if (Has(s.Gpu, "Arc")) return "intel";
        if (!string.IsNullOrEmpty(s.Gpu) && !s.HasDGpu) return "igpu";
        return null;
    }

    /// <summary>Подходит ли программа этому компьютеру. Неизвестное железо всегда считаем подходящим:
    /// лучше показать лишнее, чем спрятать нужное.</summary>
    public static bool Fits(AppItem a, SysInfo s)
    {
        if (a == null || s == null) return true;
        if (!string.IsNullOrEmpty(a.forCpu))
        {
            bool amd = AmdCpu(s);
            if (a.forCpu.Contains("amd", StringComparison.OrdinalIgnoreCase) && !amd) return false;
            if (a.forCpu.Contains("intel", StringComparison.OrdinalIgnoreCase) && amd) return false;
        }
        if (!string.IsNullOrEmpty(a.forGpu))
        {
            string? kind = GpuKind(s);
            if (kind != null)
            {
                bool ok = a.forGpu.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Any(k => k.Equals(kind, StringComparison.OrdinalIgnoreCase));
                if (!ok) return false;
            }
        }
        if (a.desktopOnly && s.Laptop) return false;
        if (a.minRam > 0 && s.RamGB > 0 && s.RamGB < a.minRam) return false;
        if (!string.IsNullOrEmpty(a.forOs))
        {
            bool win11 = Environment.OSVersion.Version.Build >= 22000;
            bool want11 = a.forOs.Contains("11", StringComparison.Ordinal);
            bool want10 = a.forOs.Contains("10", StringComparison.Ordinal);
            if (want11 && !want10 && !win11) return false;
            if (want10 && !want11 && win11) return false;
        }
        return true;
    }

    /// <summary>Что уже установлено. Смотрим список «Программы и компоненты» в реестре
    /// (winget list обрезает длинные Id и не видит программы, поставленные не через winget).</summary>
    /// <param name="onDisk">ещё искать на дисках и в ярлыках (программа осталась на D: после переустановки Windows и в «Программах» её нет).
    /// После удаления не включать: от программы могла остаться папка.</param>
    public static HashSet<string> Installed(IEnumerable<AppItem> apps, bool onDisk = true, Action? onAppxFailed = null, bool forceAppxRefresh = false)
    {
        var appList = apps as IList<AppItem> ?? apps.ToList();
        var res = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (appList.Count == 0) return res;

        bool needsWin32 = appList.Any(a => a.match?.StartsWith("appx:") != true && a.match?.StartsWith("file:") != true);
        var names = new List<string>();
        var versions = new List<(string Name, string? Version)>();
        if (needsWin32)
        {
            foreach (var hive in new[] { Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryHive.CurrentUser })
            foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
            {
                try
                {
                    using var root = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view);
                    using var un = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                    if (un == null) continue;
                    foreach (var sub in un.GetSubKeyNames())
                    {
                        try { using var k = un.OpenSubKey(sub); if (k?.GetValue("DisplayName") is string dn && dn.Length > 0) {
                            dn = dn.Replace("®", "").Replace("™", ""); names.Add(dn);
                            versions.Add((dn, k.GetValue("DisplayVersion") as string));
                        } }
                        catch { }
                    }
                }
                catch { }
            }
        }
        // приложения Магазина не видны в реестре — проверяем через Get-AppxPackage (с кэшем на 60 с)
        HashSet<string>? appx = null;
        if (appList.Any(a => a.match?.StartsWith("appx:") == true))
        {
            appx = GetUserAppxPackages(forceAppxRefresh, out bool appxOk);
            if (!appxOk)
            {
                Log.Warn("Не удалось получить список приложений Windows");
                onAppxFailed?.Invoke();
            }
        }
        foreach (var a in appList)
            if (a.match?.StartsWith("appx:") == true)
            { if (a.match[5..].Split('|').Any(n => appx?.Contains(n) == true)) res.Add(a.name); }
            else if (a.match?.StartsWith("file:") == true)   // компонент без записи в «Программах» — проверяем по файлу
            {
                // только системные переменные: %SystemRoot% из HKCU\Environment может подменить пользователь
                try { if (File.Exists(SystemVariables.Expand(a.match[5..]))) res.Add(a.name); }
                catch (IOException) { Log.Warn($"{a.name}: неизвестная переменная в пути проверки"); }
            }
            else if (string.IsNullOrEmpty(a.detectVersion) ? NameMatches(names, a.match) :
                versions.Any(v => NameMatches(new[] { v.Name }, a.match) && VersionMatches(v.Version, a.detectVersion)))
                res.Add(a.name);
        if (needsWin32)
        {
            ExtraDetect(appList, names, res);
            if (onDisk) DiskDetect(appList, res);
        }
        return res;
    }

    /// <summary>Строже, чем NameMatches: папка или ярлык называется ровно как программа или «программа …»
    /// (иначе папка «GitHub Desktop» засчиталась бы как Git).</summary>
    internal static bool DiskNameMatches(IEnumerable<string>? names, string? match)
    {
        if (names == null || string.IsNullOrEmpty(match)) return false;
        return match.Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Any(m => names.Any(n => n != null &&
                (string.Equals(n, m, StringComparison.OrdinalIgnoreCase) ||
                 n.StartsWith(m + " ", StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>Запасная проверка для программ без записи в «Программах»: ярлыки в «Пуске» и на рабочем столе,
    /// папки в корне локальных дисков, в Program Files и в Games. Папка засчитывается, только если в ней есть .exe.</summary>
    private static void DiskDetect(IEnumerable<AppItem> apps, HashSet<string> res)
    {
        try
        {
            var left = apps.Where(a => !res.Contains(a.name) && string.IsNullOrEmpty(a.detectVersion) && !string.IsNullOrEmpty(a.match)
                                       && !a.match.StartsWith("appx:") && !a.match.StartsWith("file:")).ToList();
            if (left.Count == 0) return;
            var found = new List<string>();   // названия ярлыков и папок
            foreach (var f in new[] { Environment.SpecialFolder.CommonStartMenu, Environment.SpecialFolder.StartMenu,
                                      Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.DesktopDirectory })
            {
                try
                {
                    var d = Environment.GetFolderPath(f);
                    if (Directory.Exists(d))
                        found.AddRange(Directory.EnumerateFiles(d, "*.lnk", SearchOption.AllDirectories)
                            .Where(ShortcutTargetExists)
                            .Select(f => Path.GetFileNameWithoutExtension(f) ?? ""));
                }
                catch { }
            }
            var roots = new List<string>();
            foreach (var drv in DriveInfo.GetDrives())
            {
                try
                {
                    if (drv.DriveType != DriveType.Fixed || !drv.IsReady) continue;
                    roots.Add(drv.RootDirectory.FullName);
                    foreach (var sub in new[] { "Program Files", "Program Files (x86)", "Games", "Игры" })
                        roots.Add(Path.Combine(drv.RootDirectory.FullName, sub));
                }
                catch { }
            }
            foreach (var r in roots)
            {
                try
                {
                    if (!Directory.Exists(r)) continue;
                    foreach (var dir in Directory.EnumerateDirectories(r))
                    {
                        string n = Path.GetFileName(dir);
                        if (!left.Any(a => DiskNameMatches(new[] { n }, a.match))) continue;   // .exe ищем только у подходящих папок
                        if (HasApplicationExecutable(dir)) found.Add(n);
                    }
                }
                catch { }
            }
            foreach (var a in left)
                if (DiskNameMatches(found, a.match)) res.Add(a.name);
        }
        catch (Exception ex) { Log.Skip("Поиск программ на дисках: " + ex.Message); }
    }

    /// <summary>Ярлык считается признаком установленной программы, только если его цель ещё существует:
    /// после удаления в «Пуске» и на рабочем столе часто остаются битые ярлыки.</summary>
    internal static bool ShortcutTargetExists(string lnkPath)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return false;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(lnkPath);
            string target = (link.TargetPath as string) ?? "";
            return target.Length > 0 && File.Exists(target);
        }
        catch { return false; }
    }

    /// <summary>В папке есть исполняемый файл самой программы, а не только оставшийся unins000/uninstall.</summary>
    internal static bool HasApplicationExecutable(string dir)
    {
        try
        {
            foreach (var exe in Directory.EnumerateFiles(dir, "*.exe"))
                if (!Merno.Core.Uninstall.LooksLikeUninstaller(Path.GetFileNameWithoutExtension(exe))) return true;
        }
        catch { }
        return false;
    }

    /// <summary>Совпадает ли запись «Программ и компонентов» с match из каталога.
    /// match может содержать несколько вариантов через «|». Короткий кусок (до 12 символов) считается только
    /// началом названия — иначе «PhysX» находился бы в любом упоминании; длинный может стоять в любом месте.</summary>
    internal static bool NameMatches(IEnumerable<string>? names, string? match)
    {
        if (names == null || string.IsNullOrEmpty(match)) return false;
        return match.Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Any(m => names.Any(n => n != null &&
                (n.Equals(m, StringComparison.OrdinalIgnoreCase) || n.StartsWith(m + " ", StringComparison.OrdinalIgnoreCase) ||
                 n.StartsWith(m + "-", StringComparison.OrdinalIgnoreCase) || (m.Length > 12 && n.Contains(m, StringComparison.OrdinalIgnoreCase)))));
    }
    internal static bool VersionMatches(string? actual, string? expected) =>
        Version.TryParse(actual, out var a) && Version.TryParse(expected, out var e) &&
        a.Major == e.Major && a.Minor == e.Minor && a.Build == e.Build &&
        (e.Revision < 0 || a.Revision == e.Revision);

    /// <summary>Дополнительная проверка Java и PhysX: по названию в «Программах» их находят не всегда.
    /// PhysX на русской Windows называется «NVIDIA Системное программное обеспечение PhysX»; Java бывает
    /// не только Temurin, но и Oracle, Microsoft, Zulu, Corretto, Liberica — и просто распакованной папкой.</summary>
    private static void ExtraDetect(IEnumerable<AppItem> apps, List<string> names, HashSet<string> res)
    {
        try
        {
            var physx = apps.FirstOrDefault(a => string.Equals(a.winget, "Nvidia.PhysX", StringComparison.OrdinalIgnoreCase));
            if (physx != null && !res.Contains(physx.name))
            {
                var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "NVIDIA Corporation", "PhysX", "Common");
                bool loader64 = File.Exists(Path.Combine(common, "PhysXLoader64.dll"));
                bool loader32 = File.Exists(Path.Combine(common, "PhysXLoader.dll"));
                if (PhysXDetected(names, loader64, loader32)) res.Add(physx.name);
            }

            var javas = apps.Where(a => a.winget != null && JavaPick.IsMatch(a.winget) && !res.Contains(a.name)).ToList();
            if (javas.Count == 0) return;
            var have = JavaMajors(names);
            foreach (var a in javas)
            {
                int major = JavaMajorFromWinget(a.winget);
                if (major > 0 && have.Contains(major)) res.Add(a.name);
            }
        }
        catch (Exception ex) { Log.Skip("Проверка Java/PhysX: " + ex.Message); }
    }

    private static readonly System.Text.RegularExpressions.Regex JavaPick = new(@"^EclipseAdoptium\.Temurin\.(\d+)\.", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Номер версии Java из Id пакета Temurin: EclipseAdoptium.Temurin.17.JRE → 17; 0 — не Temurin.</summary>
    internal static int JavaMajorFromWinget(string? winget)
    {
        var m = JavaPick.Match(winget ?? "");
        return m.Success && int.TryParse(m.Groups[1].Value, out var major) && major >= 5 && major <= 40 ? major : 0;
    }

    /// <summary>Установлен ли PhysX. На русской Windows он называется «NVIDIA Системное программное обеспечение PhysX»,
    /// поэтому ищем оба слова в любом порядке, а не начало «NVIDIA PhysX». Запасной признак — файлы PhysXLoader.</summary>
    internal static bool PhysXDetected(IEnumerable<string> names, bool loader64, bool loader32)
    {
        if (loader64 || loader32) return true;
        if (names == null) return false;
        return names.Any(n => n != null &&
            n.Contains("PhysX", StringComparison.OrdinalIgnoreCase) &&
            n.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Номер версии Java из строки: «1.8.0_402» → 8, «21.0.2» → 21, «17» → 17.
    /// 0 — не версия Java (например, «JavaScript»).</summary>
    internal static int JavaMajorOf(string v)
    {
        var m = System.Text.RegularExpressions.Regex.Match(v ?? "", @"^\s*(?:1\.)?(\d{1,2})(?!\d)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) && n >= 5 && n <= 40 ? n : 0;
    }

    /// <summary>Версии Java только по названиям в «Программах» (без реестра и файлов) — чистая часть для тестов.
    /// «Java 8 Update 401», «Java(TM) SE Development Kit 21.0.2», «Microsoft Build of OpenJDK with Hotspot 21.0.5»,
    /// «Zulu JDK 17», «Amazon Corretto 21», «Liberica JDK 21», «Eclipse Temurin JRE with Hotspot 17.0.12».</summary>
    internal static HashSet<int> JavaMajorsFromNames(IEnumerable<string> names)
    {
        var res = new HashSet<int>();
        if (names == null) return res;
        var rx = new System.Text.RegularExpressions.Regex(
            @"(?:\bJava(?:\s*\(TM\))?(?:\s+SE)?(?:\s+(?:Development Kit|Runtime Environment))?|OpenJDK|Hotspot|Zulu(?:\s+(?:JDK|JRE))?|Corretto|Liberica(?:\s+(?:JDK|JRE))?|Semeru[^\d]*|Temurin[^\d]*)\s+(?:1\.)?(\d{1,2})(?!\d)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        foreach (var n in names)
        {
            if (n == null) continue;
            if (n.Contains("JavaScript", StringComparison.OrdinalIgnoreCase) || n.Contains("Java Auto Updater", StringComparison.OrdinalIgnoreCase)) continue;
            var m = rx.Match(n);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var v) && v >= 5 && v <= 40) res.Add(v);
        }
        return res;
    }

    /// <summary>Какие версии Java есть на компьютере (8, 17, 21…): записи в «Программах», ключи реестра производителей и файлы release в папках Java.</summary>
    internal static HashSet<int> JavaMajors(IEnumerable<string> names)
    {
        var res = JavaMajorsFromNames(names);
        void Add(int n) { if (n > 0) res.Add(n); }

        // 2) ключи реестра, которые ставят установщики Java (имена подключей — версии)
        string[] keys =
        {
            @"SOFTWARE\JavaSoft\JDK", @"SOFTWARE\JavaSoft\JRE", @"SOFTWARE\JavaSoft\Java Runtime Environment", @"SOFTWARE\JavaSoft\Java Development Kit",
            @"SOFTWARE\Eclipse Adoptium\JRE", @"SOFTWARE\Eclipse Adoptium\JDK", @"SOFTWARE\Eclipse Foundation\JDK", @"SOFTWARE\AdoptOpenJDK\JRE", @"SOFTWARE\AdoptOpenJDK\JDK",
            @"SOFTWARE\Microsoft\JDK", @"SOFTWARE\Azul Systems\Zulu", @"SOFTWARE\BellSoft\Liberica", @"SOFTWARE\Amazon Corretto"
        };
        foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
        {
            try
            {
                using var root = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, view);
                foreach (var path in keys)
                {
                    try
                    {
                        using var k = root.OpenSubKey(path);
                        if (k == null) continue;
                        foreach (var sub in k.GetSubKeyNames()) Add(JavaMajorOf(System.Text.RegularExpressions.Regex.Replace(sub, @"^(?:zulu|liberica|jdk|jre)[-\s]*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase)));
                    }
                    catch { }
                }
            }
            catch { }
        }

        // 3) распакованная Java: файл release с JAVA_VERSION="21.0.2" в папках производителей и в JAVA_HOME
        var dirs = new List<string>();
        foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            foreach (var vendor in new[] { "Java", "Eclipse Adoptium", "Eclipse Foundation", "AdoptOpenJDK", "Zulu", "Microsoft", "Amazon Corretto", "BellSoft", "Semeru" })
            {
                try
                {
                    var d = Path.Combine(pf, vendor);
                    if (Directory.Exists(d)) dirs.AddRange(Directory.GetDirectories(d));
                }
                catch { }
            }
        try { var jh = Environment.GetEnvironmentVariable("JAVA_HOME", EnvironmentVariableTarget.Machine); if (!string.IsNullOrWhiteSpace(jh)) dirs.Add(jh); } catch { }
        foreach (var d in dirs)
        {
            try
            {
                var rel = Path.Combine(d, "release");
                if (!File.Exists(rel) || new FileInfo(rel).Length > 64 * 1024) continue;
                var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(rel), @"JAVA_VERSION=""([^""]+)""");
                if (m.Success) Add(JavaMajorOf(m.Groups[1].Value));
            }
            catch { }
        }
        return res;
    }

    /// <summary>0x8A150011 — хеш установщика не совпал с каталогом winget.</summary>
    const int HashMismatch = -1978335215;

    /// <summary>ID пакета winget: буквы, цифры, точка, дефис, подчёркивание, плюс. Всё остальное в командную строку не попадает.</summary>
    internal static bool IsWingetId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= 200 && Regex.IsMatch(id, @"^[\w.\-+]+$");

    public static (bool Ok, string? Message) Install(AppItem? a) => Install(a, CancellationToken.None);

    internal static (bool Ok, string? Message) Install(AppItem? a, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        using var operation = SystemOperation.Enter();
        if (operation == null) return (false, SystemOperation.BusyMessage);
        if (a == null) return (false, "Программа не найдена.");
        // Spotify из России через winget не ставится — берём установщик LoaderSpot
        if (a.loader == "spotify")
        {
            var sp = InstallSpotify(a, stop);
            if (sp.Ok) { InvalidateAppxCache(); return sp; }
            Log.Warn("Spotify через LoaderSpot: " + sp.Message + ". Пробую winget.");
        }
        stop.ThrowIfCancellationRequested();
        string? winget = a.winget;
        if (string.IsNullOrEmpty(winget)) return (false, "Эту программу нужно скачать вручную, нажми «Сайт».");
        Log.Write($"Устанавливаю {a.name}…");
        // WebView2 «уже установлен», а файлов нет: в реестре осталась старая запись. Убираем её (с копией), иначе установщик ничего не поставит.
        if (winget.Contains("Microsoft.EdgeWebView2Runtime", StringComparison.OrdinalIgnoreCase)) WebView2.RepairStaleRegistration();
        // в одной строке может быть несколько пакетов через «;» (например, x64 и x86)
        foreach (var id in winget.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            stop.ThrowIfCancellationRequested();
            if (!IsWingetId(id)) { Log.Warn($"{a.name}: некорректный ID пакета winget"); return (false, $"Не удалось установить {a.name}: в каталоге неверный ID пакета."); }
            string source = string.Equals(a.source, "msstore", StringComparison.OrdinalIgnoreCase) ? "msstore" : "winget";
            string args = $"install --id {id} --exact --source {source} --silent --accept-source-agreements --accept-package-agreements --disable-interactivity";
            var (code, outp, cancelled, installStarted) = WingetLive(a.name, args, 7_200_000, stop);
            if (cancelled)
            {
                Log.Skip(installStarted
                    ? $"{a.name}: ожидание установщика отменено пользователем."
                    : $"{a.name}: скачивание отменено пользователем.");
                stop.ThrowIfCancellationRequested();
                return (false, Sh.Cancelled);
            }
            if (code == HashMismatch)
            {
                // 0x8A150011: производитель уже выложил новый установщик, а каталог winget помнит старый хеш (так бывает у Chrome).
                // Проверку не обходим — она защищает от подменённого файла. Обновляем каталог и пробуем ещё раз.
                Log.Write($"{a.name}: каталог winget отстал от сайта, обновляю каталог и пробую ещё раз…");
                stop.ThrowIfCancellationRequested();
                Sh.RunCancellable(Exe, "source update --name winget", 180_000, quiet: true, stop);
                stop.ThrowIfCancellationRequested();
                (code, outp, cancelled, installStarted) = WingetLive(a.name, args, 7_200_000, stop);
                if (cancelled)
                {
                    Log.Skip(installStarted
                        ? $"{a.name}: ожидание установщика отменено пользователем."
                        : $"{a.name}: скачивание отменено пользователем.");
                    stop.ThrowIfCancellationRequested();
                    return (false, Sh.Cancelled);
                }
                if (code == HashMismatch)
                {
                    Log.Warn($"{a.name}: каталог winget ещё не знает новую версию с сайта (код {code})");
                    return (false, $"Новая версия «{a.name}» уже вышла на сайте, а каталог установщика (winget) ещё не обновился. Попробуй через несколько часов или скачай вручную, нажав «Сайт».");
                }
            }
            // 0 — установлено; 0x8A15002B — обновлений нет; 0x8A150061 — уже установлено (Merno не узнал её по названию);
            // 0x8A150109 — установлено, нужна перезагрузка
            if (code == 0 || code == -1978335189 || code == -1978335135) continue;
            if (code == -1978334967) { Log.Ok($"{a.name}: установлено, заработает после перезагрузки"); continue; }
            if (code == -1 && outp == Sh.TimedOut)
                return (false, SystemOperation.InstallerFinishing ? Sh.InstallerStillRunning : "Время ожидания истекло. Проверь результат перед повтором.");
            string? reason = DescribeWingetError(code);
            Log.Warn(reason != null ? $"{a.name}: {reason} (код {code})" : $"{a.name}: установить не получилось (код {code})");
            return (false, reason != null
                ? $"Не удалось установить «{a.name}»: {reason}"
                : $"Не удалось установить «{a.name}». Попробуй скачать вручную, нажав «Сайт».");
        }
        InvalidateAppxCache();
        Log.Ok($"Установлено: {a.name}.");
        return (true, $"{a.name}: установка завершена.");
    }

    // ---------- Spotify через LoaderSpot ----------
    private const string LoaderSpotVersions = "https://loadspot.vercel.app/versions.json";

    /// <summary>Организации, которыми Spotify подписывает свои программы. Сравниваем поле O= целиком:
    /// при поиске «O=Spotify» в тексте подошло бы и «O=Spotify Tools LLC».</summary>
    private static readonly string[] SpotifyOrgs = { "Spotify AB", "Spotify Technology S.A.", "Spotify USA Inc." };

    private static bool IsSpotifySigner(string subject)
    {
        try
        {
            var dn = new System.Security.Cryptography.X509Certificates.X500DistinguishedName(subject);
            foreach (var rdn in dn.EnumerateRelativeDistinguishedNames())
            {
                if (rdn.HasMultipleElements || rdn.GetSingleElementType().Value != "2.5.4.10") continue;   // 2.5.4.10 — O (организация)
                var org = rdn.GetSingleElementValue();
                if (SpotifyOrgs.Any(o => string.Equals(o, org, StringComparison.Ordinal))) return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Ставит Spotify установщиком LoaderSpot: берём самый свежий x64-выпуск из versions.json,
    /// качаем во временную папку и запускаем без окон.
    /// </summary>
    private static (bool Ok, string? Message) InstallSpotify(AppItem a, CancellationToken stop)
    {
        string? file = null;
        try
        {
            Log.Write("Ищу свежий Spotify в LoaderSpot…");
            var json = SpotHttp.GetStringAsync(LoaderSpotVersions, stop).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(json);
            string arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture ==
                          System.Runtime.InteropServices.Architecture.Arm64 ? "arm64"
                        : Environment.Is64BitOperatingSystem ? "x64" : "x86";
            string? bestUrl = null, bestVer = null, bestDate = null;
            DateTime bestWhen = DateTime.MinValue;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!prop.Value.TryGetProperty("win", out var win) || win.ValueKind != JsonValueKind.Object) continue;
                JsonElement? pick = null;
                if (win.TryGetProperty(arch, out var exact)) pick = exact;
                else foreach (var alt in new[] { "x64", "x86", "arm64" })
                    if (win.TryGetProperty(alt, out var any)) { pick = any; break; }
                if (pick is not JsonElement e || !e.TryGetProperty("url", out var u)) continue;
                string? url = u.GetString();
                if (string.IsNullOrWhiteSpace(url)) continue;
                string? date = e.TryGetProperty("date", out var d) ? d.GetString() : null;
                DateTime when = DateTime.MinValue;
                if (DateTime.TryParseExact(date, "dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var parsed)) when = parsed;
                else if (DateTime.TryParse(date, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var loose)) when = loose;
                if (bestUrl != null && when <= bestWhen) continue;   // при равных датах доверяем порядку в versions.json
                bestWhen = when; bestUrl = url; bestDate = date;
                bestVer = prop.Value.TryGetProperty("fullversion", out var fv) ? fv.GetString() : prop.Name;
            }
            if (bestUrl == null) return (false, "в списке LoaderSpot нет установщика для Windows");
            // список чужой — берём только https (по http файл подменили бы по дороге ещё до проверки подписи)
            if (!Uri.TryCreate(bestUrl, UriKind.Absolute, out var bestUri) || bestUri.Scheme != Uri.UriSchemeHttps)
                return (false, "в списке LoaderSpot небезопасная ссылка на установщик");
            Log.Write($"Скачиваю Spotify {bestVer} ({bestDate})…");
            // не %TEMP%: оттуда любая программа пользователя могла бы подменить файл между проверкой подписи и запуском
            var dir = Log.NewWorkDir("spotify");
            file = Path.Combine(dir, "spotify_installer.exe");
            using var downloadTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            downloadTimeout.CancelAfter(TimeSpan.FromMinutes(30));
            using (var resp = SpotHttp.GetAsync(bestUri, HttpCompletionOption.ResponseHeadersRead, downloadTimeout.Token).GetAwaiter().GetResult())
            {
                resp.EnsureSuccessStatusCode();
                using var src = resp.Content.ReadAsStream();
                using var dst = File.Create(file);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                DownloadTransfer.CopyAsync(src, dst, 400L * 1024 * 1024, TimeSpan.FromSeconds(60), downloadTimeout.Token,
                    got => NetLimit.PaceAsync(got, sw)).GetAwaiter().GetResult();
            }
            if (!File.Exists(file) || new FileInfo(file).Length < 1_000_000) return (false, "установщик скачался не полностью");
            // ссылка берётся из чужого списка, а запускаем мы с правами администратора — ставим только файл, подписанный самим Spotify
            // у X509CertificateLoader нет замены для чтения подписи из файла; саму подпись проверяет VerifyTrust ниже
#pragma warning disable SYSLIB0057
            using var rawCertificate = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(file);
            using var certificate = new System.Security.Cryptography.X509Certificates.X509Certificate2(rawCertificate);
#pragma warning restore SYSLIB0057
            if (!BundleGuard.VerifyTrust(file) || !IsSpotifySigner(certificate.Subject))
            {
                Log.Warn("Установщик Spotify не прошёл проверку подписи и удалён");
                try { File.Delete(file); } catch { }
                return (false, "установщик не подписан Spotify");
            }
            Log.Write("Запускаю установщик Spotify…");
            foreach (var args in new[] { "/silent", "/S" })
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    // установщик Spotify от администратора не работает (молча выходит) — запускаем от имени пользователя;
                    // Spotify ставится в профиль, права ему не нужны
                    if (!Unelevated.RunAndWait(file, args, 900_000, out int err))
                    {
                        stop.ThrowIfCancellationRequested();
                        Log.Skip($"Spotify: не получилось запустить установщик без прав администратора (код {err}), запускаю с правами администратора");
                        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, args)
                        { UseShellExecute = true });
                        p?.WaitForExit(900_000);
                    }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
                catch (Exception ex) { Log.Skip("Spotify, запуск установщика: " + ex.GetType().Name); }
                // установщик LoaderSpot иногда выходит раньше, чем заканчивает работу, — даём ему время
                for (int i = 0; i < 30; i++)
                {
                    if (Installed(new[] { a }).Contains(a.name)) break;
                    Thread.Sleep(2000);
                }
                if (Installed(new[] { a }).Contains(a.name))
                {
                    Log.Ok($"Установлено: {a.name} {bestVer}.");
                    return (true, $"{a.name}: установка завершена (через LoaderSpot, подпись Spotify проверена).");
                }
            }
            return (false, "установщик LoaderSpot не установил Spotify");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Log.Warn("Spotify через LoaderSpot: " + ex.GetType().Name);
            return (false, ex.Message);
        }
        finally
        {
            try { if (file != null && File.Exists(file)) File.Delete(file); } catch { }
        }
    }

    // ---------- ход установки ----------
    /// <summary>Что сейчас делает winget: «Discord: скачиваю (23 / 110 МБ, 21%) · 0:41». Приходит из фонового потока.
    /// winget при перенаправленном выводе не печатает проценты — поэтому этап, скачанные мегабайты (из Delivery Optimization или папки WinGet) и время.</summary>
    public static event Action<string>? Progress;

    /// <summary>Точный процент скачивания текущего пакета (0..100), когда Delivery Optimization сообщает размер файла; null — процент неизвестен или скачивание завершено.</summary>
    public static event Action<double?>? ProgressPercent;

    internal readonly record struct DoFileEntry(long DownloadedBytes, long TotalBytes, int Status, string SourceUrl, bool IsBackground);
    internal readonly record struct DownloadProgressInfo(long DownloadedBytes, long TotalBytes, double? Percent);

    /// <summary>Понятное описание частых кодов ошибок winget (0x8A15xxxx).</summary>
    internal static string? DescribeWingetError(int code) => code switch
    {
        -1978334959 or -1978334975 => "программа или её файлы сейчас используются другим приложением (закрой программу или использующие её приложения и попробуй снова)",
        -1978334972 => "файлы программы заняты другим процессом (закрой программу и попробуй снова)",
        -1978334974 => "сейчас уже идёт другая установка Windows, дождись её окончания",
        -1978334968 => "недостаточно свободного места на диске",
        -1978334970 => "установка отменена",
        HashMismatch => "хеш установщика не совпал с каталогом winget (попробуй позже)",
        _ => null
    };

    /// <summary>Вытаскивает URL из строки вывода winget вроде «Downloading https://...».</summary>
    internal static string? ExtractUrlFromLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        int idx = line.IndexOf("https://", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) idx = line.IndexOf("http://", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        string rest = line[idx..].Trim();
        int space = rest.IndexOfAny(new[] { ' ', '\t', '"', '\'' });
        string url = space > 0 ? rest[..space] : rest;
        return url.Length > 10 ? url : null;
    }

    private static string? UrlFileName(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        string name = Path.GetFileName(uri.AbsolutePath);
        return !string.IsNullOrWhiteSpace(name) && name.Length >= 4 ? name : null;
    }

    /// <summary>Выбирает подходящую запись Delivery Optimization для текущей загрузки winget.</summary>
    internal static DownloadProgressInfo? SelectDeliveryOptimizationProgress(IEnumerable<DoFileEntry>? entries, string? expectedUrl)
    {
        if (entries == null) return null;
        var list = entries.Where(e => e.DownloadedBytes > 0).ToList();
        if (list.Count == 0) return null;

        DoFileEntry? match = null;
        if (!string.IsNullOrWhiteSpace(expectedUrl))
        {
            string? expectedFile = UrlFileName(expectedUrl);
            var urlMatches = list.Where(e =>
                !string.IsNullOrWhiteSpace(e.SourceUrl) &&
                (e.SourceUrl.Equals(expectedUrl, StringComparison.OrdinalIgnoreCase)
                 || e.SourceUrl.Contains(expectedUrl, StringComparison.OrdinalIgnoreCase)
                 || expectedUrl.Contains(e.SourceUrl, StringComparison.OrdinalIgnoreCase)
                 || (expectedFile != null && e.SourceUrl.Contains(expectedFile, StringComparison.OrdinalIgnoreCase))))
                .ToList();
            if (urlMatches.Count > 0)
            {
                match = urlMatches
                    .OrderBy(e => e.Status == 0 ? 0 : 1)
                    .ThenByDescending(e => e.TotalBytes > 0 ? 1 : 0)
                    .ThenByDescending(e => e.DownloadedBytes)
                    .First();
            }
        }

        // Fallback: активная foreground-загрузка Delivery Optimization (winget использует IsBackground = false).
        match ??= list
            .Where(e => e.Status == 0 && !e.IsBackground)
            .OrderByDescending(e => e.TotalBytes > 0 ? 1 : 0)
            .ThenByDescending(e => e.DownloadedBytes)
            .Cast<DoFileEntry?>()
            .FirstOrDefault();

        if (match is not DoFileEntry chosen) return null;
        double? pct = chosen.TotalBytes > 0
            ? Math.Clamp(chosen.DownloadedBytes * 100.0 / chosen.TotalBytes, 0, 100)
            : null;
        return new DownloadProgressInfo(chosen.DownloadedBytes, chosen.TotalBytes, pct);
    }

    internal static string FormatDownloadProgress(DownloadProgressInfo info)
    {
        if (info.DownloadedBytes <= 0) return "";
        double gotMb = info.DownloadedBytes / 1048576.0;
        if (info.TotalBytes > 0 && info.Percent is double pct)
        {
            double totalMb = info.TotalBytes / 1048576.0;
            return $" ({gotMb:0.#} / {totalMb:0.#} МБ, {(int)Math.Round(pct)}%)";
        }
        return $" ({gotMb:0.#} МБ)";
    }

    private static DownloadProgressInfo? QueryDeliveryOptimizationProgress(string? expectedUrl)
    {
        var entries = new List<DoFileEntry>();
        bool ok = Wmi.TryQuery(
            "SELECT FileSize, TotalBytesDownloaded, Status, SourceURL, IsBackground FROM MSFT_DeliveryOptimizationFile",
            row =>
            {
                long downloaded = (long)Math.Min(long.MaxValue, Wmi.ULong(row, "TotalBytesDownloaded"));
                if (downloaded <= 0) return;
                long total = (long)Math.Min(long.MaxValue, Wmi.ULong(row, "FileSize"));
                int status = Wmi.Int(row, "Status", -1);
                string url = Wmi.Str(row, "SourceURL");
                bool isBg = Wmi.Bool(row, "IsBackground") ?? false;
                entries.Add(new DoFileEntry(downloaded, total, status, url, isBg));
            },
            @"root\Microsoft\Windows\DeliveryOptimization");
        return ok ? SelectDeliveryOptimizationProgress(entries, expectedUrl) : null;
    }

    private const int WingetIdleTimeoutMs = 900_000;

    /// <summary>winget с отчётом о ходе работы (события Progress и ProgressPercent раз в секунду) и поддержкой отмены.</summary>
    static (int Code, string Output, bool Cancelled, bool InstallStarted) WingetLive(string name, string args, int timeoutMs,
        CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var started = DateTime.Now.AddSeconds(-2);
        string stage = "готовлюсь";
        bool downloading = false;
        bool installing = false;
        string? downloadUrl = null;
        int reporting = 0;
        long lastActivityTick = Environment.TickCount64;
        long lastDownloadedBytes = 0;
        string tmp = Path.Combine(ProcessEnvironment.TempDirectory, "WinGet");
        void EmitPercent(double? pct)
        {
            try { ProgressPercent?.Invoke(pct); } catch { }
        }
        void TouchDownloadBytes(long bytes)
        {
            if (bytes <= Volatile.Read(ref lastDownloadedBytes)) return;
            Volatile.Write(ref lastDownloadedBytes, bytes);
            Volatile.Write(ref lastActivityTick, Environment.TickCount64);
        }
        void Report()
        {
            if (Interlocked.CompareExchange(ref reporting, 1, 0) != 0) return;
            try
            {
                if (ct.IsCancellationRequested) return;
                string t = $"{(int)sw.Elapsed.TotalMinutes}:{sw.Elapsed.Seconds:00}";
                string size = "";
                if (Volatile.Read(ref downloading))
                {
                    // 1) winget по умолчанию качает через Delivery Optimization (DO создаёт 0-байтовый DOxxxx.tmp
                    //    и переносит файл в папку WinGet только на 100%). Берём реальный прогресс прямо из DO WMI.
                    var doInfo = QueryDeliveryOptimizationProgress(Volatile.Read(ref downloadUrl));
                    if (doInfo is DownloadProgressInfo info && info.DownloadedBytes > 0)
                    {
                        TouchDownloadBytes(info.DownloadedBytes);
                        size = FormatDownloadProgress(info);
                        EmitPercent(info.Percent);
                    }
                    else
                    {
                        EmitPercent(null);
                        try
                        {
                            // 2) Запасной вариант (WinINet): самый свежий файл в папке загрузок winget.
                            long bytes = new DirectoryInfo(tmp).Exists
                                ? new DirectoryInfo(tmp).EnumerateFiles("*", SearchOption.AllDirectories)
                                    .Where(f => f.LastWriteTime >= started && f.DirectoryName?.Contains(@"\cache", StringComparison.OrdinalIgnoreCase) != true)
                                    .Select(f => f.Length).DefaultIfEmpty(0).Max()
                                : 0;
                            if (bytes > 0)
                            {
                                TouchDownloadBytes(bytes);
                                size = $" ({bytes / 1048576.0:0.#} МБ)";
                            }
                        }
                        catch { }
                    }
                }
                else
                {
                    EmitPercent(null);
                }
                try { Progress?.Invoke($"{name}: {Volatile.Read(ref stage)}{size} · {t}"); } catch { }
            }
            finally
            {
                Volatile.Write(ref reporting, 0);
            }
        }
        using var timer = new System.Threading.Timer(_ => Report(), null, 0, 1000);
        try
        {
            var r = Sh.RunStream(Exe, args, line =>
            {
                Volatile.Write(ref lastActivityTick, Environment.TickCount64);
                var l = line.Trim();
                if (l.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Скачивание", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Загрузка", StringComparison.OrdinalIgnoreCase))
                {
                    string? url = ExtractUrlFromLine(l);
                    if (url != null) Volatile.Write(ref downloadUrl, url);
                    Volatile.Write(ref stage, "скачиваю");
                    Volatile.Write(ref downloading, true);
                }
                else if (l.StartsWith("Starting package install", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Запуск установки", StringComparison.OrdinalIgnoreCase)
                         || l.StartsWith("Starting package uninstall", StringComparison.OrdinalIgnoreCase) || l.Contains("verified installer hash", StringComparison.OrdinalIgnoreCase)
                         || l.Contains("хэш установщика", StringComparison.OrdinalIgnoreCase))
                {
                    Volatile.Write(ref stage, "устанавливаю (может занять пару минут)");
                    Volatile.Write(ref downloading, false);
                    Volatile.Write(ref installing, true);
                    EmitPercent(null);
                }
                else if (l.StartsWith("Found ", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Найдено", StringComparison.OrdinalIgnoreCase))
                    Volatile.Write(ref stage, "нашёл, начинаю");
            }, timeoutMs, ct,
                // Неизвестный этап (например, другой язык winget) считаем установкой.
                installerStarted: () => Volatile.Read(ref installing) || !Volatile.Read(ref downloading),
                idleTimeoutMs: WingetIdleTimeoutMs,
                getLastActivityTick: () => Volatile.Read(ref lastActivityTick));
            bool cancelled = ct.IsCancellationRequested && r.Code == -1 && r.Output is Sh.Cancelled or Sh.InstallerWaitCancelled;
            if (!cancelled && r.Code != 0 && r.Code != -1978335189)
                Log.Skip($"    winget: код {r.Code}");
            return (r.Code, r.Output, cancelled, Volatile.Read(ref installing));
        }
        finally
        {
            timer.Change(Timeout.Infinite, Timeout.Infinite);
            EmitPercent(null);
        }
    }

    // ---------- обновления установленных программ (winget upgrade) ----------
    public sealed record WingetUpdate(string Name, string Id, string From, string To)
    {
        public string? Source { get; init; }
    }

    internal sealed record UpdateScan(List<WingetUpdate>? Updates, bool IsPartial = false)
    {
        // Отсутствие пакета в частичном списке не подтверждает, что версия изменилась.
        internal List<WingetUpdate>? ForVerification => IsPartial ? null : Updates;
    }

    public static List<WingetUpdate>? Updates() => ScanUpdates().ForVerification;

    internal static UpdateScan ScanUpdates()
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0) { Thread.Sleep(3000); ResetWinget(); }   // после обновления самого winget путь и пакет меняются
            if (!WingetAvailable()) continue;
            bool timedOut = false;
            var scan = ReadUpdateScan(source =>
            {
                const string args = WingetRequests.UpgradeListArguments;
                var result = source == null
                    ? Sh.RunStream(Exe, args, null, 180_000)
                    : Sh.RunStream(Exe, args + " --source " + source, null, 45_000);
                timedOut |= result.Output == Sh.TimedOut;
                if (result.Code != 0)
                    Log.Skip($"Обновления программ ({source ?? "все источники"}): winget не ответил (код {result.Code})");
                return result;
            });
            if (scan.Updates != null || timedOut) return scan;
        }
        return new UpdateScan(null);
    }

    internal static UpdateScan ReadUpdateScan(Func<string?, (int Code, string Output)> read)
    {
        var (code, output) = read(null);
        var combined = ParseUpgrades(output, out _);
        if (code == 0 && !string.IsNullOrWhiteSpace(output) && !HasUpdateSourceError(output))
            return new UpdateScan(combined);

        List<WingetUpdate>? updates = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string source in new[] { "winget", "msstore" })
        {
            (code, output) = read(source);
            if (code != 0 || string.IsNullOrWhiteSpace(output) || HasUpdateSourceError(output)) continue;
            updates ??= new List<WingetUpdate>();
            foreach (var update in ParseUpgrades(output, out _))
                if (seen.Add(update.Id)) updates.Add(update with { Source = source });
        }
        foreach (var update in combined)
            if (seen.Add(update.Id)) (updates ??= new List<WingetUpdate>()).Add(update);
        // Даже оба штатных источника не представляют настроенные пользователем каталоги.
        return new UpdateScan(updates, IsPartial: updates != null);
    }

    private static bool HasUpdateSourceError(string output) =>
        output.Contains("0x8a15003b", StringComparison.OrdinalIgnoreCase) ||
        output.Split('\r', '\n').Any(line =>
            line.TrimStart().StartsWith("Failed when searching source", StringComparison.OrdinalIgnoreCase) ||
            line.TrimStart().StartsWith("Не удалось выполнить поиск источника", StringComparison.OrdinalIgnoreCase));

    /// <summary>Разбор таблицы «winget upgrade». Колонки ищем по строке из «-----» и словам заголовка над ней —
    /// так не важен язык winget (Name/Имя, Id/ИД…). «Крутилки» перед таблицей уже отрезаны (RunStream делит по \r).</summary>
    public static List<WingetUpdate> ParseUpgrades(string o, out bool table)
    {
        var res = new List<WingetUpdate>();
        table = false;
        var lines = (o ?? "").Replace("\r\n", "\n").Split('\n', '\r');
        int d = Array.FindIndex(lines, l => l.Trim().Length > 20 && l.Trim().All(c => c == '-'));
        if (d < 1) return res;
        string head = lines[d - 1];
        // начала колонок — начала слов заголовка (слова разделены пробелами)
        var cols = new List<int>();
        for (int i = 0; i < head.Length; i++)
            if (!char.IsWhiteSpace(head[i]) && (i == 0 || char.IsWhiteSpace(head[i - 1]))) cols.Add(i);
        if (cols.Count < 4) return res;
        table = true;
        int cId = cols[1], cVer = cols[2], cAv = cols[3], cSrc = cols.Count > 4 ? cols[4] : -1;
        string Col(string l, int from, int to) => l.Length <= from ? "" : l.Substring(from, Math.Min(l.Length, to < 0 ? l.Length : to) - from).Trim();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = d + 1; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Trim().Length == 0) break;   // конец таблицы; дальше — «требуют явного указания» и т. п.
            if (l.Length < cAv || !char.IsWhiteSpace(l[cId - 1])) continue;   // строка-итог («6 upgrades available.»)
            string id = Col(l, cId, cVer);
            if (!Regex.IsMatch(id, @"^[\w.\-+]+$")) continue;
            if (!seenIds.Add(id)) continue;   // одна и та же программа может встретиться дважды в таблице winget
            string source = cSrc < 0 ? "" : Col(l, cSrc, -1);
            res.Add(new WingetUpdate(Col(l, 0, cId), id, Col(l, cVer, cAv), Col(l, cAv, cSrc))
            {
                Source = source.Length == 0 ? null : source
            });
        }
        return res;
    }

    /// <summary>Обновляет сам winget (App Installer) — его ставим последним: после него winget какое-то время не отвечает.</summary>
    public static bool IsWingetItself(WingetUpdate u) => u.Id.Equals("Microsoft.AppInstaller", StringComparison.OrdinalIgnoreCase);

    public sealed record FilteredUpdates(
        List<WingetUpdate> Available,
        List<WingetUpdate> Stuck,
        List<WingetUpdate> Ignored,
        List<WingetUpdate> Skipped);

    /// <summary>
    /// Splits winget updates into actionable, stuck, ignored apps, and skipped versions.
    /// Skipped versions only suppress the exact skipped target version (To); a newer or changed version reappears.
    /// </summary>
    public static FilteredUpdates FilterUpdates(
        IEnumerable<WingetUpdate>? all,
        IDictionary<string, string>? stuckMap,
        IEnumerable<string>? ignoredIds,
        IDictionary<string, string>? skippedVersions)
    {
        var available = new List<WingetUpdate>();
        var stuck = new List<WingetUpdate>();
        var ignored = new List<WingetUpdate>();
        var skipped = new List<WingetUpdate>();
        if (all == null) return new FilteredUpdates(available, stuck, ignored, skipped);

        var ignoredSet = BuildCaseInsensitiveSet(ignoredIds);
        var skippedLookup = BuildCaseInsensitiveMap(skippedVersions);
        var stuckLookup = BuildCaseInsensitiveMap(stuckMap);

        foreach (var u in all)
        {
            if (u == null || string.IsNullOrWhiteSpace(u.Id)) continue;
            if (ignoredSet.Contains(u.Id))
            {
                ignored.Add(u);
                continue;
            }
            if (skippedLookup.TryGetValue(u.Id, out var skippedVer) &&
                string.Equals((u.To ?? "").Trim(), skippedVer.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                skipped.Add(u);
                continue;
            }
            if (stuckLookup.TryGetValue(u.Id, out var stuckFrom) &&
                string.Equals(stuckFrom, u.From, StringComparison.Ordinal))
            {
                stuck.Add(u);
                continue;
            }
            available.Add(u);
        }

        return new FilteredUpdates(available, stuck, ignored, skipped);
    }

    /// <summary>
    /// Counts actionable updates for the header/badge counter, excluding stuck, ignored, skipped versions, and optional hidden IDs.
    /// </summary>
    public static int CountActionableUpdates(
        IEnumerable<WingetUpdate>? all,
        IDictionary<string, string>? stuckMap,
        IEnumerable<string>? ignoredIds,
        IDictionary<string, string>? skippedVersions,
        IEnumerable<string>? hiddenIds = null)
    {
        var filtered = FilterUpdates(all, stuckMap, ignoredIds, skippedVersions);
        if (hiddenIds == null) return filtered.Available.Count;
        var hiddenSet = BuildCaseInsensitiveSet(hiddenIds);
        if (hiddenSet.Count == 0) return filtered.Available.Count;
        return filtered.Available.Count(u => !hiddenSet.Contains(u.Id));
    }

    public static bool IgnoreUpdateApp(ICollection<string> ignoredIds, IDictionary<string, string>? skippedVersions, string? id)
    {
        if (ignoredIds == null || !IsWingetId(id)) return false;
        string trimmed = id!.Trim();
        bool added = false;
        if (!ignoredIds.Any(x => string.Equals(x, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            ignoredIds.Add(trimmed);
            added = true;
        }
        if (skippedVersions != null)
        {
            foreach (var key in skippedVersions.Keys.Where(k => string.Equals(k, trimmed, StringComparison.OrdinalIgnoreCase)).ToList())
                skippedVersions.Remove(key);
        }
        return added;
    }

    public static bool UnignoreUpdateApp(ICollection<string> ignoredIds, string? id)
    {
        if (ignoredIds == null || string.IsNullOrWhiteSpace(id)) return false;
        string trimmed = id.Trim();
        var matches = ignoredIds.Where(x => string.Equals(x, trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var m in matches) ignoredIds.Remove(m);
        return matches.Count > 0;
    }

    public static bool SkipUpdateVersion(IDictionary<string, string> skippedVersions, string? id, string? version)
    {
        if (skippedVersions == null || !IsWingetId(id) || string.IsNullOrWhiteSpace(version)) return false;
        string trimmedId = id!.Trim();
        string trimmedVer = version.Trim();
        foreach (var key in skippedVersions.Keys.Where(k => string.Equals(k, trimmedId, StringComparison.OrdinalIgnoreCase) && !string.Equals(k, trimmedId, StringComparison.Ordinal)).ToList())
            skippedVersions.Remove(key);
        skippedVersions[trimmedId] = trimmedVer;
        return true;
    }

    public static bool UnskipUpdateVersion(IDictionary<string, string> skippedVersions, string? id)
    {
        if (skippedVersions == null || string.IsNullOrWhiteSpace(id)) return false;
        string trimmed = id.Trim();
        var keys = skippedVersions.Keys.Where(k => string.Equals(k, trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var k in keys) skippedVersions.Remove(k);
        return keys.Count > 0;
    }

    /// <summary>Removes skipped-version entries that are no longer present with that exact target version.</summary>
    public static int PruneStaleSkippedVersions(IDictionary<string, string>? skippedVersions, IEnumerable<WingetUpdate>? all)
    {
        if (skippedVersions == null || skippedVersions.Count == 0 || all == null) return 0;
        var list = all as IList<WingetUpdate> ?? all.ToList();
        int removed = 0;
        foreach (var kv in skippedVersions.ToList())
        {
            bool stillSameTarget = list.Any(u =>
                u != null &&
                string.Equals(u.Id, kv.Key, StringComparison.OrdinalIgnoreCase) &&
                string.Equals((u.To ?? "").Trim(), (kv.Value ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
            if (!stillSameTarget)
            {
                skippedVersions.Remove(kv.Key);
                removed++;
            }
        }
        return removed;
    }

    private static HashSet<string> BuildCaseInsensitiveSet(IEnumerable<string>? ids)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ids == null) return set;
        foreach (var id in ids)
        {
            if (!string.IsNullOrWhiteSpace(id)) set.Add(id.Trim());
        }
        return set;
    }

    private static Dictionary<string, string> BuildCaseInsensitiveMap(IDictionary<string, string>? map)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (map == null) return res;
        foreach (var kv in map)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                res[kv.Key.Trim()] = kv.Value;
        }
        return res;
    }

    // ---------- standalone app bundle ("пакет программ") ----------
    public const string AppBundleFormat = "merno-app-bundle";
    public const int AppBundleVersion = 1;
    public const int MaxAppBundleFileBytes = 512 * 1024;
    public const int MaxAppBundleEntries = 500;

    public sealed class AppBundleFile
    {
        public string Format { get; set; } = AppBundleFormat;
        public int Version { get; set; } = AppBundleVersion;
        public List<string> Apps { get; set; } = new();
    }

    public sealed record AppBundleImportResult(
        bool Ok,
        string? Error,
        List<string> ValidIds,
        List<string> KnownIds,
        List<string> UnknownIds,
        List<string> RejectedEntries);

    /// <summary>Validates a winget/catalog ID for standalone app bundles (rejects flag injection and traversal sequences).</summary>
    public static bool IsSafeAppBundleId(string? id) =>
        IsWingetId(id) && !id!.StartsWith('-') && !id.Contains("..", StringComparison.Ordinal);

    /// <summary>Serializes a validated, deduplicated list of winget/catalog app IDs into standalone JSON.</summary>
    public static string SerializeAppBundle(IEnumerable<string>? appIds)
    {
        var unique = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (appIds != null)
        {
            foreach (var raw in appIds)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!IsSafeAppBundleId(part)) continue;
                    if (unique.Count >= MaxAppBundleEntries) break;
                    unique.Add(part);
                }
                if (unique.Count >= MaxAppBundleEntries) break;
            }
        }
        var bundle = new AppBundleFile
        {
            Format = AppBundleFormat,
            Version = AppBundleVersion,
            Apps = unique.ToList()
        };
        return JsonSerializer.Serialize(bundle, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Validates and parses a standalone app-bundle JSON string, rejecting invalid entries and separating known/unknown IDs.</summary>
    public static AppBundleImportResult ParseAppBundle(string? json, IEnumerable<AppItem>? catalog = null)
    {
        var validIds = new List<string>();
        var knownIds = new List<string>();
        var unknownIds = new List<string>();
        var rejected = new List<string>();

        if (string.IsNullOrWhiteSpace(json))
            return new AppBundleImportResult(false, "Файл пакета программ пуст.", validIds, knownIds, unknownIds, rejected);
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxAppBundleFileBytes)
            return new AppBundleImportResult(false, "Файл пакета программ слишком большой.", validIds, knownIds, unknownIds, rejected);

        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException)
        {
            return new AppBundleImportResult(false, "Файл повреждён или не является корректным JSON.", validIds, knownIds, unknownIds, rejected);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new AppBundleImportResult(false, "Неверный формат пакета программ: ожидается JSON-объект.", validIds, knownIds, unknownIds, rejected);

            if (TryGetPropertyIgnoreCase(root, "format", out var formatEl))
            {
                if (formatEl.ValueKind != JsonValueKind.String ||
                    !string.Equals(formatEl.GetString(), AppBundleFormat, StringComparison.OrdinalIgnoreCase))
                    return new AppBundleImportResult(false, "Этот файл не является пакетом программ Merno.", validIds, knownIds, unknownIds, rejected);
            }
            else
            {
                return new AppBundleImportResult(false, "В файле отсутствует поле format пакета программ Merno.", validIds, knownIds, unknownIds, rejected);
            }

            if (TryGetPropertyIgnoreCase(root, "version", out var versionEl))
            {
                if (versionEl.ValueKind != JsonValueKind.Number || !versionEl.TryGetInt32(out int ver) || ver != AppBundleVersion)
                    return new AppBundleImportResult(false, "Неподдерживаемая версия формата пакета программ.", validIds, knownIds, unknownIds, rejected);
            }

            if (!TryGetPropertyIgnoreCase(root, "apps", out var appsEl) || appsEl.ValueKind != JsonValueKind.Array)
                return new AppBundleImportResult(false, "В файле отсутствует список программ (apps).", validIds, knownIds, unknownIds, rejected);

            if (appsEl.GetArrayLength() > MaxAppBundleEntries)
                return new AppBundleImportResult(false, $"В пакете слишком много записей (максимум {MaxAppBundleEntries}).", validIds, knownIds, unknownIds, rejected);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in appsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    string raw = item.ToString();
                    rejected.Add(raw.Length > 60 ? raw[..60] : raw);
                    continue;
                }
                string id = (item.GetString() ?? "").Trim();
                if (!IsSafeAppBundleId(id))
                {
                    rejected.Add(id.Length > 60 ? id[..60] : id);
                    continue;
                }
                if (seen.Add(id)) validIds.Add(id);
            }
        }

        if (catalog != null)
        {
            var knownCatalogIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in catalog)
            {
                if (string.IsNullOrWhiteSpace(app?.winget)) continue;
                foreach (var part in app.winget.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (IsSafeAppBundleId(part)) knownCatalogIds.Add(part);
                }
            }
            foreach (var id in validIds)
            {
                if (knownCatalogIds.Contains(id)) knownIds.Add(id);
                else unknownIds.Add(id);
            }
        }
        else
        {
            unknownIds.AddRange(validIds);
        }

        return new AppBundleImportResult(true, null, validIds, knownIds, unknownIds, rejected);
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    /// <summary>Обновить одну программу через winget (или LoaderSpot для Spotify).</summary>
    public static bool Upgrade(WingetUpdate u) => UpgradeItem(u, CancellationToken.None) is QState.Done or QState.Skipped;

    internal static QState UpgradeItem(WingetUpdate u) => UpgradeItem(u, CancellationToken.None);

    internal static string BuildUpgradeArguments(WingetUpdate update)
    {
        string args = $"upgrade --id {update.Id} --exact --silent --accept-source-agreements --accept-package-agreements --disable-interactivity";
        string? source = update.Source?.Trim();
        // Без источника winget обращается в том числе к Microsoft Store, даже для точного ID другого каталога.
        if (!string.IsNullOrEmpty(source) && !source.StartsWith('-') && !source.Any(char.IsControl))
            args += " --source " + StartupElevation.QuoteWin32Arg(source);
        return args;
    }

    internal static QState UpgradeItem(WingetUpdate u, CancellationToken stop)
    {
        if (stop.IsCancellationRequested) return QState.Cancelled;
        using var operation = SystemOperation.Enter();
        if (operation == null) { Log.Skip(SystemOperation.BusyMessage); return QState.Fail; }
        if (u == null || !IsWingetId(u.Id)) return QState.Fail;
        Log.Write($"Обновляю {u.Name}: {u.From} → {u.To}…");

        // Spotify из России через winget не обновляется — пробуем свежий установщик LoaderSpot
        if (u.Id.Equals("Spotify.Spotify", StringComparison.OrdinalIgnoreCase)
            || u.Name.Equals("Spotify", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var sp = InstallSpotify(new AppItem { name = "Spotify", winget = "Spotify.Spotify", loader = "spotify" }, stop);
                if (sp.Ok)
                {
                    InvalidateAppxCache();
                    Log.Write($"Установщик {u.Name} завершил работу (LoaderSpot)");
                    return QState.Done;
                }
                Log.Warn("Spotify обновление через LoaderSpot: " + sp.Message + ". Пробую winget…");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                Log.Skip($"{u.Name}: обновление отменено пользователем.");
                return QState.Cancelled;
            }
        }

        if (stop.IsCancellationRequested)
        {
            Log.Skip($"{u.Name}: обновление отменено пользователем.");
            return QState.Cancelled;
        }

        var (code, output, cancelled, _) = WingetLive(u.Name, BuildUpgradeArguments(u), 7_200_000, stop);
        if (cancelled)
        {
            bool waitingCancelled = output == Sh.InstallerWaitCancelled;
            Log.Skip(waitingCancelled
                ? $"{u.Name}: ожидание установщика отменено пользователем."
                : $"{u.Name}: скачивание отменено пользователем.");
            return waitingCancelled ? QState.InstallerWaitCancelled : QState.Cancelled;
        }
        if (code == -1 && output == Sh.TimedOut) return QState.Unverified;
        if (code == -1978335189) return QState.Skipped;   // 0x8A15002B — уже последняя версия
        bool ok = code is 0 or -1978334967;
        if (IsWingetItself(u))
        {
            // winget обновил сам себя: ждём, пока новый снова ответит
            ResetWinget();
            for (int i = 0; i < 15 && !WingetAvailable(); i++) { Thread.Sleep(2000); ResetWinget(); }
            // Доступность старой версии сама по себе не подтверждает успех обновления.
            if (!ok && WingetAvailable())
            {
                InvalidateAppxCache();
                return QState.Verifying;
            }
        }
        if (ok)
        {
            InvalidateAppxCache();
            Log.Write($"Установщик {u.Name} завершил работу");
        }
        else
        {
            string? reason = DescribeWingetError(code);
            Log.Warn(reason != null
                ? $"{u.Name}: {reason} (код {code})"
                : $"{u.Name}: обновить не получилось (код {code})");
        }
        return ok ? QState.Done : QState.Fail;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> _releaseHighlightCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Queries winget show for a package release highlight.
    /// Separates transient failures (Ok == false, never cached) from valid responses (Ok == true, Highlight may be null).
    /// </summary>
    internal static (bool Ok, string? Highlight) FetchReleaseHighlight(string wingetId, string version, CancellationToken ct = default)
    {
        if (!IsWingetId(wingetId)) return (true, null);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!WingetAvailable()) return (false, null);
            ct.ThrowIfCancellationRequested();
            var (code, output) = Sh.RunCancellable(Exe, $"show --id {wingetId} --exact --accept-source-agreements --disable-interactivity", 8_000, quiet: true, ct);
            if (ct.IsCancellationRequested || code != 0 || string.IsNullOrWhiteSpace(output))
                return (false, null);

            string? notes = ExtractReleaseNotes(output);
            string? highlight = FilterReleaseHighlight(notes);
            return (true, highlight);
        }
        catch (Exception ex)
        {
            Log.Skip($"Не удалось прочитать описание обновления ({ex.GetType().Name}).");
            return (false, null);
        }
    }

    /// <summary>
    /// Запрашивает краткую сводку нововведений из winget show.
    /// Возвращает null, если в релизе только фиксы багов/мелкие правки или заметок нет.
    /// </summary>
    public static string? GetReleaseHighlight(string wingetId, string version)
    {
        if (!IsWingetId(wingetId)) return null;
        string key = WingetUpdateCoordinator.BuildDescriptionKey(wingetId, version);
        if (_releaseHighlightCache.TryGetValue(key, out var cached)) return cached;

        var (ok, highlight) = FetchReleaseHighlight(wingetId, version);
        if (ok)
            _releaseHighlightCache[key] = highlight;
        return highlight;
    }

    internal static string? ExtractReleaseNotes(string wingetShowOutput)
    {
        if (string.IsNullOrWhiteSpace(wingetShowOutput)) return null;
        var lines = wingetShowOutput.Replace("\r\n", "\n").Split('\n');
        var collected = new List<string>();
        bool inNotes = false;
        foreach (var raw in lines)
        {
            var trimmed = raw.Trim();
            if (!inNotes)
            {
                if (trimmed.StartsWith("Release Notes:", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("Заметки о выпуске:", StringComparison.OrdinalIgnoreCase))
                {
                    inNotes = true;
                    int colon = trimmed.IndexOf(':');
                    string rest = colon >= 0 ? trimmed[(colon + 1)..].Trim() : "";
                    if (rest.Length > 0) collected.Add(rest);
                }
                continue;
            }

            // Следующее поле winget show без ведущего отступа (например, "Release Notes Url:" / "Installer:")
            if (raw.Length > 0 && !char.IsWhiteSpace(raw[0]) && trimmed.Contains(':'))
                break;
            if (trimmed.Length > 0)
                collected.Add(trimmed);
            if (collected.Count >= 12) break;
        }
        return collected.Count > 0 ? string.Join("\n", collected) : null;
    }

    /// <summary>
    /// Оставляет только заметные изменения (новые функции, редизайн, поддержку);
    /// отбрасывает релизы, где только багфиксы/стабильность/ссылки.
    /// </summary>
    internal static string? FilterReleaseHighlight(string? rawNotes)
    {
        if (string.IsNullOrWhiteSpace(rawNotes)) return null;

        string[] notableKeywords =
        {
            "new ", "added", "add ", "feature", "redesign", "ui ", "interface", "support for",
            "introduc", "dark mode", "theme", "plugin", "engine", "rewrite", "overhaul",
            "добавлен", "новая ", "новые ", "новое ", "редизайн", "интерфейс", "поддержк", "функц", "переработан"
        };
        string[] trivialOnlyKeywords =
        {
            "bug fix", "bugfix", "fixes", "fixed ", "minor ", "stability", "security fix",
            "crash", "maintenance", "small improvement", "performance improvement", "under the hood",
            "исправлен", "исправляет", "мелкие", "стабильност", "ошибок"
        };

        foreach (var rawLine in rawNotes.Split('\n'))
        {
            string line = rawLine.Trim().TrimStart('-', '*', '•', '·', ' ');
            if (line.Length < 10) continue;
            if (line.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                continue;

            string low = line.ToLowerInvariant();
            bool hasNotable = notableKeywords.Any(k => low.Contains(k, StringComparison.Ordinal));
            if (!hasNotable) continue;

            // Если строка целиком про фикс ("Fixed new crash..."), пропускаем
            bool startsWithFix = low.StartsWith("fix", StringComparison.Ordinal)
                || low.StartsWith("исправ", StringComparison.Ordinal);
            if (startsWithFix && trivialOnlyKeywords.Any(k => low.Contains(k, StringComparison.Ordinal)))
                continue;

            return "Новое: " + line;
        }
        return null;
    }

    /// <summary>Result of summarizing recommended runtime components for the UI header card.</summary>
    internal sealed record RuntimeSummary(int MissingRecommended, bool CanAutoInstall, string NoteText, string ButtonText, bool ButtonEnabled);

    internal enum RuntimeItemInstallState
    {
        Installed,
        Failed,
        Skipped,
        NotStarted
    }

    internal enum RuntimeQueueVisualState
    {
        Wait,
        Done,
        Fail
    }

    internal sealed record RuntimeItemInstallResult(
        AppItem App,
        RuntimeItemInstallState State,
        RuntimeQueueVisualState QueueVisualState,
        bool IsGreenSuccess,
        string? Note);

    internal sealed record RuntimeBatchInstallSummary(
        IReadOnlyList<RuntimeItemInstallResult> Items,
        int InstalledCount,
        int FailedCount,
        int SkippedCount,
        int NotStartedCount,
        bool IsGreenSuccess,
        string NoteText,
        string NoteBrushKey,
        string StatusText,
        bool IsErrorStatus);

    /// <summary>
    /// Runs a snapshotted runtime-component batch installation and classifies every item strictly:
    /// only actually started and succeeded installations receive green success (QueueVisualState.Done).
    /// Errors, skips, and unstarted/stopped items never get green success status.
    /// </summary>
    internal static async Task<RuntimeBatchInstallSummary> RunRuntimeBatchAsync(
        IReadOnlyList<AppItem> snapshot,
        Func<AppItem, Task<bool>> isStillNeededAsync,
        Func<AppItem, bool> canAutoInstall,
        Func<int, AppItem, Task<(bool Ran, bool Ok, string? Message)>> installOneAsync,
        Func<bool> isStopRequested,
        Action<int, RuntimeQueueVisualState, string?>? onItemVisualState = null,
        Action<int, AppItem>? onItemStarting = null,
        Action<AppItem>? onItemInstalled = null,
        CancellationToken stop = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(isStillNeededAsync);
        ArgumentNullException.ThrowIfNull(canAutoInstall);
        ArgumentNullException.ThrowIfNull(installOneAsync);
        ArgumentNullException.ThrowIfNull(isStopRequested);

        var results = new List<RuntimeItemInstallResult>(snapshot.Count);
        bool IsStopped() => stop.IsCancellationRequested || isStopRequested();

        void MarkRemainingNotStarted(int fromIndex)
        {
            for (int j = fromIndex; j < snapshot.Count; j++)
            {
                var pendingApp = snapshot[j];
                const string stopNote = "остановлено";
                onItemVisualState?.Invoke(j, RuntimeQueueVisualState.Wait, stopNote);
                results.Add(new RuntimeItemInstallResult(
                    pendingApp,
                    RuntimeItemInstallState.NotStarted,
                    RuntimeQueueVisualState.Wait,
                    IsGreenSuccess: false,
                    Note: stopNote));
            }
        }

        for (int i = 0; i < snapshot.Count; i++)
        {
            if (IsStopped())
            {
                MarkRemainingNotStarted(i);
                break;
            }

            var app = snapshot[i];
            if (!canAutoInstall(app))
            {
                const string skipNote = "пропущено: нужна ручная установка с сайта";
                onItemVisualState?.Invoke(i, RuntimeQueueVisualState.Wait, skipNote);
                results.Add(new RuntimeItemInstallResult(
                    app,
                    RuntimeItemInstallState.Skipped,
                    RuntimeQueueVisualState.Wait,
                    IsGreenSuccess: false,
                    Note: skipNote));
                continue;
            }

            bool needed;
            try { needed = await isStillNeededAsync(app); }
            catch { needed = true; }

            if (IsStopped())
            {
                MarkRemainingNotStarted(i);
                break;
            }

            if (!needed)
            {
                const string alreadyNote = "пропущено: уже установлен";
                onItemVisualState?.Invoke(i, RuntimeQueueVisualState.Wait, alreadyNote);
                results.Add(new RuntimeItemInstallResult(
                    app,
                    RuntimeItemInstallState.Skipped,
                    RuntimeQueueVisualState.Wait,
                    IsGreenSuccess: false,
                    Note: alreadyNote));
                continue;
            }

            if (IsStopped())
            {
                MarkRemainingNotStarted(i);
                break;
            }

            onItemStarting?.Invoke(i, app);
            (bool Ran, bool Ok, string? Message) r;
            try { r = await installOneAsync(i, app); }
            catch (Exception ex) { r = (false, false, ex.Message); }

            if (r.Ran && r.Ok)
            {
                onItemVisualState?.Invoke(i, RuntimeQueueVisualState.Done, null);
                onItemInstalled?.Invoke(app);
                results.Add(new RuntimeItemInstallResult(
                    app,
                    RuntimeItemInstallState.Installed,
                    RuntimeQueueVisualState.Done,
                    IsGreenSuccess: true,
                    Note: null));
            }
            else if (!r.Ran && string.Equals(r.Message, Sh.Cancelled, StringComparison.Ordinal))
            {
                bool stoppedAll = IsStopped();
                onItemVisualState?.Invoke(i, RuntimeQueueVisualState.Wait, Sh.Cancelled);
                results.Add(new RuntimeItemInstallResult(
                    app,
                    stoppedAll ? RuntimeItemInstallState.NotStarted : RuntimeItemInstallState.Skipped,
                    RuntimeQueueVisualState.Wait,
                    IsGreenSuccess: false,
                    Note: "Отменено"));
            }
            else
            {
                string failNote = string.IsNullOrWhiteSpace(r.Message)
                    ? (r.Ran ? "Не получилось установить" : "Операция не выполнена")
                    : r.Message!;
                onItemVisualState?.Invoke(i, RuntimeQueueVisualState.Fail, failNote);
                results.Add(new RuntimeItemInstallResult(
                    app,
                    RuntimeItemInstallState.Failed,
                    RuntimeQueueVisualState.Fail,
                    IsGreenSuccess: false,
                    Note: failNote));
            }
        }

        return SummarizeRuntimeBatch(results);
    }

    internal static RuntimeBatchInstallSummary SummarizeRuntimeBatch(IReadOnlyList<RuntimeItemInstallResult> results)
    {
        int installedCount = results.Count(x => x.State == RuntimeItemInstallState.Installed);
        int failedCount = results.Count(x => x.State == RuntimeItemInstallState.Failed);
        int skippedCount = results.Count(x => x.State == RuntimeItemInstallState.Skipped);
        int notStartedCount = results.Count(x => x.State == RuntimeItemInstallState.NotStarted);

        var failedNames = results.Where(x => x.State == RuntimeItemInstallState.Failed).Select(x => x.App.name).ToList();
        var skippedNames = results.Where(x => x.State == RuntimeItemInstallState.Skipped).Select(x => x.App.name).ToList();
        var notStartedNames = results.Where(x => x.State == RuntimeItemInstallState.NotStarted).Select(x => x.App.name).ToList();

        bool isGreenSuccess = results.Count > 0 &&
            installedCount == results.Count &&
            failedCount == 0 &&
            skippedCount == 0 &&
            notStartedCount == 0;

        string noteText;
        string noteBrushKey;
        string statusText;
        bool isErrorStatus;

        if (results.Count == 0)
        {
            noteText = "Все рекомендованные компоненты уже установлены.";
            noteBrushKey = "Sub";
            statusText = "Нет компонентов для установки";
            isErrorStatus = false;
        }
        else if (isGreenSuccess)
        {
            noteText = "Готово: все рекомендованные компоненты установлены.";
            noteBrushKey = "Ok";
            statusText = "Рекомендованные компоненты установлены";
            isErrorStatus = false;
        }
        else if (failedCount > 0)
        {
            var noteParts = new List<string>
            {
                "Не установилось: " + string.Join(", ", failedNames) + ". Нажми «Сайт» и скачай вручную."
            };
            if (skippedCount > 0) noteParts.Add("Пропущено: " + string.Join(", ", skippedNames) + ".");
            if (notStartedCount > 0) noteParts.Add("Остановлено, остались: " + string.Join(", ", notStartedNames) + ".");
            noteText = string.Join(" ", noteParts);
            noteBrushKey = "Bad";
            statusText = notStartedCount > 0
                ? "Установка остановлена, часть компонентов не установилась"
                : "Часть компонентов не установилась";
            isErrorStatus = true;
        }
        else if (notStartedCount > 0)
        {
            var noteParts = new List<string>
            {
                installedCount > 0
                    ? $"Установка остановлена: установлено {installedCount} из {results.Count}."
                    : "Установка остановлена."
            };
            if (skippedCount > 0) noteParts.Add("Пропущено: " + string.Join(", ", skippedNames) + ".");
            noteParts.Add("Остались: " + string.Join(", ", notStartedNames) + ".");
            noteText = string.Join(" ", noteParts);
            noteBrushKey = "Warn";
            statusText = $"Установка компонентов остановлена ({installedCount} из {results.Count})";
            isErrorStatus = false;
        }
        else
        {
            noteText = installedCount > 0
                ? $"Установлено {installedCount} из {results.Count}. Пропущено: {string.Join(", ", skippedNames)}."
                : $"Установка пропущена: {string.Join(", ", skippedNames)}.";
            noteBrushKey = "Warn";
            statusText = installedCount > 0
                ? $"Компоненты установлены частично ({installedCount} из {results.Count})"
                : "Установка компонентов пропущена";
            isErrorStatus = false;
        }

        return new RuntimeBatchInstallSummary(
            Items: results,
            InstalledCount: installedCount,
            FailedCount: failedCount,
            SkippedCount: skippedCount,
            NotStartedCount: notStartedCount,
            IsGreenSuccess: isGreenSuccess,
            NoteText: noteText,
            NoteBrushKey: noteBrushKey,
            StatusText: statusText,
            IsErrorStatus: isErrorStatus);
    }

    /// <summary>Counts missing recommended runtime components regardless of winget availability.</summary>
    internal static int CountMissingRecommended(IEnumerable<AppItem>? runtimeAll, IReadOnlySet<string>? installed) =>
        (runtimeAll ?? Enumerable.Empty<AppItem>())
            .Count(a => a.rec && (installed == null || !installed.Contains(a.name)));

    /// <summary>Summarizes missing recommended runtime components and whether winget is available to install them.</summary>
    internal static RuntimeSummary SummarizeRuntime(IEnumerable<AppItem>? runtimeAll, IReadOnlySet<string>? installed, bool wingetOk) =>
        SummarizeRuntimeCount(CountMissingRecommended(runtimeAll, installed), wingetOk);

    /// <summary>Formats the runtime header summary for a known missing component count.</summary>
    internal static RuntimeSummary SummarizeRuntimeCount(int need, bool wingetOk)
    {
        if (need <= 0)
            return new RuntimeSummary(0, wingetOk, "Все рекомендованные компоненты уже установлены.", "Рекомендованные установлены", false);

        int mod100 = Math.Abs(need) % 100;
        int mod10 = mod100 % 10;
        string unit = mod10 == 1 && mod100 != 11 ? "компонента" : "компонентов";
        if (!wingetOk)
            return new RuntimeSummary(need, false, $"Не хватает {need} {unit}. Автоматическая установка сейчас недоступна (нужен установщик программ winget). Включи его выше или скачай вручную с сайта.", "Установка недоступна", false);

        return new RuntimeSummary(need, true, $"Не хватает {need} {unit}. Установка может занять несколько минут.", "Установить рекомендованные", true);
    }

    /// <summary>True only when the uninstaller reported success and the app is no longer detected.</summary>
    internal static bool IsUninstallConfirmed(bool uninstallOk, bool stillInstalled) => uninstallOk && !stillInstalled;

    /// <summary>Matches a Programs &amp; Features registry entry against an AppItem for fallback uninstallation.</summary>
    internal static bool UninstallRegistryMatches(AppItem? a, string? displayName, string? displayVersion = null)
    {
        if (a == null || string.IsNullOrWhiteSpace(displayName)) return false;
        var clean = displayName.Replace("®", "").Replace("™", "");
        if (!string.IsNullOrEmpty(a.match) && !a.match.Contains(':'))
        {
            if (NameMatches(new[] { clean }, a.match) &&
                (string.IsNullOrEmpty(a.detectVersion) || VersionMatches(displayVersion, a.detectVersion)))
                return true;
        }
        if (string.Equals(a.winget, "Nvidia.PhysX", StringComparison.OrdinalIgnoreCase) &&
            PhysXDetected(new[] { clean }, loader64: false, loader32: false))
            return true;
        int javaMajor = JavaMajorFromWinget(a.winget);
        return javaMajor > 0 && JavaMajorsFromNames(new[] { clean }).Contains(javaMajor);
    }

    /// <summary>Установить или удалить — для пакетных действий.</summary>
    public static (bool Ok, string? Message) InstallOrUninstall(AppItem? a, bool install) =>
        InstallOrUninstall(a, install, CancellationToken.None);

    internal static (bool Ok, string? Message) InstallOrUninstall(AppItem? a, bool install, CancellationToken stop) =>
        install ? Install(a, stop) : Uninstall(a);

    /// <summary>Проверка результата удаления только по реестру/пакетам, без эвристики по оставшимся папкам и ярлыкам.</summary>
    private static bool? CatalogPresent(AppItem a)
    {
        if (string.IsNullOrWhiteSpace(a.match) || a.match.StartsWith("appx:", StringComparison.OrdinalIgnoreCase)) return null;
        try { return Installed(new[] { a }, onDisk: false, forceAppxRefresh: true).Contains(a.name); }
        catch { return null; }
    }

    private static (bool Ok, string? Message) ConfirmCatalogRemoved(AppItem a)
    {
        InvalidateAppxCache();
        Merno.Core.Uninstall.NotifyMutated();
        Log.Ok($"Удалено: {a.name}.");
        return (true, null);
    }

    /// <summary>Одна и та же запись из 32/64-битных представлений реестра не должна запускать удалятор дважды.</summary>
    internal static List<InstalledApp> DeduplicateUninstallTargets(IEnumerable<InstalledApp> candidates)
    {
        var result = new List<InstalledApp>();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            string key = Merno.Core.Uninstall.UninstallEntryKey(candidate);
            if (!index.TryGetValue(key, out int at))
            {
                index[key] = result.Count;
                result.Add(candidate);
            }
            else if (string.IsNullOrWhiteSpace(result[at].QuietUninstallCmd) &&
                     !string.IsNullOrWhiteSpace(candidate.QuietUninstallCmd))
            {
                result[at] = candidate;   // из двух одинаковых записей берём ту, где есть тихая команда
            }
        }
        return result;
    }

    /// <summary>Удаляет компонент: через winget по Id, иначе — командой удаления из реестра.</summary>
    public static (bool Ok, string? Message) Uninstall(AppItem? a)
    {
        using var operation = SystemOperation.Enter();
        if (operation == null) return (false, SystemOperation.BusyMessage);
        if (a == null) return (false, "Программа не найдена.");
        Log.Write($"Удаляю {a.name}…");
        // приложения Windows (из Магазина) удаляем как пакет — так же, как «Встроенные приложения»
        if (a.match?.StartsWith("appx:") == true)
        {
            var names = a.match[5..].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                     .Where(n => System.Text.RegularExpressions.Regex.IsMatch(n, @"^[A-Za-z0-9.\-]+$")).ToList();
            if (names.Count == 0) return (false, "Удали это в «Параметры» → «Приложения».");
            var list = string.Join(",", names.Select(n => "'" + n + "'"));
            var (code, o) = Sh.PS($"$ok=$true; foreach ($n in @({list})) {{ try {{ Get-AppxPackage -Name $n -ErrorAction Stop | ForEach-Object {{ Remove-AppxPackage -Package $_.PackageFullName -ErrorAction Stop }} }} catch {{ $ok=$false }} }}; if ($ok) {{ 'OK' }} else {{ 'ERR' }}", 300_000);
            InvalidateAppxCache();
            if (code == 0 && o.Split('\n').Any(l => l.Trim() == "OK"))
            {
                Merno.Core.Uninstall.NotifyMutated();
                Log.Ok($"Удалено: {a.name}.");
                return (true, null);
            }
            return (false, $"Не удалось удалить «{a.name}». Попробуй удалить через «Параметры» → «Приложения».");
        }
        if (!string.IsNullOrEmpty(a.winget) && WingetAvailable())
        {
            int removed = 0;
            foreach (var id in a.winget.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!IsWingetId(id)) { Log.Warn($"{a.name}: некорректный ID пакета winget"); break; }
                var (code, outp) = Sh.Run(Exe,
                    $"uninstall --id {id} --exact --silent --accept-source-agreements --disable-interactivity", 7_200_000);
                if (code == 0) { removed++; continue; }
                if (code == -1)
                    return (false, "Результат удаления неизвестен. Проверь, завершился ли установщик, перед повтором.");
                // -1978335212 (0x8A150014) — такой пакет не установлен (например, нет 32-битной версии)
                if (code == -1978335212) continue;
                Log.Warn($"{a.name}: winget не удалил (код {code}). Пробую удалить через «Программы и компоненты»");
                break;
            }
            if (removed > 0) InvalidateAppxCache();
            // winget может вернуть ошибку уже после фактического удаления (а может ответить «готово», а программа остаться).
            // Поэтому решаем по фактическому состоянию, а не только по коду возврата winget.
            var presentAfterWinget = CatalogPresent(a);
            if (presentAfterWinget == false || (presentAfterWinget == null && removed > 0))
                return ConfirmCatalogRemoved(a);
            if (removed > 0) Log.Skip($"{a.name}: winget сообщил об удалении, но программа осталась на компьютере. Удаляю по записи в «Программах»");
        }
        // без winget или winget его не знает — собираем ВСЕ совпадения в «Программах и компонентах» (например, VC++ x64+x86, JDK+JRE)
        if (string.IsNullOrEmpty(a.match) || a.match.Contains(':'))
        {
            if (CatalogPresent(a) == false) return ConfirmCatalogRemoved(a);
            return (false, "Удали это в «Параметры» → «Приложения».");
        }
        var matches = new List<InstalledApp>();
        foreach (var hive in new[] { Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryHive.CurrentUser })
        foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
        {
            try
            {
                using var root = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view);
                using var un = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (un == null) continue;
                foreach (var sub in un.GetSubKeyNames())
                {
                    using var k = un.OpenSubKey(sub);
                    if (k?.GetValue("DisplayName") is not string dn ||
                        !UninstallRegistryMatches(a, dn, k.GetValue("DisplayVersion") as string)) continue;
                    var cmd = (k.GetValue("QuietUninstallString") as string) ?? (k.GetValue("UninstallString") as string);
                    if (string.IsNullOrWhiteSpace(cmd)) continue;
                    // System = false: компонент удаляется осознанно, после предупреждения
                    matches.Add(new InstalledApp
                    {
                        Name = dn, UninstallCmd = (k.GetValue("UninstallString") as string) ?? cmd,
                        QuietUninstallCmd = (k.GetValue("QuietUninstallString") as string) ?? "",
                        PerUser = hive == Microsoft.Win32.RegistryHive.CurrentUser,
                        RegistryPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + sub, RegistryHive = hive, RegistryView = view
                    });
                }
            }
            catch { }
        }
        matches = DeduplicateUninstallTargets(matches);
        if (matches.Count == 0)
        {
            if (CatalogPresent(a) == false) return ConfirmCatalogRemoved(a);
            return (false, $"Не удалось найти команду удаления для «{a.name}». Удали программу через «Параметры» → «Приложения».");
        }
        var removeErrors = new List<string>();
        foreach (var item in matches)
        {
            var (rok, rmsg) = Merno.Core.Uninstall.Remove(item);
            if (!rok) removeErrors.Add(rmsg ?? $"Не удалось удалить {item.Name}");
        }
        if (CatalogPresent(a) == false) return ConfirmCatalogRemoved(a);
        if (removeErrors.Count > 0) return (false, removeErrors[0]);
        return (false, $"Не удалось удалить «{a.name}»: программа всё ещё отображается в списке установленных. Попробуй через «Параметры» → «Приложения».");
    }

    // ---------- поиск по каталогу winget ----------
    private static bool Banned(string s) => s != null && Regex.IsMatch(s, "yandex|яндекс", RegexOptions.IgnoreCase);
    /// <summary>Запрос про Яндекс — показываем шуточный ответ вместо поиска.</summary>
    // «Алиса»/«Alice» сами по себе — только если это весь запрос; иначе нужен явный признак Яндекса
    public static bool IsYandex(string q) => q != null &&
        (Regex.IsMatch(q, @"yandex|яндекс|yndx|кинопоиск|яндкс|ya\.ru", RegexOptions.IgnoreCase) ||
         Regex.IsMatch(q.Trim(), @"^(алиса|алисы|alice)$", RegexOptions.IgnoreCase));

    // ---------- подборки по смыслу запроса: «браузер», «торрент», «плеер»… ----------
    record Pick(string Name, string Id, string Desc);
    static readonly (string Title, string[] Words, Pick[] Apps)[] Topics =
    {
        ("Браузеры", new[] { "браузер", "browser", "интернет" }, new Pick[] {
            new("Google Chrome", "Google.Chrome", "Браузер от Google с расширениями и синхронизацией."),
            new("Mozilla Firefox", "Mozilla.Firefox", "Браузер с гибкими настройками приватности."),
            new("Brave", "Brave.Brave", "Браузер со встроенной блокировкой рекламы и трекеров."),
            new("Opera GX", "Opera.OperaGX", "Браузер для геймеров: можно ограничить, сколько памяти и процессора он занимает."),
            new("Vivaldi", "Vivaldi.Vivaldi", "Браузер с гибкими настройками интерфейса.") }),
        ("Общение", new[] { "мессенджер", "чат", "общение", "звонк", "messenger", "chat" }, new Pick[] {
            new("Telegram Desktop", "Telegram.TelegramDesktop", "Мессенджер Telegram для компьютера."),
            new("Discord", "Discord.Discord", "Голосовой и текстовый чат для игр и сообществ."),
            new("Zoom", "Zoom.Zoom", "Видеозвонки и конференции.") }),
        ("Видеомонтаж", new[] { "монтаж", "видеоредактор", "редактор видео", "edit video" }, new Pick[] {
            new("Shotcut", "Meltytech.Shotcut", "Простой бесплатный видеоредактор."),
            new("Kdenlive", "KDE.Kdenlive", "Продвинутый бесплатный видеоредактор."),
            new("HandBrake", "HandBrake.HandBrake", "Сжатие и конвертация видео.") }),
        ("Видеоплееры", new[] { "плеер", "видео", "фильм", "кино", "player", "video" }, new Pick[] {
            new("VLC media player", "VideoLAN.VLC", "Проигрыватель для большинства форматов видео и музыки."),
            new("MPC-HC", "clsid2.mpc-hc", "Лёгкий классический видеоплеер."),
            new("PotPlayer", "Daum.PotPlayer", "Видеоплеер с большим числом настроек.") }),
        ("Музыка и звук", new[] { "музык", "аудио", "music", "audio", "звук" }, new Pick[] {
            new("Spotify", "Spotify.Spotify", "Музыка и подкасты (бесплатный тариф с рекламой и подписка). Установщик загружается через сторонний каталог LoaderSpot с проверкой подписи Spotify."),
            new("AIMP", "AIMP.AIMP", "Лёгкий плеер для своей музыкальной коллекции."),
            new("Audacity", "Audacity.Audacity", "Запись и монтаж звука.") }),
        ("Архиваторы", new[] { "архив", "zip", "rar", "распаков", "archive" }, new Pick[] {
            new("7-Zip", "7zip.7zip", "Бесплатный архиватор для ZIP, 7z, RAR и других форматов."),
            new("PeaZip", "Giorgiotani.Peazip", "Бесплатный архиватор с удобным окном."),
            new("WinRAR", "RARLab.WinRAR", "Классический архиватор (условно-бесплатный).") }),
        ("Торрент-клиенты", new[] { "торрент", "torrent", "скачать файлы" }, new Pick[] {
            new("qBittorrent", "qBittorrent.qBittorrent", "Бесплатный торрент-клиент без рекламы.") }),
        ("Документы и офис", new[] { "офис", "office", "ворд", "ms word", "excel", "документ", "таблиц" }, new Pick[] {
            new("LibreOffice", "TheDocumentFoundation.LibreOffice", "Бесплатный офисный пакет для документов, таблиц и презентаций."),
            new("ONLYOFFICE", "ONLYOFFICE.DesktopEditors", "Бесплатный офисный пакет для документов, таблиц и презентаций.") }),
        ("PDF", new[] { "pdf", "пдф" }, new Pick[] {
            new("SumatraPDF", "SumatraPDF.SumatraPDF", "Лёгкий просмотрщик PDF и электронных книг."),
            new("Adobe Acrobat Reader", "Adobe.Acrobat.Reader.64-bit", "Официальная программа для PDF от Adobe.") }),
        ("Скриншоты и запись экрана", new[] { "скриншот", "скрин", "запись экрана", "стрим", "screenshot", "obs studio" }, new Pick[] {
            new("OBS Studio", "OBSProject.OBSStudio", "Запись экрана и стримы."),
            new("ShareX", "ShareX.ShareX", "Скриншоты, GIF и запись экрана."),
            new("Greenshot", "Greenshot.Greenshot", "Простые скриншоты с пометками.") }),
        ("Графика и фото", new[] { "фото", "графи", "рисова", "редактор фото", "photo", "фотошоп", "photoshop" }, new Pick[] {
            new("Paint.NET", "dotPDN.PaintDotNet", "Простой и быстрый редактор картинок."),
            new("GIMP", "GIMP.GIMP", "Бесплатный редактор растровой графики."),
            new("Krita", "KDE.Krita", "Рисование и цифровая живопись."),
            new("Inkscape", "Inkscape.Inkscape", "Векторная графика.") }),
        ("Программирование", new[] { "код", "программир", "code", "разработ", "python", "питон", "пайтон", "node", "pycharm" }, new Pick[] {
            new("Visual Studio Code", "Microsoft.VisualStudioCode", "Редактор кода с поддержкой расширений."),
            new("Python 3.14", "Python.Python.3.14", "Язык программирования для скриптов и учёбы."),
            new("Node.js LTS", "OpenJS.NodeJS.LTS", "Среда выполнения JavaScript."),
            new("JetBrains Toolbox", "JetBrains.Toolbox", "Установщик PyCharm, IntelliJ IDEA и других сред."),
            new("Visual Studio Community 2026", "Microsoft.VisualStudio.Community", "Среда для C#, C++ и .NET."),
            new("Notepad++", "Notepad++.Notepad++", "Текстовый редактор для заметок и кода."),
            new("Git", "Git.Git", "Система контроля версий для работы с кодом."),
            new("Windows Terminal", "Microsoft.WindowsTerminal", "Окно со вкладками для PowerShell, командной строки и других оболочек.") }),
        ("Java для Minecraft", new[] { "java", "джава", "minecraft", "майнкрафт", "майнкрафт" }, new Pick[] {
            new("Java 8", "EclipseAdoptium.Temurin.8.JRE", "Среда Java 8 (обычно для Minecraft 1.16.5 и более ранних версий)."),
            new("Java 17", "EclipseAdoptium.Temurin.17.JRE", "Среда Java 17 (обычно для Minecraft 1.18–1.20.4)."),
            new("Java 21", "EclipseAdoptium.Temurin.21.JRE", "Среда Java 21 (для Minecraft 1.20.5–1.21.11 и программ; уточняйте требования сборки)."),
            new("Java 25", "EclipseAdoptium.Temurin.25.JRE", "Среда Java 25 (для Minecraft 26.1 и новее; старым сборкам может не подойти).") }),
        ("Базы данных", new[] { "sql", "база данных", "базы данных", "бд", "postgres", "mysql", "database" }, new Pick[] {            new("DBeaver", "dbeaver.dbeaver", "Программа для работы с разными базами данных."),
            new("SQL Server Management Studio", "Microsoft.SQLServerManagementStudio.22", "Управление базами Microsoft SQL Server."),
            new("MySQL Workbench", "Oracle.MySQLWorkbench", "Проектирование и запросы к MySQL."),
            new("PostgreSQL 18", "PostgreSQL.PostgreSQL.18", "Сервер PostgreSQL вместе с pgAdmin.") }),
        ("Железо и мониторинг", new[] { "температур", "мониторинг", "железо", "фпс", "fps", "разгон" }, new Pick[] {
            new("HWiNFO", "REALiX.HWiNFO", "Датчики, температуры и сведения о ПК."),
            new("CPU-Z", "CPUID.CPU-Z", "Сведения о процессоре, плате и памяти."),
            new("GPU-Z", "TechPowerUp.GPU-Z", "Подробные сведения о видеокарте."),
            new("MSI Afterburner", "Guru3D.Afterburner", "Мониторинг и разгон видеокарты."),
            new("CrystalDiskInfo", "CrystalDewWorld.CrystalDiskInfo", "Показывает состояние и температуру накопителей.") }),
        ("Удалённый доступ", new[] { "удалён", "удален", "remote", "доступ к компьютеру" }, new Pick[] {
            new("RustDesk", "RustDesk.RustDesk", "Бесплатное подключение к другому компьютеру."),
            new("AnyDesk", "AnyDesk.AnyDesk", "Программа удалённого доступа к компьютеру.") }),
        ("Пароли", new[] { "парол", "password" }, new Pick[] {
            new("Bitwarden", "Bitwarden.Bitwarden", "Менеджер паролей с синхронизацией."),
            new("KeePassXC", "KeePassXCTeam.KeePassXC", "Локальный менеджер паролей (файл базы при желании можно синхронизировать через облако).") }),
        ("Заметки", new[] { "замет", "note", "notion", "obsidian" }, new Pick[] {
            new("Obsidian", "Obsidian.Obsidian", "Заметки и база знаний в обычных файлах."),
            new("Notion", "Notion.Notion", "Заметки, задачи и вики в одном месте.") }),
        ("Полезное для Windows", new[] { "утилит", "powertoys", "полезн" }, new Pick[] {
            new("PowerToys", "Microsoft.PowerToys", "Набор дополнительных утилит Microsoft для Windows."),
            new("Everything", "voidtools.Everything", "Быстрый поиск файлов на компьютере по имени.") }),
    };

    /// <summary>Все приложения, которые Merno считает проверенными (каталог + подборки).</summary>
    public static HashSet<string> TrustedIds()
    {
        HashSet<string>? cached;
        lock (CatalogCacheLock) cached = _trustedIdsCache;
        if (cached == null)
        {
            var set = new HashSet<string>(Topics.SelectMany(t => t.Apps.Select(a => a.Id)), StringComparer.OrdinalIgnoreCase);
            foreach (var a in Load()) if (!string.IsNullOrEmpty(a.winget)) foreach (var id in a.winget.Split(';')) set.Add(id.Trim());
            lock (CatalogCacheLock) cached = _trustedIdsCache ??= set;
        }
        return new HashSet<string>(cached, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Replaces search/topic stub items with canonical catalog entries by winget ID so loader/source/match/detectVersion are preserved.</summary>
    internal static List<AppItem> CanonicalizeWithCatalog(IEnumerable<AppItem> items, IEnumerable<AppItem>? catalog = null)
    {
        var catList = catalog ?? Load();
        var byWinget = new Dictionary<string, AppItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in catList)
        {
            if (!string.IsNullOrWhiteSpace(c.winget) && !byWinget.ContainsKey(c.winget))
                byWinget[c.winget] = c;
        }
        var result = new List<AppItem>();
        foreach (var item in items)
        {
            if (!string.IsNullOrWhiteSpace(item.winget) && byWinget.TryGetValue(item.winget, out var canonical))
            {
                result.Add(canonical);
            }
            else
            {
                result.Add(item);
            }
        }
        return result;
    }

    /// <summary>Если запрос — тип программы («браузер»), вернуть подборку Merno.</summary>
    public static (string? Title, List<AppItem>? Apps) Topic(string? q)
    {
        var low = (q ?? "").Trim().ToLowerInvariant();
        foreach (var t in Topics)
            if (t.Words.Any(w => low.Contains(w)))
            {
                var raw = t.Apps.Select(p => new AppItem { name = p.Name, winget = p.Id, desc = p.Desc, trusted = true, match = p.Name.Length >= 4 ? p.Name : null,
                                                             url = $"https://winstall.app/apps/{p.Id}" });
                return (t.Title, CanonicalizeWithCatalog(raw));
            }
        return (null, null);
    }

    /// <summary>Поиск в официальном каталоге winget. Возвращает до 30 программ.</summary>
    public static List<AppItem> Search(string query, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var res = new List<AppItem>();
        var q = Regex.Replace(query ?? "", "[\"'`&|<>^%]", " ").Trim();
        if (q.Length < 2 || Banned(q)) return res;
        var (_, outp) = Sh.RunCancellable(Exe, $"search \"{q}\" --source winget --accept-source-agreements --disable-interactivity", 90_000, quiet: true, ct);
        ct.ThrowIfCancellationRequested();
        // у winget крутилка пишет «\r - \r» — берём текст после последнего \r в каждой строке
        var lines = outp.Replace("\r\n", "\n").Split('\n').Select(l => l.Contains('\r') ? l[(l.LastIndexOf('\r') + 1)..] : l).ToList();
        int dash = lines.FindIndex(l => Regex.IsMatch(l.Trim(), "^-{10,}$"));
        if (dash < 1) return res;
        var cols = Regex.Matches(lines[dash - 1], @"\S+").Select(m => m.Index).ToList();   // Имя | ИД | Версия | …
        if (cols.Count < 3) return res;
        foreach (var l in lines.Skip(dash + 1))
        {
            int cut = CharIndexAtWidth(l, cols[1]);   // winget выравнивает по ширине на экране, а не по числу символов
            if (cut >= l.Length) continue;
            string name = l[..cut].Trim();
            string rest = l[cut..].Trim();
            if (rest.Length == 0) continue;
            var parts = Regex.Split(rest, @"\s+");
            string id = parts[0], ver = parts.Length > 1 ? parts[1] : "";
            if (id.Length < 3 || id.Contains('…') || !id.Contains('.') || Banned(id) || Banned(name)) continue;
            res.Add(new AppItem { name = name.TrimEnd('…'), winget = id, version = ver, url = $"https://winstall.app/apps/{id}" });
        }
        return CanonicalizeWithCatalog(Rank(res, q));
    }

    /// <summary>Отсекает «хлам», найденный только по тегу, и ставит точные совпадения выше.</summary>
    private static List<AppItem> Rank(List<AppItem> all, string q)
    {
        static string N(string s) => Regex.Replace(s ?? "", @"[\s\.\-_]+", "").ToLowerInvariant();
        string nq = N(q);
        if (nq == "vscode" || nq == "code") nq = "visualstudiocode";   // у пакета Microsoft.VisualStudioCode нет «vscode» в имени/Id
        var junk = new Regex(@"experimental|nightly|unstable|canary|\.dev\b|insider|alpha", RegexOptions.IgnoreCase);
        int Score(AppItem a)
        {
            string n = N(a.name), idName = N(a.winget!.Contains('.') ? a.winget[(a.winget.IndexOf('.') + 1)..] : a.winget), id = N(a.winget);
            if (n == nq || idName == nq) return 0;                       // точное совпадение имени
            if (n.StartsWith(nq) || idName.StartsWith(nq)) return 1;
            if (n.Contains(nq) || id.Contains(nq)) return 2;
            return 99;                                                    // совпало только по тегу/описанию — выкидываем
        }
        return all
            .Where(a => !a.name.EnumerateRunes().Any(r => IsWide(r.Value)) && !junk.IsMatch(a.winget ?? "") && !junk.IsMatch(a.name))
            .Select(a => (a, sc: Score(a))).Where(x => x.sc < 99)
            .OrderBy(x => x.sc).ThenBy(x => x.a.winget?.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) == true ? 0 : 1).ThenBy(x => x.a.name.Length)
            .Select(x => x.a).Take(15).ToList();
    }

    /// <summary>Домашняя страница пакета из «winget show» — для значка и кнопки «Сайт».</summary>
    public static string? Homepage(string? id)
    {
        if (!IsWingetId(id)) return null;
        var (_, outp) = Sh.Run(Exe, $"show --id {id} --exact --source winget --accept-source-agreements --disable-interactivity", 30_000);
        string? best = null;
        foreach (var raw in outp.Replace("\r\n", "\n").Split('\n'))
        {
            var m = Regex.Match(raw, @"^\s*([^:]+):\s*(https?://\S+)");
            if (!m.Success) continue;
            var key = m.Groups[1].Value.ToLowerInvariant();
            if (key.Contains("homepage") || key.Contains("домашн")) return m.Groups[2].Value;
            if (best == null && (key.Contains("publisher url") || key.Contains("издател"))) best = m.Groups[2].Value;
        }
        return best;
    }
    private static readonly SemaphoreSlim ShowGate = new(3);

    // Индекс символа, с которого начинается экранная колонка col (иероглифы/эмодзи занимают 2 клетки).
    private static int CharIndexAtWidth(string l, int col)
    {
        int w = 0, i = 0;
        while (i < l.Length && w < col)
        {
            int len = char.IsHighSurrogate(l[i]) && i + 1 < l.Length && char.IsLowSurrogate(l[i + 1]) ? 2 : 1;
            int cp = len == 2 ? char.ConvertToUtf32(l[i], l[i + 1]) : l[i];
            w += IsWide(cp) ? 2 : 1;
            i += len;
        }
        return i;
    }
    private static bool IsWide(int c) =>
        c >= 0x1100 && (c <= 0x115F || c == 0x2329 || c == 0x232A || (c >= 0x2E80 && c <= 0xA4CF && c != 0x303F) ||
        (c >= 0xAC00 && c <= 0xD7A3) || (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFE30 && c <= 0xFE4F) ||
        (c >= 0xFF00 && c <= 0xFF60) || (c >= 0xFFE0 && c <= 0xFFE6) || (c >= 0x1F300 && c <= 0x1FAFF) || (c >= 0x20000 && c <= 0x3FFFD));

    // ---------- иконки (значок сайта, кэш в C:\ProgramData\Merno\icons) ----------
    private static readonly HttpClientHandler IconHttpHandler = new() { AllowAutoRedirect = false };
    private static readonly HttpClient Http = CreateIconHttpClient();

    static HttpClient CreateIconHttpClient()
    {
        var client = new HttpClient(IconHttpHandler, disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(6),
            MaxResponseContentBufferSize = 2 * 1024 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    }
    // установщик Spotify весит больше 150 МБ — короткий таймаут значков здесь не подходит
    private static readonly HttpClient SpotHttp = new() { Timeout = TimeSpan.FromMinutes(20) };
    private static readonly SemaphoreSlim WebIconGate = new(6, 6);
    private static readonly Regex IconSafeNameRx = new(@"[^\w]+", RegexOptions.Compiled);
    private static readonly ConcurrentDictionary<string, Task<string?>> IconInFlight = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, long> WebIconMissTick = new(StringComparer.OrdinalIgnoreCase);
    private const long WebIconMissTtlMs = 300_000; // 5 минут

    internal static string? IconCacheFileName(AppItem? a)
    {
        if (a == null || string.IsNullOrEmpty(a.url)) return null;
        if (a.url.StartsWith("ms-windows-store:", StringComparison.OrdinalIgnoreCase))
            return "store_" + IconSafeNameRx.Replace(a.winget ?? a.name, "_") + ".png";
        if (a.url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            bool fromSearch = a.url.Contains("winstall.app", StringComparison.OrdinalIgnoreCase);
            return IconSafeNameRx.Replace(fromSearch ? a.winget ?? a.name : a.name, "_") + ".png";
        }
        return null;
    }

    /// <summary>Мгновенная проверка уже декодированного значка в памяти (без диска и фоновых задач).</summary>
    public static BitmapSource? TryGetMemoryCachedIcon(AppItem? a)
    {
        string? fileName = IconCacheFileName(a);
        if (string.IsNullOrEmpty(fileName)) return null;
        lock (BitmapCache)
            return BitmapCacheByFileName.TryGetValue(fileName, out var bmp) ? bmp : null;
    }

    public static async Task<string?> IconAsync(AppItem? a)
    {
        if (a == null || string.IsNullOrEmpty(a.url)) return null;
        string? fileName = IconCacheFileName(a);
        if (string.IsNullOrEmpty(fileName)) return null;

        if (WebIconMissTick.TryGetValue(fileName, out long missAt))
        {
            if (Environment.TickCount64 - missAt < WebIconMissTtlMs) return null;
            WebIconMissTick.TryRemove(fileName, out _);
        }

        // Дедупликация параллельных запросов одного и того же значка + перенос дисковых/сетевых операций с UI-потока
        var task = IconInFlight.GetOrAdd(fileName, fn => Task.Run(() => IconCoreAsync(a, fn)));
        try { return await task.ConfigureAwait(false); }
        finally { IconInFlight.TryRemove(new KeyValuePair<string, Task<string?>>(fileName, task)); }
    }

    private static async Task<string?> IconCoreAsync(AppItem a, string fileName)
    {
        var cached = FindCachedIconFast(fileName);
        if (cached != null) return cached;

        if (a.url!.StartsWith("ms-windows-store:", StringComparison.OrdinalIgnoreCase))
        {
            var storePath = await StoreIconCoreAsync(a, fileName).ConfigureAwait(false);
            if (storePath == null) WebIconMissTick[fileName] = Environment.TickCount64;
            return storePath;
        }
        if (!a.url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            bool fromSearch = a.url.Contains("winstall.app", StringComparison.OrdinalIgnoreCase);
            string? site = a.url;
            if (fromSearch)
            {
                // для найденных программ узнаём сайт через winget show (не больше 3 одновременно)
                await ShowGate.WaitAsync().ConfigureAwait(false);
                try { site = Homepage(a.winget); } finally { ShowGate.Release(); }
                if (string.IsNullOrEmpty(site)) { WebIconMissTick[fileName] = Environment.TickCount64; return null; }
            }

            byte[]? png;
            await WebIconGate.WaitAsync().ConfigureAwait(false);
            try { png = await FetchBestWebIconPngAsync(site).ConfigureAwait(false); }
            finally { WebIconGate.Release(); }

            if (png == null) { WebIconMissTick[fileName] = Environment.TickCount64; return null; }
            return await SaveCachedIconAsync(fileName, png).ConfigureAwait(false);
        }
        catch { return null; }
    }

    static string? FindCachedIconFast(string fileName)
    {
        foreach (var root in new[] { Log.DataDir, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Merno") })
        {
            if (string.IsNullOrEmpty(root)) continue;
            var path = Path.Combine(root, "icons", fileName);
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length > 100) return path;
            }
            catch { }
        }
        return null;
    }

    static string? FindCachedIcon(string fileName)
    {
        foreach (var root in new[] { Log.DataDir, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Merno") })
        {
            if (string.IsNullOrEmpty(root)) continue;
            var path = Path.Combine(root, "icons", fileName);
            if (IsCachedIconValid(path)) return path;
        }
        return null;
    }

    static async Task<string?> SaveCachedIconAsync(string fileName, byte[] png)
    {
        foreach (var root in new[] { Log.DataDir, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Merno") })
        {
            if (string.IsNullOrEmpty(root)) continue;
            try
            {
                var dir = Path.Combine(root, "icons");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, fileName);
                await File.WriteAllBytesAsync(path, png).ConfigureAwait(false);
                return path;
            }
            catch { }
        }
        return null;
    }

    internal static bool IsCachedIconValid(string file)
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length <= 100) return false;
            var bytes = File.ReadAllBytes(file);
            if (Path.GetFileName(file).StartsWith("store_", StringComparison.OrdinalIgnoreCase))
                return ToHighResPng(bytes, minSize: 16) != null;
            return ToHighResPng(bytes, minSize: 32) != null;
        }
        catch { return false; }
    }

    static readonly Dictionary<string, BitmapSource> BitmapCache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, BitmapSource> BitmapCacheByFileName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Загружает и кэширует в памяти уменьшенный (64px) BitmapSource, чтобы UI не декодировал PNG заново.</summary>
    public static BitmapSource? LoadCachedBitmap(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string fn = Path.GetFileName(path);
        lock (BitmapCache)
        {
            if (BitmapCache.TryGetValue(path, out var cached)) return cached;
            if (!string.IsNullOrEmpty(fn) && BitmapCacheByFileName.TryGetValue(fn, out cached)) return cached;
        }
        try
        {
            if (!File.Exists(path)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(Path.GetFullPath(path), UriKind.Absolute);
            bmp.DecodePixelWidth = 64;
            bmp.EndInit();
            bmp.Freeze();
            lock (BitmapCache)
            {
                BitmapCache[path] = bmp;
                if (!string.IsNullOrEmpty(fn)) BitmapCacheByFileName[fn] = bmp;
            }
            return bmp;
        }
        catch
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            return null;
        }
    }

    internal static bool IsSafeRedirectUri(Uri? uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps) return false;
        var host = uri.Host;
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            return false;
        if (IPAddress.TryParse(host, out var ip))
            return IsPublicIp(ip);
        return true;
    }

    static bool IsPublicIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast))
            return false;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 10 || b[0] == 127 || b[0] == 0 || b[0] >= 224) return false;
            if (b[0] == 169 && b[1] == 254) return false;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
            if (b[0] == 192 && b[1] == 168) return false;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false;
            return true;
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6UniqueLocal);
        return false;
    }

    static async Task<HttpResponseMessage?> SafeSendAsync(string url, Func<Uri, bool>? extraCheck = null, int maxRedirects = 4)
    {
        string currentUrl = url;
        for (int hop = 0; hop <= maxRedirects; hop++)
        {
            if (!Uri.TryCreate(currentUrl, UriKind.Absolute, out var curUri) || !IsSafeRedirectUri(curUri))
                return null;
            if (extraCheck != null && !extraCheck(curUri))
                return null;

            var resp = await Http.GetAsync(curUri, HttpCompletionOption.ResponseHeadersRead);
            if ((int)resp.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var loc = resp.Headers.Location;
                resp.Dispose();
                if (loc == null) return null;
                var nextUri = loc.IsAbsoluteUri ? loc : new Uri(curUri, loc);
                currentUrl = nextUri.ToString();
                continue;
            }
            if (!resp.IsSuccessStatusCode)
            {
                resp.Dispose();
                return null;
            }
            return resp;
        }
        return null;
    }

    static async Task<byte[]?> SafeGetBytesAsync(string url, Func<Uri, bool>? extraCheck = null)
    {
        using var resp = await SafeSendAsync(url, extraCheck);
        return resp == null ? null : await resp.Content.ReadAsByteArrayAsync();
    }

    static async Task<(string? Text, Uri? FinalUri)> SafeGetStringWithUriAsync(string url, Func<Uri, bool>? extraCheck = null)
    {
        using var resp = await SafeSendAsync(url, extraCheck);
        if (resp == null) return (null, null);
        return (await resp.Content.ReadAsStringAsync(), resp.RequestMessage?.RequestUri);
    }

    /// <summary>Куда идти за значком сайта: для github.com/<владелец> — аватар владельца, для остальных —
    /// обычные favicon-сервисы (поддомены вроде cli.github.com не являются страницами репозитория).</summary>
    internal static List<string> IconCandidateUrls(string site)
    {
        var candidates = new List<string>();
        if (!Uri.TryCreate(site, UriKind.Absolute, out var uri)) return candidates;

        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
        {
            var owner = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!string.IsNullOrEmpty(owner) && owner is not ("sponsors" or "orgs" or "topics" or "explore" or "features" or "apps" or "marketplace"))
                candidates.Add($"https://github.com/{Uri.EscapeDataString(owner)}.png?size=128");
        }
        if (candidates.Count == 0)
        {
            candidates.Add("https://www.google.com/s2/favicons?sz=128&domain_url=" + Uri.EscapeDataString(site));
            candidates.Add("https://icon.horse/icon/" + Uri.EscapeDataString(uri.Host));
            candidates.Add("https://icons.duckduckgo.com/ip3/" + Uri.EscapeDataString(uri.Host) + ".ico");
        }
        return candidates;
    }

    static async Task<byte[]?> FetchBestWebIconPngAsync(string site)
    {
        if (!Uri.TryCreate(site, UriKind.Absolute, out var uri)) return null;
        foreach (var url in IconCandidateUrls(site))
        {
            try
            {
                var bytes = await SafeGetBytesAsync(url);
                if (bytes == null || bytes.Length < 100) continue;
                var png = ToHighResPng(bytes, minSize: 32);
                if (png != null) return png;
            }
            catch { }
        }

        // Если агрегаторы отдали только 16x16 или ошибку — пробуем вытащить apple-touch-icon / icon из <head> самого сайта
        if (!uri.Host.Contains("github.com", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var pageIconUrl in await ScrapeHtmlIconUrlsAsync(uri))
            {
                try
                {
                    var bytes = await SafeGetBytesAsync(pageIconUrl);
                    if (bytes == null || bytes.Length < 100) continue;
                    var png = ToHighResPng(bytes, minSize: 32);
                    if (png != null) return png;
                }
                catch { }
            }
        }
        return null;
    }

    static readonly Regex HtmlLinkRx = new(@"<link\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex RelAttrRx = new(@"\brel\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex HrefAttrRx = new(@"\bhref\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static async Task<List<string>> ScrapeHtmlIconUrlsAsync(Uri baseUri)
    {
        var urls = new List<(int Rank, string Url)>();
        try
        {
            var (html, finalUri) = await SafeGetStringWithUriAsync(baseUri.ToString());
            if (string.IsNullOrEmpty(html)) return new();
            var resolveBase = finalUri ?? baseUri;
            if (html.Length > 80_000) html = html[..80_000];
            foreach (Match m in HtmlLinkRx.Matches(html))
            {
                var tag = m.Value;
                var rel = RelAttrRx.Match(tag).Groups[1].Value;
                if (string.IsNullOrEmpty(rel)) continue;
                int rank = rel.Contains("apple-touch-icon", StringComparison.OrdinalIgnoreCase) ? 0
                         : rel.Contains("icon", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
                if (rank < 0) continue;
                var href = HrefAttrRx.Match(tag).Groups[1].Value.Trim();
                if (string.IsNullOrEmpty(href) || href.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                if (Uri.TryCreate(resolveBase, href, out var abs) && abs.Scheme == Uri.UriSchemeHttps)
                {
                    if ((abs.Host.EndsWith("google.com", StringComparison.OrdinalIgnoreCase) || abs.Host.EndsWith("gstatic.com", StringComparison.OrdinalIgnoreCase)) &&
                        !baseUri.Host.EndsWith("google.com", StringComparison.OrdinalIgnoreCase))
                        continue;
                    urls.Add((rank, abs.ToString()));
                }
            }
        }
        catch { }
        return urls.OrderBy(u => u.Rank).Select(u => u.Url).Distinct().Take(4).ToList();
    }

    /// <summary>Выбирает лучший кадр (для .ico — максимального разрешения, не меньше minSize×minSize) и сохраняет в PNG.</summary>
    internal static byte[]? ToHighResPng(byte[] raw, int minSize = 32)
    {
        try
        {
            using var ms = new MemoryStream(raw, writable: false);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var best = decoder.Frames
                .Where(f => f.PixelWidth >= minSize && f.PixelHeight >= minSize)
                .OrderByDescending(f => Math.Min(f.PixelWidth, f.PixelHeight) <= 128 ? Math.Min(f.PixelWidth, f.PixelHeight) : 128)
                .ThenByDescending(f => f.Format.BitsPerPixel)
                .FirstOrDefault();
            if (best == null) return null;
            if (decoder is PngBitmapDecoder && decoder.Frames.Count == 1) return raw;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(best));
            using var outMs = new MemoryStream();
            enc.Save(outMs);
            return outMs.ToArray();
        }
        catch { return null; }
    }
    /// <summary>Значок приложения из каталога Microsoft Store (тот же, что показывает сам Store).</summary>
    private static async Task<string?> StoreIconCoreAsync(AppItem a, string fileName)
    {
        try
        {
            var cached = FindCachedIconFast(fileName);
            if (cached != null) return cached;

            byte[]? bytes;
            await WebIconGate.WaitAsync().ConfigureAwait(false);
            try
            {
                string? uri = null;
                var (json, _) = await SafeGetStringWithUriAsync($"https://displaycatalog.mp.microsoft.com/v7.0/products?bigIds={a.winget}&market=US&languages=en-us").ConfigureAwait(false);
                if (!string.IsNullOrEmpty(json))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("Products", out var prods) && prods.GetArrayLength() > 0)
                        {
                            foreach (var img in prods[0].GetProperty("LocalizedProperties")[0].GetProperty("Images").EnumerateArray())
                            {
                                var purpose = img.GetProperty("ImagePurpose").GetString();
                                if (purpose == "Logo" || (uri == null && purpose is "Tile" or "BoxArt" or "Icon" or "BrandedKeyArt")) uri = img.GetProperty("Uri").GetString();
                                if (uri == null) uri = img.GetProperty("Uri").GetString();
                                if (purpose == "Logo") break;
                            }
                        }
                    }
                    catch (JsonException) { }
                }
                // Некоторые карточки (например, Microsoft Teams) уже недоступны в displaycatalog,
                // но страница apps.microsoft.com ещё отдаёт официальный логотип в og:image.
                if (string.IsNullOrEmpty(uri) && !string.IsNullOrWhiteSpace(a.winget))
                    uri = await StorePageIconUriAsync(a.winget).ConfigureAwait(false);
                if (string.IsNullOrEmpty(uri)) return null;
                if (uri.StartsWith("//")) uri = "https:" + uri;
                if (!Uri.TryCreate(uri, UriKind.Absolute, out var imageUri) || imageUri.Scheme != Uri.UriSchemeHttps ||
                    !StoreImageHost(imageUri.Host)) return null;
                bytes = await SafeGetBytesAsync(uri + (uri.Contains('?') ? "&" : "?") + "w=64&h=64", u => StoreImageHost(u.Host)).ConfigureAwait(false);
            }
            finally { WebIconGate.Release(); }

            if (bytes == null || bytes.Length < 100) return null;
            var png = ToHighResPng(bytes, minSize: 16) ?? bytes;
            return await SaveCachedIconAsync(fileName, png).ConfigureAwait(false);
        }
        catch { return null; }
    }

    private static async Task<string?> StorePageIconUriAsync(string productId)
    {
        if (!Regex.IsMatch(productId, @"^[A-Za-z0-9]{10,16}$")) return null;
        var (html, _) = await SafeGetStringWithUriAsync($"https://apps.microsoft.com/detail/{productId}?hl=en-us&gl=US").ConfigureAwait(false);
        return StorePageIconUriFromHtml(html);
    }

    internal static string? StorePageIconUriFromHtml(string? html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        var tag = Regex.Match(html, @"<meta\b[^>]*\b(?:property|name)\s*=\s*[""']og:image[""'][^>]*>", RegexOptions.IgnoreCase);
        if (!tag.Success) return null;
        var content = Regex.Match(tag.Value, @"\bcontent\s*=\s*([""'])(.*?)\1", RegexOptions.IgnoreCase);
        if (!content.Success) return null;
        var uri = WebUtility.HtmlDecode(content.Groups[2].Value);
        return Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps ? uri : null;
    }

    internal static bool StoreImageHost(string host) => new[] { "microsoft.com", "s-microsoft.com", "microsoftstore.com", "xboxlive.com", "img-prod-cms-rt-microsoft-com.akamaized.net" }
        .Any(domain => string.Equals(host, domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));

    /// <summary>Есть ли на компьютере сам Microsoft Store (без него приложения не вернуть).</summary>
    /// <returns>true — есть, false — точно нет, null — не удалось проверить (ошибка или таймаут PowerShell).</returns>
    public static bool? StorePresent(bool force = false) =>
        StorePresentCore(
            force,
            static () => Sh.PS("try { if (Get-AppxPackage -Name Microsoft.WindowsStore -ErrorAction Stop) { 'MERNO_STORE_YES' } else { 'MERNO_STORE_NO' } } catch { 'MERNO_STORE_FAIL' }", 60_000),
            static () => Environment.TickCount64);

    internal static bool? StorePresentCore(bool force, Func<(int Code, string Output)> queryStore, Func<long> nowMs)
    {
        if (!force)
        {
            lock (AppxCacheLock)
            {
                long elapsed = nowMs() - _cachedUserAppxTick;
                if (_cachedUserAppx != null && elapsed >= 0 && elapsed < (long)AppxCacheTtl.TotalMilliseconds)
                    return _cachedUserAppx.Contains("Microsoft.WindowsStore");
            }
        }
        var (code, o) = queryStore();
        return StoreAnswer(code, o);
    }

    /// <summary>Разбор ответа StorePresent: «нет» только по явному MERNO_STORE_NO, ошибка/таймаут/пустой вывод — null.</summary>
    internal static bool? StoreAnswer(int code, string output)
    {
        if (code != 0) return null;
        var last = (output ?? "").Split('\n').Select(x => x.Trim()).LastOrDefault(x => x.Length > 0);
        return last == "MERNO_STORE_YES" ? true : last == "MERNO_STORE_NO" ? false : null;
    }

    /// <summary>Имена пакетов из Get-AppxPackage. ok = false, если нет маркера успеха последней строкой или имён ноль
    /// (на живой Windows пакетов всегда много): тогда пустой список значит «не удалось узнать», а не «приложений нет».</summary>
    internal static HashSet<string> AppxNames(int code, string output, out bool ok)
    {
        var lines = (output ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        var names = new HashSet<string>(lines.Where(x => !x.StartsWith("MERNO_APPX_")), StringComparer.OrdinalIgnoreCase);
        ok = code == 0 && lines.Count > 0 && lines[^1] == "MERNO_APPX_OK" && names.Count > 0;
        return names;
    }

    /// <summary>Переустановить Microsoft Store штатной командой Windows.</summary>
    public static bool InstallStore()
    {
        Log.Write("Устанавливаю Microsoft Store…"
);
        InvalidateAppxCache();
        Sh.Run(Sh.Sys32("wsreset.exe"), "-i", 600_000);
        // wsreset -i ставит Store в фоне — ждём до 3 минут
        for (int i = 0; i < 36; i++) { if (StorePresent(force: true) == true) { InvalidateAppxCache(); return true; } Thread.Sleep(5000); }
        return false;
    }
}

internal enum AppSearchStartKind
{
    Empty,
    TooShort,
    DuplicateInFlight,
    Started
}

internal readonly record struct AppSearchStartResult(AppSearchStartKind Kind, int Generation, string Query);

/// <summary>
/// Tracks interactive app-catalog search state independently from install queues:
/// ignores duplicate requests for the same in-flight query and immediately cancels
/// any superseded search when a new query or reset arrives.
/// </summary>
internal sealed class AppSearchCoordinator
{
    private readonly object _lock = new();
    private string? _activeQuery;
    private Action? _cancelActive;
    private int _generation;

    public string? ActiveQuery
    {
        get { lock (_lock) return _activeQuery; }
    }

    public int Generation
    {
        get { lock (_lock) return _generation; }
    }

    public AppSearchStartResult TryBegin(string? rawQuery, CancellationTokenSource runCts)
    {
        ArgumentNullException.ThrowIfNull(runCts);
        string q = (rawQuery ?? "").Trim();
        if (q.Length == 0)
        {
            CancelCurrent();
            return new AppSearchStartResult(AppSearchStartKind.Empty, Generation, "");
        }
        if (q.Length < 2)
            return new AppSearchStartResult(AppSearchStartKind.TooShort, Generation, q);

        Action? previousCancel;
        int gen;
        lock (_lock)
        {
            if (_cancelActive != null && string.Equals(_activeQuery, q, StringComparison.OrdinalIgnoreCase))
                return new AppSearchStartResult(AppSearchStartKind.DuplicateInFlight, _generation, q);

            previousCancel = _cancelActive;
            _activeQuery = q;
            gen = ++_generation;
            _cancelActive = () =>
            {
                try { runCts.Cancel(); }
                catch (ObjectDisposedException) { }
            };
        }

        previousCancel?.Invoke();
        return new AppSearchStartResult(AppSearchStartKind.Started, gen, q);
    }

    public bool IsCurrent(int generation)
    {
        lock (_lock) return _generation == generation;
    }

    public void CancelCurrent()
    {
        Action? previousCancel;
        lock (_lock)
        {
            _generation++;
            _activeQuery = null;
            previousCancel = _cancelActive;
            _cancelActive = null;
        }
        previousCancel?.Invoke();
    }

    public void Complete(int generation)
    {
        lock (_lock)
        {
            if (_generation != generation) return;
            _activeQuery = null;
            _cancelActive = null;
        }
    }
}

internal enum AppInstallItemState
{
    Idle,
    Queued,
    Installing
}

internal sealed record AppInstallEntry(string TargetId, AppItem App);

internal sealed record AppInstallEnqueueResult(List<AppInstallEntry> Added, int DuplicateCount, bool AlreadyRunning);

/// <summary>
/// Thread-safe live appendable queue for catalog app installations.
/// Deduplicates targets against both the currently installing app and pending queued apps,
/// supporting seamless live appending from single clicks and multi-select batches.
/// </summary>
internal sealed class AppInstallQueueState
{
    private readonly object _lock = new();
    private readonly List<AppInstallEntry> _pending = new();
    private readonly HashSet<string> _queuedIds = new(StringComparer.OrdinalIgnoreCase);
    private string? _activeTargetId;
    private bool _sessionRunning;

    public bool IsSessionRunning
    {
        get { lock (_lock) return _sessionRunning; }
    }

    public string? ActiveTargetId
    {
        get { lock (_lock) return _activeTargetId; }
    }

    public int PendingCount
    {
        get { lock (_lock) return _pending.Count; }
    }

    public AppInstallItemState GetState(string? targetId)
    {
        if (string.IsNullOrWhiteSpace(targetId)) return AppInstallItemState.Idle;
        string normalized = targetId.Trim();
        lock (_lock)
        {
            if (string.Equals(_activeTargetId, normalized, StringComparison.OrdinalIgnoreCase))
                return AppInstallItemState.Installing;
            if (_queuedIds.Contains(normalized))
                return AppInstallItemState.Queued;
            return AppInstallItemState.Idle;
        }
    }

    public AppInstallEnqueueResult Enqueue(IEnumerable<AppItem> items, Func<AppItem, string> targetIdSelector)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(targetIdSelector);

        var added = new List<AppInstallEntry>();
        int duplicates = 0;
        bool alreadyRunning;
        lock (_lock)
        {
            alreadyRunning = _sessionRunning;
            foreach (var app in items)
            {
                if (app == null) continue;
                string id = (targetIdSelector(app) ?? "").Trim();
                if (id.Length == 0) continue;
                if (string.Equals(_activeTargetId, id, StringComparison.OrdinalIgnoreCase) || !_queuedIds.Add(id))
                {
                    duplicates++;
                    continue;
                }
                var entry = new AppInstallEntry(id, app);
                _pending.Add(entry);
                added.Add(entry);
            }
        }
        return new AppInstallEnqueueResult(added, duplicates, alreadyRunning);
    }

    public bool TryBeginSession()
    {
        lock (_lock)
        {
            if (_sessionRunning || _pending.Count == 0) return false;
            _sessionRunning = true;
            return true;
        }
    }

    public List<string> SnapshotPendingNames()
    {
        lock (_lock) return _pending.Select(x => x.App.name).ToList();
    }

    public bool TryDequeueNext(out AppInstallEntry? entry)
    {
        lock (_lock)
        {
            if (_pending.Count == 0)
            {
                _activeTargetId = null;
                entry = null;
                return false;
            }
            entry = _pending[0];
            _pending.RemoveAt(0);
            _queuedIds.Remove(entry.TargetId);
            _activeTargetId = entry.TargetId;
            return true;
        }
    }

    public void CompleteActive()
    {
        lock (_lock) _activeTargetId = null;
    }

    public List<AppInstallEntry> ClearPending()
    {
        lock (_lock)
        {
            if (_pending.Count == 0) return new List<AppInstallEntry>();
            var removed = new List<AppInstallEntry>(_pending);
            _pending.Clear();
            _queuedIds.Clear();
            return removed;
        }
    }

    public bool TryEndSessionIfEmpty()
    {
        lock (_lock)
        {
            if (_pending.Count > 0) return false;
            _activeTargetId = null;
            _sessionRunning = false;
            return true;
        }
    }

    public void EndSession()
    {
        lock (_lock)
        {
            _activeTargetId = null;
            _sessionRunning = false;
        }
    }
}
