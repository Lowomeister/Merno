// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Microsoft.Win32;
using Merno.Core;

namespace Merno.Tests;

public class TweakDriftDetailsTests
{
    [Fact]
    public void BuildSnapshot_FormatsBuildAndUbr()
    {
        Assert.Equal("", TweakDrift.BuildSnapshot(null));
        Assert.Equal("", TweakDrift.BuildSnapshot(new SysInfo { Build = 0, Ubr = 100 }));
        Assert.Equal("22631", TweakDrift.BuildSnapshot(new SysInfo { Build = 22631, Ubr = 0 }));
        Assert.Equal("26100.3915", TweakDrift.BuildSnapshot(new SysInfo { Build = 26100, Ubr = 3915 }));
    }

    [Fact]
    public void HasOsBuildChanged_HandlesNullEmptyAndDifferences()
    {
        Assert.False(TweakDrift.HasOsBuildChanged(null, "26100.1"));
        Assert.False(TweakDrift.HasOsBuildChanged("", "26100.1"));
        Assert.False(TweakDrift.HasOsBuildChanged("26100.1", ""));
        Assert.False(TweakDrift.HasOsBuildChanged("26100.3915", " 26100.3915 "));
        Assert.True(TweakDrift.HasOsBuildChanged("22631.4317", "26100.3915"));
    }

    [Fact]
    public void ShouldCheckDrift_TriggersOnBuildChangeOrManualCheckOnlyWhenTracked()
    {
        Assert.False(TweakDrift.ShouldCheckDrift(Array.Empty<string>(), "22631.1", "26100.1", manualCheck: true));
        Assert.False(TweakDrift.ShouldCheckDrift(new[] { "gamemode" }, "22631.1", "22631.1", manualCheck: false));
        Assert.True(TweakDrift.ShouldCheckDrift(new[] { "gamemode" }, "22631.1", "26100.1", manualCheck: false));
        Assert.True(TweakDrift.ShouldCheckDrift(new[] { "gamemode" }, "22631.1", "22631.1", manualCheck: true));
        Assert.True(TweakDrift.ShouldCheckDrift(new[] { "gamemode" }, null, "22631.1", manualCheck: true));
        Assert.False(TweakDrift.ShouldCheckDrift(new[] { "gamemode" }, null, "22631.1", manualCheck: false));
    }

    [Fact]
    public void DetectDrift_FindsOnlyRevertedApplicableTrackedTweaks()
    {
        var catalog = new[]
        {
            new Tweak { Id = "drifted_one", Name = "Drifted" },
            new Tweak { Id = "still_applied", Name = "Still Applied" },
            new Tweak { Id = "not_applicable", Name = "Not Applicable" },
            new Tweak { Id = "untracked", Name = "Untracked" }
        };

        var appliedIds = new[] { "DRIFTED_ONE", "still_applied", "not_applicable" };
        var drifted = TweakDrift.DetectDrift(
            catalog,
            appliedIds,
            isApplicable: t => t.Id != "not_applicable",
            isApplied: t => t.Id == "still_applied");

        Assert.Single(drifted);
        Assert.Equal("drifted_one", drifted[0].Id);
    }

    [Fact]
    public void DetectDrift_ReturnsEmptyWhenAllTrackedTweaksRemainApplied()
    {
        var catalog = new[]
        {
            new Tweak { Id = "a", Name = "A" },
            new Tweak { Id = "b", Name = "B" }
        };

        var drifted = TweakDrift.DetectDrift(
            catalog,
            new[] { "a", "b" },
            isApplicable: _ => true,
            isApplied: _ => true);

        Assert.Empty(drifted);
    }

    [Fact]
    public void Check_UsesBuildChangeTriggerAndReportsMetadata()
    {
        var catalog = new[]
        {
            new Tweak { Id = "t1", Name = "Tweak 1" },
            new Tweak { Id = "t2", Name = "Tweak 2" }
        };
        var settings = new AppSettings
        {
            AppliedTweakIds = new List<string> { "t1", "t2" },
            LastOsBuild = "22631.4000"
        };
        var ctx = new Ctx { S = new SysInfo { Build = 26100, Ubr = 3915 } };

        var res = TweakDrift.Check(catalog, settings, ctx, manualCheck: false, isAppliedOverride: t => t.Id == "t2");

        Assert.True(res.Checked);
        Assert.True(res.BuildChanged);
        Assert.Equal("22631.4000", res.PreviousBuild);
        Assert.Equal("26100.3915", res.CurrentBuild);
        Assert.Single(res.Drifted);
        Assert.Equal("t1", res.Drifted[0].Id);
    }

    [Fact]
    public void Check_DoesNotScanWhenSameBuildAndAutomatic()
    {
        var catalog = new[] { new Tweak { Id = "t1", Name = "Tweak 1" } };
        var settings = new AppSettings
        {
            AppliedTweakIds = new List<string> { "t1" },
            LastOsBuild = "26100.3915"
        };
        var ctx = new Ctx { S = new SysInfo { Build = 26100, Ubr = 3915 } };
        bool called = false;

        var res = TweakDrift.Check(catalog, settings, ctx, manualCheck: false, isAppliedOverride: _ =>
        {
            called = true;
            return false;
        });

        Assert.False(res.Checked);
        Assert.False(res.BuildChanged);
        Assert.False(called);
        Assert.Empty(res.Drifted);
    }

    [Fact]
    public void RecordTweakChanges_UpdatesAppliedListAndBuildSnapshot()
    {
        var settings = new AppSettings
        {
            AppliedTweakIds = new List<string> { "keep", "remove_me" },
            LastOsBuild = "22631.1"
        };

        TweakDrift.RecordTweakChanges(
            settings,
            appliedIds: new[] { "new_one", "keep" },
            revertedIds: new[] { "REMOVE_ME" },
            currentBuild: "26100.3915");

        Assert.Equal(new[] { "keep", "new_one" }, settings.AppliedTweakIds);
        Assert.Equal("26100.3915", settings.LastOsBuild);
    }

    [Fact]
    public void IsModified_MatchesAppliedPendingOrTracked()
    {
        var tracked = new[] { "tracked_only" };
        Assert.True(TweakDrift.IsModified("x", isCurrentlyApplied: true, hasPendingChange: false, tracked));
        Assert.True(TweakDrift.IsModified("x", isCurrentlyApplied: false, hasPendingChange: true, tracked));
        Assert.True(TweakDrift.IsModified("TRACKED_ONLY", isCurrentlyApplied: false, hasPendingChange: false, tracked));
        Assert.False(TweakDrift.IsModified("other", isCurrentlyApplied: false, hasPendingChange: false, tracked));
    }

    [Fact]
    public void TechnicalDetails_FormatsRegistryServiceAndTaskEntries()
    {
        var tweak = new Tweak
        {
            Id = "combo",
            Name = "Combo tweak",
            Reg =
            {
                new RegOp("HKCU", @"Software\Test", "Enabled", 0, RegistryValueKind.DWord),
                new RegOp("HKLM", @"Software\Skip", "Ignored", 1, RegistryValueKind.DWord) { Cond = _ => false },
                new RegOp("HKCU", @"Control Panel\Accessibility\StickyKeys", "Flags", "506", RegistryValueKind.String) { ClearBits = 4 }
            },
            Svc = { ("DiagTrack", 4) },
            Tasks = { @"\Microsoft\Windows\CEIP\Consolidator" }
        };

        var details = TweakTechnicalDetails.Build(
            tweak,
            new SysInfo { Build = 26100 },
            readReg: (_, path, name) =>
                path == @"Software\Test" && name == "Enabled" ? 1
                : path.EndsWith("StickyKeys", StringComparison.Ordinal) ? "510"
                : null,
            readSvcStart: svc => svc == "DiagTrack" ? 2 : null,
            readTaskEnabled: _ => true);

        Assert.Equal(4, details.Count);

        Assert.Equal("Реестр", details[0].Kind);
        Assert.Equal(@"HKCU\Software\Test\Enabled", details[0].Target);
        Assert.Equal("1 -> 0 (REG_DWORD)", details[0].Change);

        Assert.Equal("Реестр", details[1].Kind);
        Assert.Equal(@"HKCU\Control Panel\Accessibility\StickyKeys\Flags", details[1].Target);
        Assert.Contains("510 -> 506", details[1].Change);
        Assert.Contains("0x4", details[1].Change);

        Assert.Equal("Служба", details[2].Kind);
        Assert.Equal("DiagTrack", details[2].Target);
        Assert.Equal("Автоматически (2) -> Отключена (4)", details[2].Change);

        Assert.Equal("Задача", details[3].Kind);
        Assert.Equal(@"\Microsoft\Windows\CEIP\Consolidator", details[3].Target);
        Assert.Equal("включена -> отключена", details[3].Change);
    }

    [Fact]
    public void TechnicalDetails_HandlesMissingValuesAndDoOnlyTweaks()
    {
        var regTweak = new Tweak
        {
            Id = "reg_missing",
            Reg = { new RegOp("HKCU", @"Software\Test", "Missing", 1, RegistryValueKind.DWord) }
        };
        var regDetails = TweakTechnicalDetails.Build(regTweak, new SysInfo(), readReg: (_, _, _) => null);
        Assert.Single(regDetails);
        Assert.Equal("не задано -> 1 (REG_DWORD)", regDetails[0].Change);

        var doTweak = new Tweak
        {
            Id = "custom_do",
            Do = _ => { }
        };
        var doDetails = TweakTechnicalDetails.Build(doTweak, new SysInfo());
        Assert.Single(doDetails);
        Assert.Equal("Действие", doDetails[0].Kind);
        Assert.Equal("custom_do", doDetails[0].Target);
    }

    [Fact]
    public void AppSettings_UserUiSettingsRoundTripsAppliedTweaksAndBuild()
    {
        var source = new AppSettings
        {
            AppliedTweakIds = new List<string> { "gamemode", "telemetry" },
            LastOsBuild = "26100.3915"
        };
        var ui = AppSettings.UserUiSettings.From(source);
        var target = new AppSettings();
        ui.ApplyTo(target, includeCustomPaths: true);

        Assert.Equal(new[] { "gamemode", "telemetry" }, target.AppliedTweakIds);
        Assert.Equal("26100.3915", target.LastOsBuild);
    }
}
