// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Merno.Core;

public enum WhySlowMemoryStatus
{
    Ok,
    Tight,
    Low
}

public enum WhySlowSeverity
{
    Ok,
    Info,
    Warn,
    Bad
}

public sealed record WhySlowProcessEntry(
    string Name,
    int ProcessCount,
    long RamBytes,
    double CpuPercent,
    double DiskMbPerSec);

public sealed record WhySlowDiskInfo(
    string DriveLabel,
    long FreeBytes,
    long TotalBytes,
    string MediaType,
    bool IsLowSpace)
{
    public double FreePercent => TotalBytes > 0 ? FreeBytes * 100.0 / TotalBytes : 0;
    public bool IsHdd => string.Equals(MediaType, "HDD", StringComparison.OrdinalIgnoreCase);
}

public sealed record WhySlowStartupInfo(
    int EnabledCount,
    int TotalCount,
    bool IsTooMany,
    IReadOnlyList<string> NotableNames,
    int IgnoredCount = 0);

public sealed record WhySlowReport(
    DateTime CollectedAt,
    MemorySnapshot Memory,
    WhySlowMemoryStatus MemoryStatus,
    string MemoryVerdictLabel,
    string? CacheReassuranceNote,
    IReadOnlyList<WhySlowProcessEntry> TopRam,
    IReadOnlyList<WhySlowProcessEntry> TopCpu,
    IReadOnlyList<WhySlowProcessEntry> TopDisk,
    WhySlowDiskInfo Disk,
    WhySlowStartupInfo Startup,
    WhySlowSeverity OverallSeverity,
    string OverallHeadline,
    string OverallDetails);

/// <summary>
/// Read-only "Why is my PC slow?" diagnostic report: RAM + cache, Top-5 RAM/CPU/Disk by program,
/// system disk free space & SSD/HDD type, and startup load. Makes zero system changes.
/// </summary>
public static class WhySlow
{
    public const long MinOkFreeRamBytes = 2L * 1024 * 1024 * 1024;
    public const long MinTightFreeRamBytes = 1L * 1024 * 1024 * 1024;
    public const double MinOkFreeRamPercent = 15.0;
    public const double MinTightFreeRamPercent = 8.0;

    public const long LowDiskFreeBytes = 5L * 1024 * 1024 * 1024;
    public const double LowDiskFreePercent = 10.0;

    public const int StartupTooManyThreshold = 7;
    public const long NotableStartupFileBytes = 100L * 1024 * 1024;

    private const int SampleWindowMs = 400;

    private static readonly string[] NotableStartupKeywords =
    {
        "onedrive", "teams", "discord", "steam", "chrome", "msedge", "edge",
        "spotify", "epicgames", "epic games", "battle.net", "telegram", "slack",
        "zoom", "skype", "adobe", "creative cloud", "overwolf", "riot", "ea desktop",
        "ubisoft", "gog galaxy", "wallpaper", "icue", "synapse", "armoury"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS lpIoCounters);

    /// <summary>Collects a live, strictly read-only snapshot (~400 ms sampling window for CPU and disk I/O).</summary>
    public static WhySlowReport Collect(
        IReadOnlyList<StartupItem>? preloadedStartup = null,
        Func<StartupItem, bool>? isStartupIgnored = null)
    {
        var mem = MemoryCleaner.GetSnapshot();
        var (topRam, topCpu, topDisk) = SampleProcesses();
        var disk = CollectSystemDisk();

        IReadOnlyList<StartupItem> startupItems;
        if (preloadedStartup != null)
        {
            startupItems = preloadedStartup;
        }
        else
        {
            try { startupItems = Startup.List(); }
            catch (Exception ex)
            {
                Log.Skip("WhySlow startup: " + ex.Message);
                startupItems = Array.Empty<StartupItem>();
            }
        }

        var startup = EvaluateStartup(startupItems, isStartupIgnored: isStartupIgnored);
        return BuildReport(DateTime.Now, mem, topRam, topCpu, topDisk, disk, startup);
    }

    /// <summary>Pure assembly & verdict builder so every diagnostic rule is unit-testable without OS dependencies.</summary>
    public static WhySlowReport BuildReport(
        DateTime collectedAt,
        MemorySnapshot memory,
        IReadOnlyList<WhySlowProcessEntry> topRam,
        IReadOnlyList<WhySlowProcessEntry> topCpu,
        IReadOnlyList<WhySlowProcessEntry> topDisk,
        WhySlowDiskInfo disk,
        WhySlowStartupInfo startup)
    {
        var memStatus = EvaluateMemoryStatus(memory);
        string memLabel = FormatMemoryVerdictLabel(memStatus);
        string? cacheNote = BuildCacheReassuranceNote(memory, memStatus);
        var (sev, headline, details) = BuildOverallVerdict(memory, memStatus, topRam, topCpu, topDisk, disk, startup);

        return new WhySlowReport(
            CollectedAt: collectedAt,
            Memory: memory,
            MemoryStatus: memStatus,
            MemoryVerdictLabel: memLabel,
            CacheReassuranceNote: cacheNote,
            TopRam: topRam,
            TopCpu: topCpu,
            TopDisk: topDisk,
            Disk: disk,
            Startup: startup,
            OverallSeverity: sev,
            OverallHeadline: headline,
            OverallDetails: details);
    }

    public static WhySlowMemoryStatus EvaluateMemoryStatus(MemorySnapshot memory)
    {
        if (!memory.IsValid) return WhySlowMemoryStatus.Ok;
        double freePct = memory.AvailablePhysicalBytes * 100.0 / memory.TotalPhysicalBytes;
        if (freePct >= MinOkFreeRamPercent || memory.AvailablePhysicalBytes >= MinOkFreeRamBytes)
            return WhySlowMemoryStatus.Ok;
        if (freePct >= MinTightFreeRamPercent || memory.AvailablePhysicalBytes >= MinTightFreeRamBytes)
            return WhySlowMemoryStatus.Tight;
        return WhySlowMemoryStatus.Low;
    }

    public static string FormatMemoryVerdictLabel(WhySlowMemoryStatus status) => status switch
    {
        WhySlowMemoryStatus.Ok => "в норме",
        WhySlowMemoryStatus.Tight => "почти хватает",
        _ => "не хватает"
    };

    public static string? BuildCacheReassuranceNote(MemorySnapshot memory, WhySlowMemoryStatus status)
    {
        if (status != WhySlowMemoryStatus.Ok || !memory.IsValid || memory.SystemCacheBytes <= 0)
            return null;
        return $"{FormatGb(memory.SystemCacheBytes)} в кэше — это не проблема, Windows сама отдаст кэш.";
    }

    public static bool IsLowDiskSpace(long freeBytes, long totalBytes)
    {
        if (totalBytes <= 0 || freeBytes < 0) return false;
        double pct = freeBytes * 100.0 / totalBytes;
        return pct < LowDiskFreePercent || freeBytes < LowDiskFreeBytes;
    }

    public static WhySlowStartupInfo EvaluateStartup(
        IReadOnlyList<StartupItem> items,
        Func<string, long>? fileSizeReader = null,
        Func<StartupItem, bool>? isStartupIgnored = null)
    {
        if (items == null || items.Count == 0)
            return new WhySlowStartupInfo(0, 0, false, Array.Empty<string>());

        int enabled = 0;
        int countableEnabled = 0;
        int ignoredCount = 0;
        var notable = new List<string>();
        var seenNotable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            if (item == null || !item.Enabled) continue;
            enabled++;
            if (isStartupIgnored?.Invoke(item) == true)
            {
                ignoredCount++;
                continue;
            }
            countableEnabled++;
            if (IsNotableStartupItem(item, fileSizeReader))
            {
                string display = string.IsNullOrWhiteSpace(item.Title) ? item.Name : item.Title!;
                display = display.Trim();
                if (display.Length > 0 && seenNotable.Add(display))
                    notable.Add(display);
            }
        }

        return new WhySlowStartupInfo(
            EnabledCount: enabled,
            TotalCount: items.Count,
            IsTooMany: countableEnabled >= StartupTooManyThreshold,
            NotableNames: notable,
            IgnoredCount: ignoredCount);
    }

    internal static bool IsNotableStartupItem(StartupItem item, Func<string, long>? fileSizeReader = null)
    {
        string haystack = $"{item.Name} {item.Title} {item.Command} {item.FilePath}".ToLowerInvariant();
        foreach (var kw in NotableStartupKeywords)
        {
            if (haystack.Contains(kw, StringComparison.Ordinal))
                return true;
        }

        if (!string.IsNullOrWhiteSpace(item.FilePath))
        {
            try
            {
                long sz = fileSizeReader != null
                    ? fileSizeReader(item.FilePath)
                    : (File.Exists(item.FilePath) ? new FileInfo(item.FilePath).Length : 0);
                if (sz >= NotableStartupFileBytes)
                    return true;
            }
            catch { }
        }
        return false;
    }

    /// <summary>Aggregates raw per-PID process samples by program name and returns Top-5 lists for RAM, CPU, and Disk.</summary>
    internal static (List<WhySlowProcessEntry> TopRam, List<WhySlowProcessEntry> TopCpu, List<WhySlowProcessEntry> TopDisk)
        AggregateProcessSamples(
            IEnumerable<(int Pid, string Name, long RamBytes, double CpuPercent, double DiskMbPerSec)> samples,
            int selfPid,
            string? selfName = "Merno")
    {
        var ramMap = new Dictionary<string, (string Display, int Count, long Ram)>(StringComparer.OrdinalIgnoreCase);
        var loadMap = new Dictionary<string, (string Display, int Count, long Ram, double Cpu, double Disk)>(StringComparer.OrdinalIgnoreCase);

        foreach (var s in samples)
        {
            if (string.IsNullOrWhiteSpace(s.Name)) continue;
            string key = NormalizeProcessName(s.Name);
            if (key.Length == 0) continue;

            if (ramMap.TryGetValue(key, out var r))
                ramMap[key] = (r.Display, r.Count + 1, r.Ram + Math.Max(0, s.RamBytes));
            else
                ramMap[key] = (key, 1, Math.Max(0, s.RamBytes));

            bool isSelf = s.Pid == selfPid
                || (!string.IsNullOrEmpty(selfName) && string.Equals(key, selfName, StringComparison.OrdinalIgnoreCase));
            if (isSelf) continue;

            if (loadMap.TryGetValue(key, out var l))
                loadMap[key] = (l.Display, l.Count + 1, l.Ram + Math.Max(0, s.RamBytes), l.Cpu + Math.Max(0, s.CpuPercent), l.Disk + Math.Max(0, s.DiskMbPerSec));
            else
                loadMap[key] = (key, 1, Math.Max(0, s.RamBytes), Math.Max(0, s.CpuPercent), Math.Max(0, s.DiskMbPerSec));
        }

        var topRam = ramMap.Values
            .Where(x => x.Ram > 0)
            .OrderByDescending(x => x.Ram)
            .Take(5)
            .Select(x => new WhySlowProcessEntry(x.Display, x.Count, x.Ram, 0, 0))
            .ToList();

        var topCpu = loadMap.Values
            .Where(x => x.Cpu >= 0.5)
            .OrderByDescending(x => x.Cpu)
            .Take(5)
            .Select(x => new WhySlowProcessEntry(x.Display, x.Count, x.Ram, Math.Min(100.0, x.Cpu), x.Disk))
            .ToList();

        var topDisk = loadMap.Values
            .Where(x => x.Disk >= 0.1)
            .OrderByDescending(x => x.Disk)
            .Take(5)
            .Select(x => new WhySlowProcessEntry(x.Display, x.Count, x.Ram, x.Cpu, x.Disk))
            .ToList();

        return (topRam, topCpu, topDisk);
    }

    internal static (WhySlowSeverity Severity, string Headline, string Details) BuildOverallVerdict(
        MemorySnapshot memory,
        WhySlowMemoryStatus memStatus,
        IReadOnlyList<WhySlowProcessEntry> topRam,
        IReadOnlyList<WhySlowProcessEntry> topCpu,
        IReadOnlyList<WhySlowProcessEntry> topDisk,
        WhySlowDiskInfo disk,
        WhySlowStartupInfo startup)
    {
        // Priority 1: Memory shortage
        if (memStatus == WhySlowMemoryStatus.Low)
        {
            string top = topRam.Count > 0 ? $" Больше всего занимает {topRam[0].Name} ({Sh.Size(topRam[0].RamBytes)})." : "";
            return (
                WhySlowSeverity.Bad,
                "Не хватает оперативной памяти",
                $"Свободно всего {Sh.Size(memory.AvailablePhysicalBytes)} из {Sh.Size(memory.TotalPhysicalBytes)} — Windows приходится активно использовать файл подкачки.{top}");
        }

        if (memStatus == WhySlowMemoryStatus.Tight)
        {
            string top = topRam.Count > 0 ? $" Лидер по памяти: {topRam[0].Name} ({Sh.Size(topRam[0].RamBytes)})." : "";
            return (
                WhySlowSeverity.Warn,
                "Оперативной памяти почти впритык",
                $"Доступно {Sh.Size(memory.AvailablePhysicalBytes)} из {Sh.Size(memory.TotalPhysicalBytes)}. При открытии тяжёлых программ возможны подтормаживания.{top}");
        }

        // Priority 2: Active CPU or Disk load
        double totalCpu = topCpu.Sum(x => x.CpuPercent);
        double totalDisk = topDisk.Sum(x => x.DiskMbPerSec);
        bool heavyCpu = (topCpu.Count > 0 && topCpu[0].CpuPercent >= 20.0) || totalCpu >= 45.0;
        bool heavyDisk = (topDisk.Count > 0 && topDisk[0].DiskMbPerSec >= 15.0) || totalDisk >= 25.0;

        if (heavyCpu || heavyDisk)
        {
            var parts = new List<string>();
            if (heavyCpu && topCpu.Count > 0)
                parts.Add($"процессор нагружает {topCpu[0].Name} ({topCpu[0].CpuPercent:0.#}\u00A0%)");
            if (heavyDisk && topDisk.Count > 0)
                parts.Add($"диск нагружает {topDisk[0].Name} ({topDisk[0].DiskMbPerSec:0.#}\u00A0МБ/с)");
            return (
                WhySlowSeverity.Warn,
                "Сейчас систему нагружают активные процессы",
                char.ToUpper(parts[0][0]) + parts[0][1..] + (parts.Count > 1 ? "; " + parts[1] : "") + ".");
        }

        // Priority 3: System disk HDD or low free space
        if (disk.IsLowSpace)
        {
            string hddNote = disk.IsHdd ? " Кроме того, система установлена на HDD." : "";
            return (
                WhySlowSeverity.Warn,
                $"На системном диске {disk.DriveLabel} мало свободного места",
                $"Свободно {Sh.Size(disk.FreeBytes)} ({disk.FreePercent:0.#}\u00A0%) из {Sh.Size(disk.TotalBytes)} — при нехватке места Windows работает заметно медленнее.{hddNote}");
        }

        if (disk.IsHdd)
        {
            return (
                WhySlowSeverity.Warn,
                $"Система установлена на жёсткий диск (HDD)",
                $"Диск {disk.DriveLabel} — механический HDD. Медленный запуск Windows и программ в таком случае чаще всего связан именно с диском.");
        }

        // Priority 4: Heavy startup
        if (startup.IsTooMany)
        {
            string extra = startup.NotableNames.Count > 0
                ? " Среди заметных: " + string.Join(", ", startup.NotableNames.Take(4)) + "."
                : "";
            return (
                WhySlowSeverity.Info,
                $"В автозагрузке многовато программ ({startup.EnabledCount})",
                $"Лишние программы в автозагрузке замедляют вход в Windows и занимают ресурсы в фоне.{extra}");
        }

        // Priority 5: No obvious bottleneck
        return (
            WhySlowSeverity.Ok,
            "Явного виновника не видно",
            "Память, процессор, системный диск и автозагрузка сейчас в норме. Если тормозит конкретная игра или сайт — причина, скорее всего, внутри них или в сети.");
    }

    internal static string NormalizeProcessName(string name)
    {
        string s = name.Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];
        return s;
    }

    internal static string FormatGb(long bytes)
    {
        if (bytes < 1024L * 1024 * 1024)
            return Sh.Size(bytes);
        double gb = bytes / (1024.0 * 1024.0 * 1024.0);
        return $"{gb:0.#}\u00A0ГБ";
    }

    private static WhySlowDiskInfo CollectSystemDisk()
    {
        try
        {
            string root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            char letter = char.ToUpperInvariant(root[0]);
            var di = new DriveInfo(root);
            long total = di.TotalSize;
            long free = di.AvailableFreeSpace;
            bool? seekPenalty = SysInfo.TryDetectSeekPenalty(letter);
            string media = seekPenalty == false ? "SSD" : seekPenalty == true ? "HDD" : "Неизвестно";
            return new WhySlowDiskInfo($"{letter}:", free, total, media, IsLowDiskSpace(free, total));
        }
        catch (Exception ex)
        {
            Log.Skip("WhySlow disk: " + ex.Message);
            return new WhySlowDiskInfo("C:", 0, 0, "Неизвестно", false);
        }
    }

    private sealed record ProcSnap(string Name, TimeSpan Cpu, ulong IoBytes, long WorkingSet);

    private static (List<WhySlowProcessEntry> TopRam, List<WhySlowProcessEntry> TopCpu, List<WhySlowProcessEntry> TopDisk) SampleProcesses()
    {
        int selfPid = Environment.ProcessId;
        int cores = Math.Max(1, Environment.ProcessorCount);

        var first = CaptureProcessSnapshots();
        var sw = Stopwatch.StartNew();
        Thread.Sleep(SampleWindowMs);
        var second = CaptureProcessSnapshots();
        double elapsedSec = Math.Max(0.1, sw.Elapsed.TotalSeconds);

        var rows = new List<(int Pid, string Name, long RamBytes, double CpuPercent, double DiskMbPerSec)>(second.Count);
        foreach (var (pid, snap2) in second)
        {
            if (pid == 0 || string.Equals(snap2.Name, "Idle", StringComparison.OrdinalIgnoreCase))
                continue;

            double cpuPct = 0;
            double diskMbSec = 0;
            if (first.TryGetValue(pid, out var snap1))
            {
                double cpuDeltaSec = (snap2.Cpu - snap1.Cpu).TotalSeconds;
                if (cpuDeltaSec > 0)
                    cpuPct = Math.Clamp(cpuDeltaSec / (elapsedSec * cores) * 100.0, 0.0, 100.0);

                if (snap2.IoBytes > snap1.IoBytes)
                {
                    ulong deltaBytes = snap2.IoBytes - snap1.IoBytes;
                    diskMbSec = deltaBytes / (1024.0 * 1024.0) / elapsedSec;
                }
            }

            rows.Add((pid, snap2.Name, snap2.WorkingSet, cpuPct, diskMbSec));
        }

        return AggregateProcessSamples(rows, selfPid);
    }

    private static Dictionary<int, ProcSnap> CaptureProcessSnapshots()
    {
        var map = new Dictionary<int, ProcSnap>();
        Process[] procs;
        try { procs = Process.GetProcesses(); }
        catch { return map; }

        foreach (var p in procs)
        {
            try
            {
                int pid = p.Id;
                string name = p.ProcessName;
                long ws = p.WorkingSet64;
                TimeSpan cpu = TimeSpan.Zero;
                ulong ioBytes = 0;
                try { cpu = p.TotalProcessorTime; } catch { }
                try
                {
                    if (GetProcessIoCounters(p.Handle, out var io))
                        ioBytes = io.ReadTransferCount + io.WriteTransferCount;
                }
                catch { }
                map[pid] = new ProcSnap(name, cpu, ioBytes, ws);
            }
            catch { }
            finally
            {
                try { p.Dispose(); } catch { }
            }
        }
        return map;
    }
}
