// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class TweaksPresetTests
{
    [Fact]
    public void OrdinaryPreset_HasExactly16SafeReversibleTweaks()
    {
        var all = Catalog.All();
        var rec = Catalog.Preset("recommended", all).ToHashSet();

        Assert.Equal(16, rec.Count);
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

        Assert.Equal(24, game.Count);
        Assert.True(rec.IsSubsetOf(game));
        Assert.Contains("mmcss", game);
        Assert.Contains("power_high", game);
        Assert.Contains("hibernate_off", game);
        Assert.Contains("hags", game);
        Assert.Contains("sysmain", game);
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
