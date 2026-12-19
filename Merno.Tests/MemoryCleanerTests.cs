// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class MemoryCleanerTests
{
    [Fact]
    public void GetSnapshot_ReturnsValidPhysicalMemoryMetrics()
    {
        var snap = MemoryCleaner.GetSnapshot();
        Assert.True(snap.IsValid);
        Assert.True(snap.TotalPhysicalBytes > 0);
        Assert.InRange(snap.AvailablePhysicalBytes, 0, snap.TotalPhysicalBytes);
        Assert.Equal(snap.TotalPhysicalBytes - snap.AvailablePhysicalBytes, snap.UsedPhysicalBytes);
        Assert.InRange(snap.LoadPercent, 0, 100);
        Assert.True(snap.SystemCacheBytes >= 0);
        Assert.True(snap.CommitLimitBytes >= 0);
    }

    [Fact]
    public void SanitizeAreas_StripsUnknownBitsAndHandlesDefaults()
    {
        Assert.Equal(MemoryCleanAreas.Default, MemoryCleaner.SanitizeAreas(0));
        Assert.Equal(MemoryCleanAreas.None, MemoryCleaner.SanitizeAreas(0, fallbackToDefault: false));
        Assert.False(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.ModifiedPageList));
        Assert.False(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.StandbyList));
        Assert.True(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.WorkingSets));
        Assert.True(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.SystemFileCache));
        Assert.True(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.StandbyListLowPriority));
        Assert.True(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.RegistryCache));

        int withGarbage = (int)(MemoryCleanAreas.WorkingSets | MemoryCleanAreas.SystemFileCache) | (1 << 20);
        Assert.Equal(MemoryCleanAreas.WorkingSets | MemoryCleanAreas.SystemFileCache, MemoryCleaner.SanitizeAreas(withGarbage));
        Assert.Equal(MemoryCleanAreas.Default, MemoryCleaner.SanitizeAreas(1 << 20));
    }

    [Fact]
    public void GetAutoCleanAreas_StripsFreezeProneFlags()
    {
        var all = MemoryCleanAreas.All;
        var auto = MemoryCleaner.GetAutoCleanAreas(all);
        Assert.False(auto.HasFlag(MemoryCleanAreas.StandbyList));
        Assert.False(auto.HasFlag(MemoryCleanAreas.ModifiedPageList));
        Assert.True(auto.HasFlag(MemoryCleanAreas.WorkingSets));
        Assert.True(auto.HasFlag(MemoryCleanAreas.SystemFileCache));
        Assert.True(auto.HasFlag(MemoryCleanAreas.StandbyListLowPriority));
        Assert.True(auto.HasFlag(MemoryCleanAreas.RegistryCache));

        // If user selected only freeze-prone areas, auto-clean falls back to safe Default
        Assert.Equal(MemoryCleanAreas.Default, MemoryCleaner.GetAutoCleanAreas(MemoryCleanAreas.StandbyList | MemoryCleanAreas.ModifiedPageList));
        Assert.Equal(MemoryCleanAreas.None, MemoryCleaner.GetAutoCleanAreas(MemoryCleanAreas.None));
    }

    [Fact]
    public void ComputeFreedBytes_ClampsNegativeAndInvalidSnapshots()
    {
        var before = new MemorySnapshot(16_000, 6_000, 10_000, 62, 2_000, 12_000, 20_000);
        var afterLess = new MemorySnapshot(16_000, 8_500, 7_500, 46, 1_000, 10_000, 20_000);
        var afterMore = new MemorySnapshot(16_000, 5_000, 11_000, 68, 2_100, 12_500, 20_000);

        Assert.Equal(2_500, MemoryCleaner.ComputeFreedBytes(before, afterLess));
        Assert.Equal(0, MemoryCleaner.ComputeFreedBytes(before, afterMore));
        Assert.Equal(0, MemoryCleaner.ComputeFreedBytes(MemorySnapshot.Empty, afterLess));
        Assert.Equal(0, MemoryCleaner.ComputeFreedBytes(before, MemorySnapshot.Empty));
    }

    [Fact]
    public void Clean_WithNoAreas_ReturnsFailure()
    {
        var res = MemoryCleaner.Clean(MemoryCleanAreas.None);
        Assert.False(res.Ok);
        Assert.Equal(0, res.FreedBytes);
        Assert.False(string.IsNullOrWhiteSpace(res.Error));
    }

    [Fact]
    public void ElevatedJob_WithZeroCleanMemoryMask_ReturnsFailure()
    {
        var res = ElevatedJobRunner.Execute(new ElevatedJob { CleanMemoryMask = 0 });
        Assert.False(res.Ok);
        Assert.Contains("Очистка ОЗУ", res.Message ?? "");
    }

    [Fact]
    public void RamCleanMask_PersistsInUserUiSettings()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-ram-mask-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string sysPath = Path.Combine(root, "settings.json");
            string userPath = Path.Combine(root, "ui-settings.json");

            int customMask = (int)(MemoryCleanAreas.WorkingSets | MemoryCleanAreas.StandbyListLowPriority);
            var user = new AppSettings
            {
                RamCleanMask = customMask,
                UiUpdatedUtc = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc)
            };
            user.SaveUserTo(userPath);

            var loaded = AppSettings.LoadMerged(sysPath, userPath, isPrivileged: false, warning: m => throw new Exception(m));
            Assert.Equal(customMask, loaded.RamCleanMask);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void SanitizeAutoCleanOptions_AcceptsValidAndFallsBackOnInvalid()
    {
        foreach (int mins in new[] { 0, 5, 15, 30, 60 })
            Assert.Equal(mins, MemoryCleaner.SanitizeAutoCleanInterval(mins));
        Assert.Equal(MemoryCleaner.DefaultAutoCleanIntervalMinutes, MemoryCleaner.SanitizeAutoCleanInterval(1, allowDevInterval: false));
        Assert.Equal(1, MemoryCleaner.SanitizeAutoCleanInterval(1, allowDevInterval: true));
        Assert.Equal(MemoryCleaner.DefaultAutoCleanIntervalMinutes, MemoryCleaner.SanitizeAutoCleanInterval(-1));
        Assert.Equal(MemoryCleaner.DefaultAutoCleanIntervalMinutes, MemoryCleaner.SanitizeAutoCleanInterval(42, allowDevInterval: true));

        foreach (int pct in new[] { 0, 70, 80, 90 })
            Assert.Equal(pct, MemoryCleaner.SanitizeAutoCleanThreshold(pct));
        Assert.Equal(MemoryCleaner.DefaultAutoCleanThresholdPercent, MemoryCleaner.SanitizeAutoCleanThreshold(50));
        Assert.Equal(MemoryCleaner.DefaultAutoCleanThresholdPercent, MemoryCleaner.SanitizeAutoCleanThreshold(101));
    }

    [Fact]
    public void EvaluateAutoCleanTrigger_RespectsIntervalThresholdAndCooldown()
    {
        var t0 = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        var lowSnap = new MemorySnapshot(32_000, 20_000, 12_000, 38, 2_000, 14_000, 36_000);
        var highSnap = new MemorySnapshot(32_000, 4_000, 28_000, 88, 2_000, 30_000, 36_000);

        // Disabled -> never triggers
        Assert.Equal(RamAutoCleanTrigger.None,
            MemoryCleaner.EvaluateAutoCleanTrigger(false, 5, 70, highSnap, t0.AddHours(1), t0, DateTime.MinValue));

        // Both interval and threshold off -> never triggers
        Assert.Equal(RamAutoCleanTrigger.None,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 0, 0, highSnap, t0.AddHours(1), t0, DateTime.MinValue));

        // Before interval on low load -> None
        Assert.Equal(RamAutoCleanTrigger.None,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, lowSnap, t0.AddMinutes(29), t0, DateTime.MinValue));

        // At interval on low load -> Interval
        Assert.Equal(RamAutoCleanTrigger.Interval,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, lowSnap, t0.AddMinutes(30), t0, DateTime.MinValue));

        // High load with no previous clean -> Threshold immediately
        Assert.Equal(RamAutoCleanTrigger.Threshold,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, highSnap, t0.AddSeconds(15), t0, DateTime.MinValue));

        // High load within 2-min cooldown -> None
        Assert.Equal(RamAutoCleanTrigger.None,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, highSnap, t0.AddSeconds(90), t0, t0));

        // High load after 2-min cooldown -> Threshold
        Assert.Equal(RamAutoCleanTrigger.Threshold,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, highSnap, t0.AddMinutes(2), t0, t0));

        // Invalid snapshot does not trigger threshold, still allows interval
        Assert.Equal(RamAutoCleanTrigger.None,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, MemorySnapshot.Empty, t0.AddMinutes(5), t0, DateTime.MinValue));
        Assert.Equal(RamAutoCleanTrigger.Interval,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, MemorySnapshot.Empty, t0.AddMinutes(30), t0, DateTime.MinValue));

        // 1-minute dev interval works only when allowDevInterval is true
        Assert.Equal(RamAutoCleanTrigger.None,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 1, 0, lowSnap, t0.AddMinutes(1), t0, DateTime.MinValue, allowDevInterval: false));
        Assert.Equal(RamAutoCleanTrigger.Interval,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 1, 0, lowSnap, t0.AddMinutes(1), t0, DateTime.MinValue, allowDevInterval: true));
    }

    [Fact]
    public void RamAutoCleanSettings_PersistInUserUiSettings()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-ram-auto-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string sysPath = Path.Combine(root, "settings.json");
            string userPath = Path.Combine(root, "ui-settings.json");

            var user = new AppSettings
            {
                RamAutoCleanEnabled = true,
                RamAutoCleanIntervalMinutes = 15,
                RamAutoCleanThresholdPercent = 90,
                UiUpdatedUtc = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc)
            };
            user.SaveUserTo(userPath);

            var loaded = AppSettings.LoadMerged(sysPath, userPath, isPrivileged: false, warning: m => throw new Exception(m));
            Assert.True(loaded.RamAutoCleanEnabled);
            Assert.Equal(15, loaded.RamAutoCleanIntervalMinutes);
            Assert.Equal(90, loaded.RamAutoCleanThresholdPercent);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
