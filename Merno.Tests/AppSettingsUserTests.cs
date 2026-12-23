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
    public void OneTimeMigration_CreatesSystemSettingsFromLegacyUserUiSettingsAndRenamesSource()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-migrate-" + Guid.NewGuid().ToString("N"));
        string legacyDir = Path.Combine(root, "legacy");
        Directory.CreateDirectory(legacyDir);
        try
        {
            string sysPath = Path.Combine(root, "settings.json");
            string legacyUiPath = Path.Combine(legacyDir, "ui-settings.json");
            File.WriteAllText(legacyUiPath, JsonSerializer.Serialize(new
            {
                Theme = "ocean",
                UiScale = 125,
                SideOpen = true,
                Advanced = true,
                DownloadLimitMbps = 999, // system fields must never be imported from legacy user file
                Autostart = true,
                QuickCustom = new[] { new QuickCustom { Name = "Notes", Target = @"C:\Tools\notes.exe" } },
                UiUpdatedUtc = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc)
            }));

            bool migrated = AppSettings.TryMigrateLegacyUserSettings(sysPath, legacyDir);
            Assert.True(migrated);
            Assert.True(File.Exists(sysPath));
            Assert.False(File.Exists(legacyUiPath));
            Assert.True(File.Exists(legacyUiPath + ".migrated"));

            var loaded = AppSettings.LoadFrom(sysPath, m => throw new Exception(m));
            Assert.Equal("ocean", loaded.Theme);
            Assert.Equal(125, loaded.UiScale);
            Assert.True(loaded.SideOpen);
            Assert.True(loaded.Advanced);
            Assert.Equal(0, loaded.DownloadLimitMbps);
            Assert.False(loaded.Autostart);
            Assert.Single(loaded.QuickCustom);
            Assert.Equal("Notes", loaded.QuickCustom[0].Name);

            // Second call is a no-op because legacy file was renamed.
            Assert.False(AppSettings.TryMigrateLegacyUserSettings(sysPath, legacyDir));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void OneTimeMigration_MergesNewerLegacyUiSettingsWhilePreservingSystemFields()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-migrate-merge-" + Guid.NewGuid().ToString("N"));
        string legacyDir = Path.Combine(root, "legacy");
        Directory.CreateDirectory(legacyDir);
        try
        {
            string sysPath = Path.Combine(root, "settings.json");
            string legacyUiPath = Path.Combine(legacyDir, "ui-settings.json");

            new AppSettings
            {
                Theme = "teal",
                UiScale = 100,
                DownloadLimitMbps = 50,
                Autostart = true,
                WingetDoByMerno = true,
                NetLimitByMerno = true,
                UiUpdatedUtc = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)
            }.SaveTo(sysPath);

            File.WriteAllText(legacyUiPath, JsonSerializer.Serialize(new
            {
                Theme = "sakura",
                UiScale = 115,
                DownloadLimitMbps = 5,
                Autostart = false,
                QuickCustom = new[] { new QuickCustom { Name = "Calc", Target = @"C:\Tools\calc.exe" } },
                UiUpdatedUtc = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc)
            }));

            Assert.True(AppSettings.TryMigrateLegacyUserSettings(sysPath, legacyDir));

            var loaded = AppSettings.LoadFrom(sysPath, m => throw new Exception(m));
            Assert.Equal("sakura", loaded.Theme);
            Assert.Equal(115, loaded.UiScale);
            Assert.Single(loaded.QuickCustom);
            // System fields preserved from ProgramData\Merno\settings.json
            Assert.Equal(50, loaded.DownloadLimitMbps);
            Assert.True(loaded.Autostart);
            Assert.True(loaded.WingetDoByMerno);
            Assert.True(loaded.NetLimitByMerno);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void OneTimeMigration_PreservesLegacyQuickCustomWhenSystemSettingsAreNewer()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-migrate-qc-" + Guid.NewGuid().ToString("N"));
        string legacyDir = Path.Combine(root, "legacy");
        Directory.CreateDirectory(legacyDir);
        try
        {
            string sysPath = Path.Combine(root, "settings.json");
            string legacyUiPath = Path.Combine(legacyDir, "ui-settings.json");

            new AppSettings
            {
                Theme = "black",
                DownloadLimitMbps = 25,
                UiUpdatedUtc = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc)
            }.SaveTo(sysPath);

            File.WriteAllText(legacyUiPath, JsonSerializer.Serialize(new
            {
                Theme = "ocean",
                QuickCustom = new[] { new QuickCustom { Name = "Notes", Target = @"C:\Tools\notes.exe" } },
                UiUpdatedUtc = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)
            }));

            Assert.True(AppSettings.TryMigrateLegacyUserSettings(sysPath, legacyDir));

            var loaded = AppSettings.LoadFrom(sysPath, m => throw new Exception(m));
            Assert.Equal("black", loaded.Theme);
            Assert.Equal(25, loaded.DownloadLimitMbps);
            Assert.Single(loaded.QuickCustom);
            Assert.Equal("Notes", loaded.QuickCustom[0].Name);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
