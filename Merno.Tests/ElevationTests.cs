// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using System.Security.Principal;
using Merno.Core;

namespace Merno.Tests;

public class ElevationTests
{
    [Fact]
    public void BuildArguments_PreservesOriginalFlagsAndAppendsLoopGuard()
    {
        string args = StartupElevation.BuildArguments(new[] { "--tray", "--updated", "4242", "--auto-update" });
        Assert.Equal("--tray --updated 4242 --auto-update --elevate-attempt", args);

        string fromCmd = StartupElevation.BuildArgumentsFromCommandLine(
            new[] { @"C:\Program Files\Merno\Merno.exe", "--restart", "777", "--tray" });
        Assert.Equal("--restart 777 --tray --elevate-attempt", fromCmd);

        // Does not duplicate --elevate-attempt if already present.
        string noDup = StartupElevation.BuildArguments(new[] { "--tray", "--elevate-attempt" });
        Assert.Equal("--tray --elevate-attempt", noDup);

        // Empty args still add the loop guard.
        Assert.Equal("--elevate-attempt", StartupElevation.BuildArguments(Array.Empty<string>()));
    }

    [Fact]
    public void BuildArguments_QuotesSpacesAndQuotesPerWin32Rules()
    {
        string args = StartupElevation.BuildArguments(new[] { "--flag", @"C:\My Folder\with space", "say \"hi\"", "" });
        Assert.Equal("--flag \"C:\\My Folder\\with space\" \"say \\\"hi\\\"\" \"\" --elevate-attempt", args);

        string trailingSlash = StartupElevation.QuoteWin32Arg(@"C:\My Folder\");
        Assert.Equal("\"C:\\My Folder\\\\\"", trailingSlash);
    }

    [Fact]
    public void HasElevateAttempt_DetectsLoopGuardCaseInsensitively()
    {
        Assert.False(StartupElevation.HasElevateAttempt(null));
        Assert.False(StartupElevation.HasElevateAttempt(new[] { "Merno.exe", "--tray" }));
        Assert.True(StartupElevation.HasElevateAttempt(new[] { "Merno.exe", "--elevate-attempt" }));
        Assert.True(StartupElevation.HasElevateAttempt(new[] { "Merno.exe", "--ELEVATE-ATTEMPT", "--tray" }));
    }

    [Fact]
    public void HelperTryRun_ReturnsFalseWithoutHelperArgOrPipeName()
    {
        Assert.False(Helper.TryRun(null));
        Assert.False(Helper.TryRun(Array.Empty<string>()));
        Assert.False(Helper.TryRun(new[] { "Merno.exe", "--tray" }));
        Assert.False(Helper.TryRun(new[] { "Merno.exe", "--helper" }));
    }

    [Fact]
    public void HelperPipeSecurity_AllowsCurrentUserAdminsSystemAndUsers()
    {
        var security = Helper.CreateHelperPipeSecurity();
        var rules = security.GetAccessRules(true, false, typeof(SecurityIdentifier))
            .Cast<System.IO.Pipes.PipeAccessRule>()
            .Select(r => r.IdentityReference)
            .ToList();

        Assert.Contains(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), rules);
        Assert.Contains(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), rules);
        Assert.Contains(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), rules);
    }

    [Fact]
    public void HelperIsSystemPath_RejectsUserTempAndNetworkPaths()
    {
        Assert.False(Helper.IsSystemPath(null));
        Assert.False(Helper.IsSystemPath(""));
        Assert.False(Helper.IsSystemPath(@"\\server\share\app.exe"));
        Assert.False(Helper.IsSystemPath(Path.Combine(Path.GetTempPath(), "user-app.exe")));
        Assert.True(Helper.IsSystemPath(Path.Combine(Environment.SystemDirectory, "notepad.exe")));
    }
}
