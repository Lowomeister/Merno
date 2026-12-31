// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class TweaksPresetTests
{
    [Fact]
    public void OrdinaryPreset_HasExactly10SafeReversibleTweaks()
    {
        var all = Catalog.All();
        var rec = Catalog.Preset("recommended", all).ToHashSet();

        Assert.Equal(10, rec.Count);
        Assert.DoesNotContain("power_high", rec);
        Assert.DoesNotContain("usb_pcie_power", rec);
        Assert.DoesNotContain("power_throttling", rec);
        Assert.DoesNotContain("hibernate_off", rec);
        Assert.DoesNotContain("bing", rec);

        foreach (var id in rec)
        {
            var t = all.Single(x => x.Id == id);
            Assert.Equal(0, t.Risk);
            Assert.True(t.CanRevert);
        }
    }

    [Fact]
    public void GamingPreset_IsStrictSupersetOfOrdinary_AndIncludesGamingTweaks()
    {
        var all = Catalog.All();
        var rec = Catalog.Preset("recommended", all).ToHashSet();
        var game = Catalog.Preset("gaming", all).ToHashSet();

        Assert.Equal(12, game.Count);
        Assert.True(rec.IsSubsetOf(game));
        Assert.Equal(new[] { "gamemode", "windowed_opt" }, game.Except(rec).OrderBy(id => id));
        foreach (var id in new[] { "power_high", "usb_pcie_power", "power_throttling", "hibernate_off",
            "hags", "mmcss", "sysmain", "mouse_accel", "sticky_keys", "remote_reg", "svc_misc", "gamedvr_off" })
        {
            Assert.DoesNotContain(id, game);
            Assert.Contains(all, t => t.Id == id);
        }
    }

    [Theory]
    [InlineData(19040, true, false, false)]
    [InlineData(19045, false, false, false)]
    [InlineData(19045, true, false, true)]
    [InlineData(26100, true, true, false)]
    [InlineData(26100, true, false, true)]
    public void HagsRequiresDriverSupport(int build, bool support, bool vm, bool applicable)
    {
        Assert.False(GamingCapabilities.SupportsHags(-1, 1));
        var s = new SysInfo { Build = build, HagsSupported = GamingCapabilities.SupportsHags(0, support ? 1 : 0), IsVM = vm };
        Assert.Equal(applicable, Catalog.All().Single(t => t.Id == "hags").Applicable(s));
    }

    [Theory]
    [InlineData("Intel", "NVIDIA", true, 16, "SSD", true)]
    [InlineData("AMD", "AMD", false, 32, "HDD", false)]
    [InlineData("Intel", "Intel", false, 8, "SSD", false)]
    public void OptionalTweaksCheckDeviceCapabilities(string cpu, string gpu, bool laptop, int ram, string disk, bool sysmain)
    {
        var s = new SysInfo { Build = 22631, Cpu = cpu, Gpu = gpu, Laptop = laptop, RamGB = ram, SysDisk = disk };
        var tweaks = Catalog.All().ToDictionary(t => t.Id);
        Assert.False(tweaks["power_high"].Applicable(s));
        Assert.False(tweaks["sysmain"].Applicable(s));
        Assert.False(tweaks["hibernate_off"].Applicable(s));
        s.HasSysMain = s.HasHighPerformancePlan = s.HasHibernationFile = true;
        Assert.Equal(!laptop, tweaks["power_high"].Applicable(s));
        Assert.Equal(!laptop, tweaks["hibernate_off"].Applicable(s));
        Assert.Equal(sysmain, tweaks["sysmain"].Applicable(s));
    }

    [Fact]
    public void MinimalPreset_FallsBackToRecommended()
    {
        var all = Catalog.All();
        var rec = Catalog.Preset("recommended", all).ToHashSet();
        var min = Catalog.Preset("minimal", all).ToHashSet();
        Assert.Equal(rec, min);
    }
}
