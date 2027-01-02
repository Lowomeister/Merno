// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using System.Text.Json;
using Merno.Core;

namespace Merno.Tests;

public class TransferProfileTests
{
    private static FirstRunPlan Resolve(FirstRunPreset preset, bool oneDrivePresent = true)
    {
        var removal = new Tweak { Id = "onedrive", Name = "Удалить OneDrive", CanRevert = false };
        return preset.Resolve(
            [new Tweak { Id = "safe", Name = "Безопасная настройка" }, new Tweak { Id = "risk", Risk = 2 }],
            [new Tweak { Id = "file_ext" }], [removal],
            [new AppItem { name = "Runtime" }],
            [new AppItem { name = "Installed" }, new AppItem { name = "New" }],
            oneDrivePresent ? new HashSet<string>() : new HashSet<string> { "onedrive" },
            new HashSet<string> { "Installed" }, hasGpuSound: false);
    }

    [Fact]
    public void Export_ExcludesDetectedRemovalsAndCatalogUninstallSelections()
    {
        var preset = FirstRunPreset.ForExport(
            [new Tweak { Id = "onedrive", CanRevert = false }, new Tweak { Id = "safe" }],
            ["safe", "onedrive"], [], ["Runtime"], ["runtime"], ["Installed", "New"], ["installed"], null);
        Assert.Equal("safe", Assert.Single(preset.SelectedTweaks));
        Assert.Empty(preset.SelectedDebloat);
        Assert.Empty(preset.SelectedRuntimes);
        Assert.False(preset.InstallRuntimes);
        Assert.Equal("New", Assert.Single(preset.SelectedApps));
        Assert.Empty(Resolve(FirstRunPreset.Parse(JsonSerializer.Serialize(preset))).DebloatTweaks);
    }

    [Theory]
    [InlineData("""{"SelectedTweaks":["onedrive"]}""")]
    [InlineData("""{"SelectedModeTweaks":["onedrive"],"SelectedDebloat":null}""")]
    [InlineData("""{"SelectedLook":["onedrive"],"SelectedDebloat":[]}""")]
    [InlineData("""{"app":"Merno","version":"2.4.0","tweaks":["onedrive"]}""")]
    [InlineData("""{"Version":1,"SelectedApps":["OneDrive","Installed"]}""")]
    public void AppliedOrMissingOnSource_DoesNotRequestRemovalOnTarget(string json)
    {
        var preset = FirstRunPreset.Parse(json);
        Assert.Empty(Resolve(preset, oneDrivePresent: true).AllTweaks);
        Assert.Empty(Resolve(preset, oneDrivePresent: false).AllTweaks);
    }

    [Fact]
    public void ExplicitRemoval_RoundTripsAndOnlyTargetsInstalledOneDrive()
    {
        var preset = new FirstRunPreset { SelectedDebloat = ["onedrive", "onedrive", "unknown"] };
        var restored = FirstRunPreset.Parse(JsonSerializer.Serialize(preset));
        var plan = Resolve(restored);
        Assert.Equal("onedrive", Assert.Single(plan.DebloatTweaks).Id);
        Assert.Equal("Удалить OneDrive", Assert.Single(plan.BuildOverview().SelectMany(s => s.Groups)
            .Where(g => g.Kind == FirstRunActionKind.Remove).SelectMany(g => g.Items)));
        Assert.Empty(Resolve(restored, oneDrivePresent: false).DebloatTweaks);
    }

    [Fact]
    public void LegacyTweakFile_PreservesCompatibleSelections()
    {
        string json = UI.TweaksPlanner.SerializePreset(["safe", "file_ext", "risk", "onedrive"], "2.5.2");
        var plan = Resolve(FirstRunPreset.Parse(json));
        Assert.Equal(new[] { "safe", "file_ext" }, plan.AllTweaks.Select(t => t.Id));
    }

    [Fact]
    public void SparseProfile_OnlySelectsMissingKnownAppsAndValidSettings()
    {
        var preset = FirstRunPreset.Parse("""
            {"SelectedTweaks":null, "SelectedLook":[null," ", "unknown"],
             "SelectedApps":["Installed","New","new","Unknown"], "SelectedRuntimes":["Runtime"],
             "MuteGpuSound":true, "AppSettings":{"UiScale":500,"CloseAction":-1,"Advanced":false}}
            """);
        var plan = Resolve(preset);
        Assert.Equal("New", Assert.Single(plan.Apps).name);
        Assert.Empty(plan.AllTweaks);
        Assert.Empty(plan.Runtimes);
        Assert.False(plan.MuteGpuSound);
        Assert.Null(preset.AppSettings.UiScale);
        Assert.Null(preset.AppSettings.CloseAction);
        Assert.Null(preset.AppSettings.AutoUpdateCheck);
        Assert.Equal("Выключить расширенный режим", Assert.Single(
            preset.AppSettings.Changes(new AppSettings { Advanced = true, UiScale = 125, CloseAction = 2 })));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"Version":4}""")]
    [InlineData("""{"version":42,"tweaks":["safe"]}""")]
    [InlineData("""{"app":"Other"}""")]
    [InlineData("""{"SelectedDebloat":[],"selectedDebloat":["onedrive"]}""")]
    public void RejectsUnknownOrAmbiguousProfiles(string json) =>
        Assert.Throws<InvalidDataException>(() => FirstRunPreset.Parse(json));

    [Fact]
    public void MalformedParameterCannotPartiallyApply() =>
        Assert.Throws<JsonException>(() => FirstRunPreset.Parse("""{"InstallDrivers":true,"SelectedApps":"App"}"""));

    [Fact]
    public void TransferHandlesMissingAndNullCollectionsWithoutQueryingMachine()
    {
        var data = Transfer.Parse("""{"app":"Merno","appliedTweaks":null,"hiddenContextMenu":[null,""]}""");
        var plan = Transfer.Plan(data, new Ctx(), [], [], _ => throw new InvalidOperationException(),
            () => throw new InvalidOperationException());
        Assert.Empty(plan.Actions);
        Assert.Throws<InvalidDataException>(() => Transfer.Parse("""{"version":2}"""));
        Assert.Throws<InvalidDataException>(() => Transfer.Parse("""{"app":"Other"}"""));
    }

    [Fact]
    public void TransferPreview_ContainsOnlyActionsToPerformOnTarget()
    {
        var data = Transfer.Parse("""
            {"appliedTweaks":["a","b","c","d","e","f"], "installedCatalogApps":["Old","New","Unknown"],
             "hiddenContextMenu":["Item|Files","Hidden|Folder"]}
            """);
        var plan = Transfer.Plan(data, new Ctx(),
            [new Tweak { Id = "a", Name = "A" }, new Tweak { Id = "b", CanRevert = false },
             new Tweak { Id = "c", Risk = 2 }, new Tweak { Id = "d", Test = _ => true },
             new Tweak { Id = "e", Cond = _ => false }, new Tweak { Id = "f", Confirm = "Second confirmation" }],
            [new AppItem { name = "Old", winget = "Test.Old" }, new AppItem { name = "New", winget = "Test.New" }],
            _ => new HashSet<string> { "Old" },
            () => [new MenuItemInfo { Name = "Item", Where = "Files" },
                   new MenuItemInfo { Name = "Hidden", Where = "Folder", Hidden = true }]);
        Assert.Equal(new[] { "Применить — A", "Установить — New", "Скрыть — Item (Files)" }, plan.Actions);
    }

    [Fact]
    public void ExportUsesRemovalSelectionFromItsOwnPageOnly()
    {
        var removal = new Tweak { Id = "onedrive", CanRevert = false };
        var emptyWizard = FirstRunPlan.Build([], [], [], [], [], false, false, false, false);
        var wizard = FirstRunPreset.ForExport([removal], [], ["onedrive"], [], [], [], [], emptyWizard);
        var settings = FirstRunPreset.ForExport([removal], [], ["onedrive"], [], [], [], [], null);
        Assert.Empty(wizard.SelectedDebloat);
        Assert.Equal("onedrive", Assert.Single(settings.SelectedDebloat));
    }

    [Fact]
    public void StandardModeCardUsesFreshDefaultsWithoutRemovals()
    {
        var plan = FirstRunPlan.StandardDefaults([new Tweak { Id = "gamemode" }],
            [new Tweak { Id = "file_ext" }, new Tweak { Id = "this_pc" }, new Tweak { Id = "conv_other" }],
            [new AppItem { name = "Installed" }, new AppItem { name = "New" }], [],
            new HashSet<string> { "this_pc" }, new HashSet<string> { "Installed" });
        Assert.Equal("file_ext", Assert.Single(plan.LookTweaks).Id);
        Assert.Equal("New", Assert.Single(plan.Runtimes).name);
        Assert.Empty(plan.DebloatTweaks);
        Assert.False(plan.InstallDrivers);
        Assert.False(plan.InstallWindowsUpdates);
        Assert.False(plan.MuteGpuSound);
        Assert.Equal(plan.TotalActionCount, FirstRunRunner.BuildQueueLayout(plan).Items.Count);
    }

    [Fact]
    public void DecliningRemovalRetainsSafeChoicesAndReportsOnlyOmittedActions()
    {
        var safe = new Tweak { Id = "safe" };
        var removal = new Tweak { Id = "onedrive", Name = "OneDrive", Cat = "Приложения", CanRevert = false };
        var preset = new FirstRunPreset { SelectedTweaks = ["safe"], SelectedDebloat = ["onedrive"] };
        var applied = new HashSet<string>();
        FirstRunPlan MakePlan(bool allow) => preset.Resolve([safe], [], [removal], [], [], applied,
            new HashSet<string>(), false, includeRemovals: allow);

        var declined = MakePlan(false);
        Assert.Equal(safe, Assert.Single(declined.AllTweaks));
        var result = FirstRunPreset.ResolveImport(preset, [safe, removal], null, applied, declined);
        Assert.Equal("OneDrive", Assert.Single(result.SkippedIrreversibleNames));
        Assert.DoesNotContain("onedrive", result.PendingTweakIds);
        Assert.Empty(FirstRunPreset.ResolveImport(preset, [safe, removal], null, applied, MakePlan(true)).SkippedIrreversibleNames);
    }

    [Fact]
    public void LegacyPresetResolveExcludesDebloatMatchingResolveImport()
    {
        var removal = new Tweak { Id = "remove_onedrive", Name = "OneDrive", Cat = "Приложения", CanRevert = false };
        var legacy = new FirstRunPreset { Version = 2, SelectedDebloat = ["remove_onedrive"] };
        var v3 = new FirstRunPreset { Version = FirstRunPreset.CurrentVersion, SelectedDebloat = ["remove_onedrive"] };

        var legacyPlan = legacy.Resolve([], [], [removal], [], [], new HashSet<string>(), new HashSet<string>(), false);
        var legacyResolved = FirstRunPreset.ResolveImport(legacy, [removal], null, new HashSet<string>());
        Assert.Empty(legacyPlan.DebloatTweaks);
        Assert.Empty(legacyResolved.DebloatTweakIds);
        Assert.Single(legacyResolved.SkippedIrreversibleIds);

        var v3Plan = v3.Resolve([], [], [removal], [], [], new HashSet<string>(), new HashSet<string>(), false);
        var v3Resolved = FirstRunPreset.ResolveImport(v3, [removal], null, new HashSet<string>());
        Assert.Single(v3Plan.DebloatTweaks);
        Assert.Single(v3Resolved.DebloatTweakIds);
    }
}
