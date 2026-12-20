// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Globalization;
using System.Runtime.InteropServices;

namespace Merno.Core;

/// <summary>Memory areas that can be cleaned via Windows Native API (clean-room implementation using NtSetSystemInformation).</summary>
[Flags]
public enum MemoryCleanAreas
{
    None = 0,
    /// <summary>Working sets of user and system processes.</summary>
    WorkingSets = 1 << 0,
    /// <summary>Windows system file cache working set.</summary>
    SystemFileCache = 1 << 1,
    /// <summary>Standby page list (cached pages of all priorities).</summary>
    StandbyList = 1 << 2,
    /// <summary>Priority-0 standby page list (lowest priority cached pages).</summary>
    StandbyListLowPriority = 1 << 3,
    /// <summary>Modified page list (flushes dirty pages to disk; disabled by default).</summary>
    ModifiedPageList = 1 << 4,
    /// <summary>Combine identical physical memory pages (Windows 10+).</summary>
    CombineMemoryLists = 1 << 5,
    /// <summary>Flush registry cache (Windows 8.1+).</summary>
    RegistryCache = 1 << 6,

    /// <summary>Areas that may cause brief system freezes (excluded from defaults and background auto-clean).</summary>
    FreezeProne = StandbyList | ModifiedPageList,

    /// <summary>Safe default mask for smooth cleaning without brief system freezes (excludes StandbyList and ModifiedPageList).</summary>
    Default = WorkingSets | SystemFileCache | StandbyListLowPriority | CombineMemoryLists | RegistryCache,

    /// <summary>All known memory clean areas.</summary>
    All = WorkingSets | SystemFileCache | StandbyList | StandbyListLowPriority | ModifiedPageList | CombineMemoryLists | RegistryCache
}

/// <summary>Point-in-time snapshot of Windows physical RAM, system cache, and commit charge.</summary>
public sealed record MemorySnapshot(
    long TotalPhysicalBytes,
    long AvailablePhysicalBytes,
    long UsedPhysicalBytes,
    int LoadPercent,
    long SystemCacheBytes,
    long CommitTotalBytes,
    long CommitLimitBytes)
{
    public static readonly MemorySnapshot Empty = new(0, 0, 0, 0, 0, 0, 0);
    public bool IsValid => TotalPhysicalBytes > 0;
}

/// <summary>Outcome of a memory cleanup pass.</summary>
public sealed record MemoryCleanResult(
    bool Ok,
    MemorySnapshot Before,
    MemorySnapshot After,
    long FreedBytes,
    MemoryCleanAreas SucceededAreas,
    MemoryCleanAreas FailedAreas,
    string? Error);

/// <summary>Reason why background automatic RAM cleaning was triggered.</summary>
public enum RamAutoCleanTrigger
{
    None = 0,
    Interval = 1,
    Threshold = 2
}

/// <summary>
/// Reads live RAM statistics and cleans Windows memory lists (Working Sets, System File Cache,
/// Standby Lists, Modified Page List, Combine Memory Lists) using NtSetSystemInformation.
/// </summary>
public static class MemoryCleaner
{
    public static readonly int[] AutoCleanIntervalOptions = [0, 5, 15, 30, 60];
    public static readonly int[] AutoCleanDevIntervalOptions = [0, 1, 5, 15, 30, 60];
    public static readonly int[] AutoCleanThresholdOptions = [0, 70, 80, 90];
    public const int AutoCleanDevIntervalMinutes = 1;
    public const int DefaultAutoCleanIntervalMinutes = 30;
    public const int DefaultAutoCleanThresholdPercent = 80;
    public static readonly TimeSpan AutoCleanThresholdCooldown = TimeSpan.FromMinutes(2);
    private const int SystemFileCacheInformationClass = 21;
    private const int SystemMemoryListInformationClass = 80;
    private const int SystemFileCacheInformationExClass = 81;
    private const int SystemCombinePhysicalMemoryInformationClass = 130;
    private const int SystemRegistryReconciliationInformationClass = 155;

    private const int MemoryEmptyWorkingSets = 2;
    private const int MemoryFlushModifiedList = 3;
    private const int MemoryPurgeStandbyList = 4;
    private const int MemoryPurgeLowPriorityStandbyList = 5;

    private const int StatusSuccess = 0;
    private const int StatusInvalidInfoClass = unchecked((int)0xC0000003);
    private const int StatusNotImplemented = unchecked((int)0xC0000002);

    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;
    private const int ErrorSuccess = 0;

    private const string SeIncreaseQuotaName = "SeIncreaseQuotaPrivilege";
    private const string SeProfileSingleProcessName = "SeProfileSingleProcessPrivilege";

    /// <summary>Sanitizes a persisted bitmask so unknown bits are stripped; falls back to Default if invalid.</summary>
    public static MemoryCleanAreas SanitizeAreas(int rawMask, bool fallbackToDefault = true)
    {
        var masked = (MemoryCleanAreas)rawMask & MemoryCleanAreas.All;
        if (masked == MemoryCleanAreas.None && fallbackToDefault)
            return MemoryCleanAreas.Default;
        return masked;
    }

    /// <summary>
    /// Returns areas safe for unattended background auto-clean by stripping FreezeProne flags
    /// (StandbyList and ModifiedPageList) to avoid brief system stalls.
    /// </summary>
    public static MemoryCleanAreas GetAutoCleanAreas(MemoryCleanAreas selected)
    {
        var masked = selected & MemoryCleanAreas.All;
        if (masked == MemoryCleanAreas.None) return MemoryCleanAreas.None;
        var smooth = masked & ~MemoryCleanAreas.FreezeProne;
        return smooth != MemoryCleanAreas.None ? smooth : MemoryCleanAreas.Default;
    }

    /// <summary>Sanitizes auto-clean interval minutes to a supported option.</summary>
    public static int SanitizeAutoCleanInterval(int minutes, bool allowDevInterval = false)
    {
        var allowed = allowDevInterval ? AutoCleanDevIntervalOptions : AutoCleanIntervalOptions;
        return Array.IndexOf(allowed, minutes) >= 0 ? minutes : DefaultAutoCleanIntervalMinutes;
    }

    /// <summary>Sanitizes auto-clean load threshold percent to a supported option.</summary>
    public static int SanitizeAutoCleanThreshold(int percent) =>
        Array.IndexOf(AutoCleanThresholdOptions, percent) >= 0 ? percent : DefaultAutoCleanThresholdPercent;

    /// <summary>Evaluates whether background auto-clean should fire now by threshold or interval.</summary>
    public static RamAutoCleanTrigger EvaluateAutoCleanTrigger(
        bool enabled,
        int intervalMinutes,
        int thresholdPercent,
        MemorySnapshot snapshot,
        DateTime nowUtc,
        DateTime lastIntervalBaseUtc,
        DateTime lastCleanUtc,
        bool allowDevInterval = false)
    {
        if (!enabled) return RamAutoCleanTrigger.None;

        int interval = SanitizeAutoCleanInterval(intervalMinutes, allowDevInterval);
        int threshold = SanitizeAutoCleanThreshold(thresholdPercent);
        if (interval <= 0 && threshold <= 0) return RamAutoCleanTrigger.None;

        if (threshold > 0 && snapshot.IsValid && snapshot.LoadPercent >= threshold)
        {
            if (lastCleanUtc == DateTime.MinValue || (nowUtc - lastCleanUtc) >= AutoCleanThresholdCooldown)
                return RamAutoCleanTrigger.Threshold;
        }

        if (interval > 0 && (nowUtc - lastIntervalBaseUtc) >= TimeSpan.FromMinutes(interval))
            return RamAutoCleanTrigger.Interval;

        return RamAutoCleanTrigger.None;
    }

    /// <summary>Reads current physical RAM, system cache, and commit statistics without requiring admin rights.</summary>
    public static MemorySnapshot GetSnapshot()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status))
            return MemorySnapshot.Empty;

        long total = ClampToInt64(status.ullTotalPhys);
        long avail = Math.Min(total, ClampToInt64(status.ullAvailPhys));
        long used = Math.Max(0L, total - avail);
        int load = (int)Math.Clamp(status.dwMemoryLoad, 0u, 100u);

        long cache = 0;
        long commitTotal = 0;
        long commitLimit = 0;

        var perf = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
        if (K32GetPerformanceInfo(out perf, perf.cb))
        {
            ulong pageSize = perf.PageSize;
            cache = ClampProductToInt64(perf.SystemCache, pageSize);
            commitTotal = ClampProductToInt64(perf.CommitTotal, pageSize);
            commitLimit = ClampProductToInt64(perf.CommitLimit, pageSize);
        }

        return new MemorySnapshot(total, avail, used, load, cache, commitTotal, commitLimit);
    }

    /// <summary>Cleans selected Windows memory areas. Requires administrator privileges.</summary>
    public static MemoryCleanResult Clean(MemoryCleanAreas areas)
    {
        areas &= MemoryCleanAreas.All;
        var before = GetSnapshot();
        if (areas == MemoryCleanAreas.None)
            return new MemoryCleanResult(false, before, before, 0, MemoryCleanAreas.None, MemoryCleanAreas.None,
                "Выберите хотя бы одну область памяти для очистки.");

        if (!Environment.IsPrivilegedProcess)
            return new MemoryCleanResult(false, before, before, 0, MemoryCleanAreas.None, areas,
                "Для очистки памяти нужны права администратора.");

        bool hasProfilePriv = EnablePrivilege(SeProfileSingleProcessName);
        bool hasQuotaPriv = EnablePrivilege(SeIncreaseQuotaName);

        var succeeded = MemoryCleanAreas.None;
        var failed = MemoryCleanAreas.None;
        var logErrors = new List<string>();
        var userErrors = new List<string>();

        void RunListCommand(MemoryCleanAreas area, int command, string logLabel, string userLabel)
        {
            if ((areas & area) == 0) return;
            if (!hasProfilePriv)
            {
                failed |= area;
                logErrors.Add($"{logLabel}: нет привилегии {SeProfileSingleProcessName}");
                userErrors.Add(userLabel);
                return;
            }
            int cmd = command;
            int nt = NtSetSystemInformation(SystemMemoryListInformationClass, ref cmd, sizeof(int));
            if (nt == StatusSuccess)
            {
                succeeded |= area;
            }
            else
            {
                failed |= area;
                logErrors.Add($"{logLabel} (0x{nt:X8})");
                userErrors.Add(userLabel);
            }
        }

        // Order matters for this clean-room Windows Native API pass:
        // 1. Trim working sets -> pages move to modified/standby lists
        RunListCommand(MemoryCleanAreas.WorkingSets, MemoryEmptyWorkingSets, "Рабочие наборы", "неиспользуемая память программ");

        // 2. Trim system file cache
        if ((areas & MemoryCleanAreas.SystemFileCache) != 0)
        {
            if (!hasQuotaPriv)
            {
                failed |= MemoryCleanAreas.SystemFileCache;
                logErrors.Add($"Системный кэш: нет привилегии {SeIncreaseQuotaName}");
                userErrors.Add("кэш файлов Windows");
            }
            else
            {
                var sfci = new SYSTEM_FILECACHE_INFORMATION
                {
                    MinimumWorkingSet = unchecked((nuint)(-1L)),
                    MaximumWorkingSet = unchecked((nuint)(-1L))
                };
                int sfciSize = Marshal.SizeOf<SYSTEM_FILECACHE_INFORMATION>();
                int nt = NtSetSystemInformation(SystemFileCacheInformationExClass, ref sfci, sfciSize);
                if (nt == StatusInvalidInfoClass || nt == StatusNotImplemented)
                    nt = NtSetSystemInformation(SystemFileCacheInformationClass, ref sfci, sfciSize);
                if (nt == StatusSuccess)
                    succeeded |= MemoryCleanAreas.SystemFileCache;
                else
                {
                    failed |= MemoryCleanAreas.SystemFileCache;
                    logErrors.Add($"Системный кэш (0x{nt:X8})");
                    userErrors.Add("кэш файлов Windows");
                }
            }
        }

        // 3. Flush modified page list (if requested) -> pages move to standby list
        RunListCommand(MemoryCleanAreas.ModifiedPageList, MemoryFlushModifiedList, "Изменённые страницы", "изменённые страницы памяти");

        // 4. Purge standby lists (full standby covers priority-0 too, but priority-0 can be run on its own)
        if ((areas & MemoryCleanAreas.StandbyList) != 0)
        {
            RunListCommand(MemoryCleanAreas.StandbyList, MemoryPurgeStandbyList, "Резервный список", "весь резервный кэш");
            if ((areas & MemoryCleanAreas.StandbyListLowPriority) != 0 && (succeeded & MemoryCleanAreas.StandbyList) != 0)
                succeeded |= MemoryCleanAreas.StandbyListLowPriority;
            else if ((areas & MemoryCleanAreas.StandbyListLowPriority) != 0)
                RunListCommand(MemoryCleanAreas.StandbyListLowPriority, MemoryPurgeLowPriorityStandbyList, "Резервный список (приоритет 0)", "кэш низкого приоритета");
        }
        else if ((areas & MemoryCleanAreas.StandbyListLowPriority) != 0)
        {
            RunListCommand(MemoryCleanAreas.StandbyListLowPriority, MemoryPurgeLowPriorityStandbyList, "Резервный список (приоритет 0)", "кэш низкого приоритета");
        }

        // 5. Flush registry cache (Windows 8.1+, SystemRegistryReconciliationInformation)
        if ((areas & MemoryCleanAreas.RegistryCache) != 0)
        {
            int nt = NtSetSystemInformation(SystemRegistryReconciliationInformationClass, IntPtr.Zero, 0);
            if (nt == StatusSuccess)
                succeeded |= MemoryCleanAreas.RegistryCache;
            else if (nt != StatusNotImplemented && nt != StatusInvalidInfoClass)
            {
                failed |= MemoryCleanAreas.RegistryCache;
                logErrors.Add($"Кэш реестра (0x{nt:X8})");
                userErrors.Add("кэш реестра");
            }
        }

        // 6. Combine identical physical memory pages (Windows 10+)
        if ((areas & MemoryCleanAreas.CombineMemoryLists) != 0)
        {
            if (!hasProfilePriv)
            {
                failed |= MemoryCleanAreas.CombineMemoryLists;
                logErrors.Add($"Объединение страниц: нет привилегии {SeProfileSingleProcessName}");
                userErrors.Add("объединение одинаковых страниц");
            }
            else
            {
                var combine = new MEMORY_COMBINE_INFORMATION_EX();
                int nt = NtSetSystemInformation(SystemCombinePhysicalMemoryInformationClass, ref combine, Marshal.SizeOf<MEMORY_COMBINE_INFORMATION_EX>());
                if (nt == StatusSuccess)
                    succeeded |= MemoryCleanAreas.CombineMemoryLists;
                else if (nt != StatusNotImplemented && nt != StatusInvalidInfoClass)
                {
                    failed |= MemoryCleanAreas.CombineMemoryLists;
                    logErrors.Add($"Объединение страниц (0x{nt:X8})");
                    userErrors.Add("объединение одинаковых страниц");
                }
            }
        }

        var after = GetSnapshot();
        long freed = ComputeFreedBytes(before, after);
        bool ok = succeeded != MemoryCleanAreas.None;
        string? logError = logErrors.Count > 0 ? string.Join("; ", logErrors) : null;
        string? userError = userErrors.Count > 0
            ? $"Не удалось очистить: {string.Join(", ", userErrors.Distinct())}. Подробности записаны в журнал (Настройки → Журнал)."
            : null;

        if (ok)
        {
            Log.Ok($"Очистка ОЗУ: освобождено {Sh.Size(freed)} (было {Sh.Size(before.UsedPhysicalBytes)}, стало {Sh.Size(after.UsedPhysicalBytes)})");
            if (logError != null)
                Log.Warn("Очистка ОЗУ (часть областей не очищена): " + logError);
        }
        else
            Log.Warn("Очистка ОЗУ не выполнена: " + (logError ?? "неизвестная ошибка"));

        return new MemoryCleanResult(ok, before, after, freed, succeeded, failed, userError);
    }

    internal static long ComputeFreedBytes(MemorySnapshot before, MemorySnapshot after)
    {
        if (!before.IsValid || !after.IsValid) return 0;
        long diff = before.UsedPhysicalBytes - after.UsedPhysicalBytes;
        return diff > 0 ? diff : 0;
    }

    /// <summary>Formats a user-friendly status message after cleaning RAM.</summary>
    public static string FormatResultMessage(long freedBytes) =>
        freedBytes > 0
            ? $"Освобождено {Sh.Size(freedBytes)} памяти, занятой кэшем. Позже Windows снова использует её под кэш."
            : "Свободной памяти не прибавилось. Windows использует свободную память под кэш.";

    /// <summary>Formats the persisted last RAM cleanup status line and optional next auto-clean schedule.</summary>
    public static string FormatLastCleanStatus(
        DateTime lastCleanUtc,
        long freedBytes,
        bool wasAuto,
        DateTime nowLocal,
        bool autoEnabled,
        bool isAdmin,
        int intervalMinutes,
        DateTime intervalBaseUtc,
        int thresholdPercent = 0)
    {
        string prefix;
        if (lastCleanUtc != default)
        {
            DateTime lastLocal = (lastCleanUtc.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(lastCleanUtc, DateTimeKind.Utc)
                : lastCleanUtc).ToLocalTime();

            string when;
            if (lastLocal.Date == nowLocal.Date)
                when = "сегодня в " + lastLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
            else if (lastLocal.Date == nowLocal.Date.AddDays(-1))
                when = "вчера в " + lastLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
            else
                when = lastLocal.ToString("dd.MM", CultureInfo.InvariantCulture) + " в " + lastLocal.ToString("HH:mm", CultureInfo.InvariantCulture);

            string src = wasAuto ? " автоматически" : " вручную";
            string freed = freedBytes > 0 ? $"освободилось {Sh.Size(freedBytes)}." : "свободной памяти не прибавилось.";
            prefix = $"Последняя очистка прошла {when}{src}: {freed}";
        }
        else
        {
            prefix = "Очистка памяти ещё не выполнялась.";
        }

        if (autoEnabled && isAdmin)
        {
            string? nextSentence = null;
            if (intervalMinutes > 0)
            {
                DateTime nowUtc = nowLocal.ToUniversalTime();
                DateTime baseUtc = intervalBaseUtc == default
                    ? nowUtc
                    : intervalBaseUtc.Kind switch
                    {
                        DateTimeKind.Local => intervalBaseUtc.ToUniversalTime(),
                        DateTimeKind.Unspecified => DateTime.SpecifyKind(intervalBaseUtc, DateTimeKind.Utc),
                        _ => intervalBaseUtc
                    };

                DateTime nextUtc = baseUtc.AddMinutes(intervalMinutes);
                DateTime nextLocal = nextUtc.ToLocalTime();

                string nextWhen;
                if (nextLocal.Date == nowLocal.Date)
                    nextWhen = nextLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
                else if (nextLocal.Date == nowLocal.Date.AddDays(1))
                    nextWhen = "завтра в " + nextLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
                else
                    nextWhen = nextLocal.ToString("dd.MM", CultureInfo.InvariantCulture) + " в " + nextLocal.ToString("HH:mm", CultureInfo.InvariantCulture);

                bool hasPreposition = nextWhen.Contains(" в ", StringComparison.Ordinal);
                TimeSpan remaining = nextUtc - nowUtc;
                string timerPart;
                if (remaining <= TimeSpan.FromMinutes(1))
                {
                    timerPart = hasPreposition
                        ? $"скоро ({nextWhen})"
                        : $"скоро (в {nextWhen})";
                }
                else
                {
                    int minutes = (int)Math.Ceiling(remaining.TotalMinutes);
                    string minStr = minutes.ToString(CultureInfo.InvariantCulture);
                    timerPart = hasPreposition
                        ? $"примерно {nextWhen} (через ~{minStr} мин)"
                        : $"примерно в {nextWhen} (через ~{minStr} мин)";
                }

                nextSentence = thresholdPercent > 0
                    ? $"Следующая очистка — {timerPart} или раньше, если загрузка памяти достигнет {thresholdPercent.ToString(CultureInfo.InvariantCulture)}\u00A0%."
                    : $"Следующая очистка — {timerPart}.";
            }
            else if (thresholdPercent > 0)
            {
                nextSentence = $"Следующая очистка — когда загрузка памяти достигнет {thresholdPercent.ToString(CultureInfo.InvariantCulture)}\u00A0%.";
            }

            if (nextSentence != null)
                return $"{prefix} {nextSentence} Автоочистка работает, пока программа запущена от имени администратора.";
        }

        return prefix;
    }

    private static bool EnablePrivilege(string name)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out token))
                return false;
            if (!LookupPrivilegeValueW(null, name, out var luid))
                return false;

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SePrivilegeEnabled
            };

            if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero))
                return false;

            return Marshal.GetLastWin32Error() == ErrorSuccess;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    private static long ClampToInt64(ulong value) => value >= long.MaxValue ? long.MaxValue : (long)value;

    private static long ClampProductToInt64(nuint count, ulong pageSize)
    {
        if (count == 0 || pageSize == 0) return 0;
        ulong c = count;
        if (c > (ulong)long.MaxValue / pageSize) return long.MaxValue;
        return (long)(c * pageSize);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_FILECACHE_INFORMATION
    {
        public nuint CurrentSize;
        public nuint PeakSize;
        public uint PageFaultCount;
        public nuint MinimumWorkingSet;
        public nuint MaximumWorkingSet;
        public nuint CurrentSizeIncludingTransitionInPages;
        public nuint PeakSizeIncludingTransitionInPages;
        public uint TransitionRePurposeCount;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_COMBINE_INFORMATION_EX
    {
        public IntPtr Handle;
        public nuint PagesCombined;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetPerformanceInfo(out PERFORMANCE_INFORMATION pPerformanceInformation, uint cb);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState,
        uint bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(
        int systemInformationClass,
        ref int systemInformation,
        int systemInformationLength);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(
        int systemInformationClass,
        ref SYSTEM_FILECACHE_INFORMATION systemInformation,
        int systemInformationLength);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(
        int systemInformationClass,
        ref MEMORY_COMBINE_INFORMATION_EX systemInformation,
        int systemInformationLength);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(
        int systemInformationClass,
        IntPtr systemInformation,
        int systemInformationLength);
}
