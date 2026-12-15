// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class FirstRunPlanTests
{
    private static Tweak MakeTweak(string id, int risk = 0, bool canRevert = true, bool reboot = false) =>
        new()
        {
            Id = id,
            Name = id,
            Risk = risk,
            CanRevert = canRevert,
            Reboot = reboot
        };

    private static AppItem MakeApp(string name) =>
        new()
        {
            name = name,
            winget = $"Test.{name}"
        };

    [Fact]
    public void Build_SafeReversibleTweaksOnlyWithoutDrivers_DoesNotCreateRestorePoint()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: new[] { MakeTweak("safe_mode", risk: 0, canRevert: true) },
            lookTweaks: new[] { MakeTweak("file_ext", risk: 0, canRevert: true) },
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: true,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        Assert.False(plan.WillCreateRestorePoint);
        Assert.False(plan.HasIrreversibleChanges);
        Assert.True(plan.StepHasSelection(0));
        Assert.True(plan.StepHasSelection(1));
        Assert.Equal(2, plan.StageCount);
    }

    [Fact]
    public void Build_RiskOneTweakWithRestorePointRequested_CreatesRestorePoint()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: new[] { MakeTweak("risky_tweak", risk: 1, canRevert: true) },
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: true,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        Assert.True(plan.WillCreateRestorePoint);
        Assert.False(plan.HasIrreversibleChanges);
        Assert.True(plan.StepHasSelection(0));
        Assert.Equal(2, plan.StageCount); // restore point + mode tweaks
    }

    [Fact]
    public void Build_IrreversibleTweakWithRestorePointRequested_CreatesRestorePointAndFlagsIrreversible()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: Array.Empty<Tweak>(),
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: new[] { MakeTweak("debloat", risk: 0, canRevert: false) },
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: true,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        Assert.True(plan.WillCreateRestorePoint);
        Assert.True(plan.HasIrreversibleChanges);
        Assert.True(plan.StepHasSelection(0));
        Assert.True(plan.StepHasSelection(1));
        Assert.Equal(2, plan.StageCount); // restore point + look/debloat
    }

    [Fact]
    public void Build_DriversWithRestorePointRequested_CreatesRestorePoint()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: Array.Empty<Tweak>(),
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: true,
            installDrivers: true,
            muteGpuSound: false,
            installWindowsUpdates: false);

        Assert.True(plan.WillCreateRestorePoint);
        Assert.True(plan.NeedsReboot);
        Assert.True(plan.StepHasSelection(0));
        Assert.True(plan.StepHasSelection(3));
        Assert.Equal(2, plan.StageCount); // restore point + drivers
    }

    [Fact]
    public void Build_RestorePointAloneWithNothingSelected_ProducesEmptyPlan()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: Array.Empty<Tweak>(),
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: true,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        Assert.False(plan.WillCreateRestorePoint);
        Assert.Equal(0, plan.StageCount);
        Assert.False(plan.StepHasSelection(0));
        Assert.False(plan.StepHasSelection(1));
        Assert.False(plan.StepHasSelection(2));
        Assert.False(plan.StepHasSelection(3));
        Assert.False(plan.NeedsReboot);
        Assert.False(plan.HasIrreversibleChanges);
    }

    [Fact]
    public void Build_Step0SkippedWithDriversAndRestorePoint_DoesNotCreateRestorePoint()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: new[] { MakeTweak("risky_mode", risk: 1, canRevert: true) },
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: true,
            installDrivers: true,
            muteGpuSound: false,
            installWindowsUpdates: false,
            skippedSteps: new HashSet<int> { 0 });

        Assert.Empty(plan.ModeTweaks);
        Assert.False(plan.WillCreateRestorePoint);
        Assert.False(plan.StepHasSelection(0));
        Assert.True(plan.StepHasSelection(3));
        Assert.Equal(1, plan.StageCount); // drivers only
    }

    [Fact]
    public void Build_AllStagesEnabled_CountsExactEightStagesAndDedupsTweaks()
    {
        var dup = MakeTweak("shared_id", risk: 1, canRevert: true);
        var plan = FirstRunPlan.Build(
            modeTweaks: new[] { dup },
            lookTweaks: new[] { MakeTweak("shared_id", risk: 0, canRevert: true) },
            debloatTweaks: new[] { MakeTweak("debloat", risk: 0, canRevert: false) },
            runtimes: new[] { MakeApp("VC++") },
            apps: new[] { MakeApp("7-Zip") },
            restorePointRequested: true,
            installDrivers: true,
            muteGpuSound: true,
            installWindowsUpdates: true);

        Assert.True(plan.WillCreateRestorePoint);
        Assert.Equal(8, plan.StageCount);
        Assert.Equal(2, plan.AllTweaks.Count); // shared_id deduped + debloat
        Assert.True(plan.NeedsReboot);
        Assert.True(plan.HasIrreversibleChanges);
        Assert.True(plan.StepHasSelection(0));
        Assert.True(plan.StepHasSelection(1));
        Assert.True(plan.StepHasSelection(2));
        Assert.True(plan.StepHasSelection(3));
    }
}
