// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class NonAdminSyncTests
{
    [Fact]
    public void DriversCachePrefersNewestValidFileAcrossUserAndCommonDirs()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-drv-cache-" + Guid.NewGuid().ToString("N"));
        string userDir = Path.Combine(root, "user");
        string commonDir = Path.Combine(root, "common");
        Directory.CreateDirectory(userDir);
        Directory.CreateDirectory(commonDir);
        try
        {
            const string file = "drivers-catalog.json";
            Drivers.SaveCache(commonDir, file, """{"nvidia":{"good":["560.94"]}}""");
            File.SetLastWriteTimeUtc(Path.Combine(commonDir, file), DateTime.UtcNow.AddMinutes(-10));

            Drivers.SaveCache(userDir, file, """{"nvidia":{"good":["572.16"]}}""");
            File.SetLastWriteTimeUtc(Path.Combine(userDir, file), DateTime.UtcNow.AddMinutes(-2));

            var loaded = Drivers.LoadNewestCache(file, Drivers.ParseCatalog, userDir, commonDir);
            Assert.NotNull(loaded);
            Assert.Contains("572.16", loaded!.NvGood);
            Assert.DoesNotContain("560.94", loaded.NvGood);

            // Corrupt newer file falls back to older valid file.
            Drivers.SaveCache(userDir, file, "{not-valid-json");
            File.SetLastWriteTimeUtc(Path.Combine(userDir, file), DateTime.UtcNow);
            var fallback = Drivers.LoadNewestCache(file, Drivers.ParseCatalog, userDir, commonDir);
            Assert.NotNull(fallback);
            Assert.Contains("560.94", fallback!.NvGood);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void ElevatedJobRejectsInvalidNetLimitMbps()
    {
        var rLow = ElevatedJobRunner.Execute(new ElevatedJob { NetLimit = new NetLimitCommand { Mbps = -1 } });
        Assert.False(rLow.Ok);

        var rHigh = ElevatedJobRunner.Execute(new ElevatedJob { NetLimit = new NetLimitCommand { Mbps = 1001 } });
        Assert.False(rHigh.Ok);
    }
}
