// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Merno.Core;

/// <summary>Deep reversible disable, permanent removal, and verified rollback for Windows Defender.</summary>
internal static class DefenderControl
{
    private const string PolicyRoot = @"SOFTWARE\Policies\Microsoft\Windows Defender";
    internal const string PolicyRealTimePath = PolicyRoot + @"\Real-Time Protection";
    private const string PolicySpynetPath = PolicyRoot + @"\Spynet";
    private const string PolicyMpEnginePath = PolicyRoot + @"\MpEngine";
    private const string DefenderFeaturesPath = @"SOFTWARE\Microsoft\Windows Defender\Features";
    private const string DefenderLiveRealTimePath = @"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection";
    private const string DefenderLiveSpynetPath = @"SOFTWARE\Microsoft\Windows Defender\Spynet";
    private const string ServicesRoot = @"SYSTEM\CurrentControlSet\Services\";
    private const string WinDefendService = "WinDefend";
    private const string ThreatSettingsUri = "windowsdefender://threatsettings";

    private static readonly HashSet<string> ProtectedFirewallServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "mpssvc",
        "BFE"
    };

    /// <summary>Services and minifilter drivers disabled by reversible deep disable (defender_off).</summary>
    internal static readonly string[] DisableServices =
    {
        "WinDefend",
        "WdNisSvc",
        "WdFilter",
        "WdBoot",
        "WdNisDrv",
        "MDCoreSvc",
        "Sense"
    };

    /// <summary>Services and minifilter drivers removed by permanent removal (defender_remove). Excludes mpssvc, BFE, wscsvc.</summary>
    internal static readonly string[] RemoveServices =
    {
        "WinDefend",
        "WdNisSvc",
        "WdFilter",
        "WdBoot",
        "WdNisDrv",
        "MDCoreSvc",
        "Sense",
        "SecurityHealthService"
    };

    private static readonly HashSet<string> DisableServiceSet = new(DisableServices, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> RemoveServiceSet = new(RemoveServices, StringComparer.OrdinalIgnoreCase);

    /// <summary>Scheduled tasks owned by Microsoft Defender.</summary>
    internal static readonly string[] ScheduledTasks =
    {
        @"\Microsoft\Windows\Windows Defender\Windows Defender Cache Maintenance",
        @"\Microsoft\Windows\Windows Defender\Windows Defender Cleanup",
        @"\Microsoft\Windows\Windows Defender\Windows Defender Scheduled Scan",
        @"\Microsoft\Windows\Windows Defender\Windows Defender Verification"
    };

    private static readonly HashSet<string> ScheduledTaskSet = new(ScheduledTasks, StringComparer.OrdinalIgnoreCase);

    /// <summary>HKLM policy entries written by defender_off and allowed for rollback in Backup.</summary>
    internal static readonly (string Hive, string Path, string Name, int Value)[] PolicyValues =
    {
        ("HKLM", PolicyRoot, "DisableAntiSpyware", 1),
        ("HKLM", PolicyRoot, "DisableAntiVirus", 1),
        ("HKLM", PolicyRoot, "ServiceKeepAlive", 0),
        ("HKLM", PolicyRealTimePath, "DisableRealtimeMonitoring", 1),
        ("HKLM", PolicyRealTimePath, "DisableBehaviorMonitoring", 1),
        ("HKLM", PolicyRealTimePath, "DisableOnAccessProtection", 1),
        ("HKLM", PolicyRealTimePath, "DisableScanOnRealtimeEnable", 1),
        ("HKLM", PolicyRealTimePath, "DisableIOAVProtection", 1),
        ("HKLM", PolicyRealTimePath, "DisableScriptScanning", 1),
        ("HKLM", PolicySpynetPath, "SpynetReporting", 0),
        ("HKLM", PolicySpynetPath, "SubmitSamplesConsent", 2),
        ("HKLM", PolicyMpEnginePath, "MpEnablePus", 0)
    };

    private static readonly string[] ShellMenuHandlerPaths =
    {
        @"*\shellex\ContextMenuHandlers\EPP",
        @"Directory\shellex\ContextMenuHandlers\EPP",
        @"Drive\shellex\ContextMenuHandlers\EPP"
    };

    // ==================== PURE TESTABLE HELPERS ====================

    internal static bool IsFirewallService(string? serviceName) =>
        !string.IsNullOrWhiteSpace(serviceName) && ProtectedFirewallServices.Contains(serviceName.Trim());

    internal static bool IsServiceAllowedForDisable(string? serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName)) return false;
        string trimmed = serviceName.Trim();
        return !IsFirewallService(trimmed) && DisableServiceSet.Contains(trimmed);
    }

    internal static bool IsServiceAllowedForRemoval(string? serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName)) return false;
        string trimmed = serviceName.Trim();
        return !IsFirewallService(trimmed) && RemoveServiceSet.Contains(trimmed);
    }

    internal static bool IsDefenderTaskAllowed(string? taskPath) =>
        !string.IsNullOrWhiteSpace(taskPath) && ScheduledTaskSet.Contains(taskPath.Trim());

    internal static bool IsAllowedDefenderPolicy(string? hive, string? path, string? name)
    {
        if (!string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(name))
            return false;
        foreach (var entry in PolicyValues)
        {
            if (string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Parses HKLM\SOFTWARE\Microsoft\Windows Defender\Features\TamperProtection.
    /// 5 or 1 = enabled, 4 or 0 = disabled, anything else = unknown (null).
    /// </summary>
    internal static bool? ParseTamperProtectionValue(object? raw)
    {
        if (raw == null) return null;
        long value;
        switch (raw)
        {
            case int i: value = i; break;
            case uint u: value = u; break;
            case long l: value = l; break;
            case string s when long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed):
                value = parsed;
                break;
            default:
                return null;
        }
        return value switch
        {
            5 or 1 => true,
            4 or 0 => false,
            _ => null
        };
    }

    internal static bool IsServiceKeyRemoved(bool keyExists, object? deleteFlag) =>
        !keyExists || (deleteFlag is int i && i == 1) || (deleteFlag is long l && l == 1);

    internal static bool EvaluateDeepDisabled(bool defenderRemoved, int? winDefendStart) =>
        !defenderRemoved && winDefendStart == 4;

    internal static string SerializeServicesSnapshot(IReadOnlyDictionary<string, int> services, IReadOnlyList<string> tasks)
    {
        var cleanServices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, start) in services)
        {
            if (!IsServiceAllowedForDisable(name) || start is < 0 or > 4)
                throw new InvalidDataException($"Недопустимая служба в снимке Защитника: {name}.");
            cleanServices[name] = start;
        }

        var cleanTasks = new List<string>();
        foreach (var task in tasks)
        {
            if (!IsDefenderTaskAllowed(task))
                throw new InvalidDataException($"Недопустимая задача в снимке Защитника: {task}.");
            if (!cleanTasks.Contains(task, StringComparer.OrdinalIgnoreCase))
                cleanTasks.Add(task);
        }

        var payload = new Dictionary<string, object>(2)
        {
            ["services"] = cleanServices,
            ["tasks"] = cleanTasks
        };
        return JsonSerializer.Serialize(payload);
    }

    internal static bool IsValidServicesSnapshot(string? json) =>
        TryParseServicesSnapshot(json, out _, out _);

    internal static bool TryParseServicesSnapshot(
        string? json,
        out Dictionary<string, int> services,
        out List<string> tasks)
    {
        services = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        tasks = new List<string>();
        if (string.IsNullOrWhiteSpace(json) || json.Length > 16_384) return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name == "services")
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) return false;
                    foreach (var svc in prop.Value.EnumerateObject())
                    {
                        if (!IsServiceAllowedForDisable(svc.Name)) return false;
                        if (svc.Value.ValueKind != JsonValueKind.Number || !svc.Value.TryGetInt32(out int start) || start is < 0 or > 4)
                            return false;
                        services[svc.Name] = start;
                    }
                }
                else if (prop.Name == "tasks")
                {
                    if (prop.Value.ValueKind != JsonValueKind.Array) return false;
                    foreach (var item in prop.Value.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String) return false;
                        string? taskPath = item.GetString();
                        if (!IsDefenderTaskAllowed(taskPath)) return false;
                        if (!tasks.Contains(taskPath!, StringComparer.OrdinalIgnoreCase))
                            tasks.Add(taskPath!);
                    }
                }
                else
                {
                    return false;
                }
            }

            return services.Count > 0 || tasks.Count > 0;
        }
        catch
        {
            services.Clear();
            tasks.Clear();
            return false;
        }
    }

    internal static bool RestoreServicesAndTasks(string snapshotJson)
    {
        if (!TryParseServicesSnapshot(snapshotJson, out var parsedServices, out _))
        {
            Log.Warn("Откат Защитника пропущен: некорректный снимок служб.");
            return false;
        }

        if (IsDefenderRemoved())
        {
            Log.Warn("Откат служб Защитника невозможен: Защитник Windows был удалён.");
            return false;
        }

        bool ok = RunAsTrustedInstaller(() =>
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            bool restored = RestoreSnapshot(
                snapshotJson,
                (svc, start) =>
                {
                    if (!IsServiceAllowedForDisable(svc)) return false;
                    string subKey = ServicesRoot + svc;
                    if (!SubKeyExists(hklm, subKey)) return false;
                    return SetServiceStartAsTi(hklm, subKey, start);
                },
                task => IsDefenderTaskAllowed(task) && TrySetTaskEnabled(task, enabled: true));

            if (parsedServices.TryGetValue("MDCoreSvc", out int mdStart) && mdStart != 4)
                TryStartServiceBestEffort("MDCoreSvc", waitMs: 3_000);
            if (parsedServices.TryGetValue(WinDefendService, out int wdStart) && wdStart != 4)
                TryStartServiceBestEffort(WinDefendService, waitMs: 5_000);

            return restored;
        });

        if (ok) Log.Ok("Откат: параметры запуска и задачи Защитника Windows восстановлены.");
        else Log.Warn("Защита восстановлена не полностью. Проверь состояние в «Безопасности Windows».");
        return ok;
    }

    internal static bool RestoreSnapshot(string json, Func<string, int, bool> restoreService,
        Func<string, bool> enableTask)
    {
        if (!TryParseServicesSnapshot(json, out var services, out var tasks)) return false;
        bool ok = true;

        void Restore(string name, Func<bool> attempt)
        {
            try { if (attempt()) return; }
            catch (Exception ex) { Log.Warn($"Откат: {name} ({ex.GetType().Name})"); }
            Log.Warn($"Откат: не удалось восстановить {name}.");
            ok = false;
        }

        foreach (var (name, start) in services)
            Restore(name, () => restoreService(name, start));
        foreach (var task in tasks)
            Restore(task, () => enableTask(task));
        return ok;
    }

    // ==================== LIVE STATE DETECTION ====================

    internal static bool IsDefenderRemoved()
    {
        string keyPath = ServicesRoot + WinDefendService;
        bool exists = Reg.KeyExists("HKLM", keyPath);
        object? deleteFlag = exists ? Reg.Get("HKLM", keyPath, "DeleteFlag") : null;
        return IsServiceKeyRemoved(exists, deleteFlag);
    }

    internal static bool IsDefenderDeepDisabled()
    {
        bool removed = IsDefenderRemoved();
        int? start = removed ? null : Reg.ServiceStart(WinDefendService);
        return EvaluateDeepDisabled(removed, start);
    }

    /// <summary>
    /// Verifies that Tamper Protection is disabled before modifying Defender.
    /// Opens Windows Security threat settings and throws InvalidOperationException if enabled.
    /// </summary>
    internal static (bool Ok, bool RealTimeEnabled, bool TamperProtected) EnsureTamperProtectionOff(Ctx? c, bool forRemoval)
    {
        var def = Ctx.QueryDefenderStatus();
        bool? regTamper = ParseTamperProtectionValue(Reg.Get("HKLM", DefenderFeaturesPath, "TamperProtection"));
        bool tamperOn = def.Ok ? def.TamperProtected : regTamper == true;

        if (tamperOn)
        {
            if (c != null) c.DefenderDisabled = false;
            if (!Unelevated.Open(ThreatSettingsUri))
                Log.Warn("Не удалось открыть окно параметров Защитника Windows.");
            string verb = forRemoval ? "удалить" : "отключить";
            throw new InvalidOperationException(
                $"Включена «Защита от подделки», поэтому Windows не даёт {verb} Защитник. " +
                "Выключи её в открывшемся окне и снова нажми «Применить». Пока ничего не изменено.");
        }

        return def;
    }

    // ==================== DEEP REVERSIBLE DISABLE (defender_off) ====================

    internal static void DisableDeep(Ctx c)
    {
        if (IsDefenderRemoved())
            throw new InvalidOperationException("Защитник Windows уже удалён с этого компьютера.");

        var def = EnsureTamperProtectionOff(c, forRemoval: false);

        // 1. Capture original Defender preferences and services/tasks BEFORE changing anything.
        if (def.Ok)
        {
            Backup.RecordDefender();
        }
        else
        {
            try { Backup.RecordDefender(); }
            catch { Backup.RecordDefenderSnapshot(DefenderSnapshot.WindowsDefaults); }
        }

        var originalServices = CaptureOriginalServices(DisableServices);
        var enabledTasks = CaptureEnabledDefenderTasks();
        if (originalServices.Count > 0 || enabledTasks.Count > 0)
            Backup.RecordDefenderServices(SerializeServicesSnapshot(originalServices, enabledTasks));

        // 2. Write Defender policies (recorded automatically by Reg.Set for rollback).
        foreach (var entry in PolicyValues)
        {
            if (!Reg.Set(entry.Hive, entry.Path, entry.Name, entry.Value, RegistryValueKind.DWord))
                throw new IOException("Не удалось сохранить политики Защитника Windows. Исходное состояние сохранено для отката.");
        }

        // 3. Best-effort live disable via Set-MpPreference before shutting down services.
        if (def.Ok && def.RealTimeEnabled)
        {
            var (mpCode, mpOut) = Sh.PS(
                "Set-MpPreference -DisableRealtimeMonitoring $true -DisableBehaviorMonitoring $true " +
                "-DisableIOAVProtection $true -DisableScriptScanning $true -MAPSReporting 0 -SubmitSamplesConsent 2 -ErrorAction Stop",
                60_000);
            if (mpCode != 0)
                Log.Skip("Set-MpPreference: " + (string.IsNullOrWhiteSpace(mpOut) ? $"код {mpCode}" : mpOut));
        }

        // 4. Disable Defender services, minifilter drivers and scheduled tasks under TrustedInstaller.
        var (disabledServices, failedServices, disabledTasks) = RunAsTrustedInstaller(() =>
        {
            int svcOk = 0;
            var svcFailed = new List<string>();
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

            foreach (string svc in DisableServices)
            {
                if (!IsServiceAllowedForDisable(svc)) continue;
                string subKey = ServicesRoot + svc;
                if (!SubKeyExists(hklm, subKey)) continue;

                if (SetServiceStartAsTi(hklm, subKey, 4))
                {
                    svcOk++;
                    TryStopServiceBestEffort(svc);
                }
                else
                {
                    svcFailed.Add(svc);
                }
            }

            int tasksOk = 0;
            foreach (string task in ScheduledTasks)
            {
                if (TrySetTaskEnabled(task, enabled: false))
                    tasksOk++;
            }

            return (svcOk, svcFailed, tasksOk);
        });

        if (failedServices.Count > 0)
            Log.Warn("Не все службы Защитника удалось отключить: " + string.Join(", ", failedServices));

        int? winDefendStart = Reg.ServiceStart(WinDefendService);
        var after = Ctx.QueryDefenderStatus();
        bool realtimeOff = after.Ok && !after.RealTimeEnabled;
        bool deepOff = winDefendStart == 4;

        c.DefenderDisabled = realtimeOff || deepOff;
        if (!c.DefenderDisabled)
            throw new IOException("Windows не дала отключить Защитник. Проверь, что «Защита от подделки» выключена, и попробуй ещё раз.");

        Log.Ok($"Защитник Windows глубоко отключён (служб: {disabledServices}, задач: {disabledTasks}). Перезагрузи компьютер.");
    }

    // ==================== PERMANENT REMOVAL (defender_remove) ====================

    internal static void RemovePermanently(Ctx c)
    {
        if (IsDefenderRemoved())
        {
            Log.Ok("Защитник Windows уже удалён.");
            return;
        }

        var def = EnsureTamperProtectionOff(c, forRemoval: true);

        // 1. Write disable policies (no backup, irreversible) and stop real-time protection if active.
        foreach (var entry in PolicyValues)
            Reg.SetNoBackup(entry.Hive, entry.Path, entry.Name, entry.Value, RegistryValueKind.DWord);

        if (def.Ok && def.RealTimeEnabled)
        {
            Sh.PS(
                "Set-MpPreference -DisableRealtimeMonitoring $true -DisableBehaviorMonitoring $true " +
                "-DisableIOAVProtection $true -DisableScriptScanning $true -MAPSReporting 0 -SubmitSamplesConsent 2 -ErrorAction SilentlyContinue",
                60_000);
        }

        // 2. Remove services, drivers, autorun, shell menu handlers, tasks and files under TrustedInstaller.
        var summary = RunAsTrustedInstaller(() =>
        {
            int servicesHandled = 0;
            int tasksDeleted = 0;
            int filesDeleted = 0;
            int filesScheduled = 0;

            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

            try
            {
                using var runKey = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", writable: true);
                runKey?.DeleteValue("SecurityHealth", throwOnMissingValue: false);
            }
            catch { }

            foreach (string svc in RemoveServices)
            {
                if (!IsServiceAllowedForRemoval(svc)) continue;
                string subKey = ServicesRoot + svc;
                if (!SubKeyExists(hklm, subKey)) continue;

                // Always disable Start=4 first so the service/driver cannot load after reboot.
                SetServiceStartAsTi(hklm, subKey, 4);
                TryStopServiceBestEffort(svc);

                // Try SCM DeleteService (marks DeleteFlag=1 if still running in memory) AND key tree delete.
                bool scmDeleted = TryDeleteServiceScm(svc);
                bool keyDeleted = DeleteSubKeyTreeAsTi(hklm, subKey);
                if (scmDeleted || keyDeleted)
                    servicesHandled++;
            }

            // Clean up Explorer "Scan with Microsoft Defender" context menu handlers (best-effort).
            using var hkcr = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, RegistryView.Registry64);
            foreach (string handlerPath in ShellMenuHandlerPaths)
                DeleteSubKeyTreeAsTi(hkcr, handlerPath);

            // Delete Defender scheduled tasks.
            foreach (string task in ScheduledTasks)
            {
                if (TryDeleteTask(task))
                    tasksDeleted++;
            }

            // Delete Defender directories immediately where unlocked, and queue locked binaries for reboot cleanup.
            foreach (string dir in GetRemovalDirectories())
                DeleteOrScheduleDirectory(dir, ref filesDeleted, ref filesScheduled);

            return (servicesHandled, tasksDeleted, filesDeleted, filesScheduled);
        });

        // 3. Best-effort removal of Windows Security AppX (Microsoft.SecHealthUI).
        var (appxCode, _) = Sh.PS(
            "$ErrorActionPreference='SilentlyContinue'\n" +
            "Get-AppxPackage -AllUsers Microsoft.SecHealthUI | Remove-AppxPackage -AllUsers\n" +
            "Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -eq 'Microsoft.SecHealthUI' } | Remove-AppxProvisionedPackage -Online | Out-Null",
            120_000);
        if (appxCode != 0)
            Log.Skip("Удаление пакета Microsoft.SecHealthUI завершилось частично (допустимо для части сборок Windows).");

        c.InvalidateAppxCache();
        c.DefenderDisabled = false;

        if (!IsDefenderRemoved())
            throw new IOException("Windows не дала удалить службы Защитника. Проверь, что «Защита от подделки» выключена, и попробуй ещё раз.");

        Log.Ok(
            $"Защитник Windows удалён (служб: {summary.servicesHandled}, задач: {summary.tasksDeleted}, " +
            $"удалено файлов: {summary.filesDeleted}, отложено до перезагрузки: {summary.filesScheduled}). Перезагрузи компьютер.");
    }

    // ==================== SNAPSHOT CAPTURE ====================

    private static Dictionary<string, int> CaptureOriginalServices(IEnumerable<string> services)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string svc in services)
        {
            if (!IsServiceAllowedForDisable(svc)) continue;
            int? start = Reg.ServiceStart(svc);
            if (start is >= 0 and <= 4)
                result[svc] = start.Value;
        }
        return result;
    }

    private static List<string> CaptureEnabledDefenderTasks()
    {
        var enabled = new List<string>();
        foreach (string task in ScheduledTasks)
        {
            if (TryQueryTaskEnabledCom(task) == true)
                enabled.Add(task);
        }
        return enabled;
    }

    // ==================== TRUSTEDINSTALLER EXECUTION ====================

    /// <summary>
    /// Runs an action on a dedicated thread impersonating NT SERVICE\TrustedInstaller.
    /// Uses a dedicated thread and always calls RevertToSelf() in finally so thread-pool threads never leak tokens.
    /// </summary>
    private static T RunAsTrustedInstaller<T>(Func<T> action)
    {
        if (!Environment.IsPrivilegedProcess)
            throw new InvalidOperationException("Для изменения Защитника Windows нужны права администратора.");

        T result = default!;
        ExceptionDispatchInfo? captured = null;

        var thread = new Thread(() =>
        {
            bool impersonating = false;
            try
            {
                EnableCurrentProcessPrivileges();

                using var systemToken = AcquireSystemImpersonationToken();
                if (!SetThreadToken(IntPtr.Zero, systemToken))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                impersonating = true;

                uint tiPid = EnsureTrustedInstallerRunning();
                using var tiToken = AcquireTrustedInstallerImpersonationToken(tiPid);
                EnableTokenPrivileges(tiToken);

                if (!SetThreadToken(IntPtr.Zero, tiToken))
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                result = action();
            }
            catch (Exception ex)
            {
                captured = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                if (impersonating)
                    _ = RevertToSelf();
            }
        })
        {
            IsBackground = true,
            Name = "Merno TrustedInstaller"
        };

        thread.Start();
        thread.Join();

        if (captured != null)
            captured.Throw();

        return result;
    }

    private static void EnableCurrentProcessPrivileges()
    {
        bool ok = OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token);
        using (token)
        {
            if (ok && !token.IsInvalid)
                EnableTokenPrivileges(token);
        }
    }

    private static void EnableTokenPrivileges(SafeKernelHandle token)
    {
        string[] privileges =
        {
            "SeDebugPrivilege",
            "SeImpersonatePrivilege",
            "SeTakeOwnershipPrivilege",
            "SeRestorePrivilege",
            "SeBackupPrivilege",
            "SeSecurityPrivilege"
        };

        foreach (string name in privileges)
        {
            if (!LookupPrivilegeValueW(null, name, out var luid)) continue;
            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privileges = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = SE_PRIVILEGE_ENABLED }
            };
            _ = AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private static SafeKernelHandle AcquireSystemImpersonationToken()
    {
        uint winlogonPid = FindWinlogonPid();
        if (winlogonPid == 0)
            throw new IOException("Не удалось подготовить системные права для изменения Защитника Windows.");

        using var proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, winlogonPid);
        if (proc.IsInvalid)
            throw new IOException("Не удалось получить системные права для изменения Защитника Windows.");

        bool opened = OpenProcessToken(proc, TOKEN_DUPLICATE | TOKEN_QUERY, out var procToken);
        using (procToken)
        {
            if (!opened || procToken.IsInvalid)
                throw new IOException("Не удалось получить системные права для изменения Защитника Windows.");

            if (DuplicateTokenEx(procToken, TOKEN_IMPERSONATE | TOKEN_QUERY | TOKEN_DUPLICATE,
                IntPtr.Zero, SecurityImpersonation, TokenImpersonation, out var dupFull))
                return dupFull;
            dupFull.Dispose();

            if (DuplicateTokenEx(procToken, TOKEN_IMPERSONATE | TOKEN_QUERY,
                IntPtr.Zero, SecurityImpersonation, TokenImpersonation, out var dupMin))
                return dupMin;
            dupMin.Dispose();

            throw new IOException("Не удалось получить системные права для изменения Защитника Windows.");
        }
    }

    private static uint FindWinlogonPid()
    {
        int mySession = Process.GetCurrentProcess().SessionId;
        Process[] procs = Process.GetProcessesByName("winlogon");
        try
        {
            uint fallback = 0;
            foreach (var p in procs)
            {
                try
                {
                    uint pid = unchecked((uint)p.Id);
                    if (p.SessionId == mySession) return pid;
                    if (fallback == 0) fallback = pid;
                }
                catch { }
            }
            return fallback;
        }
        finally
        {
            foreach (var p in procs) p.Dispose();
        }
    }

    private static uint EnsureTrustedInstallerRunning()
    {
        using var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm.IsInvalid)
            throw new IOException("Не удалось открыть диспетчер служб Windows.");

        using var svc = OpenServiceW(scm, "TrustedInstaller", SERVICE_START | SERVICE_QUERY_STATUS);
        if (svc.IsInvalid)
            throw new IOException("Не удалось запустить службу «Установщик модулей Windows». Проверь, что она не отключена.");

        if (QueryServicePid(svc, out uint pid, out uint state) && state == SERVICE_RUNNING && pid != 0)
            return pid;

        _ = StartServiceW(svc, 0, IntPtr.Zero);

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 5_000)
        {
            if (QueryServicePid(svc, out pid, out state) && state == SERVICE_RUNNING && pid != 0)
                return pid;
            Thread.Sleep(100);
        }

        throw new IOException("Служба «Установщик модулей Windows» не успела запуститься. Попробуй ещё раз.");
    }

    private static bool QueryServicePid(SafeScHandle svc, out uint pid, out uint state)
    {
        pid = 0;
        state = 0;
        if (!QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, out var status, (uint)Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _))
            return false;
        pid = status.dwProcessId;
        state = status.dwCurrentState;
        return true;
    }

    private static SafeKernelHandle AcquireTrustedInstallerImpersonationToken(uint tiPid)
    {
        using var proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, tiPid);
        if (proc.IsInvalid)
            throw new IOException("Не удалось получить системные права для изменения Защитника Windows.");

        bool opened = OpenProcessToken(proc, TOKEN_DUPLICATE | TOKEN_QUERY, out var procToken);
        using (procToken)
        {
            if (!opened || procToken.IsInvalid)
                throw new IOException("Не удалось получить системные права для изменения Защитника Windows.");

            if (DuplicateTokenEx(procToken, TOKEN_IMPERSONATE | TOKEN_QUERY | TOKEN_ADJUST_PRIVILEGES,
                IntPtr.Zero, SecurityImpersonation, TokenImpersonation, out var dupFull))
                return dupFull;
            dupFull.Dispose();

            if (DuplicateTokenEx(procToken, TOKEN_IMPERSONATE | TOKEN_QUERY,
                IntPtr.Zero, SecurityImpersonation, TokenImpersonation, out var dupMin))
                return dupMin;
            dupMin.Dispose();

            throw new IOException("Не удалось получить системные права для изменения Защитника Windows.");
        }
    }

    // ==================== REGISTRY & SERVICE OPS UNDER TI ====================

    private static bool SubKeyExists(RegistryKey root, string subKey)
    {
        try
        {
            using var k = root.OpenSubKey(subKey, writable: false);
            return k != null;
        }
        catch { return false; }
    }

    private static bool SetServiceStartAsTi(RegistryKey hklm, string subKey, int start) =>
        SetDwordAsTi(hklm, subKey, "Start", start);

    private static bool SetDwordAsTi(RegistryKey root, string subKey, string name, int value, bool createIfMissing = false)
    {
        try
        {
            using var key = createIfMissing ? root.CreateSubKey(subKey, writable: true) : root.OpenSubKey(subKey, writable: true);
            if (key != null)
            {
                key.SetValue(name, value, RegistryValueKind.DWord);
                return true;
            }
        }
        catch (UnauthorizedAccessException)
        {
            if (GrantRegistryKeyFullControl(root, subKey))
            {
                try
                {
                    using var retry = createIfMissing ? root.CreateSubKey(subKey, writable: true) : root.OpenSubKey(subKey, writable: true);
                    if (retry != null)
                    {
                        retry.SetValue(name, value, RegistryValueKind.DWord);
                        return true;
                    }
                }
                catch { }
            }
        }
        catch { }

        return false;
    }

    private static bool DeleteSubKeyTreeAsTi(RegistryKey root, string subKey)
    {
        if (!SubKeyExists(root, subKey)) return true;
        try
        {
            root.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
            return !SubKeyExists(root, subKey);
        }
        catch
        {
            GrantRegistryTreeFullControl(root, subKey);
            try
            {
                root.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
                return !SubKeyExists(root, subKey);
            }
            catch { return !SubKeyExists(root, subKey); }
        }
    }

    private static void GrantRegistryTreeFullControl(RegistryKey root, string subKey)
    {
        GrantRegistryKeyFullControl(root, subKey);
        try
        {
            string[] children;
            using (var k = root.OpenSubKey(subKey, writable: false))
            {
                if (k == null) return;
                children = k.GetSubKeyNames();
            }
            foreach (string child in children)
                GrantRegistryTreeFullControl(root, subKey + @"\" + child);
        }
        catch { }
    }

    private static bool GrantRegistryKeyFullControl(RegistryKey root, string subKey)
    {
        try
        {
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var ti = TrustedDataDirectory.TrustedInstallerSid;

            using (var ownKey = root.OpenSubKey(subKey, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.TakeOwnership))
            {
                if (ownKey != null)
                {
                    var sec = new RegistrySecurity();
                    sec.SetOwner(admins);
                    ownKey.SetAccessControl(sec);
                }
            }

            using (var dacKey = root.OpenSubKey(subKey, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadPermissions | RegistryRights.ChangePermissions))
            {
                if (dacKey != null)
                {
                    var sec = dacKey.GetAccessControl(AccessControlSections.Access);
                    const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                    sec.AddAccessRule(new RegistryAccessRule(admins, RegistryRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                    sec.AddAccessRule(new RegistryAccessRule(system, RegistryRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                    sec.AddAccessRule(new RegistryAccessRule(ti, RegistryRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                    dacKey.SetAccessControl(sec);
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static void TryStopServiceBestEffort(string serviceName)
    {
        if (IsFirewallService(serviceName)) return;
        try
        {
            using var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
            if (scm.IsInvalid) return;
            using var svc = OpenServiceW(scm, serviceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
            if (svc.IsInvalid) return;
            _ = ControlService(svc, SERVICE_CONTROL_STOP, out _);
        }
        catch { }
    }

    private static void TryStartServiceBestEffort(string serviceName, int waitMs)
    {
        if (IsFirewallService(serviceName)) return;
        try
        {
            using var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
            if (scm.IsInvalid) return;
            using var svc = OpenServiceW(scm, serviceName, SERVICE_START | SERVICE_QUERY_STATUS);
            if (svc.IsInvalid) return;
            if (!StartServiceW(svc, 0, IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                if (err != ERROR_SERVICE_ALREADY_RUNNING) return;
            }

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < waitMs)
            {
                if (QueryServicePid(svc, out _, out uint state) && state == SERVICE_RUNNING)
                    return;
                Thread.Sleep(150);
            }
        }
        catch { }
    }

    private static bool TryDeleteServiceScm(string serviceName)
    {
        if (!IsServiceAllowedForRemoval(serviceName)) return false;
        try
        {
            using var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
            if (scm.IsInvalid) return false;
            using var svc = OpenServiceW(scm, serviceName, DELETE);
            if (svc.IsInvalid) return false;
            if (DeleteService(svc)) return true;
            return Marshal.GetLastWin32Error() == ERROR_SERVICE_MARKED_FOR_DELETE;
        }
        catch { return false; }
    }

    // ==================== SCHEDULED TASKS ====================

    private static (string FolderPath, string TaskName) SplitTaskPath(string taskPath)
    {
        string normalized = taskPath.Trim();
        if (!normalized.StartsWith('\\')) normalized = "\\" + normalized;
        int slash = normalized.LastIndexOf('\\');
        string folderPath = slash <= 0 ? "\\" : normalized[..slash];
        string taskName = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        return (folderPath, taskName);
    }

    private static bool? TryQueryTaskEnabledCom(string taskPath)
    {
        object? svcObj = null, folderObj = null, taskObj = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null) return null;
            svcObj = Activator.CreateInstance(type);
            if (svcObj == null) return null;
            dynamic svc = svcObj;
            svc.Connect();
            var (folderPath, taskName) = SplitTaskPath(taskPath);
            folderObj = svc.GetFolder(folderPath);
            if (folderObj == null) return null;
            taskObj = ((dynamic)folderObj).GetTask(taskName);
            if (taskObj == null) return null;
            return (bool)((dynamic)taskObj).Enabled;
        }
        catch { return null; }
        finally
        {
            if (taskObj != null) try { Marshal.ReleaseComObject(taskObj); } catch { }
            if (folderObj != null) try { Marshal.ReleaseComObject(folderObj); } catch { }
            if (svcObj != null) try { Marshal.ReleaseComObject(svcObj); } catch { }
        }
    }

    private static bool TrySetTaskEnabled(string taskPath, bool enabled)
    {
        if (!IsDefenderTaskAllowed(taskPath)) return false;

        object? svcObj = null, folderObj = null, taskObj = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type != null)
            {
                svcObj = Activator.CreateInstance(type);
                if (svcObj != null)
                {
                    dynamic svc = svcObj;
                    svc.Connect();
                    var (folderPath, taskName) = SplitTaskPath(taskPath);
                    folderObj = svc.GetFolder(folderPath);
                    if (folderObj == null) return true;
                    taskObj = ((dynamic)folderObj).GetTask(taskName);
                    if (taskObj == null) return true;
                    dynamic task = taskObj;
                    task.Enabled = enabled;
                    if ((bool)task.Enabled == enabled) return true;
                }
            }
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (COMException cex) when (cex.HResult == unchecked((int)0x80070002) || cex.HResult == unchecked((int)0x80070003))
        {
            return true;
        }
        catch { }
        finally
        {
            if (taskObj != null) try { Marshal.ReleaseComObject(taskObj); } catch { }
            if (folderObj != null) try { Marshal.ReleaseComObject(folderObj); } catch { }
            if (svcObj != null) try { Marshal.ReleaseComObject(svcObj); } catch { }
        }

        string flag = enabled ? "/Enable" : "/Disable";
        var (code, _) = Sh.Run(Sh.Sys32("schtasks.exe"), $"/Change /TN \"{taskPath}\" {flag}", 20_000, quiet: true);
        return code == 0;
    }

    private static bool TryDeleteTask(string taskPath)
    {
        if (!IsDefenderTaskAllowed(taskPath)) return false;

        object? svcObj = null, folderObj = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type != null)
            {
                svcObj = Activator.CreateInstance(type);
                if (svcObj != null)
                {
                    dynamic svc = svcObj;
                    svc.Connect();
                    var (folderPath, taskName) = SplitTaskPath(taskPath);
                    folderObj = svc.GetFolder(folderPath);
                    if (folderObj == null) return true;
                    ((dynamic)folderObj).DeleteTask(taskName, 0);
                    return true;
                }
            }
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (COMException cex) when (cex.HResult == unchecked((int)0x80070002) || cex.HResult == unchecked((int)0x80070003))
        {
            return true;
        }
        catch { }
        finally
        {
            if (folderObj != null) try { Marshal.ReleaseComObject(folderObj); } catch { }
            if (svcObj != null) try { Marshal.ReleaseComObject(svcObj); } catch { }
        }

        var (code, _) = Sh.Run(Sh.Sys32("schtasks.exe"), $"/Delete /TN \"{taskPath}\" /F", 20_000, quiet: true);
        return code == 0;
    }

    // ==================== DIRECTORY & REBOOT CLEANUP ====================

    private static string[] GetRemovalDirectories()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var list = new List<string>(5);
        if (!string.IsNullOrWhiteSpace(pf))
        {
            list.Add(Path.Combine(pf, "Windows Defender"));
            list.Add(Path.Combine(pf, "Windows Defender Advanced Threat Protection"));
        }
        if (!string.IsNullOrWhiteSpace(pf86))
            list.Add(Path.Combine(pf86, "Windows Defender"));
        if (!string.IsNullOrWhiteSpace(pd))
        {
            list.Add(Path.Combine(pd, "Microsoft", "Windows Defender"));
            list.Add(Path.Combine(pd, "Microsoft", "Windows Defender Advanced Threat Protection"));
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }

    private static bool HasReparsePointOnPath(string fullPath)
    {
        try
        {
            string? cur = Path.GetFullPath(fullPath).TrimEnd(Path.DirectorySeparatorChar);
            string? root = Path.GetPathRoot(cur)?.TrimEnd(Path.DirectorySeparatorChar);
            while (!string.IsNullOrEmpty(cur) && !string.Equals(cur, root, StringComparison.OrdinalIgnoreCase))
            {
                if ((Directory.Exists(cur) || File.Exists(cur)) && IsReparsePoint(cur))
                    return true;
                cur = Path.GetDirectoryName(cur);
            }
            return false;
        }
        catch { return true; }
    }

    private static void DeleteOrScheduleDirectory(string dir, ref int deletedCount, ref int scheduledCount)
    {
        if (!Directory.Exists(dir) || HasReparsePointOnPath(dir)) return;
        DeleteOrScheduleDirectoryRecursive(dir, ref deletedCount, ref scheduledCount);
    }

    private static void DeleteOrScheduleDirectoryRecursive(string dir, ref int deletedCount, ref int scheduledCount)
    {
        if (IsReparsePoint(dir)) return;

        try
        {
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                if (IsReparsePoint(file)) continue;
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                    deletedCount++;
                }
                catch
                {
                    if (File.Exists(file) && MoveFileExW(file, null, MOVEFILE_DELAY_UNTIL_REBOOT))
                        scheduledCount++;
                }
            }
        }
        catch { }

        try
        {
            foreach (string subDir in Directory.EnumerateDirectories(dir))
                DeleteOrScheduleDirectoryRecursive(subDir, ref deletedCount, ref scheduledCount);
        }
        catch { }

        try
        {
            File.SetAttributes(dir, FileAttributes.Normal);
            Directory.Delete(dir, recursive: false);
            deletedCount++;
        }
        catch
        {
            if (Directory.Exists(dir) && MoveFileExW(dir, null, MOVEFILE_DELAY_UNTIL_REBOOT))
                scheduledCount++;
        }
    }

    // ==================== NATIVE HANDLES & P/INVOKE ====================

    private sealed class SafeKernelHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeKernelHandle() : base(ownsHandle: true) { }
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    private sealed class SafeScHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeScHandle() : base(ownsHandle: true) { }
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_DUPLICATE = 0x0002;
    private const uint TOKEN_IMPERSONATE = 0x0004;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const int SecurityImpersonation = 2;
    private const int TokenImpersonation = 2;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;
    private const uint DELETE = 0x00010000;
    private const uint SERVICE_CONTROL_STOP = 0x00000001;
    private const uint SERVICE_RUNNING = 0x00000004;
    private const uint SC_STATUS_PROCESS_INFO = 0;
    private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;
    private const int ERROR_SERVICE_MARKED_FOR_DELETE = 1072;
    private const uint MOVEFILE_DELAY_UNTIL_REBOOT = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID_AND_ATTRIBUTES
    {
        public LUID Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID_AND_ATTRIBUTES Privileges;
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

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeKernelHandle OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string lpExistingFileName, string? lpNewFileName, uint dwFlags);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out SafeKernelHandle TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeKernelHandle ProcessHandle, uint DesiredAccess, out SafeKernelHandle TokenHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        SafeKernelHandle TokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool DisableAllPrivileges,
        ref TOKEN_PRIVILEGES NewState,
        uint BufferLength,
        IntPtr PreviousState,
        IntPtr ReturnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(
        SafeKernelHandle hExistingToken,
        uint dwDesiredAccess,
        IntPtr lpTokenAttributes,
        int ImpersonationLevel,
        int TokenType,
        out SafeKernelHandle phNewToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadToken(IntPtr Thread, SafeKernelHandle Token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RevertToSelf();

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeScHandle OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeScHandle OpenServiceW(SafeScHandle hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceW(SafeScHandle hService, uint dwNumServiceArgs, IntPtr lpServiceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(SafeScHandle hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteService(SafeScHandle hService);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(
        SafeScHandle hService,
        uint infoLevel,
        out SERVICE_STATUS_PROCESS lpBuffer,
        uint cbBufSize,
        out uint pcbBytesNeeded);
}
