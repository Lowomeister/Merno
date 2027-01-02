// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable annotations

using System.IO;
using System.Text.Json;
using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class WingetUxTests
{
    [Fact]
    public void FilterUpdates_ExcludesIgnoredAppsAndExactSkippedVersions()
    {
        var all = new List<Apps.WingetUpdate>
        {
            new("7-Zip", "7zip.7zip", "24.08", "24.09"),
            new("Notepad++", "Notepad++.Notepad++", "8.6.9", "8.7.0"),
            new("Git", "Git.Git", "2.46.0", "2.47.0"),
            new("ChatGPT", "OpenAI.ChatGPT", "1.0.0", "1.0.1")
        };
        var stuck = new Dictionary<string, string> { ["openai.chatgpt"] = "1.0.0" };
        var ignored = new List<string> { "7ZIP.7ZIP" };
        var skipped = new Dictionary<string, string> { ["notepad++.notepad++"] = " 8.7.0 " };

        var filtered = Apps.FilterUpdates(all, stuck, ignored, skipped);

        Assert.Single(filtered.Available);
        Assert.Equal("Git.Git", filtered.Available[0].Id);
        Assert.Single(filtered.Stuck);
        Assert.Equal("OpenAI.ChatGPT", filtered.Stuck[0].Id);
        Assert.Single(filtered.Ignored);
        Assert.Equal("7zip.7zip", filtered.Ignored[0].Id);
        Assert.Single(filtered.Skipped);
        Assert.Equal("Notepad++.Notepad++", filtered.Skipped[0].Id);
    }

    [Fact]
    public void FilterUpdates_NewerVersionSupersedesSkippedVersion()
    {
        var all = new List<Apps.WingetUpdate>
        {
            new("Notepad++", "Notepad++.Notepad++", "8.6.9", "8.7.1")
        };
        var skipped = new Dictionary<string, string> { ["Notepad++.Notepad++"] = "8.7.0" };

        var filtered = Apps.FilterUpdates(all, null, null, skipped);

        Assert.Single(filtered.Available);
        Assert.Equal("8.7.1", filtered.Available[0].To);
        Assert.Empty(filtered.Skipped);
    }

    [Fact]
    public void FilterUpdates_IgnoredTakesPrecedenceOverSkippedAndStuck()
    {
        var all = new List<Apps.WingetUpdate>
        {
            new("Demo", "Vendor.Demo", "1.0.0", "1.1.0")
        };
        var stuck = new Dictionary<string, string> { ["Vendor.Demo"] = "1.0.0" };
        var ignored = new List<string> { "Vendor.Demo" };
        var skipped = new Dictionary<string, string> { ["Vendor.Demo"] = "1.1.0" };

        var filtered = Apps.FilterUpdates(all, stuck, ignored, skipped);

        Assert.Empty(filtered.Available);
        Assert.Empty(filtered.Stuck);
        Assert.Empty(filtered.Skipped);
        Assert.Single(filtered.Ignored);
    }

    [Fact]
    public void CountActionableUpdates_RespectsIgnoredSkippedStuckAndHidden()
    {
        var all = new List<Apps.WingetUpdate>
        {
            new("A", "Vendor.A", "1.0", "2.0"),
            new("B", "Vendor.B", "1.0", "2.0"),
            new("C", "Vendor.C", "1.0", "2.0"),
            new("D", "Vendor.D", "1.0", "2.0"),
            new("E", "Vendor.E", "1.0", "2.1")
        };
        var stuck = new Dictionary<string, string> { ["Vendor.A"] = "1.0" };
        var ignored = new List<string> { "Vendor.B" };
        var skipped = new Dictionary<string, string>
        {
            ["Vendor.C"] = "2.0",
            ["Vendor.E"] = "2.0" // superseded by 2.1
        };
        var hidden = new List<string> { "vendor.d" };

        Assert.Equal(2, Apps.CountActionableUpdates(all, stuck, ignored, skipped));
        Assert.Equal(1, Apps.CountActionableUpdates(all, stuck, ignored, skipped, hidden));
        Assert.Equal(0, Apps.CountActionableUpdates(null, stuck, ignored, skipped));
    }

    [Fact]
    public void IgnoreAndSkipMutations_WorkCaseInsensitivelyAndPruneStaleEntries()
    {
        var ignored = new List<string>();
        var skipped = new Dictionary<string, string>();

        Assert.True(Apps.SkipUpdateVersion(skipped, "Vendor.App", "2.0.0"));
        Assert.True(Apps.SkipUpdateVersion(skipped, "vendor.app", "2.1.0"));
        Assert.Single(skipped);

        Assert.True(Apps.IgnoreUpdateApp(ignored, skipped, "VENDOR.APP"));
        Assert.Single(ignored);
        Assert.Empty(skipped);
        Assert.False(Apps.IgnoreUpdateApp(ignored, skipped, "vendor.app"));

        Assert.True(Apps.UnignoreUpdateApp(ignored, "vendor.app"));
        Assert.Empty(ignored);

        Assert.True(Apps.SkipUpdateVersion(skipped, "Vendor.Keep", "3.0.0"));
        Assert.True(Apps.SkipUpdateVersion(skipped, "Vendor.Superseded", "1.0.0"));
        Assert.True(Apps.SkipUpdateVersion(skipped, "Vendor.Gone", "4.0.0"));

        var current = new List<Apps.WingetUpdate>
        {
            new("Keep", "Vendor.Keep", "2.0.0", "3.0.0"),
            new("Superseded", "Vendor.Superseded", "0.9.0", "1.1.0")
        };

        int removed = Apps.PruneStaleSkippedVersions(skipped, current);
        Assert.Equal(2, removed);
        Assert.Single(skipped);
        Assert.True(skipped.ContainsKey("Vendor.Keep"));
    }

    [Fact]
    public void AppSettings_PersistsIgnoredAppsAndSkippedVersionsBackwardCompatibly()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-winget-ux-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string sysPath = Path.Combine(root, "settings.json");

            // Legacy settings file without new fields must load cleanly with empty collections.
            File.WriteAllText(sysPath, """{"Theme":"teal","UiUpdatedUtc":"2026-12-01T10:00:00Z"}""");
            var legacy = AppSettings.LoadFrom(sysPath, warning: m => throw new Exception(m));
            Assert.Empty(legacy.UpdIgnored);
            Assert.Empty(legacy.UpdSkippedVersions);

            var updated = new AppSettings
            {
                Theme = "ocean",
                UpdIgnored = new() { "7zip.7zip" },
                UpdSkippedVersions = new() { ["Notepad++.Notepad++"] = "8.7.0" },
                UiUpdatedUtc = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc)
            };
            updated.SaveTo(sysPath);

            var reloaded = AppSettings.LoadFrom(sysPath, warning: m => throw new Exception(m));
            Assert.Equal(new[] { "7zip.7zip" }, reloaded.UpdIgnored);
            Assert.Equal("8.7.0", reloaded.UpdSkippedVersions["Notepad++.Notepad++"]);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void AppBundle_SerializeAndParse_RoundTripsAndValidatesCatalog()
    {
        var catalog = new List<AppItem>
        {
            new() { name = "7-Zip", winget = "7zip.7zip" },
            new() { name = "VC++", winget = "Microsoft.VCRedist.2015+.x64;Microsoft.VCRedist.2015+.x86" }
        };

        string json = Apps.SerializeAppBundle(new[]
        {
            "7zip.7zip",
            "7ZIP.7ZIP",
            "Microsoft.VCRedist.2015+.x64;Microsoft.VCRedist.2015+.x86",
            "Vendor.Unknown",
            "--malicious-flag",
            "bad id with spaces",
            "../../evil"
        });

        using (var doc = JsonDocument.Parse(json))
        {
            Assert.Equal(Apps.AppBundleFormat, doc.RootElement.GetProperty("Format").GetString());
            Assert.Equal(Apps.AppBundleVersion, doc.RootElement.GetProperty("Version").GetInt32());
            Assert.Equal(4, doc.RootElement.GetProperty("Apps").GetArrayLength());
        }

        var result = Apps.ParseAppBundle(json, catalog);
        Assert.True(result.Ok);
        Assert.Equal(4, result.ValidIds.Count);
        Assert.Equal(3, result.KnownIds.Count);
        Assert.Single(result.UnknownIds);
        Assert.Equal("Vendor.Unknown", result.UnknownIds[0]);
        Assert.Empty(result.RejectedEntries);
    }

    [Fact]
    public void AppBundle_Parse_RejectsInvalidAndMaliciousEntries()
    {
        const string json = """
        {
          "format": "merno-app-bundle",
          "version": 1,
          "apps": [
            "Git.Git",
            "Git.Git;calc.exe",
            "--source=evil",
            "Vendor..App",
            "C:\\Windows\\System32\\cmd.exe",
            "app with space",
            "",
            123
          ]
        }
        """;

        var result = Apps.ParseAppBundle(json, new[] { new AppItem { name = "Git", winget = "Git.Git" } });
        Assert.True(result.Ok);
        Assert.Equal(new[] { "Git.Git" }, result.ValidIds);
        Assert.Equal(new[] { "Git.Git" }, result.KnownIds);
        Assert.Empty(result.UnknownIds);
        Assert.Equal(7, result.RejectedEntries.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{not json")]
    [InlineData("[]")]
    [InlineData("""{"format":"other","version":1,"apps":[]}""")]
    [InlineData("""{"format":"merno-app-bundle","version":99,"apps":[]}""")]
    [InlineData("""{"version":1,"apps":["Git.Git"]}""")]
    [InlineData("""{"format":"merno-app-bundle","version":1,"apps":"Git.Git"}""")]
    public void AppBundle_Parse_RejectsInvalidContainer(string json)
    {
        var result = Apps.ParseAppBundle(json);
        Assert.False(result.Ok);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Theory]
    [InlineData("Git.Git", true)]
    [InlineData("Microsoft.VCRedist.2015+.x64", true)]
    [InlineData("7zip.7zip", true)]
    [InlineData("--force", false)]
    [InlineData("-id", false)]
    [InlineData("foo..bar", false)]
    [InlineData("foo;bar", false)]
    [InlineData("foo bar", false)]
    [InlineData("foo/bar", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSafeAppBundleId_ValidatesStrictAllowlist(string? id, bool expected)
    {
        Assert.Equal(expected, Apps.IsSafeAppBundleId(id));
    }

    [Theory]
    [InlineData("Downloading https://github.com/obsproject/obs-studio/releases/download/33.1.0/OBS-Studio-33.1.0-Windows-x64-Installer.exe", "https://github.com/obsproject/obs-studio/releases/download/33.1.0/OBS-Studio-33.1.0-Windows-x64-Installer.exe")]
    [InlineData("Скачивание https://example.com/setup.exe", "https://example.com/setup.exe")]
    [InlineData("Downloading...", null)]
    [InlineData("", null)]
    public void ExtractUrlFromLine_ParsesDownloadUrl(string line, string? expected)
    {
        Assert.Equal(expected, Apps.ExtractUrlFromLine(line));
    }

    [Fact]
    public void SelectDeliveryOptimizationProgress_MatchesUrlFilenameAndForegroundFallback()
    {
        var entries = new[]
        {
            new Apps.DoFileEntry(50_000_000, 100_000_000, Status: 0, SourceUrl: "https://windowsupdate.microsoft.com/kb.cab", IsBackground: true),
            new Apps.DoFileEntry(104_857_600, 209_715_200, Status: 0, SourceUrl: "https://release-assets.githubusercontent.com/OBS-Studio-33.1.0-Windows-x64-Installer.exe?sig=1", IsBackground: false)
        };

        var matched = Apps.SelectDeliveryOptimizationProgress(
            entries,
            "https://github.com/obsproject/obs-studio/releases/download/33.1.0/OBS-Studio-33.1.0-Windows-x64-Installer.exe");
        Assert.NotNull(matched);
        Assert.Equal(104_857_600, matched!.Value.DownloadedBytes);
        Assert.Equal(209_715_200, matched.Value.TotalBytes);
        Assert.Equal(50.0, matched.Value.Percent!.Value, precision: 2);

        // Fallback picks active foreground download even when URL is absent.
        var fallback = Apps.SelectDeliveryOptimizationProgress(entries, null);
        Assert.NotNull(fallback);
        Assert.Equal(104_857_600, fallback!.Value.DownloadedBytes);

        // Background-only downloads are ignored when no URL matches.
        var bgOnly = Apps.SelectDeliveryOptimizationProgress(entries.Take(1), null);
        Assert.Null(bgOnly);
    }

    [Fact]
    public void DescribeWingetError_ExplainsInUseError()
    {
        string? msg = Apps.DescribeWingetError(-1978334959);
        Assert.NotNull(msg);
        Assert.Contains("используются", msg!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(Apps.DescribeWingetError(0));
    }
}
