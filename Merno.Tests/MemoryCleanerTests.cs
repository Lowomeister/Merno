// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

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
}
