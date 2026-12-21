// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Text.Json;
using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Unit tests for Windows Update hide/unhide and KB uninstall safety:
/// strict KB validation, strict UpdateID validation, safe wusa/WUA builders,
/// hidden update parsing, and ElevatedJob serialization/dispatch metadata.
/// </summary>
public class WinUpdateKbToolsTests
{
    [Theory]
    [InlineData("KB5048667", "5048667", "KB5048667")]
    [InlineData("kb5048667", "5048667", "KB5048667")]
    [InlineData("  KB890830  ", "890830", "KB890830")]
    [InlineData("5048667", "5048667", "KB5048667")]
    [InlineData("12345", "12345", "KB12345")]
    [InlineData("123456789", "123456789", "KB123456789")]
    [InlineData("KB123456789", "123456789", "KB123456789")]
    public void NormalizeKb_AcceptsValidIdentifiers(string input, string expectedDigits, string expectedId)
    {
        Assert.Equal(expectedDigits, WinUpdate.NormalizeKbDigits(input));
        Assert.Equal(expectedId, WinUpdate.NormalizeKbId(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("KB1234")]
    [InlineData("1234")]
    [InlineData("KB1234567890")]
    [InlineData("1234567890")]
    [InlineData("KB 5048667")]
    [InlineData("KB-5048667")]
    [InlineData("AB5048667")]
    [InlineData("KB5048667; calc.exe")]
    [InlineData("KB5048667 & whoami")]
    [InlineData("KB5048667|dir")]
    [InlineData("KB5048667\" /restart")]
    [InlineData("KB5048667\n")]
    [InlineData("KB5048667\r\n")]
    [InlineData("../../KB5048667")]
    [InlineData("KB50486670000000000000000")]
    public void NormalizeKb_RejectsInvalidAndInjectionStrings(string? input)
    {
        Assert.Null(WinUpdate.NormalizeKbDigits(input));
        Assert.Null(WinUpdate.NormalizeKbId(input));
        Assert.Null(WinUpdate.BuildWusaUninstallArgs(input));
    }

    [Theory]
    [InlineData("KB5048667", "/uninstall /kb:5048667 /quiet /norestart")]
    [InlineData("kb890830", "/uninstall /kb:890830 /quiet /norestart")]
    [InlineData(" 5043080 ", "/uninstall /kb:5043080 /quiet /norestart")]
    public void BuildWusaUninstallArgs_BuildsSafeArguments(string kb, string expectedArgs) =>
        Assert.Equal(expectedArgs, WinUpdate.BuildWusaUninstallArgs(kb));

    [Theory]
    [InlineData("3f2504e0-4f89-41d3-9a0c-0305e82c3301", "3f2504e0-4f89-41d3-9a0c-0305e82c3301")]
    [InlineData("  3F2504E0-4F89-41D3-9A0C-0305E82C3301  ", "3f2504e0-4f89-41d3-9a0c-0305e82c3301")]
    public void NormalizeUpdateId_AcceptsValidDFormatGuid(string input, string expected)
    {
        Assert.True(WinUpdate.IsValidUpdateId(input));
        Assert.Equal(expected, WinUpdate.NormalizeUpdateId(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("3f2504e04f8941d39a0c0305e82c3301")]
    [InlineData("{3f2504e0-4f89-41d3-9a0c-0305e82c3301}")]
    [InlineData("3f2504e0-4f89-41d3-9a0c-0305e82c3301'; calc.exe; '")]
    [InlineData("3f2504e0-4f89-41d3-9a0c-0305e82c3301\n")]
    [InlineData("not-a-guid")]
    public void NormalizeUpdateId_RejectsInvalidAndInjectionStrings(string? input)
    {
        Assert.False(WinUpdate.IsValidUpdateId(input));
        Assert.Null(WinUpdate.NormalizeUpdateId(input));
    }

    [Fact]
    public void BuildSetHiddenScript_UsesValidatedGuidAndNeverDisablesService()
    {
        const string guid = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
        string hideScript = WinUpdate.BuildSetHiddenScript(guid, hidden: true);
        Assert.Contains($"$targetId = '{guid}'", hideScript);
        Assert.Contains("$u.IsHidden = $true", hideScript);
        Assert.DoesNotContain("Stop-Service", hideScript, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Set-Service", hideScript, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sc.exe", hideScript, StringComparison.OrdinalIgnoreCase);

        string unhideScript = WinUpdate.BuildSetHiddenScript(guid, hidden: false);
        Assert.Contains("$u.IsHidden = $false", unhideScript);

        Assert.Throws<ArgumentException>(() => WinUpdate.BuildSetHiddenScript("invalid'; whoami; '", hidden: true));
    }

    [Theory]
    [InlineData(0, "OK:1", true, true)]
    [InlineData(0, "OK:0", false, true)]
    [InlineData(0, "OK:0", true, false)]
    [InlineData(0, "ERR:NOT_FOUND", true, false)]
    [InlineData(1, "ERR:Access denied", true, false)]
    [InlineData(-1, "", false, false)]
    public void ParseSetHiddenOutput_ReturnsExpectedResult(int code, string output, bool hidden, bool expectedOk)
    {
        var (ok, err) = WinUpdate.ParseSetHiddenOutput(code, output, hidden);
        Assert.Equal(expectedOk, ok);
        if (expectedOk) Assert.Null(err);
        else Assert.False(string.IsNullOrWhiteSpace(err));
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(3010, true, true)]
    [InlineData(1641, true, true)]
    [InlineData(2359303, false, false)]
    [InlineData(-2145124329, false, false)]
    [InlineData(1223, false, false)]
    [InlineData(1602, false, false)]
    [InlineData(87, false, false)]
    [InlineData(5, false, false)]
    public void ParseWusaExitCode_MapsStandardCodes(int exitCode, bool expectedOk, bool expectedReboot)
    {
        var (ok, reboot, err) = WinUpdate.ParseWusaExitCode(exitCode);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedReboot, reboot);
        if (expectedOk) Assert.Null(err);
        else Assert.False(string.IsNullOrWhiteSpace(err));
    }

    [Fact]
    public void ParseAllPendingOutput_PreservesHiddenSoftwareAndSkipsHiddenDrivers()
    {
        const string json = """
            [
              {"Kind":"S","Id":"3f2504e0-4f89-41d3-9a0c-0305e82c3301","Title":"Cumulative Update (KB5048667)","Class":"","Date":"","Size":123.4,"Hidden":false},
              {"Kind":"S","Id":"8a123456-4f89-41d3-9a0c-0305e82c3302","Title":"Preview Update (KB5049999)","Class":"","Date":"","Size":50,"Hidden":true},
              {"Kind":"D","Id":"9b123456-4f89-41d3-9a0c-0305e82c3303","Title":"Vendor Display Driver","Class":"Display","Date":"01.12.2026","Size":200,"Hidden":true}
            ]
            """;

        var (software, drivers, err) = WinUpdate.ParseAllPendingOutput(0, json);
        Assert.Null(err);
        Assert.Equal(2, software.Count);
        Assert.False(software[0].IsHidden);
        Assert.True(software[1].IsHidden);
        Assert.Empty(drivers);
    }

    [Fact]
    public void ElevatedJob_RoundTripsHideAndUninstallKbFields()
    {
        var job = new ElevatedJob
        {
            SetWinUpdateHidden = new WinUpdateHiddenCommand
            {
                UpdateId = "3f2504e0-4f89-41d3-9a0c-0305e82c3301",
                Hidden = true
            },
            UninstallKb = "KB5048667"
        };

        string json = JsonSerializer.Serialize(job);
        var restored = ElevatedJobRunner.DeserializeJob(json);

        Assert.NotNull(restored.SetWinUpdateHidden);
        Assert.Equal("3f2504e0-4f89-41d3-9a0c-0305e82c3301", restored.SetWinUpdateHidden.UpdateId);
        Assert.True(restored.SetWinUpdateHidden.Hidden);
        Assert.Equal("KB5048667", restored.UninstallKb);
        Assert.Equal("Скрытие обновления Windows", ElevatedJobRunner.DescribeJobTitle(new ElevatedJob { SetWinUpdateHidden = new WinUpdateHiddenCommand { Hidden = true } }));
        Assert.Equal("Возврат обновления Windows", ElevatedJobRunner.DescribeJobTitle(new ElevatedJob { SetWinUpdateHidden = new WinUpdateHiddenCommand { Hidden = false } }));
        Assert.Equal("Удаление обновления Windows", ElevatedJobRunner.DescribeJobTitle(new ElevatedJob { UninstallKb = "KB5048667" }));
    }

    [Theory]
    [InlineData("Package_for_KB5048667~31bf3856ad364e35~amd64~~26100.2894.1.11", true)]
    [InlineData("Package_for_DotNetRollup~31bf3856ad364e35~amd64~~10.0.9277.1", true)]
    [InlineData("", false)]
    [InlineData("Package_for_KB5048667 ", false)]
    [InlineData("Package;whoami", false)]
    [InlineData("Package /force", false)]
    [InlineData("Package\nEvil", false)]
    public void IsValidDismPackageName_ValidatesStrictly(string name, bool expected) =>
        Assert.Equal(expected, WinUpdate.IsValidDismPackageName(name));

    [Fact]
    public void FindDismPackageNamesForKb_MatchesExactKbAndIgnoresPartialDigits()
    {
        const string dismOutput = """
            Package Identity : Package_for_KB5048667~31bf3856ad364e35~amd64~~26100.1.1.0
            State : Installed
            Package Identity : Package_for_KB50486670~31bf3856ad364e35~amd64~~26100.1.1.0
            State : Installed
            Package Identity : Package_for_KB5048667~31bf3856ad364e35~amd64~~26100.1.1.0
            State : Superseded
            Package Identity : Bad Package Name With Spaces
            State : Installed
            """;

        var found = WinUpdate.FindDismPackageNamesForKb(dismOutput, "KB5048667");
        Assert.Single(found);
        Assert.Equal("Package_for_KB5048667~31bf3856ad364e35~amd64~~26100.1.1.0", found[0]);
        Assert.Equal(
            "/online /remove-package /packagename:Package_for_KB5048667~31bf3856ad364e35~amd64~~26100.1.1.0 /norestart",
            WinUpdate.BuildDismRemovePackageArgs(found[0]));
        Assert.Null(WinUpdate.BuildDismRemovePackageArgs("bad pkg"));
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(3010, true, true)]
    [InlineData(1641, true, true)]
    [InlineData(87, false, false)]
    [InlineData(-2146498523, false, false)]
    public void ParseDismRemoveExitCode_MapsCodes(int code, bool expectedOk, bool expectedReboot)
    {
        var (ok, reboot, err) = WinUpdate.ParseDismRemoveExitCode(code);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedReboot, reboot);
        if (expectedOk) Assert.Null(err);
        else Assert.False(string.IsNullOrWhiteSpace(err));
    }
}
