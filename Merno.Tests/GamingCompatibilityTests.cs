// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class GamingCompatibilityTests
{
    [Fact]
    public void HybridGpuChecksAnotherAdapterAfterErrorOrUnsupportedDriver()
    {
        var adapters = new[] { (-1, 1), (0, 6), (0, 3) };
        Assert.False(GamingCapabilities.AnyAdapterSupportsHags(0, _ => throw new InvalidOperationException()));
        Assert.False(GamingCapabilities.AnyAdapterSupportsHags(2, i => adapters[i]));
        Assert.True(GamingCapabilities.AnyAdapterSupportsHags(3, i => adapters[i]));
        Assert.True(GamingCapabilities.AnyAdapterSupportsHags(2, i =>
            i == 0 ? (0, 1) : throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(0, "Unknown", null)]
    [InlineData(1, "", null)]
    [InlineData(1, "Desktop", false)]
    [InlineData(2, "", true)]
    [InlineData(3, "Workstation", false)]
    [InlineData(8, "Unknown", null)]
    public void ChassisNeedsPositiveIdentification(int type, string model, bool? mobile)
        => Assert.Equal(mobile, SysInfo.MobileComputer(type, model));

    [Fact]
    public void UnknownChassisOrVirtualMachineCannotUseDesktopPowerOptions()
    {
        var info = new SysInfo { Build = 22631, Cpu = "AMD", HasHighPerformancePlan = true, HasHibernationFile = true };
        Assert.DoesNotContain("Настольный", info.OneLine());
        Assert.DoesNotContain("встроенная графика", info.OneLine());
        var all = Catalog.All().ToDictionary(t => t.Id);
        foreach (var id in new[] { "power_high", "usb_pcie_power", "power_throttling", "hibernate_off" })
        {
            Assert.False(all[id].Applicable(null));
            Assert.False(all[id].Applicable(info));
        }
        info.Laptop = false;
        foreach (var id in new[] { "power_high", "usb_pcie_power", "power_throttling", "hibernate_off" })
        {
            info.IsVM = false;
            Assert.True(all[id].Applicable(info));
            info.IsVM = true;
            Assert.False(all[id].Applicable(info));
        }
    }

    [Theory]
    [InlineData(0, 12, 12, false, null)]
    [InlineData(8, 12, 12, false, null)]
    [InlineData(12, 0, 12, false, null)]
    [InlineData(12, 12, 8, false, null)]
    [InlineData(12, 12, 16, false, null)]
    [InlineData(12, 12, 12, false, false)]
    [InlineData(12, 12, 12, true, true)]
    public void MissingSeekPenaltyFieldDoesNotMeanSsd(int bytes, int version, int size, bool flag, bool? expected)
        => Assert.Equal(expected, SysInfo.ReadSeekPenalty((uint)bytes, (uint)version, (uint)size, flag));

    [Theory]
    [InlineData(SysInfo.UnknownDisk, 32, true, false)]
    [InlineData("", 32, true, false)]
    [InlineData("HDD", 32, true, false)]
    [InlineData("SSD", 0, true, false)]
    [InlineData("SSD", 15, true, false)]
    [InlineData("SSD", 16, false, false)]
    [InlineData("SSD", 16, true, true)]
    public void SysMainNeedsAllThreeSignals(string media, int ram, bool service, bool expected)
    {
        var info = new SysInfo { SysDisk = media, RamGB = ram, HasSysMain = service };
        Assert.Equal(expected, Catalog.All().Single(t => t.Id == "sysmain").Applicable(info));
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(1, null)]
    [InlineData(-1, 0)]
    [InlineData(2, 0)]
    [InlineData(0, 3)]
    public void PowerSettingsRejectIncompleteOrInvalidIndices(int? usb, int? pcie)
        => Assert.Throws<IOException>(() => Catalog.ValidatePowerIndices(usb, pcie));

    [Fact]
    public void ValidIndicesArePreservedForRollback()
    {
        Assert.Equal((0, 0), Catalog.ValidatePowerIndices(0, 0));
        Assert.Equal((1, 2), Catalog.ValidatePowerIndices(1, 2));
    }

    [Theory]
    [InlineData("gamemode", 15063)]
    [InlineData("windowed_opt", 22621)]
    [InlineData("power_throttling", 16299)]
    [InlineData("hags", 19041)]
    public void BuildThresholdDoesNotIncludeUnknownOrPreviousBuild(string id, int minimum)
    {
        var info = new SysInfo { Laptop = false, HagsSupported = true };
        var option = Catalog.All().Single(t => t.Id == id);
        Assert.False(option.Applicable(info));
        info.Build = minimum - 1;
        Assert.False(option.Applicable(info));
        info.Build = minimum;
        Assert.True(option.Applicable(info));
    }

    [Fact]
    public void BothPowerSettingsMustBeSavedBeforeAnyWrite()
    {
        int saves = 0, writes = 0;
        Assert.Throws<IOException>(() => Catalog.ApplyDevicePower(() => "scheme", (_, _) => 1,
            _ => { if (++saves == 2) throw new IOException(); }, _ => ++writes));
        Assert.Equal(2, saves);
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedSecondPowerWriteAttemptsToRestoreBothInReverseOrder(bool rollbackWorks)
    {
        var saved = new List<string>();
        var commands = new List<string>();
        var failure = Assert.Throws<IOException>(() => Catalog.ApplyDevicePower(
            () => "scheme", (_, _) => 1, saved.Add, command =>
            {
                commands.Add(command);
                return commands.Count == 2 || (!rollbackWorks && commands.Count == 3) ? 1 : 0;
            }));
        Assert.Equal(2, saved.Count);
        Assert.Equal(saved.AsEnumerable().Reverse(), commands.Skip(2).Take(2));
        Assert.Equal("/setactive SCHEME_CURRENT", commands.Last());
        Assert.Equal(!rollbackWorks, failure.Message.Contains("Откат изменений"));
    }

    [Fact]
    public void UserSwitchingSchemesDoesNotActivateAnOldPlan()
    {
        var commands = new List<string>();
        Assert.Throws<IOException>(() => Catalog.ApplyDevicePower(
            () => commands.Count == 0 ? "old" : "new", (_, _) => 1,
            _ => { }, cmd => { commands.Add(cmd); return 0; }));
        Assert.Equal(2, commands.Count);
        Assert.All(commands, cmd => Assert.StartsWith("/setacvalueindex old ", cmd));
        Assert.EndsWith(" 1", commands.Last());
    }
}
