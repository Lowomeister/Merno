// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class BackupRestorePointTests
{
    [Fact]
    public void Preflight_RejectsLowFreeSpaceBelowOneGigabyte()
    {
        string? err = Backup.CheckRestorePointPreflight(
            freeBytes: 512L * 1024 * 1024,
            vssStart: 3,
            sdrsvcStart: 3,
            swprvStart: 3);

        Assert.NotNull(err);
        Assert.Contains("1 ГБ", err);
    }

    [Fact]
    public void Preflight_RejectsDisabledRestoreServices()
    {
        string? err = Backup.CheckRestorePointPreflight(
            freeBytes: 50L * 1024 * 1024 * 1024,
            vssStart: 4,
            sdrsvcStart: 3,
            swprvStart: 4);

        Assert.NotNull(err);
        Assert.Contains("VSS", err);
        Assert.Contains("swprv", err);
        Assert.DoesNotContain("SDRSVC", err);
    }

    [Fact]
    public void Preflight_PassesWhenSpaceAndServicesAreHealthy()
    {
        string? err = Backup.CheckRestorePointPreflight(
            freeBytes: 10L * 1024 * 1024 * 1024,
            vssStart: 3,
            sdrsvcStart: 3,
            swprvStart: 3);

        Assert.Null(err);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, true)]
    public void ShouldEnableSystemRestore_SkipsOnlyWhenConfirmedEnabled(bool? enabled, bool expected)
    {
        Assert.Equal(expected, Backup.ShouldEnableSystemRestore(enabled));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1440, true)]
    [InlineData(null, true)]
    public void ShouldOverrideRestoreFrequency_SkipsWhenAlreadyZero(int? freq, bool expected)
    {
        Assert.Equal(expected, Backup.ShouldOverrideRestoreFrequency(freq));
    }

    [Fact]
    public void ClassifyRestorePointError_CoversTimeoutServiceCodeSpaceAndMissingPoint()
    {
        string timeoutMsg = Backup.ClassifyRestorePointError(-1, Sh.TimedOut, timedOut: true, "создание точки восстановления");
        Assert.Contains("время ожидания", timeoutMsg, StringComparison.OrdinalIgnoreCase);

        string missingMsg = Backup.ClassifyRestorePointError(0, "OK", timedOut: false, "проверка", verifiedMissing: true);
        Assert.Contains("не появилась", missingMsg, StringComparison.OrdinalIgnoreCase);

        string svcMsg = Backup.ClassifyRestorePointError(1, "Error 0x80070422 service disabled", timedOut: false, "создание");
        Assert.Contains("0X80070422", svcMsg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("отключена", svcMsg, StringComparison.OrdinalIgnoreCase);

        string spaceMsg = Backup.ClassifyRestorePointError(1, "Failed with 0x80070070", timedOut: false, "создание");
        Assert.Contains("места", spaceMsg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0X80070070", spaceMsg, StringComparison.OrdinalIgnoreCase);

        string genericCode = Backup.ClassifyRestorePointError(1, "Unexpected 0x80042318 failure", timedOut: false, "создание");
        Assert.Contains("0X80042318", genericCode, StringComparison.OrdinalIgnoreCase);
    }
}
