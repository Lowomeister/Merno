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
        Assert.True(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.WorkingSets));
        Assert.True(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.SystemFileCache));
        Assert.True(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.StandbyList));

        int withGarbage = (int)(MemoryCleanAreas.WorkingSets | MemoryCleanAreas.SystemFileCache) | (1 << 20);
        Assert.Equal(MemoryCleanAreas.WorkingSets | MemoryCleanAreas.SystemFileCache, MemoryCleaner.SanitizeAreas(withGarbage));
        Assert.Equal(MemoryCleanAreas.Default, MemoryCleaner.SanitizeAreas(1 << 20));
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
}
