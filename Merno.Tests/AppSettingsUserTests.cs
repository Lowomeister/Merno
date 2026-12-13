// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using System.Text.Json;
using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class AppSettingsUserTests
{
    [Fact]
    public void UserUiSettingsPersistAndOverrideStaleSystemSettings()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-ui-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string sysPath = Path.Combine(root, "settings.json");
            string userPath = Path.Combine(root, "ui-settings.json");

            var system = new AppSettings
            {
                Theme = "teal",
                UiScale = 100,
                DownloadLimitMbps = 50,
                Autostart = true,
                UiUpdatedUtc = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)
            };
            system.SaveTo(sysPath);

            var user = new AppSettings
            {
                Theme = "ocean",
                UiScale = 125,
                SideOpen = true,
                Advanced = true,
                DownloadLimitMbps = 999, // must not be persisted in user ui-settings.json
                Autostart = false,       // must not be persisted in user ui-settings.json
                QuickCustom = new() { new QuickCustom { Name = "Custom", Target = @"C:\Tools\app.exe" } },
                UiUpdatedUtc = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc)
            };
            user.SaveUserTo(userPath);

            // Non-privileged UI gets user theme, scale, custom quick panels, and inherits system DownloadLimitMbps/Autostart.
            var nonAdmin = AppSettings.LoadMerged(sysPath, userPath, isPrivileged: false, warning: m => throw new Exception(m));
            Assert.Equal("ocean", nonAdmin.Theme);
            Assert.Equal(125, nonAdmin.UiScale);
            Assert.True(nonAdmin.SideOpen);
            Assert.True(nonAdmin.Advanced);
            Assert.Equal(50, nonAdmin.DownloadLimitMbps);
            Assert.True(nonAdmin.Autostart);
            Assert.Single(nonAdmin.QuickCustom);

            // Privileged process takes safe visual prefs (theme/scale) but NEVER imports QuickCustom or system flags from user file.
            var admin = AppSettings.LoadMerged(sysPath, userPath, isPrivileged: true, warning: m => throw new Exception(m));
            Assert.Equal("ocean", admin.Theme);
            Assert.Equal(125, admin.UiScale);
            Assert.Equal(50, admin.DownloadLimitMbps);
            Assert.True(admin.Autostart);
            Assert.Empty(admin.QuickCustom);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void NewerSystemSettingsWinOverOlderUserUiSettings()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-ui-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string sysPath = Path.Combine(root, "settings.json");
            string userPath = Path.Combine(root, "ui-settings.json");

            var user = new AppSettings
            {
                Theme = "sakura",
                UiUpdatedUtc = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)
            };
            user.SaveUserTo(userPath);

            var system = new AppSettings
            {
                Theme = "black",
                UiUpdatedUtc = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc)
            };
            system.SaveTo(sysPath);

            var loaded = AppSettings.LoadMerged(sysPath, userPath, isPrivileged: false, warning: m => throw new Exception(m));
            Assert.Equal("black", loaded.Theme);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void UserUiSettingsFileDoesNotSerializeSystemFields()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-ui-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string userPath = Path.Combine(root, "ui-settings.json");
            var settings = new AppSettings
            {
                Theme = "lavender",
                DownloadLimitMbps = 25,
                WingetDoByMerno = true,
                NetLimitByMerno = true,
                Autostart = true,
                UiUpdatedUtc = DateTime.UtcNow
            };
            settings.SaveUserTo(userPath);

            string raw = File.ReadAllText(userPath);
            using var doc = JsonDocument.Parse(raw);
            Assert.False(doc.RootElement.TryGetProperty("DownloadLimitMbps", out _));
            Assert.False(doc.RootElement.TryGetProperty("WingetDoByMerno", out _));
            Assert.False(doc.RootElement.TryGetProperty("NetLimitByMerno", out _));
            Assert.False(doc.RootElement.TryGetProperty("Autostart", out _));
            Assert.Equal("lavender", doc.RootElement.GetProperty("Theme").GetString());
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
