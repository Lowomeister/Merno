// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;
using Merno.UI;

namespace Merno.Tests;

public class TweaksAiWpbtDeferTests
{
    private static readonly string[] NewIds =
    {
        "ai_recall_off",
        "ai_click_to_do_off",
        "ai_notepad_paint_off",
        "ai_agents_block_window",
        "wpbt_block",
        "defer_quality_4d"
    };

    private static readonly string[] WindowsAiIds =
    {
        "ai_recall_off",
        "ai_click_to_do_off",
        "ai_notepad_paint_off",
        "ai_agents_block_window"
    };

    private static readonly string[] PolicyIds =
    {
        "ai_recall_off",
        "ai_click_to_do_off",
        "ai_notepad_paint_off",
        "ai_agents_block_window",
        "defer_quality_4d"
    };

    private static SysInfo MakeSys(int build, int ubr, string edition) => new()
    {
        Build = build,
        Ubr = ubr,
        Edition = edition
    };

    [Fact]
    public void WindowsAiCategoryExists_AndContainsAllFourAiTweaks()
    {
        Assert.Contains("Windows AI", Catalog.Categories);

        var all = Catalog.All();
        foreach (var id in WindowsAiIds)
        {
            var t = all.Single(x => x.Id == id);
            Assert.Equal("Windows AI", t.Cat);
            Assert.True(t.CanRevert);
            Assert.Equal(0, t.Risk);
        }
    }

    [Fact]
    public void NewTweaks_AreNotAddedToExistingPresets()
    {
        var all = Catalog.All();
        var rec = Catalog.Preset("recommended", all).ToHashSet(StringComparer.Ordinal);
        var game = Catalog.Preset("gaming", all).ToHashSet(StringComparer.Ordinal);
        var min = Catalog.Preset("minimal", all).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(16, rec.Count);
        Assert.Equal(24, game.Count);
        Assert.Equal(rec, min);

        foreach (var id in NewIds)
        {
            Assert.DoesNotContain(id, Catalog.OrdinaryPresetIds);
            Assert.DoesNotContain(id, Catalog.GamingExtraPresetIds);
            Assert.DoesNotContain(id, rec);
            Assert.DoesNotContain(id, game);
            Assert.DoesNotContain(id, min);
        }
    }

    [Fact]
    public void NewTweaks_HaveValidDefaultsPlanReturningAbsent()
    {
        var all = Catalog.All();
        var win11Pro = MakeSys(26100, 3915, "Professional");

        foreach (var id in NewIds)
        {
            var t = all.Single(x => x.Id == id);
            Assert.True(t.CanRevert, $"{id} must be reversible");
            Assert.NotEmpty(t.Reg);

            var plan = Catalog.DefaultsPlan(t, win11Pro);
            Assert.NotNull(plan);
            Assert.Equal(t.Reg.Count, plan.Count);
            Assert.All(plan, item => Assert.Same(Catalog.Absent, item.Value));
        }
    }

    [Fact]
    public void PolicyBackedTweaks_HonestlyMentionPoliciesInDescriptionAndPreview()
    {
        var all = Catalog.All();
        foreach (var id in PolicyIds)
        {
            var t = all.Single(x => x.Id == id);
            Assert.Contains("Policies", t.Desc, StringComparison.OrdinalIgnoreCase);

            Assert.True(TweakPreviewCatalog.TryGet(id, out var spec));
            Assert.NotNull(spec);
            Assert.Contains("Policies", spec.AfterLabel, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("политик", spec.SummaryDiff, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void NewTweaks_HaveNoEmDashesInUiTextOrPreviews()
    {
        var all = Catalog.All();
        foreach (var id in NewIds)
        {
            var t = all.Single(x => x.Id == id);
            Assert.DoesNotContain('\u2014', t.Name);
            Assert.DoesNotContain('\u2014', t.Desc);
            Assert.DoesNotContain('\u2014', t.Hint);

            Assert.True(TweakPreviewCatalog.TryGet(id, out var spec));
            Assert.NotNull(spec);
            Assert.DoesNotContain('\u2014', spec.SceneTitle);
            Assert.DoesNotContain('\u2014', spec.BeforeLabel);
            Assert.DoesNotContain('\u2014', spec.AfterLabel);
            Assert.DoesNotContain('\u2014', spec.SummaryDiff);
        }
    }

    [Fact]
    public void ApplicabilityGuards_HandleWindowsVersionsAndEditionsSafely()
    {
        var all = Catalog.All();
        var win10Pro = MakeSys(19045, 4529, "Professional");
        var win11Home = MakeSys(26100, 3915, "Core");
        var win11ProOld = MakeSys(22631, 3000, "Professional");
        var win11Pro24H2 = MakeSys(26100, 3915, "Professional");

        foreach (var id in new[] { "ai_recall_off", "ai_click_to_do_off", "ai_agents_block_window" })
        {
            var t = all.Single(x => x.Id == id);
            Assert.False(t.Applicable(win10Pro));
            Assert.False(t.Applicable(win11Home));
            Assert.False(t.Applicable(win11ProOld));
            Assert.True(t.Applicable(win11Pro24H2));
        }

        var notepadPaint = all.Single(x => x.Id == "ai_notepad_paint_off");
        Assert.False(notepadPaint.Applicable(win10Pro));
        Assert.False(notepadPaint.Applicable(win11Home));
        Assert.True(notepadPaint.Applicable(win11ProOld));
        Assert.True(notepadPaint.Applicable(win11Pro24H2));

        var defer4d = all.Single(x => x.Id == "defer_quality_4d");
        Assert.True(defer4d.Applicable(win10Pro));
        Assert.False(defer4d.Applicable(win11Home));
        Assert.True(defer4d.Applicable(win11Pro24H2));

        var wpbt = all.Single(x => x.Id == "wpbt_block");
        Assert.True(wpbt.Applicable(win10Pro));
        Assert.True(wpbt.Applicable(win11Home));
        Assert.True(wpbt.Applicable(win11Pro24H2));
    }

    [Fact]
    public void WpbtAndDeferQuality4d_UseExpectedRegistryValues()
    {
        var all = Catalog.All();

        var wpbt = all.Single(x => x.Id == "wpbt_block");
        Assert.Equal(1, wpbt.Risk);
        Assert.True(wpbt.Reboot);
        var wpbtOp = Assert.Single(wpbt.Reg);
        Assert.Equal("HKLM", wpbtOp.Hive);
        Assert.Equal(@"SYSTEM\CurrentControlSet\Control\Session Manager", wpbtOp.Path);
        Assert.Equal("DisableWpbtExecution", wpbtOp.Name);
        Assert.Equal(1L, wpbtOp.Value);

        var defer4d = all.Single(x => x.Id == "defer_quality_4d");
        Assert.Equal("Обновления", defer4d.Cat);
        Assert.Equal(1, defer4d.Risk);
        Assert.Contains(defer4d.Reg, r => r.Hive == "HKLM"
            && r.Path == @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate"
            && r.Name == "DeferQualityUpdates"
            && Equals(r.Value, 1L));
        Assert.Contains(defer4d.Reg, r => r.Hive == "HKLM"
            && r.Path == @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate"
            && r.Name == "DeferQualityUpdatesPeriodInDays"
            && Equals(r.Value, 4L));
    }
}
