// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class Audit20261218FixesTests
{
    [Fact]
    public void TryGetTrustedLauncher_RejectsUntrustedOrMissingInstall()
    {
        Assert.Null(Elevation.TryGetTrustedLauncher(@"C:\Program Files\Merno\Merno.exe", _ => false));
        Assert.Null(Elevation.TryGetTrustedLauncher("", _ => true));
        Assert.Equal(
            @"C:\Program Files\Merno\Merno.exe",
            Elevation.TryGetTrustedLauncher(@"C:\Program Files\Merno\Merno.exe", _ => true));
    }

    [Fact]
    public void ElevatedJobRunner_IsForeignInitiatorSid_DetectsMismatch()
    {
        Assert.False(ElevatedJobRunner.IsForeignInitiatorSid(null, "S-1-5-21-100-1001"));
        Assert.False(ElevatedJobRunner.IsForeignInitiatorSid("S-1-5-21-100-1001", "s-1-5-21-100-1001"));
        Assert.True(ElevatedJobRunner.IsForeignInitiatorSid("S-1-5-21-100-1001", "S-1-5-21-100-500"));
    }

    [Fact]
    public void ElevatedJobRunner_Execute_SetsOkFalseOnPartialFailureAndRecordsItems()
    {
        var job = new ElevatedJob
        {
            Apply = new List<string> { "nonexistent_tweak_id_for_test" }
        };

        var result = ElevatedJobRunner.Execute(job);

        Assert.False(result.Ok);
        Assert.NotNull(result.Message);
        Assert.Contains(result.Items, i => i.Id == "nonexistent_tweak_id_for_test" && i.Status == "Failed");
    }

    [Fact]
    public void ElevatedJobRunner_DescribeJobTitle_RecognizesUpgradeApps()
    {
        var job = new ElevatedJob
        {
            UpgradeApps = new List<WingetUpgradeCommand> { new() { Id = "7zip.7zip", Name = "7-Zip" } }
        };

        Assert.Equal("Обновление программ", ElevatedJobRunner.DescribeJobTitle(job));
    }

    [Fact]
    public void WinUpdate_ParseInstallOutput_FlagsSkippedRequestedUpdates()
    {
        var output = "STAGE:search\nSKIPPED:11111111-1111-1111-1111-111111111111\nTOTAL:1\nITEM:1|Update A\nRES:1:0\n";
        var (installed, reboot, error) = WinUpdate.ParseInstallOutput(output, hasSelection: true, requestedCount: 2);

        Assert.Equal(1, installed);
        Assert.False(reboot);
        Assert.NotNull(error);
        Assert.Contains("1 из 2", error);
    }

    [Fact]
    public void Apps_CanonicalizeWithCatalog_PreservesLoaderAndMatchMetadata()
    {
        var catalog = new List<AppItem>
        {
            new() { name = "Spotify", winget = "Spotify.Spotify", loader = "spotify", match = "Spotify", desc = "Music" }
        };
        var searchStubs = new List<AppItem>
        {
            new() { name = "Spotify", winget = "Spotify.Spotify", version = "1.2.3" },
            new() { name = "CustomTool", winget = "Example.CustomTool", version = "2.0" }
        };

        var canonical = Apps.CanonicalizeWithCatalog(searchStubs, catalog);

        Assert.Equal(2, canonical.Count);
        Assert.Equal("spotify", canonical[0].loader);
        Assert.Equal("Spotify", canonical[0].match);
        Assert.Equal("Example.CustomTool", canonical[1].winget);
    }

    [Fact]
    public void Startup_TriggerMatchesCurrentUser_HandlesSidAndNames()
    {
        Assert.True(Startup.TriggerMatchesCurrentUser("", "S-1-5-21-1-1001", @"PC\Alice", "Alice"));
        Assert.True(Startup.TriggerMatchesCurrentUser("S-1-5-21-1-1001", "S-1-5-21-1-1001", @"PC\Alice", "Alice"));
        Assert.True(Startup.TriggerMatchesCurrentUser(@"PC\Alice", "S-1-5-21-1-1001", @"PC\Alice", "Alice"));
        Assert.True(Startup.TriggerMatchesCurrentUser("alice", "S-1-5-21-1-1001", @"PC\Alice", "Alice"));
        Assert.False(Startup.TriggerMatchesCurrentUser(@"PC\Bob", "S-1-5-21-1-1001", @"PC\Alice", "Alice"));
        Assert.False(Startup.TriggerMatchesCurrentUser("S-1-5-21-1-500", "S-1-5-21-1-1001", @"PC\Alice", "Alice"));
    }
}
