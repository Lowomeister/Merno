// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class CleanStorageTests
{
    [Fact]
    public void ChangingSelectionOnlyRedistributesUsedSpace()
    {
        var disk = new CleanDriveSnapshot(@"C:\", 1_000, 250);
        Assert.Equal(new CleanStorageUsage(1_000, 250, 400, 0, 350, 0), disk.Usage(0, 400));
        Assert.Equal(new CleanStorageUsage(1_000, 250, 400, 0, 250, 100), disk.Usage(100, 400));

        var refreshed = disk with { AvailableFreeSpace = 350 };
        Assert.Equal(new CleanStorageUsage(1_000, 350, 400, 0, 250, 0), refreshed.Usage(0, 400));
    }

    [Fact]
    public void SecondaryDriveUsesOnlyItsOwnBreakdown()
    {
        var disk = new CleanDriveSnapshot(@"D:\", 1_000, 100);
        Assert.Equal(new CleanStorageUsage(1_000, 100, 0, 0, 900, 0), disk.Usage(0, 0));
        Assert.Equal(new CleanStorageUsage(1_000, 100, 200, 400, 250, 50), disk.Usage(50, 200, 400));
    }

    [Theory]
    [InlineData(-2, -1, -2, 0, 0, 0, 900)]
    [InlineData(800, 700, 600, 800, 100, 0, 0)]
    [InlineData(100, 300, 800, 100, 300, 500, 0)]
    [InlineData(long.MaxValue, long.MaxValue, long.MaxValue, 900, 0, 0, 0)]
    public void PendingOrOverlappingEstimatesCannotExceedUsedSpace(long clean, long system, long apps,
        long expectedClean, long expectedSystem, long expectedApps, long expectedData)
    {
        var disk = new CleanDriveSnapshot(@"D:\", 1_000, 100);
        Assert.Equal(new CleanStorageUsage(1_000, 100, expectedSystem, expectedApps, expectedData, expectedClean),
            disk.Usage(clean, system, apps));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 0, 9_999)]
    [InlineData(0, 9_999, 0)]
    [InlineData(9_999, 0, 0)]
    public void SmallCleanableSegmentRemainsVisibleWithoutInflatingTotals(long free, long system, long apps)
    {
        var usage = new CleanDriveSnapshot(@"D:\", 10_000, free).Usage(1, system, apps);
        var shares = usage.Shares(0.009);
        Assert.Equal(0.009, shares.Cleanable);
        Assert.Equal(1d, shares.System + shares.Apps + shares.Data + shares.Cleanable + shares.Free, 12);
        Assert.Equal(1, usage.CleanableBytes);
        Assert.Equal(free, usage.Free);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(1_001, 1_000)]
    public void ImpossibleFreeSpaceReadingsAreClamped(long reported, long expected)
    {
        var usage = new CleanDriveSnapshot(@"D:\", 1_000, reported).Usage(0, 0);
        Assert.Equal(expected, usage.Free);
        Assert.Equal(1_000 - expected, usage.DataBytes);
        Assert.Equal(0d, usage.Shares(0.009).Cleanable);
    }
}
