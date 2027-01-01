// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class DriverInstallResultTests
{
    private const string Valid = "11111111-2222-3333-4444-555555555555";

    [Theory]
    [InlineData("RES:1:0:1:2:", 0, false)]
    [InlineData("RES:1:1:1:2:", 0, true)]
    [InlineData("RES:1:1:2:2:4(0x80246007)", 0, true)]
    [InlineData("RES:1:1:2:3:4", -1, true)]
    public void MissingOrFailedDriverRetainsKnownResults(string line, int exitCode, bool reboot)
    {
        var result = Drivers.ParseInstallOutput(line, exitCode, 2);
        Assert.Equal(1, result.Installed);
        Assert.Equal(reboot, result.Reboot);
        Assert.NotNull(result.Error);
        if (exitCode == 0) Assert.Contains("1 из 2", result.Error);
    }

    [Fact]
    public void ProcessErrorOverridesSuccessfulResultButPreservesReboot()
    {
        var result = Drivers.ParseInstallOutput("RES:2:1:2:2:\r\n", 1, 2);
        Assert.Equal(2, result.Installed);
        Assert.True(result.Reboot);
        Assert.NotNull(result.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("RES:2:1")]
    [InlineData("RES:2:1:2:2")]
    [InlineData("RES:2:1:2:2::")]
    [InlineData("RES:2:1:2:invalid:")]
    [InlineData("RES:2:1:2:6:")]
    [InlineData("RES:2:true:2:2:")]
    [InlineData("RES:-2:0:2:2:")]
    [InlineData("RES:3:0:3:2:")]
    [InlineData("RES:2:0:1:2:")]
    [InlineData("RES:2:0:2:2:4")]
    [InlineData("RES:1:0:2:3:")]
    [InlineData("RES:1:0:2:3:4(0xZZZZZZZZ)")]
    [InlineData("RES:2:1:2:2:\nRES:2:1:2:2:")]
    [InlineData("ERR:private\nRES:2:1:2:2:")]
    [InlineData("RES:2:1:2:2:\nERR:private")]
    [InlineData("ERR:private")]
    [InlineData("RES:1:1:2:3:private")]
    public void BrokenProtocolIsNeverSuccessAndDoesNotExposeRawOutput(string output)
    {
        var result = Drivers.ParseInstallOutput(output, 0, 2);
        Assert.Equal(0, result.Installed);
        Assert.False(result.Reboot);
        Assert.NotNull(result.Error);
        Assert.DoesNotContain("private", result.Error);
    }

    [Fact]
    public void KnownDownloadErrorIsReportedWithoutRawText()
    {
        var result = Drivers.ParseInstallOutput("RES:0:0:1:4:4(0x80246007)", 0, 1);
        Assert.Contains("0x80246007", result.Error);
        var failed = Drivers.ParseInstallOutput("private diagnostics", -1, 1);
        Assert.NotNull(failed.Error);
        Assert.DoesNotContain("private", failed.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("invalid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void MixedSelectionIsRejectedBeforeReachingSystemOperations(string invalid)
    {
        // Отменённый токен исключает переход к установке даже при регрессии валидации.
        var result = Drivers.Install(new[] { Valid, invalid }, new CancellationToken(canceled: true));
        Assert.NotNull(result.Error);
        Assert.Equal(0, result.Installed);
    }

    [Fact]
    public void CancelledSelectionStopsBeforeTheOperationLock()
    {
        Assert.Throws<OperationCanceledException>(() => Drivers.Install(new[] { Valid }, new CancellationToken(canceled: true)));
    }
}
