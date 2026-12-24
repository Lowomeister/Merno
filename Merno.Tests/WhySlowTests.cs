// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class WhySlowTests
{
    private const long Gb = 1024L * 1024 * 1024;
    private const long Mb = 1024L * 1024;

    [Fact]
    public void EvaluateMemoryStatus_RespectsPercentAndAbsoluteThresholds()
    {
        // >= 15% free -> Ok
        Assert.Equal(WhySlowMemoryStatus.Ok, WhySlow.EvaluateMemoryStatus(
            new MemorySnapshot(16 * Gb, 3 * Gb, 13 * Gb, 81, 4 * Gb, 14 * Gb, 20 * Gb)));

        // < 15% free, but >= 2 GB free (e.g. 64 GB machine with 3 GB free) -> Ok
        Assert.Equal(WhySlowMemoryStatus.Ok, WhySlow.EvaluateMemoryStatus(
            new MemorySnapshot(64 * Gb, 3 * Gb, 61 * Gb, 95, 10 * Gb, 62 * Gb, 70 * Gb)));

        // 10% free on 8 GB (800 MB) -> Tight (>= 8%)
        Assert.Equal(WhySlowMemoryStatus.Tight, WhySlow.EvaluateMemoryStatus(
            new MemorySnapshot(8 * Gb, (long)(0.8 * Gb), (long)(7.2 * Gb), 90, 1 * Gb, 7 * Gb, 12 * Gb)));

        // 6% free on 16 GB (~960 MB < 1 GB and < 8%) -> Low
        Assert.Equal(WhySlowMemoryStatus.Low, WhySlow.EvaluateMemoryStatus(
            new MemorySnapshot(16 * Gb, 900 * Mb, 16 * Gb - 900 * Mb, 94, 500 * Mb, 16 * Gb, 20 * Gb)));
    }

    [Fact]
    public void CacheReassuranceNote_AppearsOnlyWhenMemoryIsOk()
    {
        var okMem = new MemorySnapshot(16 * Gb, 6 * Gb, 10 * Gb, 62, 4 * Gb, 11 * Gb, 20 * Gb);
        string? note = WhySlow.BuildCacheReassuranceNote(okMem, WhySlowMemoryStatus.Ok);
        Assert.NotNull(note);
        Assert.Contains("в кэше", note);
        Assert.Contains("Windows сама отдаст кэш", note);

        Assert.Null(WhySlow.BuildCacheReassuranceNote(okMem, WhySlowMemoryStatus.Low));
        Assert.Null(WhySlow.BuildCacheReassuranceNote(okMem, WhySlowMemoryStatus.Tight));
    }

    [Fact]
    public void AggregateProcessSamples_GroupsByProgramAndExcludesSelfFromCpuAndDisk()
    {
        var samples = new (int Pid, string Name, long RamBytes, double CpuPercent, double DiskMbPerSec)[]
        {
            (100, "chrome", 400 * Mb, 8.0, 2.0),
            (101, "chrome.exe", 600 * Mb, 12.5, 3.5),
            (200, "Merno", 150 * Mb, 35.0, 50.0), // self excluded from CPU/Disk
            (300, "Discord", 300 * Mb, 2.0, 0.5),
        };

        var (topRam, topCpu, topDisk) = WhySlow.AggregateProcessSamples(samples, selfPid: 200);

        Assert.Equal("chrome", topRam[0].Name);
        Assert.Equal(2, topRam[0].ProcessCount);
        Assert.Equal(1000 * Mb, topRam[0].RamBytes);

        Assert.DoesNotContain(topCpu, x => x.Name.Equals("Merno", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(topDisk, x => x.Name.Equals("Merno", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("chrome", topCpu[0].Name);
        Assert.Equal(20.5, topCpu[0].CpuPercent, 1);
        Assert.Equal(5.5, topDisk[0].DiskMbPerSec, 1);
    }

    [Fact]
    public void EvaluateStartup_FlagsNotableAppsLargeFilesAndTooManyThreshold()
    {
        var items = new List<StartupItem>
        {
            new() { Name = "OneDrive", Enabled = true },
            new() { Name = "Discord", Enabled = true },
            new() { Name = "Steam", Enabled = true },
            new() { Name = "DisabledSpotify", Enabled = false },
            new() { Name = "CustomTool", FilePath = @"C:\big.exe", Enabled = true },
            new() { Name = "Helper1", Enabled = true },
            new() { Name = "Helper2", Enabled = true },
            new() { Name = "Helper3", Enabled = true },
        };

        var info = WhySlow.EvaluateStartup(items, path => path == @"C:\big.exe" ? 120 * Mb : 1 * Mb);
        Assert.Equal(7, info.EnabledCount);
        Assert.Equal(8, info.TotalCount);
        Assert.True(info.IsTooMany);
        Assert.Contains("OneDrive", info.NotableNames);
        Assert.Contains("Discord", info.NotableNames);
        Assert.Contains("Steam", info.NotableNames);
        Assert.Contains("CustomTool", info.NotableNames);
        Assert.DoesNotContain("DisabledSpotify", info.NotableNames);
    }

    [Fact]
    public void EvaluateStartup_ExcludesIgnoredItemsFromNotableAndTooManyWhileCountingThem()
    {
        var items = new List<StartupItem>
        {
            new() { Name = "OneDrive", Enabled = true },
            new() { Name = "Discord", Enabled = true },
            new() { Name = "Steam", Enabled = true },
            new() { Name = "Helper1", Enabled = true },
            new() { Name = "Helper2", Enabled = true },
            new() { Name = "Helper3", Enabled = true },
            new() { Name = "Helper4", Enabled = true },
            new() { Name = "DisabledSpotify", Enabled = false },
        };

        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "OneDrive", "Discord" };
        var info = WhySlow.EvaluateStartup(items, isStartupIgnored: item => ignored.Contains(item.Name));

        Assert.Equal(7, info.EnabledCount);
        Assert.Equal(8, info.TotalCount);
        Assert.Equal(2, info.IgnoredCount);
        Assert.False(info.IsTooMany);
        Assert.DoesNotContain("OneDrive", info.NotableNames);
        Assert.DoesNotContain("Discord", info.NotableNames);
        Assert.Contains("Steam", info.NotableNames);
    }

    [Fact]
    public void OverallVerdict_FollowsPriorityMemoryThenLoadThenDiskThenStartupThenClean()
    {
        var okMem = new MemorySnapshot(16 * Gb, 8 * Gb, 8 * Gb, 50, 3 * Gb, 9 * Gb, 20 * Gb);
        var lowMem = new MemorySnapshot(16 * Gb, 500 * Mb, 16 * Gb - 500 * Mb, 97, 200 * Mb, 16 * Gb, 18 * Gb);
        var okDisk = new WhySlowDiskInfo("C:", 120 * Gb, 500 * Gb, "SSD", IsLowSpace: false);
        var hddDisk = new WhySlowDiskInfo("C:", 120 * Gb, 500 * Gb, "HDD", IsLowSpace: false);
        var lowDisk = new WhySlowDiskInfo("C:", 3 * Gb, 500 * Gb, "SSD", IsLowSpace: true);
        var okStartup = new WhySlowStartupInfo(3, 5, IsTooMany: false, Array.Empty<string>());
        var manyStartup = new WhySlowStartupInfo(9, 10, IsTooMany: true, new[] { "Steam", "Discord" });
        var empty = Array.Empty<WhySlowProcessEntry>();
        var heavyCpu = new[] { new WhySlowProcessEntry("Encoder", 1, 500 * Mb, 65.0, 0) };

        // 1. Memory wins over everything
        var r1 = WhySlow.BuildReport(DateTime.Now, lowMem, empty, heavyCpu, empty, lowDisk, manyStartup);
        Assert.Equal(WhySlowSeverity.Bad, r1.OverallSeverity);
        Assert.Contains("памяти", r1.OverallHeadline, StringComparison.OrdinalIgnoreCase);

        // 2. Active CPU/Disk load wins over HDD/startup
        var r2 = WhySlow.BuildReport(DateTime.Now, okMem, empty, heavyCpu, empty, hddDisk, manyStartup);
        Assert.Equal(WhySlowSeverity.Warn, r2.OverallSeverity);
        Assert.Contains("Encoder", r2.OverallDetails);

        // 3. Low disk space wins over startup
        var r3 = WhySlow.BuildReport(DateTime.Now, okMem, empty, empty, empty, lowDisk, manyStartup);
        Assert.Equal(WhySlowSeverity.Warn, r3.OverallSeverity);
        Assert.Contains("мало свободного места", r3.OverallHeadline, StringComparison.OrdinalIgnoreCase);

        // 4. HDD wins over startup
        var r4 = WhySlow.BuildReport(DateTime.Now, okMem, empty, empty, empty, hddDisk, manyStartup);
        Assert.Equal(WhySlowSeverity.Warn, r4.OverallSeverity);
        Assert.Contains("HDD", r4.OverallHeadline);

        // 5. Startup when >= 7
        var r5 = WhySlow.BuildReport(DateTime.Now, okMem, empty, empty, empty, okDisk, manyStartup);
        Assert.Equal(WhySlowSeverity.Info, r5.OverallSeverity);
        Assert.Contains("автозагрузке", r5.OverallHeadline, StringComparison.OrdinalIgnoreCase);

        // 6. Clean verdict when everything is healthy
        var r6 = WhySlow.BuildReport(DateTime.Now, okMem, empty, empty, empty, okDisk, okStartup);
        Assert.Equal(WhySlowSeverity.Ok, r6.OverallSeverity);
        Assert.Contains("Явного виновника не видно", r6.OverallHeadline);
        Assert.DoesNotContain("освободить", r6.OverallDetails, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ускорено", r6.OverallDetails, StringComparison.OrdinalIgnoreCase);
    }
}
