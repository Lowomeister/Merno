// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Merno.Core;

public record RegOp(string Hive, string Path, string Name, object Value, RegistryValueKind Kind = RegistryValueKind.DWord)
{
    public Func<SysInfo, bool>? Cond { get; init; }
    public bool Applicable(SysInfo? s) => Cond == null || s != null && Cond(s);
    public Func<SysInfo, object?>? ValueFor { get; init; }
    public object ExpectedValue(SysInfo? s) => ValueFor == null ? Value : ValueFor(s!) ?? Value;
    public int ClearBits { get; init; }
    internal static string ClearFlags(object? current, int bits)
    {
        if (!int.TryParse(current?.ToString(), out int flags) || flags < 0) throw new IOException("Не удалось прочитать текущие параметры специальных возможностей.");
        return (flags & ~bits).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}

public class Ctx
{
    internal static readonly TimeSpan AppxCacheTtl = TimeSpan.FromSeconds(60);
    private readonly object _appxLock = new();
    private long _appxCachedAtTick;
    private bool _hasAppxCache;

    public SysInfo? S;
    public HashSet<string> Appx = new(StringComparer.OrdinalIgnoreCase);
    public bool AppxKnown;
    public bool DefenderDisabled;

    internal static (bool Ok, bool RealTimeEnabled, bool TamperProtected) QueryDefenderStatus()
    {
        bool? rt = null, tamper = null;
        bool ok = Wmi.TryQuery("SELECT RealTimeProtectionEnabled, IsTamperProtected FROM MSFT_MpComputerStatus", row =>
        {
            rt ??= Wmi.Bool(row, "RealTimeProtectionEnabled");
            tamper ??= Wmi.Bool(row, "IsTamperProtected");
        }, @"root\Microsoft\Windows\Defender");
        if (ok && rt.HasValue && tamper.HasValue) return (true, rt.Value, tamper.Value);
        return (false, false, false);
    }

    public void InvalidateAppxCache()
    {
        lock (_appxLock)
        {
            _hasAppxCache = false;
            _appxCachedAtTick = 0;
        }
    }

    public void RefreshAppx(bool force = false) =>
        RefreshAppxCore(
            force,
            static () => Sh.PS(ProcessEnvironment.Elevated
                ? "Get-AppxPackage -AllUsers -ErrorAction Stop | ForEach-Object { $_.Name }"
                : "Get-AppxPackage -ErrorAction Stop | ForEach-Object { $_.Name }", 120_000),
            QueryDefenderStatus,
            static () => Environment.TickCount64);

    internal void RefreshAppxCore(
        bool force,
        Func<(int Code, string Output)> queryAppx,
        Func<(bool Ok, bool RealTimeEnabled, bool TamperProtected)> queryDefender,
        Func<long> nowMs)
    {
        bool useCache;
        lock (_appxLock)
        {
            long elapsed = nowMs() - _appxCachedAtTick;
            useCache = !force && _hasAppxCache && AppxKnown && elapsed >= 0 && elapsed < (long)AppxCacheTtl.TotalMilliseconds;
        }

        if (!useCache)
        {
            var (appxCode, o) = queryAppx();
            var parsed = new HashSet<string>(
                (o ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0),
                StringComparer.OrdinalIgnoreCase);
            lock (_appxLock)
            {
                AppxKnown = appxCode == 0;
                Appx = parsed;
                if (AppxKnown)
                {
                    _hasAppxCache = true;
                    _appxCachedAtTick = nowMs();
                }
                else
                {
                    _hasAppxCache = false;
                    _appxCachedAtTick = 0;
                }
            }
        }

        var def = queryDefender();
        DefenderDisabled = def.Ok && !def.RealTimeEnabled && !def.TamperProtected;
    }
    internal static bool DefenderIsDisabled(string status) => string.Equals(status?.Trim(), "False|False", StringComparison.OrdinalIgnoreCase);
    public bool HasAppx(params string[] names) => !AppxKnown || names.Any(n => Appx.Contains(n));
}

public class Tweak
{
    public string Id = "", Cat = "", Name = "", Desc = "", Hint = "";
    public bool Rec, Game, Min, Reboot;
    /// <summary>false — твик удаляет приложения, автоматически вернуть нельзя.</summary>
    public bool CanRevert = true;
    public int Risk; // 0 — безопасно, 1 — осторожно, 2 — риск
    /// <summary>Отдельное второе подтверждение перед включением (после общего «могут сломать Windows»). null — не нужно.</summary>
    public string? Confirm;
    public List<RegOp> Reg = new();
    public List<(string Svc, int Start)> Svc = new();
    public List<string> Tasks = new();
    /// <summary>Сначала Do, потом реестр/службы: vbs_off должен проверить UEFI-lock до записи.</summary>
    public bool DoFirst;
    public Func<SysInfo, bool>? Cond;
    public Func<Ctx, bool>? Test;
    public Action<Ctx>? Do;

    public bool Applicable(SysInfo? s) => Cond == null || (s != null && Cond(s));

    public bool IsApplied(Ctx? c) => IsAppliedCore(c, queryTaskXml: null);

    internal static (int Code, string Output) QueryTaskXml(string task) =>
        Sh.Run(Sh.Sys32("schtasks.exe"), $"/Query /TN \"{task}\" /XML", 20_000, quiet: true);

    internal static bool IsTaskXmlEnabled(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return false;
        try
        {
            var doc = XDocument.Parse(xml);
            var settings = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Settings");
            if (settings != null)
            {
                var enabled = settings.Elements().FirstOrDefault(e => e.Name.LocalName == "Enabled");
                if (enabled != null)
                    return !string.Equals(enabled.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
                return true; // Task Scheduler defaults Settings/Enabled to true when omitted.
            }
        }
        catch
        {
            // Fall back to substring check if XML is partial or malformed.
        }
        return !xml.Contains("<Enabled>false</Enabled>", StringComparison.OrdinalIgnoreCase);
    }

    private static (string FolderPath, string TaskName) SplitTaskPath(string taskPath)
    {
        string normalized = taskPath.Trim();
        if (!normalized.StartsWith('\\')) normalized = "\\" + normalized;
        int slash = normalized.LastIndexOf('\\');
        string folderPath = slash <= 0 ? "\\" : normalized[..slash];
        string taskName = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        return (folderPath, taskName);
    }

    /// <summary>
    /// Queries enabled state for multiple scheduled tasks over a single COM Schedule.Service connection.
    /// Value: true = enabled, false = disabled, null = task not found. Returns null per task if COM fails and caller should fall back.
    /// </summary>
    private static bool TryQueryTasksEnabledCom(IReadOnlyList<string> taskPaths, Dictionary<string, bool?> results)
    {
        object? svcObj = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null) return false;
            svcObj = Activator.CreateInstance(type);
            if (svcObj == null) return false;
            dynamic svc = svcObj;
            svc.Connect();

            foreach (var taskPath in taskPaths)
            {
                var (folderPath, taskName) = SplitTaskPath(taskPath);
                object? folderObj = null;
                object? taskObj = null;
                try
                {
                    folderObj = svc.GetFolder(folderPath);
                    if (folderObj == null) { results[taskPath] = null; continue; }
                    taskObj = ((dynamic)folderObj).GetTask(taskName);
                    if (taskObj == null) { results[taskPath] = null; continue; }
                    results[taskPath] = (bool)((dynamic)taskObj).Enabled;
                }
                catch (FileNotFoundException) { results[taskPath] = null; }
                catch (DirectoryNotFoundException) { results[taskPath] = null; }
                catch (COMException cex) when (cex.HResult == unchecked((int)0x80070002) || cex.HResult == unchecked((int)0x80070003))
                {
                    results[taskPath] = null;
                }
                catch
                {
                    // Unknown COM error for this task: let caller fall back to QueryTaskXml.
                }
                finally
                {
                    if (taskObj != null) try { Marshal.ReleaseComObject(taskObj); } catch { }
                    if (folderObj != null) try { Marshal.ReleaseComObject(folderObj); } catch { }
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (svcObj != null) try { Marshal.ReleaseComObject(svcObj); } catch { }
        }
    }

    private static bool TryDisableTaskCom(string taskPath)
    {
        object? svcObj = null;
        object? folderObj = null;
        object? taskObj = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null) return false;
            svcObj = Activator.CreateInstance(type);
            if (svcObj == null) return false;
            dynamic svc = svcObj;
            svc.Connect();
            var (folderPath, taskName) = SplitTaskPath(taskPath);
            folderObj = svc.GetFolder(folderPath);
            if (folderObj == null) return false;
            taskObj = ((dynamic)folderObj).GetTask(taskName);
            if (taskObj == null) return false;
            dynamic task = taskObj;
            task.Enabled = false;
            return !(bool)task.Enabled;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (taskObj != null) try { Marshal.ReleaseComObject(taskObj); } catch { }
            if (folderObj != null) try { Marshal.ReleaseComObject(folderObj); } catch { }
            if (svcObj != null) try { Marshal.ReleaseComObject(svcObj); } catch { }
        }
    }

    internal bool IsApplied(Ctx? c, Func<string, (int Code, string Output)> queryTaskXml) =>
        IsAppliedCore(c, queryTaskXml);

    private bool IsAppliedCore(Ctx? c, Func<string, (int Code, string Output)>? queryTaskXml)
    {
        try
        {
            if (!Applicable(c?.S)) return false;
            if (Test != null) return Test(c!);
            if (Reg.Count == 0 && Svc.Count == 0 && Tasks.Count == 0) return false;
            foreach (var r in Reg.Where(r => r.Applicable(c?.S)))
            {
                object? current = Core.Reg.Get(r.Hive, r.Path, r.Name);
                if (!Core.Reg.Equal(current, r.ClearBits == 0 ? r.ExpectedValue(c?.S) : RegOp.ClearFlags(current, r.ClearBits))) return false;
            }
            foreach (var (svc, start) in Svc)
            {
                var cur = Core.Reg.ServiceStart(svc);
                if (cur != null && cur != start) return false;
            }
            if (Tasks.Count > 0)
            {
                Dictionary<string, bool?>? comStates = null;
                if (queryTaskXml == null)
                {
                    comStates = new Dictionary<string, bool?>(Tasks.Count, StringComparer.OrdinalIgnoreCase);
                    TryQueryTasksEnabledCom(Tasks, comStates);
                }

                foreach (var task in Tasks)
                {
                    if (comStates != null && comStates.TryGetValue(task, out bool? enabled))
                    {
                        if (enabled == true) return false;
                        continue;
                    }
                    var (qc, xml) = (queryTaskXml ?? QueryTaskXml)(task);
                    if (qc != 0) continue;
                    if (IsTaskXmlEnabled(xml)) return false;
                }
            }
            return true;
        }
        catch { return false; }
    }

    public void Apply(Ctx c)
    {
        if (!Applicable(c.S)) throw new InvalidOperationException("Эта настройка не поддерживается текущей Windows.");
        if (IsApplied(c)) { Log.Skip($"Настройка «{Name}» уже применена"); return; }
        using var ownSession = Backup.Current == null ? Backup.Session() : null;
        Backup.CurrentTweak = Id;
        try { ApplyCore(c); }
        finally { Backup.CurrentTweak = null; }
    }

    void ApplyCore(Ctx c)
    {
        int failed = 0;
        if (DoFirst) Do?.Invoke(c);
        foreach (var r in Reg.Where(r => r.Applicable(c?.S))) if (!Core.Reg.Set(r.Hive, r.Path, r.Name,
            r.ClearBits == 0 ? r.ExpectedValue(c?.S) : RegOp.ClearFlags(Core.Reg.Get(r.Hive, r.Path, r.Name), r.ClearBits), r.Kind)) failed++;
        foreach (var (svc, start) in Svc) if (!Core.Reg.SetService(svc, start)) failed++;
        if (Tasks.Count > 0)
        {
            var comStates = new Dictionary<string, bool?>(Tasks.Count, StringComparer.OrdinalIgnoreCase);
            TryQueryTasksEnabledCom(Tasks, comStates);
            foreach (var t in Tasks)
            {
                bool isEnabled;
                if (comStates.TryGetValue(t, out bool? comEnabled))
                {
                    if (comEnabled != true) continue;
                    isEnabled = true;
                }
                else
                {
                    // XML-вид не зависит от языка Windows: запоминаем только задачи, которые были включены
                    var (qc, xml) = QueryTaskXml(t);
                    if (qc != 0 || !IsTaskXmlEnabled(xml)) continue;
                    isEnabled = true;
                }
                if (!isEnabled) continue;
                Backup.AddTask(t);
                if (!TryDisableTaskCom(t))
                {
                    var (code, _) = Sh.Run(Sh.Sys32("schtasks.exe"), $"/Change /TN \"{t}\" /Disable", 20_000);
                    if (code != 0) failed++;
                }
            }
        }
        if (!DoFirst) Do?.Invoke(c!);
        if (failed > 0)
        {
            // частично записанное откатывается как обычно, но применённым твик не считаем
            throw new IOException($"Настройка «{Name}» применена не полностью: не удалось изменить {failed} {SysInfo.Plural(failed, "параметр", "параметра", "параметров")}. Прежние значения сохранены для отката.");
        }
        // Некоторые Do-твики меняют не реестр, а состояние Windows: проверяем, что оно действительно изменилось.
        // Кэш списка приложений после удаления устарел — обновляем его принудительно до проверки.
        if (c != null && (Id == "widgets" || Id == "xbox_bar")) c.RefreshAppx(force: true);
        if (!IsApplied(c))
            throw new IOException($"Настройка «{Name}» не применилась: Windows оставила прежнее состояние. Прежние значения сохранены для отката.");
        var cur = Backup.Current;
        if (cur != null) lock (cur) { if (!cur.Tweaks.Contains(Id)) cur.Tweaks.Add(Id); }
    }
}

public static class Catalog
{
    const string CU = "HKCU", LM = "HKLM";
    const string ADV = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    const string CDM = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    const string MM = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
    internal static readonly string[] DebloatPackages = { "Microsoft.BingNews", "Microsoft.BingWeather", "Microsoft.BingSearch", "Microsoft.Getstarted",
                "Microsoft.MicrosoftSolitaireCollection", "Microsoft.People", "Microsoft.WindowsFeedbackHub", "Microsoft.WindowsMaps",
                "Microsoft.ZuneVideo", "Microsoft.MixedReality.Portal", "Microsoft.SkypeApp", "Microsoft.Microsoft3DViewer",
                "Microsoft.MicrosoftOfficeHub", "Microsoft.PowerAutomateDesktop", "Clipchamp.Clipchamp",
                "Microsoft.549981C3F5F10", "Microsoft.Windows.DevHome", "Microsoft.Copilot", "Microsoft.MicrosoftJournal",
                "*Disney*", "*TikTok*", "*Instagram*", "*Facebook*", "*CandyCrush*", "*king.com*", "*Netflix*",
                "*AmazonVideo*", "*Twitter*", "*LinkedIn*", "*Duolingo*" };
    const string DEF_RT = @"SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection";
    internal const string HP ="8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    const string CLASSIC = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32";
    static RegOp D(string h, string p, string n, long v) => new(h, p, n, v);
    static RegOp Str(string h, string p, string n, string v) => new(h, p, n, v, RegistryValueKind.String);
    const string USB_SUB = "2a737441-1930-4402-8d77-b2bebba308a3", USB_SET = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";
    const string PCIE_SUB = "501a4d13-42af-4429-9fd1-a8218c268e20", PCIE_SET = "ee12f906-d277-404b-b6da-e5fa1a576df5";

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        out uint acValueIndex);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static bool TryGetActiveSchemeGuid(out Guid scheme)
    {
        scheme = Guid.Empty;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    scheme = Marshal.PtrToStructure<Guid>(ptr);
                    return scheme != Guid.Empty;
                }
                finally { LocalFree(ptr); }
            }
        }
        catch { }
        return false;
    }

    /// <summary>Текущее значение параметра питания «от сети». Сначала через powrprof.dll (без запуска powercfg.exe).</summary>
    static int? PowerAc(string sub, string setting)
    {
        try
        {
            if (Guid.TryParse(sub, out Guid subGuid) &&
                Guid.TryParse(setting, out Guid setGuid) &&
                TryGetActiveSchemeGuid(out Guid schemeGuid) &&
                PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGuid, ref setGuid, out uint val) == 0)
            {
                return unchecked((int)val);
            }
        }
        catch { }

        var (code, o) = Sh.Run(Sh.Sys32("powercfg.exe"), $"/query SCHEME_CURRENT {sub} {setting}", 10_000);
        if (code != 0) return null;
        var m = System.Text.RegularExpressions.Regex.Match(o, "0x([0-9a-fA-F]{8})");
        return m.Success ? Convert.ToInt32(m.Groups[1].Value, 16) : null;
    }

    public static readonly string[] Categories =
        { "Производительность", "Игры", "Ввод", "Конфиденциальность", "Windows AI", "Интерфейс", "Удобство", "Проводник", "Службы", "Обновления", "Приложения", "Защита Windows" };

    /// <summary>Windows закрепила VBS в UEFI: реестр её не выключит.</summary>
    static bool VbsLocked() => Reg.Get(LM, @"SYSTEM\CurrentControlSet\Control\DeviceGuard", "Locked") is int locked && locked == 1;

    static string? ActiveScheme()
    {
        if (TryGetActiveSchemeGuid(out Guid g))
            return g.ToString("D");
        var (code, o) = Sh.Run(Sh.Sys32("powercfg.exe"), "/getactivescheme", 10_000);
        if (code != 0) return null;
        var m = System.Text.RegularExpressions.Regex.Match(o, "[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}");
        return m.Success && Guid.TryParseExact(m.Value, "D", out var guid) && guid != Guid.Empty ? guid.ToString("D") : null;
    }

    internal static (int Usb, int Pcie) ValidatePowerIndices(int? usb, int? pcie)
    {
        if (usb is not (0 or 1) || pcie is not (0 or 1 or 2))
            throw new IOException("Не удалось прочитать исходные настройки питания USB и PCI Express.");
        return (usb.Value, pcie.Value);
    }

    internal static void ApplyDevicePower(Func<string?> active, Func<string, string, int?> read,
        Action<string> save, Func<string, int> run)
    {
        var scheme = active() ?? throw new IOException("Не удалось определить активную схему питания.");
        var (usb, pcie) = ValidatePowerIndices(read(USB_SUB, USB_SET), read(PCIE_SUB, PCIE_SET));
        if (active() != scheme) throw new IOException("Схема питания изменилась во время проверки.");
        var changes = new[] { (Sub: USB_SUB, Set: USB_SET, Old: usb), (Sub: PCIE_SUB, Set: PCIE_SET, Old: pcie) }
            .Where(item => item.Old != 0).ToArray();
        if (changes.Length == 0) return;

        string Command(int index, int value) =>
            $"/setacvalueindex {scheme} {changes[index].Sub} {changes[index].Set} {value}";

        // Обе записи отката должны попасть на диск до первого вызова powercfg.
        for (int i = 0; i < changes.Length; i++) save(Command(i, changes[i].Old));
        int attempted = 0;
        try
        {
            for (int i = 0; i < changes.Length; i++)
            {
                if (active() != scheme) throw new IOException("Схема питания изменилась.");
                attempted++;
                if (run(Command(i, 0)) != 0)
                    throw new IOException("Windows не изменила настройку энергосбережения устройств.");
            }
            if (active() != scheme || run("/setactive SCHEME_CURRENT") != 0 || active() != scheme ||
                read(USB_SUB, USB_SET) != 0 || read(PCIE_SUB, PCIE_SET) != 0)
                throw new IOException("Не удалось подтвердить применение настроек питания USB и PCI Express.");
        }
        catch (Exception failure)
        {
            // Даже при ошибке powercfg запись могла пройти. Не активируем старую
            // схему поверх новой, если пользователь переключил её в другом окне.
            bool restored = true;
            for (int i = attempted - 1; i >= 0; i--)
            {
                try { restored &= run(Command(i, changes[i].Old)) == 0; }
                catch (Exception ex) { restored = false; Log.Warn($"Откат параметра питания: {ex.GetType().Name}"); }
            }
            try
            {
                if (attempted > 0 && active() == scheme)
                    restored &= run("/setactive SCHEME_CURRENT") == 0 &&
                        read(USB_SUB, USB_SET) == usb && read(PCIE_SUB, PCIE_SET) == pcie;
            }
            catch (Exception ex) { restored = false; Log.Warn($"Проверка отката питания: {ex.GetType().Name}"); }
            if (!restored)
                throw new IOException("Не удалось полностью вернуть параметры питания. Проверь «Откат изменений».", failure);
            throw;
        }
    }

    static void RemoveAppx(params string[] patterns) => RemoveAppxCore(true, patterns);
    /// <summary>Удаление только для текущего пользователя, без снятия подготовленных пакетов.</summary>
    static void RemoveAppxUser(params string[] patterns) => RemoveAppxCore(false, patterns);

    private const string CurrentUserAppxRepo = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    internal static bool MatchesAppxPattern(string packageName, string pattern)
    {
        if (string.IsNullOrEmpty(packageName) || string.IsNullOrEmpty(pattern)) return false;
        if (!pattern.Contains('*') && !pattern.Contains('?'))
            return string.Equals(packageName, pattern, StringComparison.OrdinalIgnoreCase);
        return FileSystemName.MatchesSimpleExpression(pattern, packageName, ignoreCase: true);
    }

    internal static bool MatchesAnyAppx(IEnumerable<string> installedNames, IReadOnlyList<string> patterns)
    {
        foreach (var pkg in installedNames)
        {
            for (int i = 0; i < patterns.Count; i++)
            {
                if (MatchesAppxPattern(pkg, patterns[i])) return true;
            }
        }
        return false;
    }

    private static bool TryReadCurrentUserAppxFromRegistry(out HashSet<string> names)
    {
        names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var repo = Registry.CurrentUser.OpenSubKey(CurrentUserAppxRepo);
            if (repo == null) return false;
            var subKeys = repo.GetSubKeyNames();
            if (subKeys.Length == 0) return false;
            foreach (var full in subKeys)
            {
                int us = full.IndexOf('_');
                if (us > 0) names.Add(full[..us]);
            }
            return names.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Быстрая проверка Appx-пакетов текущего пользователя без запуска PowerShell (кэш Ctx / HKCU AppModel).</summary>
    private static bool UserHasAppxFast(Ctx? c, params string[] patterns)
    {
        if (c != null && c.AppxKnown)
        {
            if (!ProcessEnvironment.Elevated)
                return MatchesAnyAppx(c.Appx, patterns);
            if (!MatchesAnyAppx(c.Appx, patterns))
                return false;
        }
        if (TryReadCurrentUserAppxFromRegistry(out var regNames))
            return MatchesAnyAppx(regNames, patterns);
        return UserHasAppx(patterns);
    }

    /// <summary>Есть ли хоть один из пакетов у текущего пользователя.</summary>
    static bool UserHasAppx(params string[] names)
    {
        var list = string.Join(",", names.Select(n => $"'{n}'"));
        var (code, o) = Sh.PS($"foreach ($a in @({list})) {{ if (Get-AppxPackage -Name $a -ErrorAction Stop) {{ 'YES'; break }} }}", 60_000);
        return code != 0 || o.Contains("YES");
    }

    static void RemoveAppxCore(bool allUsers, string[] patterns)
    {
        var list = string.Join(",", patterns.Select(p => $"'{p}'"));
        var script = allUsers ? $@"
$prov = Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue
foreach ($a in @({list})) {{
  Get-AppxPackage -AllUsers -Name $a -ErrorAction SilentlyContinue | ForEach-Object {{
    $n = $_.Name; $full = $_.PackageFullName
    try {{ Remove-AppxPackage -Package $full -AllUsers -ErrorAction Stop; ""OK $n"" }}
    catch {{ ""FAIL $n"" }} }}
  $prov | Where-Object DisplayName -like $a | ForEach-Object {{ Remove-AppxProvisionedPackage -Online -PackageName $_.PackageName -ErrorAction SilentlyContinue | Out-Null }}
}}" : $@"
foreach ($a in @({list})) {{
  Get-AppxPackage -Name $a -ErrorAction SilentlyContinue | ForEach-Object {{
    $n = $_.Name
    try {{ Remove-AppxPackage -Package $_.PackageFullName -ErrorAction Stop; ""OK $n"" }} catch {{ ""FAIL $n"" }} }}
}}";
        try
        {
            var (code, o) = Sh.PS(script.Replace("-ErrorAction SilentlyContinue", "-ErrorAction Stop"), 900_000);
            foreach (var line in o.Split('\n').Select(l => l.Trim()))
            {
                if (line.StartsWith("OK ")) Log.Write("    удалено: " + line[3..]);
                else if (line.StartsWith("FAIL ")) Log.Warn("    не получилось удалить: " + line[5..]);
            }
            if (code != 0 || o.Split('\n').Any(line => line.TrimStart().StartsWith("FAIL ")) || UserHasAppx(patterns))
                throw new IOException("Не все приложения удалось удалить. Подробности записаны в журнал.");
        }
        finally
        {
            Apps.InvalidateAppxCache();
        }
    }

    public static readonly HashSet<string> OrdinaryPresetIds = new(StringComparer.Ordinal)
    {
        "telemetry", "ads", "activity", "copilot", "delivery_opt",
        "menu_delay", "end_task", "file_ext", "this_pc", "no_auto_reboot"
    };

    // Питание, службы, запись экрана, доступность и параметры ввода меняются только вручную.
    public static readonly HashSet<string> GamingExtraPresetIds = new(StringComparer.Ordinal)
    {
        "gamemode", "windowed_opt"
    };

    public static List<Tweak> All()
    {
        var list = AllRaw();
        foreach (var t in list)
        {
            t.Rec = OrdinaryPresetIds.Contains(t.Id);
            t.Game = t.Rec || GamingExtraPresetIds.Contains(t.Id);
            t.Min = t.Rec;
        }
        return list;
    }

    private static List<Tweak> AllRaw() => new()
    {
        // ================= ПРОИЗВОДИТЕЛЬНОСТЬ =================
        new Tweak { Id="power_high", Cat="Производительность", Rec=true, Game=true,
            Name="Высокая производительность",
            Desc="Выбирает схему «Высокая производительность»: компьютер может тратить больше энергии и сильнее греться.",
            Hint="То же, что «Высокая производительность» в разделе «Электропитание». На ноутбуках не включается; поведение частоты зависит от процессора и настроек.",
            Cond = s => s.IsDesktop && s.HasHighPerformancePlan,
            Test = c => { var a = ActiveScheme() ?? ""; return a.Equals(HP, StringComparison.OrdinalIgnoreCase) || a.StartsWith("e9a42b02", StringComparison.OrdinalIgnoreCase); },
            Do = c => {
                var cur = ActiveScheme();
                Backup.SetPowerScheme(cur);
                var (rc, _) = Sh.Run(Sh.Sys32("powercfg.exe"), $"/setactive {HP}");
                if (rc != 0 || !string.Equals(ActiveScheme(), HP, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Windows не подтвердила смену схемы питания.");
            } },
        new Tweak { Id="usb_pcie_power", Cat="Производительность", Rec=true, Game=true,
            Name="Отключить энергосбережение USB и PCI Express",
            Desc="Устройства USB и PCI Express (например, видеокарта) не переводятся в режим энергосбережения.",
            Hint="Энергопотребление компьютера может немного вырасти.",
            Cond = s => s.IsDesktop,
            Test = c => PowerAc(USB_SUB, USB_SET) == 0 && PowerAc(PCIE_SUB, PCIE_SET) == 0,
            Do = c => ApplyDevicePower(ActiveScheme, PowerAc, Backup.AddPowerUndo,
                args => Sh.Run(Sh.Sys32("powercfg.exe"), args).Code) },
        new Tweak { Id="power_throttling", Cat="Производительность", Rec=true, Game=true,
            Name="Не урезать скорость фоновых программ",
            Desc="Отключает ограничение производительности фоновых задач для экономии энергии.",
            Hint="На ноутбуках не включается.",
            Cond = s => s.IsDesktop && s.Build >= 16299,
            Reg = { D(LM, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 1) } },
        new Tweak { Id="hibernate_off", Cat="Производительность", Rec=true, Min=true,
            Name="Отключить гибернацию и быстрый запуск",
            Desc="Удаляет файл гибернации; на системном диске может освободиться несколько ГБ.",
            Hint="Гибернация и быстрый запуск станут недоступны. Откат включает гибернацию, но не восстанавливает размер и тип файла.",
            Cond = s => s.IsDesktop && s.HasHibernationFile,
            Test = c => !File.Exists(System.IO.Path.Combine(System.IO.Path.GetPathRoot(Environment.SystemDirectory)!, "hiberfil.sys")),
            Do = c => {
                if (File.Exists(System.IO.Path.Combine(System.IO.Path.GetPathRoot(Environment.SystemDirectory)!, "hiberfil.sys")))
                    Backup.MarkHibernate();
                var (code, _) = Sh.Run(Sh.Sys32("powercfg.exe"), "/hibernate off");
                if (code != 0) throw new IOException("Windows не выключила гибернацию. Проверь журнал и попробуй ещё раз.");
            } },
        new Tweak { Id="mmcss", Cat="Производительность", Risk=1,
            Name="Приоритет для игр и мультимедиа",
            Desc="Меняет долю времени для фоновых задач и категорию планирования игр в MMCSS.",
            Hint="Действует только на игры и программы, которые сами просят Windows о таком приоритете. Прирост FPS не гарантируется, фоновые задачи могут работать медленнее.",
            Reg = { D(LM, MM, "SystemResponsiveness", 10),
                    D(LM, MM + @"\Tasks\Games", "GPU Priority", 8) with { Cond = s => false },
                    D(LM, MM + @"\Tasks\Games", "Priority", 6) with { Cond = s => false },
                    Str(LM, MM + @"\Tasks\Games", "Scheduling Category", "High") } },
        new Tweak { Id="ntfs_lastaccess", Cat="Производительность", Risk=1, Reboot=true,
            Name="Не записывать время открытия файлов",
            Desc="Windows не записывает, когда файл открывали в последний раз.",
            Hint="Некоторые программы резервного копирования и очистки опираются на эту дату. Ускорение не гарантируется.",
            Reg = { D(LM, @"SYSTEM\CurrentControlSet\Control\FileSystem", "NtfsDisableLastAccessUpdate", 0x80000001) } },
        new Tweak { Id="sysmain", Cat="Производительность", Risk=1,
            Name="Запускать SysMain только при необходимости",
            Desc="Служба SysMain заранее загружает частые программы в память. Она будет запускаться, только когда нужна.",
            Hint="Программы могут открываться чуть медленнее. Польза заметна не на каждом компьютере.",
            Cond = s => s.HasSysMain && s.SysDisk == "SSD" && s.RamGB >= 16,
            Svc = { ("SysMain", 3) } },
        new Tweak { Id="search_index", Cat="Производительность", Risk=1,
            Name="Отключить индексацию поиска",
            Desc="Поиск в меню «Пуск» и Проводнике станет медленнее.",
            Svc = { ("WSearch", 4) } },
        new Tweak { Id="vbs_off", Cat="Производительность", Risk=2, Reboot=true, DoFirst=true,
            Name="Отключить «Целостность памяти»",
            Desc="Снижает защиту системы. Некоторые античиты могут перестать работать.",
            Confirm="Снижает защиту системы: отключаются изоляция ядра и проверка целостности памяти. Некоторые античиты, игры и программы могут перестать работать.\n\nПродолжай, только если точно знаешь, зачем это нужно.",
            Test = c => !VbsLocked() &&
                        Reg.Equal(Reg.Get(LM, @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled"), 0) &&
                        Reg.Equal(Reg.Get(LM, @"SYSTEM\CurrentControlSet\Control\DeviceGuard", "EnableVirtualizationBasedSecurity"), 0),
            Reg = { D(LM, @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled", 0),
                    D(LM, @"SYSTEM\CurrentControlSet\Control\DeviceGuard", "EnableVirtualizationBasedSecurity", 0) },
            Do = c => {
                // если защита закреплена в UEFI (часто на ноутбуках и рабочих ПК), реестр её не выключит — говорим честно
                int vbsStatus = 0;
                Wmi.TryQuery("SELECT VirtualizationBasedSecurityStatus FROM Win32_DeviceGuard", row =>
                {
                    vbsStatus = Wmi.Int(row, "VirtualizationBasedSecurityStatus");
                }, @"root\Microsoft\Windows\DeviceGuard");
                if (VbsLocked())
                    throw new IOException("«Целостность памяти» закреплена в UEFI: Windows не даст её выключить отсюда. Выключи её в BIOS/UEFI или в «Безопасность Windows» → «Безопасность устройства».");
                if (vbsStatus == 2) Log.Write("    после перезагрузки «Целостность памяти» выключится");
            } },

        // ================= ИГРЫ =================
        new Tweak { Id="gamedvr_off", Cat="Игры", Rec=true, Game=true, Min=true,
            Name="Отключить фоновую запись игр",
            Desc="Windows перестанет записывать игры в фоне. Запись и снимки через Xbox Game Bar тоже выключатся.",
            Reg = { D(CU, @"System\GameConfigStore", "GameDVR_Enabled", 0),
                    D(CU, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0),
                    D(CU, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled", 0),
                    D(LM, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0)
                        with { Cond = s => s.HasManagedPolicies && s.Build >= 10240 && !s.IsWin11 } } },
        new Tweak { Id="gamemode", Cat="Игры", Rec=true, Game=true,
            Name="Включить игровой режим",
            Desc="Во время игры Windows уделяет игре больше внимания и меньше мешают фоновые задачи.",
            Cond = s => s.Build >= 15063,
            Reg = { D(CU, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1), D(CU, @"Software\Microsoft\GameBar", "AllowAutoGameMode", 1) } },
        new Tweak { Id="hags", Cat="Игры", Risk=1, Reboot=true,
            Name="Аппаратное планирование видеокарты",
            Desc="Меняет способ планирования работы видеокарты.",
            Hint="Работает, если видеокарта и драйвер это поддерживают: тогда в параметрах графики Windows есть такой пункт. Прирост FPS и снижение задержки не гарантируются.",
            Cond = s => s.Build >= 19041 && !s.IsVM && s.HagsSupported,
            Reg = { D(LM, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2) } },
        new Tweak { Id="windowed_opt", Cat="Игры", Rec=true, Game=true,
            Name="Оптимизация игр в оконном режиме",
            Desc="Оптимизирует вывод DirectX 10/11 в окне и без рамки.",
            Hint="Результат зависит от игры. После изменения перезапусти игру.",
            Cond = s => s.Build >= 22621,
            Test = c => (Reg.Get(CU, @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings")?.ToString() ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains("SwapEffectUpgradeEnable=1", StringComparer.Ordinal),
            Do = c => {
                var cur = Reg.Get(CU, @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings")?.ToString() ?? "";
                cur = System.Text.RegularExpressions.Regex.Replace(cur, @"(?:^|;)SwapEffectUpgradeEnable=\d+(?=;|$)", "").Trim(';');
                if (!Reg.Set(CU, @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings",
                    (cur.Length > 0 ? cur + ";" : "") + "SwapEffectUpgradeEnable=1;", RegistryValueKind.String))
                    throw new IOException("Не удалось сохранить оптимизацию игр в оконном режиме.");
            } },
        new Tweak { Id="sticky_keys", Cat="Игры", Rec=true, Game=true,
            Name="Отключить вызов залипания и связанных спецвозможностей клавишами",
            Desc="Убирает запуск по сочетаниям клавиш для залипания (5× Shift), фильтрации ввода и озвучивания переключений (Caps, Num, Scroll Lock).",
            Hint="Меняются горячие клавиши StickyKeys, Keyboard Response и ToggleKeys. Сами специальные возможности остаются доступны в «Параметрах».",
            // снимаем только бит HOTKEYACTIVE (0x4), включено ли залипание и остальные флаги не трогаем
            // https://learn.microsoft.com/windows/win32/api/winuser/ns-winuser-stickykeys
            Reg = { Str(CU, @"Control Panel\Accessibility\StickyKeys", "Flags", "506") with { ClearBits = 4 },
                    Str(CU, @"Control Panel\Accessibility\ToggleKeys", "Flags", "58") with { ClearBits = 4 },
                    Str(CU, @"Control Panel\Accessibility\Keyboard Response", "Flags", "122") with { ClearBits = 4 } } },

        // ================= ВВОД =================
        new Tweak { Id="mouse_accel", Cat="Ввод", Game=true,
            Name="Отключить ускорение курсора",
            Desc="Отключает ускорение курсора: перемещение мыши будет точнее повторяться указателем. Эффект проявится после повторного входа в Windows.",
            Hint="Заработает после повторного входа в Windows.",
            Reg = { Str(CU, @"Control Panel\Mouse", "MouseSpeed", "0"), Str(CU, @"Control Panel\Mouse", "MouseThreshold1", "0"), Str(CU, @"Control Panel\Mouse", "MouseThreshold2", "0") } },
        new Tweak { Id="mouse_speed_default", Cat="Ввод",
            Name="Средняя скорость курсора",
            Desc="Задаёт стандартную среднюю скорость указателя (значение 10 из 20, 6-е деление, 1:1 без программного масштабирования). Эффект проявится после повторного входа в Windows.",
            Hint="Заработает после повторного входа в Windows.",
            Reg = { Str(CU, @"Control Panel\Mouse", "MouseSensitivity", "10") } },
        new Tweak { Id="mouse_no_snap", Cat="Ввод",
            Name="Не переводить курсор на кнопку по умолчанию",
            Desc="Отключает автоматический перенос курсора на кнопку по умолчанию в диалоговых окнах Windows. Эффект проявится после повторного входа в Windows.",
            Hint="Заработает после повторного входа в Windows.",
            Reg = { Str(CU, @"Control Panel\Mouse", "SnapToDefaultButton", "0") } },

        // ================= КОНФИДЕНЦИАЛЬНОСТЬ =================
        new Tweak { Id="telemetry", Cat="Конфиденциальность", Rec=true, Game=true, Min=true,
            Name="Минимальная отправка данных в Microsoft",
            Desc="Задаёт минимальный объём диагностических данных, доступный в твоей редакции Windows, и отключает связанные службы и задачи.",
            Hint="Обязательные и служебные диагностические сведения всё равно могут отправляться. Доступный минимум зависит от редакции Windows.",
            Cond = s => s.HasManagedPolicies && s.Build >= 10240,
            Reg = { D(LM, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0)
                        with { ValueFor = s => s?.HasEnterprisePolicies == true ? 0 : 1 } },
            Svc = { ("DiagTrack", 4), ("dmwappushservice", 4) },
            Tasks = { @"\Microsoft\Windows\Application Experience\ProgramDataUpdater",
                      @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator",
                      @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip",
                      @"\Microsoft\Windows\Feedback\Siuf\DmClient",
                      @"\Microsoft\Windows\Feedback\Siuf\DmClientOnScenarioDownload" } },
        new Tweak { Id="ads", Cat="Конфиденциальность", Rec=true, Game=true, Min=true,
            Name="Отключить рекламные и рекомендательные блоки",
            Desc="Отключает предложения и подсказки в меню «Пуск», на экране блокировки, в Проводнике и в ряде уведомлений Windows.",
            Hint="Какие именно блоки скроются, зависит от версии и редакции Windows. Рекламу внутри отдельных приложений это не отключает.",
            Reg = { D(CU, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0),
                    D(CU, CDM, "SilentInstalledAppsEnabled", 0), D(CU, CDM, "SystemPaneSuggestionsEnabled", 0),
                    D(CU, CDM, "SoftLandingEnabled", 0), D(CU, CDM, "PreInstalledAppsEnabled", 0),
                    D(CU, CDM, "OemPreInstalledAppsEnabled", 0), D(CU, CDM, "RotatingLockScreenOverlayEnabled", 0),
                    D(CU, CDM, "SubscribedContent-338387Enabled", 0), D(CU, CDM, "SubscribedContent-338388Enabled", 0),
                    D(CU, CDM, "SubscribedContent-338389Enabled", 0), D(CU, CDM, "SubscribedContent-310093Enabled", 0),
                    D(CU, CDM, "SubscribedContent-353694Enabled", 0), D(CU, CDM, "SubscribedContent-353696Enabled", 0),
                    D(CU, ADV, "Start_IrisRecommendations", 0), D(CU, ADV, "ShowSyncProviderNotifications", 0),
                    D(CU, @"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0),
                    D(LM, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures", 1)
                        with { Cond = s => s.HasEnterprisePolicies && s.Build >= 14393 },
                    D(CU, @"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0) } },
        new Tweak { Id="bing", Cat="Конфиденциальность", Rec=true, Game=true, Min=true,
            Name="Не показывать веб-результаты в поиске Windows",
            Desc="Поиск в меню «Пуск» ищет только на компьютере, без результатов из интернета.",
            Hint="Работает только в редакциях «Корпоративная» и «Для образования». Интернет в браузерах и других программах не отключается.",
            Cond = s => s.HasEnterprisePolicies && s.Build >= 17134,
            Reg = { D(LM, @"SOFTWARE\Policies\Microsoft\Windows\Windows Search", "ConnectedSearchUseWeb", 0),
                    // эти значения больше не записываются (Cond = false), но остаются в каталоге, чтобы откат мог их вернуть
                    D(CU, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1) with { Cond = s => false },
                    D(CU, @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0) with { Cond = s => false } } },
        new Tweak { Id="activity", Cat="Конфиденциальность", Rec=true,
            Name="Не публиковать журнал действий Windows",
            Desc="Ограничивает журнал действий и его синхронизацию.",
            Cond = s => s.HasManagedPolicies && s.Build >= 16299,
            Reg = { D(LM, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", 0),
                    D(LM, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0),
                    D(LM, @"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0) } },
        new Tweak { Id="copilot", Cat="Конфиденциальность", Rec=true,
            Name="Отключить встроенный Copilot и снимки Recall",
            Desc="Выключает встроенную панель Copilot и снимки экрана Recall, если они есть в твоей Windows.",
            Hint="Отдельное приложение Copilot это не отключает. Recall бывает только в свежих версиях Windows 11.",
            Cond = s => s.SupportsLegacyCopilotPolicy || s.SupportsRecallPolicy,
            Reg = { D(CU, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1)
                        with { Cond = s => s.SupportsLegacyCopilotPolicy },
                    // в HKLM не записываем (политика документирована только для HKCU), но держим в каталоге, чтобы откат мог её вернуть
                    D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1)
                        with { Cond = s => false },
                    D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1)
                        with { Cond = s => s.SupportsRecallPolicy },
                    D(CU, ADV, "ShowCopilotButton", 0) with { Cond = s => false } } },
        new Tweak { Id="delivery_opt", Cat="Конфиденциальность", Rec=true, Game=true,
            Name="Не раздавать обновления другим компьютерам",
            Desc="Обновления Windows загружаются только с серверов Microsoft, без раздачи другим компьютерам в сети.",
            Cond = s => s.HasManagedPolicies && s.Build >= 10240,
            Reg = { D(LM, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0) } },

        // ================= WINDOWS AI =================
        new Tweak { Id="ai_recall_off", Cat="Windows AI",
            Name="Отключить Windows Recall",
            Desc="Запрещает снимки экрана и анализ истории работы в Windows Recall. Применяется через политики Windows (Policies).",
            Hint="Использует политики HKLM\\SOFTWARE\\Policies\\Microsoft\\Windows\\WindowsAI (DisableAIDataAnalysis и AllowRecallEnablement). Действует в поддерживаемых редакциях (Pro, Enterprise, Education) на свежих сборках Windows 11.",
            Cond = s => s.SupportsRecallPolicy,
            Reg = { D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1),
                    D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "AllowRecallEnablement", 0) } },
        new Tweak { Id="ai_click_to_do_off", Cat="Windows AI",
            Name="Отключить Click To Do",
            Desc="Отключает контекстную ИИ-панель Click To Do поверх экрана. Применяется через политики Windows (Policies).",
            Hint="Использует политику HKLM\\SOFTWARE\\Policies\\Microsoft\\Windows\\WindowsAI (DisableClickToDo). Действует в поддерживаемых редакциях (Pro, Enterprise, Education) на свежих сборках Windows 11.",
            Cond = s => s.SupportsRecallPolicy,
            Reg = { D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableClickToDo", 1) } },
        new Tweak { Id="ai_notepad_paint_off", Cat="Windows AI",
            Name="Отключить ИИ-функции в Блокноте и Paint",
            Desc="Отключает генерацию текста и изображений, Cocreator, генеративное заполнение и удаление фона с ИИ. Применяется через политики Windows (Policies).",
            Hint="Использует политики HKLM\\SOFTWARE\\Policies\\WindowsNotepad (DisableAIFeatures) и HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\Paint. Если установленные версии Блокнота или Paint не поддерживают часть параметров, они безопасно игнорируются.",
            Cond = s => s.IsWin11 && s.HasManagedPolicies,
            Reg = { D(LM, @"SOFTWARE\Policies\WindowsNotepad", "DisableAIFeatures", 1),
                    D(LM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint", "DisableCocreator", 1),
                    D(LM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint", "DisableGenerativeFill", 1),
                    D(LM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint", "DisableImageCreator", 1),
                    D(LM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint", "DisableGenerativeErase", 1),
                    D(LM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint", "DisableRemoveBackground", 1) } },
        new Tweak { Id="ai_agents_block_window", Cat="Windows AI",
            Name="Запретить ИИ-агентам читать содержимое окон",
            Desc="Ограничивает доступ встроенного ИИ-агента параметров Windows AI к данным окон. Применяется через политики Windows (Policies).",
            Hint="Использует политику HKLM\\SOFTWARE\\Policies\\Microsoft\\Windows\\WindowsAI (DisableSettingsAgent). Не блокирует сторонние приложения и расширения браузеров, которые сами снимают экран.",
            Cond = s => s.SupportsRecallPolicy,
            Reg = { D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableSettingsAgent", 1) } },

        // ================= ИНТЕРФЕЙС =================
        new Tweak { Id="classic_menu", Cat="Интерфейс", Rec=false,
            Name="Классическое меню правой кнопки мыши",
            Desc="Без «Показать дополнительные параметры».",
            Hint="Заработает после перезагрузки.",
            Cond = s => s.IsWin11,
            Test = c => Reg.KeyExists(CU, CLASSIC),
            Do = c => {
                if (!Reg.Set(CU, CLASSIC, "", "", RegistryValueKind.String)) throw new IOException("Не удалось изменить контекстное меню.");
            } },
        new Tweak { Id="menu_delay", Cat="Интерфейс", Rec=true, Min=true,
            Name="Уменьшить задержку появления меню",
            Desc="Уменьшает задержку открытия вложенных меню со стандартных 400 мс до 100 мс.",
            Reg = { Str(CU, @"Control Panel\Desktop", "MenuShowDelay", "100") } },
        new Tweak { Id="visual_fx", Cat="Интерфейс",
            Name="Уменьшить анимации окон и панели задач",
            Desc="Окна сворачиваются и разворачиваются без анимации, панель задач тоже без неё.",
            Hint="Заработает после повторного входа в Windows.",
            Reg = { D(CU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting", 3) with { Cond = s => false },
                    new RegOp(CU, @"Control Panel\Desktop", "UserPreferencesMask", new byte[] { 0x90, 0x12, 0x03, 0x80, 0x10, 0x00, 0x00, 0x00 }, RegistryValueKind.Binary) with { Cond = s => false },
                    Str(CU, @"Control Panel\Desktop\WindowMetrics", "MinAnimate", "0"),
                    D(CU, ADV, "TaskbarAnimations", 0) } },
        new Tweak { Id="transparency", Cat="Интерфейс",
            Name="Отключить прозрачность",
            Reg = { D(CU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0) } },
        new Tweak { Id="end_task", Cat="Интерфейс", Rec=true,
            Name="Пункт «Завершить задачу» на панели задач",
            Desc="Закрыть зависшую программу правым щелчком.",
            Cond = s => s.IsWin11 && s.Build >= 22631,
            Reg = { D(CU, ADV + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1) } },

        // ================= УДОБСТВО =================
        // file_ext и this_pc находятся ниже в категории «Проводник», mouse_accel — в «Игры».
        new Tweak { Id="conv_start_left", Cat="Удобство",
            Name="Кнопка «Пуск» слева",
            Desc="Как в Windows 10.",
            Cond = s => s.IsWin11,
            Reg = { D(CU, ADV, "TaskbarAl", 0) } },
        new Tweak { Id="conv_desktop_pc", Cat="Удобство",
            Name="Значок «Этот компьютер» на рабочем столе",
            Reg = { D(CU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel", "{20D04FE0-3AEA-1069-A2D8-08002B30309D}", 0),
                    D(CU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\ClassicStartMenu", "{20D04FE0-3AEA-1069-A2D8-08002B30309D}", 0) } },
        new Tweak { Id="conv_dark_theme", Cat="Удобство",
            Name="Тёмная тема Windows",
            Reg = { D(CU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0),
                    D(CU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) } },
        new Tweak { Id="conv_hide_search", Cat="Удобство",
            Name="Скрыть поиск на панели задач",
            Desc="Искать можно, открыв меню «Пуск».",
            Reg = { D(CU, @"Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode", 0) } },
        new Tweak { Id="conv_hide_taskview", Cat="Удобство",
            Name="Скрыть кнопку «Представление задач»",
            Desc="Win+Tab продолжит работать.",
            Reg = { D(CU, ADV, "ShowTaskViewButton", 0) } },

        // ================= ПРОВОДНИК =================
        new Tweak { Id="file_ext", Cat="Проводник", Rec=true, Min=true,
            Name="Показывать расширения файлов",
            Hint="Будет видно «документ.pdf» и «программа.exe». Проще распознать опасный файл, замаскированный под фото.",
            Reg = { D(CU, ADV, "HideFileExt", 0) } },
        new Tweak { Id="this_pc", Cat="Проводник", Rec=true,
            Name="Проводник открывается на «Этот компьютер»",
            Reg = { D(CU, ADV, "LaunchTo", 1) } },
        new Tweak { Id="no_recent", Cat="Проводник",
            Name="Не показывать недавние файлы",
            Reg = { D(CU, @"Software\Microsoft\Windows\CurrentVersion\Explorer", "ShowRecent", 0),
                    D(CU, @"Software\Microsoft\Windows\CurrentVersion\Explorer", "ShowFrequent", 0),
                    D(CU, ADV, "Start_TrackDocs", 0) } },
        new Tweak { Id="checkboxes", Cat="Проводник",
            Name="Галочки для выделения файлов",
            Reg = { D(CU, ADV, "AutoCheckSelect", 1) } },
        new Tweak { Id="hidden_files", Cat="Проводник",
            Name="Показывать скрытые файлы",
            Reg = { D(CU, ADV, "Hidden", 1) } },

        // ================= СЛУЖБЫ =================
        new Tweak { Id="svc_misc", Cat="Службы", Rec=true, Game=true,
            Name="Перевести часть системных служб в запуск вручную",
            Desc="Переводит на запуск вручную службы карт, факса, геолокации, отчётов об ошибках, общего доступа к медиатеке, телефонии и родительского контроля; демо-режим магазина отключается.",
            Hint="Если пользуешься картами, геолокацией, факсом, телефонией, общим доступом к медиатеке или родительским контролем, эти функции могут запускаться с задержкой или потребовать ручного включения.",
            Svc = { ("MapsBroker", 3), ("RetailDemo", 4), ("Fax", 3), ("WerSvc", 3), ("lfsvc", 3), ("WMPNetworkSvc", 3), ("PhoneSvc", 3), ("WpcMonSvc", 3) } },
        new Tweak { Id="remote_reg", Cat="Службы", Rec=true, Game=true, Min=true,
            Name="Отключить удалённый доступ к реестру",
            Desc="Другие компьютеры в сети не смогут читать и менять реестр этого компьютера.",
            Svc = { ("RemoteRegistry", 4) } },
        new Tweak { Id="print_off", Cat="Службы", Risk=1,
            Name="Отключить печать",
            Desc="Только если нет принтера. Печать в PDF тоже перестанет работать.",
            Svc = { ("Spooler", 4) } },

        // ================= ОБНОВЛЕНИЯ =================
        new Tweak { Id="no_auto_reboot", Cat="Обновления", Rec=true, Game=true, Min=true,
            Name="Не перезагружать при плановой установке обновлений",
            Desc="Пока ты работаешь за ПК, Windows не перезагрузит его сама после установки обновлений.",
            Hint="Действует, когда в политиках Windows настроена установка обновлений по расписанию. Перезагрузку, которую ты назначил сам, Windows выполнит.",
            Cond = s => s.HasManagedPolicies && s.Build >= 10240 &&
                Reg.Equal(Reg.Get(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "AUOptions"), 4),
            Reg = { D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoRebootWithLoggedOnUsers", 1) } },
        new Tweak { Id="no_driver_wu", Cat="Обновления", Risk=1,
            Name="Не обновлять драйверы через Центр обновления Windows",
            Desc="Обновлять драйверы придётся вручную. Другие способы установки эта настройка не блокирует.",
            Cond = s => s.HasManagedPolicies && s.Build >= 14393,
            Reg = { D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", 1) } },
        new Tweak { Id="defer_feature", Cat="Обновления", Risk=1,
            Name="Откладывать крупные обновления функций (до 365 дней)",
            Desc="Откладывает получение крупных новых версий до 365 дней; обновления безопасности устанавливаются как обычно, когда это поддерживает редакция.",
            Hint="Применимость политики зависит от версии и редакции Windows. Это не гарантирует отсутствие ошибок в отложенном обновлении.",
            Cond = s => s.HasManagedPolicies && s.Build >= 14393,
            Reg = { D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "DeferFeatureUpdates", 1),
                    D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "DeferFeatureUpdatesPeriodInDays", 365) } },
        new Tweak { Id="defer_quality_4d", Cat="Обновления", Risk=1,
            Name="Откладывать обновления безопасности и качества на 4 дня",
            Desc="Откладывает ежемесячные исправления безопасности и качества на 4 дня без отключения Центра обновления. Применяется через политики Windows (Policies).",
            Hint="Использует политики HKLM\\SOFTWARE\\Policies\\Microsoft\\Windows\\WindowsUpdate (DeferQualityUpdates и DeferQualityUpdatesPeriodInDays = 4). Помогает переждать первые дни после выхода проблемных патчей, но свежие исправления уязвимостей тоже придут на 4 дня позже.",
            Cond = s => s.HasManagedPolicies && s.Build >= 14393,
            Reg = { D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "DeferQualityUpdates", 1),
                    D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "DeferQualityUpdatesPeriodInDays", 4) } },

        // ================= ЗАЩИТА WINDOWS (только вручную, мастер не трогает) =================
        new Tweak { Id="wpbt_block", Cat="Защита Windows", Risk=1, Reboot=true,
            Name="Заблокировать WPBT (тихую установку ПО от производителя)",
            Desc="Запрещает Windows автоматически ставить программы, зашитые в материнскую плату при загрузке.",
            Hint="Меняет параметр HKLM\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\DisableWpbtExecution (значение 1). Не включай, если нужна встроенная защита ноутбука или фирменные утилиты. Действует после перезагрузки.",
            Reg = { D(LM, @"SYSTEM\CurrentControlSet\Control\Session Manager", "DisableWpbtExecution", 1) } },
        new Tweak { Id="defender_off", Cat="Защита Windows", Risk=2, Reboot=true,
            Name="Отключить Защитник Windows (Microsoft Defender)",
            Desc="Выключает встроенную защиту от вирусов в реальном времени.",
            Confirm="Компьютер останется без встроенной защиты от вирусов: Защитник Windows перестанет проверять файлы, загрузки и программы. Включайте, только если у тебя установлен другой антивирус.",
            Hint="Компьютер останется без встроенной защиты от вирусов. Если Windows не даст выключить, Merno откроет нужное окно. Выключи в нём «Защиту от подделки» и попробуй ещё раз.",
            Test = c => c.DefenderDisabled,
            Do = c => {
                var def = Ctx.QueryDefenderStatus();
                if (!def.Ok)
                    throw new IOException("Не удалось определить состояние Защитника Windows. Изменения не внесены.");
                bool wasOff = !def.RealTimeEnabled;
                bool tamper = def.TamperProtected;
                if (tamper)
                {
                    c.DefenderDisabled = false;
                    Sh.Open("windowsdefender://threatsettings");
                    throw new IOException("Включена «Защита от подделки», поэтому Windows не даёт выключить Защитник. Выключи её в открывшемся окне и нажми ещё раз. Пока ничего не изменено.");
                }
                Backup.RecordDefender();
                // политики пишем и когда уже выключен — чтобы Защитник не включился сам
                foreach (var r in new[] {
                    D(LM, DEF_RT, "DisableRealtimeMonitoring", 1), D(LM, DEF_RT, "DisableBehaviorMonitoring", 1),
                    D(LM, DEF_RT, "DisableOnAccessProtection", 1), D(LM, DEF_RT, "DisableScanOnRealtimeEnable", 1),
                    D(LM, DEF_RT, "DisableIOAVProtection", 1),
                    D(LM, @"SOFTWARE\Policies\Microsoft\Windows Defender\Spynet", "SpynetReporting", 0),
                    D(LM, @"SOFTWARE\Policies\Microsoft\Windows Defender\Spynet", "SubmitSamplesConsent", 2) })
                    if (!Reg.Set(r.Hive, r.Path, r.Name, r.Value, r.Kind)) throw new IOException("Не удалось сохранить политику Защитника. Исходное состояние сохранено для отката.");
                if (wasOff) { c.DefenderDisabled = true; Log.Ok("Защитник Windows уже выключен."); return; }
                var (defCode, defOut) = Sh.PS("Set-MpPreference -DisableRealtimeMonitoring $true -DisableBehaviorMonitoring $true -DisableIOAVProtection $true -MAPSReporting 0 -SubmitSamplesConsent 2 -ErrorAction Stop", 60_000);
                if (defCode != 0) Log.Skip("Set-MpPreference: " + (string.IsNullOrWhiteSpace(defOut) ? $"код {defCode}" : defOut));
                var after = Ctx.QueryDefenderStatus();
                c.DefenderDisabled = after.Ok && !after.RealTimeEnabled;
                if (c.DefenderDisabled) Log.Ok("Защитник Windows выключен.");
                else throw new IOException("Windows не дала выключить Защитник. Исходное состояние сохранено для отката.");
            } },
        new Tweak { Id="uac_quiet", Cat="Защита Windows", Risk=2,
            Name="Отключить запрос прав администратора (UAC)",
            Desc="Любая программа сможет получать права администратора и менять систему без твоего согласия.",
            Hint="Контроль учётных записей (UAC) перестанет показывать окно «Разрешить этому приложению вносить изменения на вашем устройстве?».",
            Confirm="Любая программа, включая вредоносную, сможет получить права администратора без твоего разрешения: менять системные настройки, отключать защиту и устанавливать программы. Окно подтверждения больше не появится.",
            Reg = { D(LM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "ConsentPromptBehaviorAdmin", 0),
                    D(LM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "PromptOnSecureDesktop", 0) } },
        new Tweak { Id="smartscreen_off", Cat="Защита Windows", Risk=2,
            Name="Отключить предупреждения об опасных файлах и сайтах (SmartScreen)",
            Desc="Выключает проверку репутации скачанных файлов в Проводнике и сайтов в Microsoft Edge.",
            Hint="Меняет политики Проводника и Microsoft Edge. Антивирус и проверки других браузеров этой настройкой не отключаются.",
            Confirm="Windows перестанет предупреждать о незнакомых и потенциально опасных файлах из интернета, а также о вредоносных сайтах в Microsoft Edge. Поддельную программу можно будет запустить без предупреждения.",
            Cond = s => s.HasManagedPolicies && s.Build >= 15063,
            Reg = { D(LM, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableSmartScreen", 0),
                    Str(LM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "SmartScreenEnabled", "Off") with { Cond = s => false },
                    D(CU, @"Software\Microsoft\Windows\CurrentVersion\AppHost", "EnableWebContentEvaluation", 0) with { Cond = s => false },
                    D(LM, @"SOFTWARE\Policies\Microsoft\Edge", "SmartScreenEnabled", 0) } },
        new Tweak { Id="edge_remove", Cat="Защита Windows", Risk=2, CanRevert=false,
            Name="Удалить Microsoft Edge",
            Desc="Сначала установи другой браузер. Кнопкой отката вернуть нельзя.",
            Hint="Пароли и закладки заранее перенеси в новый браузер. Могут перестать работать виджеты, новый Outlook и Teams. После крупного обновления Windows браузер может установиться снова. Вернуть его можно вручную с официального сайта Microsoft.",
            Test = c => !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"))
                     && !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe")),
            Do = c => {
                // системные папки берём у Windows и передаём в скрипт готовыми: переменные окружения ($env:ProgramFiles и т. п.)
                // пользователь может переопределить, и setup.exe запустился бы с правами администратора из его папки
                static string Q(string s) => "'" + Sh.Esc(s) + "'";
                string head = $"$pf86 = {Q(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86))}; " +
                              $"$pf = {Q(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))}; " +
                              $"$sr = {Q(Environment.GetFolderPath(Environment.SpecialFolder.Windows))}; " +
                              $"$pd = {Q(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData))}; " +
                              $"$publicDesktop = {Q(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory))}; " +
                              $"$userDesktop = {Q(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))}; " +
                              $"$appdata = {Q(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))}\n";
                var (code, o) = Sh.PS(head + @"$ErrorActionPreference='SilentlyContinue'
Get-Process msedge,MicrosoftEdgeUpdate,widgets | Stop-Process -Force
New-Item 'HKLM:\SOFTWARE\Microsoft\EdgeUpdate' -Force | Out-Null
Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\EdgeUpdate' -Name DoNotUpdateToEdgeWithChromium -Value 1 -Type DWord
$stub = ""$sr\SystemApps\Microsoft.MicrosoftEdge_8wekyb3d8bbwe""
New-Item $stub -ItemType Directory -Force | Out-Null
$madeStub = -not (Test-Path ""$stub\MicrosoftEdge.exe"")
if ($madeStub) { New-Item ""$stub\MicrosoftEdge.exe"" -ItemType File -Force | Out-Null }
New-Item 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdateDev' -Force | Out-Null
Set-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdateDev' -Name AllowUninstall -Value 1 -Type DWord
foreach ($root in ""$pf86\Microsoft\Edge\Application"", ""$pf\Microsoft\Edge\Application"") {
  Get-ChildItem ""$root\*\Installer\setup.exe"" | ForEach-Object { Start-Process $_.FullName '--uninstall --system-level --force-uninstall --verbose-logging' -Wait }
}
if ($madeStub) { Remove-Item ""$stub\MicrosoftEdge.exe"" -Force }
Get-AppxPackage -AllUsers *MicrosoftEdge* | Where-Object { $_.Name -notlike '*WebView*' -and $_.NonRemovable -eq $false } | Remove-AppxPackage -AllUsers
Remove-Item ""$publicDesktop\Microsoft Edge.lnk"", ""$pd\Microsoft\Windows\Start Menu\Programs\Microsoft Edge.lnk"", ""$userDesktop\Microsoft Edge.lnk"" -Force
Remove-Item ""$appdata\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\Microsoft Edge.lnk"" -Force
if ((Test-Path ""$pf86\Microsoft\Edge\Application\msedge.exe"") -or (Test-Path ""$pf\Microsoft\Edge\Application\msedge.exe"")) { 'FAIL' } else { 'OK' }", 600_000);
                if (code != 0 || !o.TrimEnd().EndsWith("OK", StringComparison.Ordinal) || o.Contains("FAIL"))
                {
                    c?.InvalidateAppxCache();
                    Apps.InvalidateAppxCache();
                    throw new IOException("Удаление Edge не подтверждено. Проверь журнал и повтори после перезагрузки.");
                }
                c?.InvalidateAppxCache();
                Apps.InvalidateAppxCache();
                Log.Ok("Edge удалён.");
            } },

        // ================= ПРИЛОЖЕНИЯ =================
        new Tweak { Id="debloat", Cat="Приложения", Rec=false, Risk=1, Game=true, CanRevert=false,
            Name="Удалить часть встроенных и промо-приложений",
            Desc="Удаляет предустановленные новости, погоду, карты, видеоредактор, ИИ-приложения, игры и соцсети. Вернуть кнопкой отката нельзя.",
            Hint="Удаляются приложения из категорий: новости и погода, карты, советы и отзывы, 3D и смешанная реальность, встроенные утилиты (Power Automate, Dev Home, Journal, Clipchamp, Copilot), старые пакеты (если установлены), а также предустановленные игры и соцсети. Калькулятор, «Фотографии», «Блокнот» и Microsoft Store остаются. Вернуть удалённое можно только вручную, и не все приложения есть в Microsoft Store.",
            // удаляем только у текущего пользователя, поэтому и проверяем только его (у -AllUsers пакеты остаются «подготовленными»)
            Test = c => !UserHasAppxFast(c, DebloatPackages),
            Do = c => { try { RemoveAppxUser(DebloatPackages); } finally { c?.InvalidateAppxCache(); } } },
        new Tweak { Id="widgets", Cat="Приложения", Rec=false, Game=true, CanRevert=false,
            Name="Удалить панель виджетов",
            Desc="Удаляет пакет виджетов с погодой и новостями. Вернуть кнопкой отката нельзя, только вручную из Microsoft Store.",
            Cond = s => s.IsWin11,
            Test = c => !c.HasAppx("MicrosoftWindows.Client.WebExperience"),
            Do = c => { try { RemoveAppx("MicrosoftWindows.Client.WebExperience"); } finally { c?.InvalidateAppxCache(); } } },
        new Tweak { Id="xbox_bar", Cat="Приложения", CanRevert=false,
            Name="Удалить Xbox Game Bar",
            Desc="Удаляет панель Win+G. Приложение Xbox и Game Pass остаются. Вернуть кнопкой отката нельзя.",
            Test = c => !c.HasAppx("Microsoft.XboxGamingOverlay"),
            Do = c => { try { RemoveAppx("Microsoft.XboxGamingOverlay"); } finally { c?.InvalidateAppxCache(); } } },
        new Tweak { Id="onedrive", Cat="Приложения", Risk=1, CanRevert=false,
            Name="Удалить OneDrive",
            Desc="Файлы, которые хранятся только в облаке, станут недоступны. Вернуть кнопкой отката нельзя.",
            Hint="Сначала сохрани нужные файлы на компьютер. При необходимости OneDrive можно установить вручную с сайта Microsoft.",
            Test = c => !File.Exists(Path.Combine(CleanupPaths.Profile, @"AppData\Local\Microsoft\OneDrive\OneDrive.exe"))
                        && !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft OneDrive\OneDrive.exe")),
            Do = c => {
                Sh.Run(Sh.Sys32("taskkill.exe"), "/f /im OneDrive.exe", 10_000);
                // SysWOW64 — у Windows (SystemX86), не из %SystemRoot%: переменную пользователь может переопределить
                foreach (var p in new[] { Sh.Sys32("OneDriveSetup.exe"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "OneDriveSetup.exe") })
                    if (File.Exists(p)) { Sh.Run(p, "/uninstall", 300_000); break; }
                Sh.Run(Apps.Exe, "uninstall --id Microsoft.OneDrive --silent --accept-source-agreements", 300_000);
                if (File.Exists(Path.Combine(CleanupPaths.Profile, @"AppData\Local\Microsoft\OneDrive\OneDrive.exe")) ||
                    File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft OneDrive\OneDrive.exe")))
                    throw new IOException("OneDrive остался на компьютере. Удаление не завершено.");
            } },
    };

    /// <summary>«Значения нет» — так Windows и стоит по умолчанию.</summary>
    internal static readonly object Absent = new();

    /// <summary>
    /// Значения Windows по умолчанию для настроек вне Policies — чтобы выключить настройку, включённую до Merno
    /// или в самой Windows (копии «как было» тогда нет). Только то, что одинаково на всех компьютерах:
    /// VBS, HAGS и залипание клавиш зависят от железа и прежних настроек — их здесь нет намеренно.
    /// </summary>
    static readonly Dictionary<string, object> WinDefaults = new(StringComparer.OrdinalIgnoreCase)
    {
        [K(LM, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff")] = Absent,
        [K(LM, MM, "SystemResponsiveness")] = 20L,
        [K(LM, MM + @"\Tasks\Games", "Scheduling Category")] = "Medium",
        [K(LM, @"SYSTEM\CurrentControlSet\Control\FileSystem", "NtfsDisableLastAccessUpdate")] = 0x80000002L,
        [K(CU, @"System\GameConfigStore", "GameDVR_Enabled")] = 1L,
        [K(CU, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled")] = Absent,
        [K(CU, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled")] = Absent,
        [K(CU, @"Software\Microsoft\GameBar", "AutoGameModeEnabled")] = Absent,
        [K(CU, @"Software\Microsoft\GameBar", "AllowAutoGameMode")] = Absent,
        [K(CU, @"Control Panel\Mouse", "MouseSpeed")] = "1",
        [K(CU, @"Control Panel\Mouse", "MouseThreshold1")] = "6",
        [K(CU, @"Control Panel\Mouse", "MouseThreshold2")] = "10",
        [K(CU, @"Control Panel\Mouse", "MouseSensitivity")] = "10",
        [K(CU, @"Control Panel\Mouse", "SnapToDefaultButton")] = "0",
        [K(CU, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled")] = 1L,
        [K(CU, CDM, "SilentInstalledAppsEnabled")] = 1L,
        [K(CU, CDM, "SystemPaneSuggestionsEnabled")] = 1L,
        [K(CU, CDM, "SoftLandingEnabled")] = 1L,
        [K(CU, CDM, "PreInstalledAppsEnabled")] = 1L,
        [K(CU, CDM, "OemPreInstalledAppsEnabled")] = 1L,
        [K(CU, CDM, "RotatingLockScreenOverlayEnabled")] = 1L,
        [K(CU, CDM, "SubscribedContent-338387Enabled")] = 1L,
        [K(CU, CDM, "SubscribedContent-338388Enabled")] = 1L,
        [K(CU, CDM, "SubscribedContent-338389Enabled")] = 1L,
        [K(CU, CDM, "SubscribedContent-310093Enabled")] = 1L,
        [K(CU, CDM, "SubscribedContent-353694Enabled")] = 1L,
        [K(CU, CDM, "SubscribedContent-353696Enabled")] = 1L,
        [K(CU, ADV, "Start_IrisRecommendations")] = Absent,
        [K(CU, ADV, "ShowSyncProviderNotifications")] = Absent,
        [K(CU, @"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled")] = Absent,
        [K(CU, @"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod")] = Absent,
        [K(CU, @"Control Panel\Desktop", "MenuShowDelay")] = "400",
        [K(CU, @"Control Panel\Desktop\WindowMetrics", "MinAnimate")] = "1",
        [K(CU, ADV, "TaskbarAnimations")] = 1L,
        [K(CU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency")] = 1L,
        [K(CU, ADV + @"\TaskbarDeveloperSettings", "TaskbarEndTask")] = Absent,
        [K(CU, ADV, "TaskbarAl")] = Absent,
        [K(CU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel", "{20D04FE0-3AEA-1069-A2D8-08002B30309D}")] = Absent,
        [K(CU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\ClassicStartMenu", "{20D04FE0-3AEA-1069-A2D8-08002B30309D}")] = Absent,
        [K(CU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme")] = 1L,
        [K(CU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme")] = 1L,
        [K(CU, @"Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode")] = Absent,
        [K(CU, ADV, "ShowTaskViewButton")] = Absent,
        [K(CU, ADV, "HideFileExt")] = 1L,
        [K(CU, ADV, "LaunchTo")] = Absent,
        [K(CU, @"Software\Microsoft\Windows\CurrentVersion\Explorer", "ShowRecent")] = Absent,
        [K(CU, @"Software\Microsoft\Windows\CurrentVersion\Explorer", "ShowFrequent")] = Absent,
        [K(CU, ADV, "Start_TrackDocs")] = Absent,
        [K(CU, ADV, "AutoCheckSelect")] = 0L,
        [K(CU, ADV, "Hidden")] = 2L,
        [K(LM, @"SYSTEM\CurrentControlSet\Control\Session Manager", "DisableWpbtExecution")] = Absent,
    };
    static string K(string hive, string path, string name) => hive + "|" + path + "|" + name;

    /// <summary>
    /// Как вернуть настройку к виду Windows по умолчанию: (параметр, значение; Absent — удалить значение).
    /// null — нельзя: у настройки есть службы, задачи или своё действие, либо значение по умолчанию неизвестно.
    /// Политики (…\Policies\…) по умолчанию не заданы — их значение просто удаляется.
    /// </summary>
    public static List<(RegOp Op, object? Value)>? DefaultsPlan(Tweak t, SysInfo? s)
    {
        if (t == null || !t.CanRevert || t.Do != null || t.Svc.Count > 0 || t.Tasks.Count > 0) return null;
        var plan = new List<(RegOp, object?)>();
        foreach (var op in t.Reg.Where(o => o.Applicable(s)))
        {
            if (op.ClearBits != 0) return null;
            if (op.Path.Contains(@"\Policies\", StringComparison.OrdinalIgnoreCase)) plan.Add((op, Absent));
            else if (WinDefaults.TryGetValue(K(op.Hive, op.Path, op.Name), out var v)) plan.Add((op, v));
            else return null;
        }
        return plan.Count > 0 ? plan : null;
    }

    public static IEnumerable<string> Preset(string name, List<Tweak> all) => name switch
    {
        "gaming" => all.Where(t => t.Game && t.CanRevert && t.Risk < 2).Select(t => t.Id),
        "minimal" => all.Where(t => t.Rec && t.CanRevert && t.Risk == 0).Select(t => t.Id),
        _ => all.Where(t => t.Rec && t.CanRevert && t.Risk == 0).Select(t => t.Id)
    };
}
