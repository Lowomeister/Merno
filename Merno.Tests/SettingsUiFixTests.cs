// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using System.Windows;
using Merno.Core;
using Merno.UI;
using Xunit;

namespace Merno.Tests;

public class SettingsUiFixTests
{
    [Fact]
    public void AdminSaveDoesNotWipeUserQuickCustomOnNextNonAdminLaunch()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-quickcustom-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string sysPath = Path.Combine(root, "settings.json");
            string userPath = Path.Combine(root, "ui-settings.json");

            var user = new AppSettings
            {
                Theme = "ocean",
                QuickCustom = new() { new QuickCustom { Name = "Notes", Target = @"C:\Tools\notes.exe" } },
                UiUpdatedUtc = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)
            };
            user.SaveUserTo(userPath);

            // Simulate an admin launch loading merged settings (QuickCustom excluded for security) and saving a system setting.
            var adminLoaded = AppSettings.LoadMerged(sysPath, userPath, isPrivileged: true, warning: m => throw new Exception(m));
            Assert.Empty(adminLoaded.QuickCustom);
            adminLoaded.DownloadLimitMbps = 25;
            adminLoaded.UiUpdatedUtc = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
            adminLoaded.SaveTo(sysPath);

            // Next non-admin launch must still preserve user QuickCustom even though system UiUpdatedUtc is newer.
            var nonAdmin = AppSettings.LoadMerged(sysPath, userPath, isPrivileged: false, warning: m => throw new Exception(m));
            Assert.Equal(25, nonAdmin.DownloadLimitMbps);
            Assert.Single(nonAdmin.QuickCustom);
            Assert.Equal("Notes", nonAdmin.QuickCustom[0].Name);
            Assert.Equal(@"C:\Tools\notes.exe", nonAdmin.QuickCustom[0].Target);

            // Privileged launch still must not import user QuickCustom.
            var adminAgain = AppSettings.LoadMerged(sysPath, userPath, isPrivileged: true, warning: m => throw new Exception(m));
            Assert.Empty(adminAgain.QuickCustom);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void NetLimitPartialWriteRestoresPreviousMernoLimitWhenAlreadyActive()
    {
        const string Fg = "DOMaxForegroundDownloadBandwidth";
        const string Bg = "DOMaxBackgroundDownloadBandwidth";
        const string Old = "DOMaxDownloadBandwidth";

        static NetLimit.SavedValue Val(string name, long n) => new() { Name = name, Exists = true, Kind = "DWord", N = n };

        var key = new Dictionary<string, NetLimit.SavedValue>
        {
            [Fg] = Val(Fg, 1250),
            [Bg] = Val(Bg, 1250),
            [Old] = Val(Old, 1250)
        };
        var state = new NetLimit.State
        {
            ByMerno = true,
            Values = { Val(Fg, 777) }
        };

        int writes = 0;
        bool ok = NetLimit.ApplyValues(25, state,
            name => key.TryGetValue(name, out var v) ? v : null,
            v =>
            {
                if (++writes == 2) throw new IOException("simulated partial write failure");
                key[v.Name!] = v;
            },
            name => key.Remove(name),
            () => { },
            out string? error);

        Assert.False(ok);
        Assert.NotNull(error);
        Assert.True(state.ByMerno);
        // Original non-Merno value must remain in state.Values for eventual removal.
        Assert.Equal(777, state.Values.Single().N);
        // Registry must be rolled back to the previous Merno limit (10 Mbps = 1250 kbps), not 777.
        Assert.Equal(1250, key[Fg].N);
        Assert.Equal(1250, key[Bg].N);
        Assert.Equal(1250, key[Old].N);
    }

    [Fact]
    public void NetLimitPendingRoundTripsAndClearsOnConsume()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-netlimit-pending-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "pending-netlimit.txt");
            NetLimit.SavePendingTo(path, 50);
            Assert.Equal(50, NetLimit.ConsumePendingFrom(path));
            Assert.False(File.Exists(path));
            Assert.Null(NetLimit.ConsumePendingFrom(path));

            NetLimit.SavePendingTo(path, 25);
            NetLimit.ClearPendingAt(path);
            Assert.Null(NetLimit.ConsumePendingFrom(path));

            // Out-of-range values are ignored.
            NetLimit.SavePendingTo(path, 5000);
            Assert.False(File.Exists(path));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void MatchDiskReadingMatchesByModelNotIndex()
    {
        var readings = new List<TempReading>
        {
            new() { Name = "WD Blue HDD", C = 34 },
            new() { Name = "Samsung SSD 980", C = 42 }
        };
        var driveModels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\"] = "Samsung SSD 980",
            [@"D:\"] = "WD Blue HDD"
        };

        var cReading = MainWindow.MatchDiskReading(@"C:\", driveModels, readings);
        var dReading = MainWindow.MatchDiskReading(@"D:\", driveModels, readings);
        var eReading = MainWindow.MatchDiskReading(@"E:\", driveModels, readings);

        Assert.NotNull(cReading);
        Assert.Equal("Samsung SSD 980", cReading!.Name);
        Assert.Equal(42, cReading.C);

        Assert.NotNull(dReading);
        Assert.Equal("WD Blue HDD", dReading!.Name);
        Assert.Equal(34, dReading.C);

        Assert.Null(eReading);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4060: 566.36 (в Windows: 32.0.15.6636) от 03.12.2024", "драйвер 566.36 от 03.12.2024")]
    [InlineData("Intel(R) UHD Graphics: 31.0.101.5333 от 01.02.2024", "драйвер 31.0.101.5333 от 01.02.2024")]
    [InlineData("AMD Radeon RX 7800 XT: 31.0.21921.1000 от 15.05.2024", "драйвер 31.0.21921.1000 от 15.05.2024")]
    [InlineData("AMD Radeon RX 6700 XT: 24.5.1 (в Windows: 31.0.24033.1003) от 10.05.2024", "драйвер 24.5.1 от 10.05.2024")]
    [InlineData("NVIDIA GeForce: от 03.12.2024", null)]
    public void ShortDriverHandlesNvidiaIntelAndAmdFormats(string input, string? expected)
    {
        Assert.Equal(expected, HomeFormatter.ShortDriver(input));
    }

    [Fact]
    public void ConvertWorkAreaToDipUsesMonitorRectAndDpi()
    {
        Rect wa = MainWindow.ConvertWorkAreaToDip(1920, 0, 4480, 1400, 1.25, 1.25);
        Assert.Equal(1536, wa.Left, 3);
        Assert.Equal(0, wa.Top, 3);
        Assert.Equal(2048, wa.Width, 3);
        Assert.Equal(1120, wa.Height, 3);
    }
}
