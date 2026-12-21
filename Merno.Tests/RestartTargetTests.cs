// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Tests;

public class RestartTargetTests
{
    private const string DevExe = @"C:\Dev\Merno\bin\Release\Merno.exe";
    private const string InstalledLauncher = @"C:\Program Files\Merno\Merno.exe";

    [Fact]
    public void DevBuildRestartsItselfInsteadOfOlderInstalledCopy()
    {
        Assert.Equal(DevExe, Elevation.ChooseRestartTarget(DevExe, InstalledLauncher, currentIsInstalledPayload: false, _ => true));
    }

    [Fact]
    public void InstalledPayloadUsesTrustedOuterLauncher()
    {
        const string payload = @"C:\Program Files\Merno\versions\2.2.0\Merno.exe";
        Assert.Equal(InstalledLauncher, Elevation.ChooseRestartTarget(payload, InstalledLauncher, currentIsInstalledPayload: true, _ => true));
    }

    [Fact]
    public void MissingOrNonExeCurrentFallsBackToTrustedLauncher()
    {
        Assert.Equal(InstalledLauncher, Elevation.ChooseRestartTarget(null, InstalledLauncher, currentIsInstalledPayload: false, _ => true));
        Assert.Equal(InstalledLauncher, Elevation.ChooseRestartTarget(DevExe, InstalledLauncher, currentIsInstalledPayload: false, _ => false));
        Assert.Equal(InstalledLauncher, Elevation.ChooseRestartTarget(@"C:\Dev\Merno\dotnet.exe.txt", InstalledLauncher, currentIsInstalledPayload: false, _ => true));
    }

    [Fact]
    public void InstalledPayloadWithoutTrustedLauncherStillRestartsItself()
    {
        const string payload = @"C:\Program Files\Merno\versions\2.2.0\Merno.exe";
        Assert.Equal(payload, Elevation.ChooseRestartTarget(payload, null, currentIsInstalledPayload: true, _ => true));
        Assert.Null(Elevation.ChooseRestartTarget(null, null, currentIsInstalledPayload: false, _ => true));
    }
}
