// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Tests;

public class RestartTargetTests
{
    private const string DevExe = @"C:\Dev\Merno\bin\Release\Merno.exe";
    private const string InstalledLauncher = @"C:\Program Files\Merno\Merno.exe";

    [Fact]
    public void DevBuildTargetsItselfInsteadOfOlderInstalledCopy()
    {
        Assert.Equal(DevExe, StartupElevation.ChooseTarget(DevExe, InstalledLauncher, currentIsInstalledPayload: false, _ => true));
    }

    [Fact]
    public void InstalledPayloadUsesTrustedOuterLauncher()
    {
        const string payload = @"C:\Program Files\Merno\versions\2.2.1\Merno.exe";
        Assert.Equal(InstalledLauncher, StartupElevation.ChooseTarget(payload, InstalledLauncher, currentIsInstalledPayload: true, _ => true));
    }

    [Fact]
    public void MissingOrNonExeCurrentFallsBackToTrustedLauncher()
    {
        Assert.Equal(InstalledLauncher, StartupElevation.ChooseTarget(null, InstalledLauncher, currentIsInstalledPayload: false, _ => true));
        Assert.Equal(InstalledLauncher, StartupElevation.ChooseTarget(DevExe, InstalledLauncher, currentIsInstalledPayload: false, _ => false));
        Assert.Equal(InstalledLauncher, StartupElevation.ChooseTarget(@"C:\Dev\Merno\dotnet.exe.txt", InstalledLauncher, currentIsInstalledPayload: false, _ => true));
    }

    [Fact]
    public void InstalledPayloadWithoutTrustedLauncherStillTargetsItself()
    {
        const string payload = @"C:\Program Files\Merno\versions\2.2.1\Merno.exe";
        Assert.Equal(payload, StartupElevation.ChooseTarget(payload, null, currentIsInstalledPayload: true, _ => true));
        Assert.Null(StartupElevation.ChooseTarget(null, null, currentIsInstalledPayload: false, _ => true));
    }
}
