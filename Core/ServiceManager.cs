// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Merno.Core;

public enum ServiceOrigin { Windows, ThirdParty }

public enum ServiceAdviceKind { SafeToDisable, Optional, Critical, Unknown }

public enum ServiceRunState { Stopped, Running, Paused, StartPending, StopPending, Unknown }

public enum ServiceStartupType
{
    Boot = 0,
    System = 1,
    Automatic = 2,
    Manual = 3,
    Disabled = 4,
    AutomaticDelayed = 5,
    Unknown = -1
}

public sealed record ServiceEntry(
    string Name,
    string DisplayName,
    ServiceRunState State,
    ServiceStartupType StartupType,
    int ProcessId,
    string BinaryPath,
    string ExecutablePath,
    string Description,
    string Publisher,
    ServiceOrigin Origin,
    ServiceAdviceKind Advice,
    string AdviceSummary,
    string ImpactNote,
    string SourceTag,
    bool CanControl);

/// <summary>
/// Read-only enumeration and administrator-gated control of Windows services via advapi32 SCM P/Invoke.
/// All startup-type changes are recorded into Merno's rollback backup session.
/// </summary>
public static class ServiceManager
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ScManagerEnumerateService = 0x0004;

    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceChangeConfig = 0x0002;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStartAccess = 0x0010;
    private const uint ServiceStopAccess = 0x0020;

    private const uint ServiceWin32 = 0x00000030;
    private const uint ServiceStateAll = 0x00000003;
    private const uint ScEnumProcessInfo = 0;
    private const uint ScStatusProcessInfo = 0;

    private const uint ServiceConfigDescription = 1;
    private const uint ServiceConfigDelayedAutoStartInfo = 3;

    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceNoChange = 0xFFFFFFFF;

    private const uint ServiceStopped = 0x00000001;
    private const uint ServiceStartPending = 0x00000002;
    private const uint ServiceStopPending = 0x00000003;
    private const uint ServiceRunning = 0x00000004;
    private const uint ServiceContinuePending = 0x00000005;
    private const uint ServicePausePending = 0x00000006;
    private const uint ServicePaused = 0x00000007;

    private const int ErrorAccessDenied = 5;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorMoreData = 234;
    private const int ErrorServiceAlreadyRunning = 1056;
    private const int ErrorServiceDoesNotExist = 1060;
    private const int ErrorServiceNotActive = 1062;
    private const int ErrorServiceDisabled = 1058;

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private static readonly string WinDirPrefix = NormalizeDirPrefix(Environment.GetFolderPath(Environment.SpecialFolder.Windows));

    private static readonly ConcurrentDictionary<string, string> PublisherCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Lazy<AdviceCatalog> Catalog = new(LoadAdviceCatalog);

    private sealed class RawAdviceEntry
    {
        public string? Pattern { get; set; }
        public string? Advice { get; set; }
        public string? Summary { get; set; }
        public string? Impact { get; set; }
        public string? Source { get; set; }
    }

    private sealed record AdviceRule(
        string Pattern,
        string Prefix,
        bool IsWildcard,
        ServiceAdviceKind Advice,
        string Summary,
        string Impact,
        string Source);

    private sealed class AdviceCatalog
    {
        public Dictionary<string, AdviceRule> Exact { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<AdviceRule> Wildcards { get; } = new();

        public AdviceRule? Match(string serviceName)
        {
            if (string.IsNullOrWhiteSpace(serviceName)) return null;
            if (Exact.TryGetValue(serviceName, out var exact)) return exact;

            AdviceRule? best = null;
            foreach (var rule in Wildcards)
            {
                if (serviceName.StartsWith(rule.Prefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (best == null || rule.Prefix.Length > best.Prefix.Length)
                        best = rule;
                }
            }
            return best;
        }
    }

    private sealed class SafeScHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeScHandle() : base(ownsHandle: true) { }

        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    private static readonly HashSet<string> NotRecommendedExact = new(StringComparer.OrdinalIgnoreCase)
    {
        "MicrosoftEdgeElevationService",
        "AdobeUpdateService",
        "MozillaMaintenance",
        "BraveElevationService",
        "ClickToRunSvc",
        "NVDisplay.ContainerLocalSystem",
        "WpcMonSvc",
        "InstallService",
        "DoSvc"
    };

    private static readonly string[] NotRecommendedPrefixes =
    [
        "edgeupdate",
        "GoogleUpdater",
        "gupdate",
        "AdobeARM",
        "AsusUpdate"
    ];

    internal static int AdviceRuleCount => Catalog.Value.Exact.Count + Catalog.Value.Wildcards.Count;

    /// <summary>Returns true for services that must not be mass-disabled and whose disabling is discouraged.</summary>
    public static bool IsDisableNotRecommended(string? serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName)) return false;
        if (NotRecommendedExact.Contains(serviceName)) return true;
        foreach (string prefix in NotRecommendedPrefixes)
        {
            if (serviceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static (ServiceAdviceKind Advice, string Summary, string Impact, string Source) LookupAdvice(string serviceName)
    {
        var rule = Catalog.Value.Match(serviceName);
        return rule == null
            ? (ServiceAdviceKind.Unknown, "", "", "")
            : (rule.Advice, rule.Summary, rule.Impact, rule.Source);
    }

    /// <summary>Enumerates installed Win32 services (works without administrator privileges).</summary>
    public static List<ServiceEntry> Scan()
    {
        var result = new List<ServiceEntry>();
        using var scm = OpenSCManagerW(null, null, ScManagerConnect | ScManagerEnumerateService);
        if (scm.IsInvalid)
        {
            Log.Warn("Службы: не удалось открыть диспетчер служб Windows (код " + Marshal.GetLastWin32Error() + ")");
            return result;
        }

        uint bytesNeeded = 0;
        uint servicesReturned = 0;
        uint resumeHandle = 0;
        EnumServicesStatusExW(
            scm,
            ScEnumProcessInfo,
            ServiceWin32,
            ServiceStateAll,
            IntPtr.Zero,
            0,
            out bytesNeeded,
            out servicesReturned,
            ref resumeHandle,
            null);

        int lastErr = Marshal.GetLastWin32Error();
        if (bytesNeeded == 0 || (lastErr != ErrorMoreData && lastErr != ErrorInsufficientBuffer))
            return result;

        int enumBufSize = checked((int)bytesNeeded);
        IntPtr enumBuf = Marshal.AllocHGlobal(enumBufSize);
        int scratchSize = 8192;
        IntPtr scratchBuf = Marshal.AllocHGlobal(scratchSize);
        try
        {
            resumeHandle = 0;
            if (!EnumServicesStatusExW(
                scm,
                ScEnumProcessInfo,
                ServiceWin32,
                ServiceStateAll,
                enumBuf,
                bytesNeeded,
                out _,
                out servicesReturned,
                ref resumeHandle,
                null))
            {
                return result;
            }

            int structSize = Marshal.SizeOf<ENUM_SERVICE_STATUS_PROCESS>();
            var adviceCatalog = Catalog.Value;

            for (int i = 0; i < servicesReturned; i++)
            {
                IntPtr itemPtr = IntPtr.Add(enumBuf, i * structSize);
                var item = Marshal.PtrToStructure<ENUM_SERVICE_STATUS_PROCESS>(itemPtr);
                string name = Marshal.PtrToStringUni(item.lpServiceName)?.Trim() ?? "";
                if (name.Length == 0) continue;

                string displayName = Marshal.PtrToStringUni(item.lpDisplayName)?.Trim() ?? "";
                if (displayName.Length == 0) displayName = name;

                var state = MapRunState(item.ServiceStatusProcess.dwCurrentState);
                int pid = state == ServiceRunState.Running ? unchecked((int)item.ServiceStatusProcess.dwProcessId) : 0;

                ReadServiceDetails(scm, name, ref scratchBuf, ref scratchSize, out var startupType, out string binaryPath, out string description);

                string exePath = ExtractExecutablePath(binaryPath);
                string publisher = GetPublisherCached(exePath);
                var origin = ClassifyOrigin(exePath, publisher);

                var rule = adviceCatalog.Match(name);
                var advice = rule?.Advice ?? ServiceAdviceKind.Unknown;
                string adviceSummary = rule?.Summary ?? "";
                string impactNote = rule?.Impact ?? "";
                string sourceTag = rule?.Source ?? "";

                bool canControl = advice != ServiceAdviceKind.Critical
                    && startupType != ServiceStartupType.Boot
                    && startupType != ServiceStartupType.System;

                result.Add(new ServiceEntry(
                    name,
                    displayName,
                    state,
                    startupType,
                    pid,
                    binaryPath,
                    exePath,
                    description,
                    publisher,
                    origin,
                    advice,
                    adviceSummary,
                    impactNote,
                    sourceTag,
                    canControl));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(enumBuf);
            if (scratchBuf != IntPtr.Zero) Marshal.FreeHGlobal(scratchBuf);
        }

        return result;
    }

    /// <summary>Changes the startup type of a non-critical service, recording the previous registry state for rollback.</summary>
    public static (bool Ok, string? Error) SetStartupType(string serviceName, ServiceStartupType target)
    {
        if (!Environment.IsPrivilegedProcess)
            return (false, "Для управления службами нужны права администратора.");

        if (!IsValidServiceName(serviceName))
            return (false, "Некорректное имя службы.");

        if (target is not (ServiceStartupType.Automatic or ServiceStartupType.AutomaticDelayed or ServiceStartupType.Manual or ServiceStartupType.Disabled))
            return (false, "Недопустимый тип запуска службы.");

        if (!CanControlService(serviceName, out string? denyReason))
            return (false, denyReason);

        try
        {
            using var session = Backup.Session();
            Backup.Current!.Title = "Управление службами";
            return ApplyStartupTypeInSession(serviceName, target);
        }
        catch (Exception ex)
        {
            Log.Warn($"Служба {serviceName}: {ex.Message}");
            return (false, "Не удалось изменить параметры службы. Подробности записаны в журнал.");
        }
    }

    /// <summary>Starts a service and waits briefly for it to enter the running state.</summary>
    public static (bool Ok, string? Error) StartService(string serviceName)
    {
        if (!Environment.IsPrivilegedProcess)
            return (false, "Для управления службами нужны права администратора.");

        if (!IsValidServiceName(serviceName))
            return (false, "Некорректное имя службы.");

        var currentStartup = ReadStartupTypeFromRegistry(serviceName);
        if (currentStartup is ServiceStartupType.Boot or ServiceStartupType.System)
            return (false, "Системную службу драйвера нельзя запускать вручную.");

        using var scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm.IsInvalid)
            return (false, FormatWin32Error("Не удалось открыть диспетчер служб", Marshal.GetLastWin32Error()));

        using var svc = OpenServiceW(scm, serviceName, ServiceStartAccess | ServiceQueryStatus);
        if (svc.IsInvalid)
            return (false, FormatWin32Error($"Не удалось открыть службу «{serviceName}»", Marshal.GetLastWin32Error()));

        if (!StartServiceW(svc, 0, IntPtr.Zero))
        {
            int err = Marshal.GetLastWin32Error();
            if (err == ErrorServiceAlreadyRunning)
                return (true, null);
            if (err == ErrorServiceDisabled)
                return (false, "Служба отключена — сначала выберите «Авто» или «Вручную».");
            return (false, FormatWin32Error($"Не удалось запустить службу «{serviceName}»", err));
        }

        WaitForServiceState(svc, ServiceRunning, TimeSpan.FromSeconds(10));
        Log.Ok($"Служба запущена: {serviceName}");
        return (true, null);
    }

    /// <summary>Stops a non-critical service and waits briefly for it to enter the stopped state.</summary>
    public static (bool Ok, string? Error) StopService(string serviceName)
    {
        if (!Environment.IsPrivilegedProcess)
            return (false, "Для управления службами нужны права администратора.");

        if (!IsValidServiceName(serviceName))
            return (false, "Некорректное имя службы.");

        if (!CanControlService(serviceName, out string? denyReason))
            return (false, denyReason);

        var (ok, err) = StopServiceInternal(serviceName);
        if (ok) Log.Ok($"Служба остановлена: {serviceName}");
        return (ok, err);
    }

    /// <summary>Restarts a non-critical service by stopping and starting it again.</summary>
    public static (bool Ok, string? Error) RestartService(string serviceName)
    {
        if (!Environment.IsPrivilegedProcess)
            return (false, "Для управления службами нужны права администратора.");

        if (!IsValidServiceName(serviceName))
            return (false, "Некорректное имя службы.");

        if (!CanControlService(serviceName, out string? denyReason))
            return (false, denyReason);

        var stop = StopServiceInternal(serviceName);
        if (!stop.Ok) return stop;

        return StartService(serviceName);
    }

    /// <summary>
    /// Disables and stops multiple curated usually-unneeded services in a single Merno backup session.
    /// Services outside SafeToDisable, discouraged services, and critical services are refused as defense-in-depth.
    /// </summary>
    public static (int Changed, int Failed, string? FirstError) DisableSafeJunk(IEnumerable<string> serviceNames)
    {
        if (!Environment.IsPrivilegedProcess)
            return (0, 0, "Для отключения служб нужны права администратора.");

        if (serviceNames == null)
            return (0, 0, null);

        var unique = serviceNames
            .Where(IsValidServiceName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (unique.Count == 0)
            return (0, 0, null);

        int changed = 0;
        int failed = 0;
        string? firstError = null;
        var adviceCatalog = Catalog.Value;

        try
        {
            using var session = Backup.Session();
            Backup.Current!.Title = "Отключение служб";

            foreach (string name in unique)
            {
                var rule = adviceCatalog.Match(name);
                if (rule == null || rule.Advice != ServiceAdviceKind.SafeToDisable || IsDisableNotRecommended(name))
                {
                    failed++;
                    firstError ??= $"Служба «{name}» не входит в список служб для массового отключения.";
                    continue;
                }

                var currentStartup = ReadStartupTypeFromRegistry(name);
                if (currentStartup is ServiceStartupType.Boot or ServiceStartupType.System)
                {
                    failed++;
                    firstError ??= $"Системная служба «{name}» защищена от изменений.";
                    continue;
                }

                var (ok, err) = ApplyStartupTypeInSession(name, ServiceStartupType.Disabled);
                if (ok)
                {
                    changed++;
                }
                else
                {
                    failed++;
                    firstError ??= err ?? $"Не удалось отключить службу «{name}».";
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Отключение служб: " + ex.Message);
            return (changed, Math.Max(1, failed), firstError ?? "Не удалось отключить службы. Подробности записаны в журнал.");
        }

        if (changed > 0)
            Log.Ok($"Отключено служб: {changed}" + (failed > 0 ? $", ошибок: {failed}" : ""));

        return (changed, failed, firstError);
    }

    public static string FormatState(ServiceRunState state) => state switch
    {
        ServiceRunState.Running => "Работает",
        ServiceRunState.Stopped => "Остановлена",
        ServiceRunState.Paused => "Приостановлена",
        ServiceRunState.StartPending => "Запускается…",
        ServiceRunState.StopPending => "Останавливается…",
        _ => "Неизвестно"
    };

    public static string FormatStartupType(ServiceStartupType type) => type switch
    {
        ServiceStartupType.Automatic => "Авто",
        ServiceStartupType.AutomaticDelayed => "Авто (отложенный)",
        ServiceStartupType.Manual => "Вручную",
        ServiceStartupType.Disabled => "Отключена",
        ServiceStartupType.Boot => "Загрузка",
        ServiceStartupType.System => "Системная",
        _ => "Неизвестно"
    };

    public static string FormatAdvice(ServiceAdviceKind advice) => advice switch
    {
        ServiceAdviceKind.SafeToDisable => "Обычно можно отключить",
        ServiceAdviceKind.Optional => "По ситуации",
        ServiceAdviceKind.Critical => "Защищена",
        _ => "Неизвестная"
    };

    public static string FormatAdvice(ServiceEntry entry)
    {
        if (entry.Advice == ServiceAdviceKind.Optional && IsDisableNotRecommended(entry.Name))
            return "Не рекомендуется";
        return FormatAdvice(entry.Advice);
    }

    private static (bool Ok, string? Error) ApplyStartupTypeInSession(string serviceName, ServiceStartupType target)
    {
        string regPath = $@"SYSTEM\CurrentControlSet\Services\{serviceName}";
        if (!Reg.KeyExists("HKLM", regPath))
            return (false, $"Служба «{serviceName}» не найдена.");

        int startValue = target switch
        {
            ServiceStartupType.Automatic or ServiceStartupType.AutomaticDelayed => 2,
            ServiceStartupType.Manual => 3,
            ServiceStartupType.Disabled => 4,
            _ => 3
        };

        // Record original values in Backup session via Reg.Set so "Откат изменений" can revert every change.
        if (!Reg.Set("HKLM", regPath, "Start", startValue))
            return (false, $"Нет доступа к параметрам службы «{serviceName}» (возможно, защищена системой).");

        if (target == ServiceStartupType.AutomaticDelayed)
            Reg.Set("HKLM", regPath, "DelayedAutostart", 1);
        else if (Reg.Has("HKLM", regPath, "DelayedAutostart"))
            Reg.Set("HKLM", regPath, "DelayedAutostart", 0);

        // Notify SCM immediately so live queries reflect the new startup type without a reboot.
        using var scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (!scm.IsInvalid)
        {
            using var svc = OpenServiceW(scm, serviceName, ServiceChangeConfig);
            if (!svc.IsInvalid)
            {
                if (!ChangeServiceConfigW(
                    svc,
                    ServiceNoChange,
                    (uint)startValue,
                    ServiceNoChange,
                    null,
                    null,
                    IntPtr.Zero,
                    null,
                    null,
                    null,
                    null))
                {
                    Log.Warn($"Служба {serviceName}: ChangeServiceConfigW вернул ошибку {Marshal.GetLastWin32Error()}.");
                }

                if (target is ServiceStartupType.Automatic or ServiceStartupType.AutomaticDelayed)
                {
                    var delayedInfo = new SERVICE_DELAYED_AUTO_START_INFO
                    {
                        fDelayedAutostart = target == ServiceStartupType.AutomaticDelayed
                    };
                    if (!ChangeServiceConfig2W(svc, ServiceConfigDelayedAutoStartInfo, ref delayedInfo))
                        Log.Warn($"Служба {serviceName}: ChangeServiceConfig2W вернул ошибку {Marshal.GetLastWin32Error()}.");
                }
            }
        }

        if (target == ServiceStartupType.Disabled)
            StopServiceInternal(serviceName);

        Log.Ok($"Служба {serviceName}: тип запуска → {FormatStartupType(target)}");
        return (true, null);
    }

    private static (bool Ok, string? Error) StopServiceInternal(string serviceName)
    {
        using var scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm.IsInvalid)
            return (false, FormatWin32Error("Не удалось открыть диспетчер служб", Marshal.GetLastWin32Error()));

        using var svc = OpenServiceW(scm, serviceName, ServiceStopAccess | ServiceQueryStatus);
        if (svc.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == ErrorServiceDoesNotExist) return (false, $"Служба «{serviceName}» не найдена.");
            return (false, FormatWin32Error($"Не удалось открыть службу «{serviceName}»", err));
        }

        if (!ControlService(svc, ServiceControlStop, out _))
        {
            int err = Marshal.GetLastWin32Error();
            if (err == ErrorServiceNotActive)
                return (true, null);
            return (false, FormatWin32Error($"Не удалось остановить службу «{serviceName}»", err));
        }

        WaitForServiceState(svc, ServiceStopped, TimeSpan.FromSeconds(12));
        return (true, null);
    }

    private static void WaitForServiceState(SafeScHandle svc, uint desiredState, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        int bufSize = Marshal.SizeOf<SERVICE_STATUS_PROCESS>();
        IntPtr buf = Marshal.AllocHGlobal(bufSize);
        try
        {
            while (sw.Elapsed < timeout)
            {
                if (!QueryServiceStatusEx(svc, ScStatusProcessInfo, buf, (uint)bufSize, out _))
                    break;
                var st = Marshal.PtrToStructure<SERVICE_STATUS_PROCESS>(buf);
                if (st.dwCurrentState == desiredState)
                    break;
                Thread.Sleep(150);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static bool CanControlService(string serviceName, out string? denyReason)
    {
        var rule = Catalog.Value.Match(serviceName);
        if (rule?.Advice == ServiceAdviceKind.Critical)
        {
            denyReason = "Критическая служба Windows защищена от изменений.";
            return false;
        }

        var startup = ReadStartupTypeFromRegistry(serviceName);
        if (startup is ServiceStartupType.Boot or ServiceStartupType.System)
        {
            denyReason = "Системная служба уровня драйвера защищена от изменений.";
            return false;
        }

        denyReason = null;
        return true;
    }

    internal static bool IsValidServiceName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= 256
        && name.IndexOf('\\') < 0
        && name.IndexOf('/') < 0
        && !name.Contains("..", StringComparison.Ordinal)
        && !name.Any(char.IsControl);

    private static void ReadServiceDetails(
        SafeScHandle scm,
        string name,
        ref IntPtr scratchBuf,
        ref int scratchSize,
        out ServiceStartupType startupType,
        out string binaryPath,
        out string description)
    {
        startupType = ServiceStartupType.Unknown;
        binaryPath = "";
        description = "";

        using var svc = OpenServiceW(scm, name, ServiceQueryConfig);
        if (svc.IsInvalid)
        {
            ReadDetailsFromRegistryFallback(name, out startupType, out binaryPath, out description);
            return;
        }

        if (QueryServiceConfigIntoScratch(svc, ref scratchBuf, ref scratchSize))
        {
            var cfg = Marshal.PtrToStructure<QUERY_SERVICE_CONFIG>(scratchBuf);
            startupType = MapStartupType(cfg.dwStartType);
            binaryPath = Marshal.PtrToStringUni(cfg.lpBinaryPathName)?.Trim() ?? "";
        }

        if (startupType == ServiceStartupType.Automatic
            && QueryServiceConfig2IntoScratch(svc, ServiceConfigDelayedAutoStartInfo, ref scratchBuf, ref scratchSize))
        {
            var delayed = Marshal.PtrToStructure<SERVICE_DELAYED_AUTO_START_INFO>(scratchBuf);
            if (delayed.fDelayedAutostart)
                startupType = ServiceStartupType.AutomaticDelayed;
        }

        if (QueryServiceConfig2IntoScratch(svc, ServiceConfigDescription, ref scratchBuf, ref scratchSize))
        {
            var descStruct = Marshal.PtrToStructure<SERVICE_DESCRIPTION>(scratchBuf);
            if (descStruct.lpDescription != IntPtr.Zero)
                description = Marshal.PtrToStringUni(descStruct.lpDescription)?.Trim() ?? "";
        }
    }

    private static bool QueryServiceConfigIntoScratch(SafeScHandle svc, ref IntPtr scratchBuf, ref int scratchSize)
    {
        if (QueryServiceConfigW(svc, scratchBuf, (uint)scratchSize, out uint needed))
            return true;

        if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || needed == 0 || needed > 262_144)
            return false;

        EnsureScratchCapacity(ref scratchBuf, ref scratchSize, checked((int)needed));
        return QueryServiceConfigW(svc, scratchBuf, (uint)scratchSize, out _);
    }

    private static bool QueryServiceConfig2IntoScratch(SafeScHandle svc, uint infoLevel, ref IntPtr scratchBuf, ref int scratchSize)
    {
        if (QueryServiceConfig2W(svc, infoLevel, scratchBuf, (uint)scratchSize, out uint needed))
            return true;

        if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || needed == 0 || needed > 262_144)
            return false;

        EnsureScratchCapacity(ref scratchBuf, ref scratchSize, checked((int)needed));
        return QueryServiceConfig2W(svc, infoLevel, scratchBuf, (uint)scratchSize, out _);
    }

    private static void EnsureScratchCapacity(ref IntPtr scratchBuf, ref int scratchSize, int required)
    {
        if (required <= scratchSize) return;
        int next = Math.Max(required, scratchSize * 2);
        IntPtr grown = Marshal.AllocHGlobal(next);
        if (scratchBuf != IntPtr.Zero) Marshal.FreeHGlobal(scratchBuf);
        scratchBuf = grown;
        scratchSize = next;
    }

    private static void ReadDetailsFromRegistryFallback(
        string name,
        out ServiceStartupType startupType,
        out string binaryPath,
        out string description)
    {
        startupType = ServiceStartupType.Unknown;
        binaryPath = "";
        description = "";
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
            if (k == null) return;
            if (k.GetValue("Start") is int st)
            {
                startupType = MapStartupType(unchecked((uint)st));
                if (startupType == ServiceStartupType.Automatic
                    && k.GetValue("DelayedAutostart") is int del
                    && del != 0)
                {
                    startupType = ServiceStartupType.AutomaticDelayed;
                }
            }
            binaryPath = k.GetValue("ImagePath")?.ToString()?.Trim() ?? "";
            string rawDesc = k.GetValue("Description")?.ToString()?.Trim() ?? "";
            if (!rawDesc.StartsWith('@'))
                description = rawDesc;
        }
        catch { }
    }

    private static ServiceStartupType ReadStartupTypeFromRegistry(string serviceName)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            if (k?.GetValue("Start") is int st)
            {
                var mapped = MapStartupType(unchecked((uint)st));
                if (mapped == ServiceStartupType.Automatic
                    && k.GetValue("DelayedAutostart") is int del
                    && del != 0)
                {
                    return ServiceStartupType.AutomaticDelayed;
                }
                return mapped;
            }
        }
        catch { }
        return ServiceStartupType.Unknown;
    }

    internal static string ExtractExecutablePath(string? binaryPath)
    {
        if (string.IsNullOrWhiteSpace(binaryPath)) return "";
        string raw = binaryPath.Trim();

        string candidate;
        if (raw[0] == '"')
        {
            int endQuote = raw.IndexOf('"', 1);
            candidate = endQuote > 1 ? raw[1..endQuote] : raw.Trim('"');
        }
        else
        {
            candidate = ExtractUnquotedPath(raw);
        }

        candidate = candidate.Trim();
        if (candidate.Length == 0) return "";

        if (candidate.StartsWith(@"\??\", StringComparison.Ordinal))
            candidate = candidate[4..];
        else if (candidate.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            candidate = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), candidate[12..]);
        else if (candidate.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase))
            candidate = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), candidate);

        try
        {
            candidate = Environment.ExpandEnvironmentVariables(candidate).Trim();
        }
        catch { }

        return SafeFs.IsLocal(candidate) ? candidate : "";
    }

    private static string ExtractUnquotedPath(string raw)
    {
        // Prefer splitting right after .exe or .sys to handle unquoted paths containing spaces (e.g. C:\Program Files\...)
        foreach (string ext in new[] { ".exe", ".sys" })
        {
            int idx = raw.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
            while (idx > 0)
            {
                int end = idx + ext.Length;
                if (end == raw.Length || char.IsWhiteSpace(raw[end]))
                    return raw[..end];
                idx = raw.IndexOf(ext, end, StringComparison.OrdinalIgnoreCase);
            }
        }

        int space = raw.IndexOf(' ');
        return space > 0 ? raw[..space] : raw;
    }

    private static string GetPublisherCached(string exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return "";
        if (PublisherCache.TryGetValue(exePath, out string? cached))
            return cached;

        string publisher = "";
        try
        {
            if (SafeFs.IsLocal(exePath) && File.Exists(exePath))
                publisher = FileVersionInfo.GetVersionInfo(exePath).CompanyName?.Trim() ?? "";
        }
        catch { }

        if (PublisherCache.Count > 1024)
            PublisherCache.Clear();
        PublisherCache[exePath] = publisher;
        return publisher;
    }

    private static ServiceOrigin ClassifyOrigin(string exePath, string publisher)
    {
        bool inWindowsDir = !string.IsNullOrEmpty(exePath)
            && exePath.StartsWith(WinDirPrefix, StringComparison.OrdinalIgnoreCase);
        bool isMicrosoftOrInbox = string.IsNullOrWhiteSpace(publisher)
            || publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
        return inWindowsDir && isMicrosoftOrInbox ? ServiceOrigin.Windows : ServiceOrigin.ThirdParty;
    }

    private static string NormalizeDirPrefix(string dir) =>
        dir.EndsWith('\\') ? dir : dir + "\\";

    private static ServiceRunState MapRunState(uint state) => state switch
    {
        ServiceStopped => ServiceRunState.Stopped,
        ServiceRunning => ServiceRunState.Running,
        ServicePaused => ServiceRunState.Paused,
        ServiceStartPending or ServiceContinuePending => ServiceRunState.StartPending,
        ServiceStopPending or ServicePausePending => ServiceRunState.StopPending,
        _ => ServiceRunState.Unknown
    };

    private static ServiceStartupType MapStartupType(uint startType) => startType switch
    {
        0 => ServiceStartupType.Boot,
        1 => ServiceStartupType.System,
        2 => ServiceStartupType.Automatic,
        3 => ServiceStartupType.Manual,
        4 => ServiceStartupType.Disabled,
        _ => ServiceStartupType.Unknown
    };

    private static string FormatWin32Error(string action, int errorCode)
    {
        if (errorCode == ErrorAccessDenied)
            return $"{action}: нет доступа (служба может быть защищена Windows).";
        string detail = new Win32Exception(errorCode).Message;
        Log.Warn($"{action} (код {errorCode}): {detail}");
        return $"{action}. Подробности записаны в журнал.";
    }

    private static AdviceCatalog LoadAdviceCatalog()
    {
        var catalog = new AdviceCatalog();
        try
        {
            using var stream = typeof(ServiceManager).Assembly.GetManifestResourceStream("services.json");
            if (stream == null) return catalog;

            var items = JsonSerializer.Deserialize<List<RawAdviceEntry>>(stream, JsonOpts);
            if (items == null) return catalog;

            foreach (var raw in items)
            {
                string pattern = raw.Pattern?.Trim() ?? "";
                if (pattern.Length == 0) continue;

                var advice = (raw.Advice?.Trim().ToLowerInvariant()) switch
                {
                    "safe" => ServiceAdviceKind.SafeToDisable,
                    "optional" => ServiceAdviceKind.Optional,
                    "critical" => ServiceAdviceKind.Critical,
                    _ => ServiceAdviceKind.Unknown
                };
                if (advice == ServiceAdviceKind.Unknown) continue;

                bool wildcard = pattern.EndsWith('*');
                string prefix = wildcard ? pattern[..^1] : pattern;
                if (prefix.Length == 0) continue;

                var rule = new AdviceRule(
                    pattern,
                    prefix,
                    wildcard,
                    advice,
                    raw.Summary?.Trim() ?? "",
                    raw.Impact?.Trim() ?? "",
                    raw.Source?.Trim() ?? "");

                if (wildcard)
                    catalog.Wildcards.Add(rule);
                else
                    catalog.Exact[pattern] = rule;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Справочник служб: " + ex.Message);
        }
        return catalog;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS_PROCESS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ENUM_SERVICE_STATUS_PROCESS
    {
        public IntPtr lpServiceName;
        public IntPtr lpDisplayName;
        public SERVICE_STATUS_PROCESS ServiceStatusProcess;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QUERY_SERVICE_CONFIG
    {
        public uint dwServiceType;
        public uint dwStartType;
        public uint dwErrorControl;
        public IntPtr lpBinaryPathName;
        public IntPtr lpLoadOrderGroup;
        public uint dwTagId;
        public IntPtr lpDependencies;
        public IntPtr lpServiceStartName;
        public IntPtr lpDisplayName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_DESCRIPTION
    {
        public IntPtr lpDescription;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_DELAYED_AUTO_START_INFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fDelayedAutostart;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeScHandle OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeScHandle OpenServiceW(SafeScHandle hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumServicesStatusExW(
        SafeScHandle hSCManager,
        uint infoLevel,
        uint dwServiceType,
        uint dwServiceState,
        IntPtr lpServices,
        uint cbBufSize,
        out uint pcbBytesNeeded,
        out uint lpServicesReturned,
        ref uint lpResumeHandle,
        string? pszGroupName);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfigW(
        SafeScHandle hService,
        IntPtr lpServiceConfig,
        uint cbBufSize,
        out uint pcbBytesNeeded);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfig2W(
        SafeScHandle hService,
        uint dwInfoLevel,
        IntPtr lpBuffer,
        uint cbBufSize,
        out uint pcbBytesNeeded);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfigW(
        SafeScHandle hService,
        uint dwServiceType,
        uint dwStartType,
        uint dwErrorControl,
        string? lpBinaryPathName,
        string? lpLoadOrderGroup,
        IntPtr lpdwTagId,
        string? lpDependencies,
        string? lpServiceStartName,
        string? lpPassword,
        string? lpDisplayName);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2W(
        SafeScHandle hService,
        uint dwInfoLevel,
        ref SERVICE_DELAYED_AUTO_START_INFO lpInfo);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceW(SafeScHandle hService, uint dwNumServiceArgs, IntPtr lpServiceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(SafeScHandle hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(
        SafeScHandle hService,
        uint infoLevel,
        IntPtr lpBuffer,
        uint cbBufSize,
        out uint pcbBytesNeeded);
}
