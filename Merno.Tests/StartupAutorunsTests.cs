// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable annotations

using Merno.Core;

namespace Merno.Tests;

public class StartupAutorunsTests
{
    private static readonly Dictionary<string, string> TestEnv = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SystemRoot"] = @"C:\Windows",
        ["windir"] = @"C:\Windows",
        ["ProgramFiles"] = @"C:\Program Files",
        ["ProgramFiles(x86)"] = @"C:\Program Files (x86)",
        ["LOCALAPPDATA"] = @"C:\Users\Test\AppData\Local",
        ["APPDATA"] = @"C:\Users\Test\AppData\Roaming"
    };

    private static string? LookupEnv(string name) => TestEnv.TryGetValue(name, out var val) ? val : null;

    [Theory]
    [InlineData("\"C:\\Program Files\\My App\\app.exe\" --minimized", @"C:\Program Files\My App\app.exe")]
    [InlineData("\"C:\\Program Files (x86)\\Vendor\\Tool.exe\"", @"C:\Program Files (x86)\Vendor\Tool.exe")]
    [InlineData(@"C:\Program Files\Vendor App\tool.exe /silent --tray", @"C:\Program Files\Vendor App\tool.exe")]
    [InlineData(@"C:\Program Files (x86)\Acme Corp\agent.exe -mode=bg", @"C:\Program Files (x86)\Acme Corp\agent.exe")]
    [InlineData(@"%SystemRoot%\System32\ctfmon.exe", @"C:\Windows\System32\ctfmon.exe")]
    [InlineData("\"%ProgramFiles%\\Discord\\Update.exe\" --processStart Discord.exe", @"C:\Program Files\Discord\Update.exe")]
    [InlineData(@"%LOCALAPPDATA%\Programs\Helper\helper.exe --autostart", @"C:\Users\Test\AppData\Local\Programs\Helper\helper.exe")]
    [InlineData("rundll32.exe shell32.dll,Control_RunDLL", "rundll32.exe")]
    [InlineData("cmd.exe /c echo hello", "cmd.exe")]
    [InlineData("regsvr32.exe /s some.dll", "regsvr32.exe")]
    [InlineData("mshta", "mshta")]
    [InlineData("explorer.exe", "explorer.exe")]
    public void ParseCommandExecutableHandlesQuotesSpacesArgsAndEnvVars(string command, string expected)
    {
        Assert.Equal(expected, StartupInspector.ParseCommandExecutable(command, LookupEnv));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"unterminated")]
    [InlineData("shell:AppsFolder\\Some.App!App")]
    [InlineData(@"\\server\share\app.exe")]
    public void ParseCommandExecutableReturnsNullForInvalidOrNonLocalCommands(string? command)
    {
        Assert.Null(StartupInspector.ParseCommandExecutable(command, LookupEnv));
    }

    [Fact]
    public void MissingFileDetectionFindsBrokenAbsolutePaths()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Program Files\Real\real.exe"
        };
        Func<string, bool> exists = p => existing.Contains(p);

        var okItem = new StartupItem { Kind = StartKind.Registry, Command = "\"C:\\Program Files\\Real\\real.exe\" --bg" };
        var brokenItem = new StartupItem { Kind = StartKind.Registry, Command = "\"C:\\Program Files\\Gone\\gone.exe\" --bg" };

        Assert.False(StartupInspector.IsMissingTarget(okItem, exists, LookupEnv));
        Assert.True(StartupInspector.IsMissingTarget(brokenItem, exists, LookupEnv));
    }

    [Theory]
    [InlineData("cmd.exe /c start")]
    [InlineData("rundll32.exe shell32.dll,Control_RunDLL")]
    [InlineData("regsvr32.exe /s myext.dll")]
    [InlineData("mshta")]
    [InlineData("explorer.exe")]
    [InlineData(@"%SystemRoot%\System32\ctfmon.exe")]
    public void MissingFileDetectionDoesNotFalsePositiveOnSystemCommandsOrEnvVars(string command)
    {
        var searchDirs = new[] { @"C:\Windows\System32", @"C:\Windows" };
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Windows\System32\cmd.exe",
            @"C:\Windows\System32\rundll32.exe",
            @"C:\Windows\System32\regsvr32.exe",
            @"C:\Windows\System32\mshta.exe",
            @"C:\Windows\System32\ctfmon.exe",
            @"C:\Windows\explorer.exe"
        };
        Func<string, bool> exists = p => existing.Contains(p);

        var item = new StartupItem { Kind = StartKind.Registry, Command = command };
        Assert.False(StartupInspector.IsMissingTarget(item, exists, LookupEnv, searchDirs));
    }

    [Fact]
    public void MissingFileDetectionIgnoresUnknownEnvVarsStoreAppsAndUncPaths()
    {
        Func<string, bool> exists = _ => false;

        Assert.False(StartupInspector.IsMissingTarget(
            new StartupItem { Kind = StartKind.Registry, Command = @"%UNKNOWN_CUSTOM_VAR%\app.exe" }, exists, LookupEnv));
        Assert.False(StartupInspector.IsMissingTarget(
            new StartupItem { Kind = StartKind.Store, Command = "Microsoft.GamingApp_8wekyb3d8bbwe" }, exists, LookupEnv));
        Assert.False(StartupInspector.IsMissingTarget(
            new StartupItem { Kind = StartKind.Registry, Command = @"\\fileserver\share\launcher.exe" }, exists, LookupEnv));
    }

    [Fact]
    public void MissingFileDetectionFlagsHostWrapperWithMissingAbsoluteTargetOnly()
    {
        var searchDirs = new[] { @"C:\Windows\System32" };
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Windows\System32\rundll32.exe",
            @"C:\Tools\present.dll"
        };
        Func<string, bool> exists = p => existing.Contains(p);

        Assert.False(StartupInspector.IsMissingTarget(
            new StartupItem { Kind = StartKind.Registry, Command = "rundll32.exe \"C:\\Tools\\present.dll\",Start" },
            exists, LookupEnv, searchDirs));
        Assert.True(StartupInspector.IsMissingTarget(
            new StartupItem { Kind = StartKind.Registry, Command = "rundll32.exe \"C:\\Tools\\deleted.dll\",Start" },
            exists, LookupEnv, searchDirs));
    }

    [Fact]
    public void MissingFileDetectionChecksShortcutTargetPath()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Users\Test\Startup\Valid.lnk",
            @"C:\Users\Test\Startup\Broken.lnk",
            @"C:\Apps\Valid\app.exe"
        };
        Func<string, bool> exists = p => existing.Contains(p);
        Func<string, string?> lnkResolver = p => p.Contains("Valid", StringComparison.OrdinalIgnoreCase)
            ? @"C:\Apps\Valid\app.exe"
            : @"C:\Apps\Removed\app.exe";

        Assert.False(StartupInspector.IsMissingTarget(
            new StartupItem { Kind = StartKind.Folder, Command = @"C:\Users\Test\Startup\Valid.lnk" },
            exists, LookupEnv, lnkTargetResolver: lnkResolver));
        Assert.True(StartupInspector.IsMissingTarget(
            new StartupItem { Kind = StartKind.Folder, Command = @"C:\Users\Test\Startup\Broken.lnk" },
            exists, LookupEnv, lnkTargetResolver: lnkResolver));
        Assert.True(StartupInspector.IsMissingTarget(
            new StartupItem { Kind = StartKind.Folder, Command = @"C:\Users\Test\Startup\GoneShortcut.lnk" },
            exists, LookupEnv, lnkTargetResolver: lnkResolver));
    }

    [Fact]
    public void ThirdPartyFilterHidesMicrosoftEntriesAndKeepsOthers()
    {
        var msBySig = new StartupItem { Kind = StartKind.Registry, Name = "EdgeUpdate", Company = null };
        var msSig = new StartupSignatureInfo(StartupSignatureStatus.Valid, "Microsoft Corporation", "Microsoft Corporation");

        var msByCompany = new StartupItem { Kind = StartKind.Registry, Name = "OneDrive", Company = "Microsoft Corporation" };
        var msStore = new StartupItem { Kind = StartKind.Store, Name = "StartupTask", Command = "Microsoft.GamingApp_8wekyb3d8bbwe" };
        var msBySystemPath = new StartupItem { Kind = StartKind.Registry, Name = "SecurityHealth", FilePath = @"C:\Windows\System32\SecurityHealthSystray.exe" };

        var discord = new StartupItem { Kind = StartKind.Registry, Name = "Discord", Company = "Discord Inc." };
        var discordSig = new StartupSignatureInfo(StartupSignatureStatus.Valid, "Discord Inc.", "Discord Inc.");
        var valve = new StartupItem { Kind = StartKind.Registry, Name = "Steam", Company = "Valve Corp." };
        var thirdPartyStore = new StartupItem { Kind = StartKind.Store, Name = "Spotify", Command = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0" };

        Assert.True(StartupInspector.IsMicrosoftEntry(msBySig, msSig));
        Assert.True(StartupInspector.IsMicrosoftEntry(msByCompany));
        Assert.True(StartupInspector.IsMicrosoftEntry(msStore));
        Assert.True(StartupInspector.IsMicrosoftEntry(msBySystemPath));

        Assert.False(StartupInspector.IsMicrosoftEntry(discord, discordSig));
        Assert.False(StartupInspector.IsMicrosoftEntry(valve));
        Assert.False(StartupInspector.IsMicrosoftEntry(thirdPartyStore));

        // Filter disabled: all visible
        Assert.True(StartupInspector.MatchesThirdPartyFilter(msBySig, thirdPartyOnly: false, msSig));
        Assert.True(StartupInspector.MatchesThirdPartyFilter(discord, thirdPartyOnly: false, discordSig));

        // Filter enabled: only third-party visible
        Assert.False(StartupInspector.MatchesThirdPartyFilter(msBySig, thirdPartyOnly: true, msSig));
        Assert.False(StartupInspector.MatchesThirdPartyFilter(msByCompany, thirdPartyOnly: true));
        Assert.False(StartupInspector.MatchesThirdPartyFilter(msStore, thirdPartyOnly: true));
        Assert.False(StartupInspector.MatchesThirdPartyFilter(msBySystemPath, thirdPartyOnly: true));
        Assert.True(StartupInspector.MatchesThirdPartyFilter(discord, thirdPartyOnly: true, discordSig));
        Assert.True(StartupInspector.MatchesThirdPartyFilter(valve, thirdPartyOnly: true));
        Assert.True(StartupInspector.MatchesThirdPartyFilter(thirdPartyStore, thirdPartyOnly: true));
    }

    [Fact]
    public void SignatureStatusTextUsesNoEmDashes()
    {
        var statuses = new[]
        {
            new StartupSignatureInfo(StartupSignatureStatus.Valid, "Microsoft Corporation", "Microsoft Corporation"),
            new StartupSignatureInfo(StartupSignatureStatus.Valid, null, null),
            new StartupSignatureInfo(StartupSignatureStatus.Invalid, "Unknown", "Unknown"),
            new StartupSignatureInfo(StartupSignatureStatus.Unsigned, "Acme", null),
            new StartupSignatureInfo(StartupSignatureStatus.Missing, null, null),
            new StartupSignatureInfo(StartupSignatureStatus.Checking, null, null),
            new StartupSignatureInfo(StartupSignatureStatus.NotApplicable, null, null),
            new StartupSignatureInfo(StartupSignatureStatus.Unknown, null, null)
        };

        foreach (var s in statuses)
        {
            string text = StartupInspector.SignatureStatusText(s);
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.DoesNotContain('—', text);
        }
    }
}
