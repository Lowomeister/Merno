// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class AuditPresetImportTests
{
    private static SysInfo Win11Pro() => new()
    {
        Build = 22631,
        Edition = "Professional",
        RamGB = 16,
        SysDisk = "SSD",
        Laptop = false
    };

    [Fact]
    public void ExportFromPcWithoutOneDrive_JsonRoundTrip_ImportOnPcWithOneDrive_DoesNotEnterWizardOrPending()
    {
        var catalog = Catalog.All();
        var sys = Win11Pro();

        // Source PC: OneDrive is absent (applied == true), so its UI checkbox in «Настройки Windows» is checked & disabled.
        // Reversible tweaks "telemetry" and "file_ext" are applied and checked.
        // Wizard has NO debloat selected.
        var sourceStates = new Dictionary<string, (bool Applicable, bool Applied)>(StringComparer.Ordinal)
        {
            ["onedrive"] = (true, true),
            ["telemetry"] = (true, true),
            ["file_ext"] = (true, true)
        };
        var sourceUiChecks = new Dictionary<string, (bool IsChecked, bool IsEnabled)>(StringComparer.Ordinal)
        {
            ["onedrive"] = (IsChecked: true, IsEnabled: false),
            ["telemetry"] = (IsChecked: true, IsEnabled: true),
            ["file_ext"] = (IsChecked: true, IsEnabled: true)
        };

        var sourceWizardPlan = FirstRunPlan.Build(
            modeTweaks: catalog.Where(t => t.Id == "telemetry"),
            lookTweaks: catalog.Where(t => t.Id == "file_ext"),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        var exported = FirstRunPreset.ForExport(
            catalog,
            sourceUiChecks.Where(kv => kv.Value.IsChecked).Select(kv => kv.Key),
            explicitRemovals: Array.Empty<string>(),
            selectedRuntimes: Array.Empty<string>(),
            installedRuntimes: Array.Empty<string>(),
            selectedApps: Array.Empty<string>(),
            installedApps: Array.Empty<string>(),
            sourceWizardPlan);
        exported.Mode = "custom";
        exported.SourceAppliedTweaks = sourceStates.Where(kv => kv.Value.Applied).Select(kv => kv.Key)
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        exported.ExplicitIrreversibleTweaks = exported.SelectedDebloat
            .Where(id => catalog.Any(t => t.Id == id && !t.CanRevert))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(FirstRunPreset.CurrentVersion, exported.Version);
        Assert.Contains("onedrive", exported.SourceAppliedTweaks);
        Assert.DoesNotContain("onedrive", exported.SelectedTweaks);
        Assert.DoesNotContain("onedrive", exported.SelectedModeTweaks);
        Assert.DoesNotContain("onedrive", exported.SelectedDebloat);
        Assert.DoesNotContain("onedrive", exported.ExplicitIrreversibleTweaks);
        Assert.Contains("telemetry", exported.SelectedTweaks);
        Assert.Contains("file_ext", exported.SelectedTweaks);

        string tempFile = Path.Combine(Path.GetTempPath(), $"merno-preset-audit-{Guid.NewGuid():N}.json");
        try
        {
            FirstRunPreset.Save(tempFile, exported);
            var loaded = FirstRunPreset.Load(tempFile);
            Assert.NotNull(loaded);
            Assert.Equal(FirstRunPreset.CurrentVersion, loaded.Version);

            // Target PC: OneDrive IS installed (NOT in targetApplied).
            var targetApplied = new HashSet<string>(StringComparer.Ordinal);
            var resolved = FirstRunPreset.ResolveImport(loaded, catalog, sys, targetApplied);

            Assert.False(resolved.IsLegacyProfile);
            Assert.Empty(resolved.DebloatTweakIds);
            Assert.Empty(resolved.SkippedIrreversibleIds);
            Assert.DoesNotContain("onedrive", resolved.PendingTweakIds);
            Assert.Contains("telemetry", resolved.ModeTweakIds);
            Assert.Contains("file_ext", resolved.LookTweakIds);
            Assert.Contains("telemetry", resolved.PendingTweakIds);
            Assert.Contains("file_ext", resolved.PendingTweakIds);

            var plan = FirstRunPreset.BuildPlanFromImport(
                loaded,
                resolved,
                catalog,
                baseRuntimes: Array.Empty<AppItem>(),
                mainApps: Array.Empty<AppItem>(),
                installedApps: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                hasGpuSoundOption: false,
                targetSysInfo: sys);

            Assert.Empty(plan.DebloatTweaks);
            Assert.DoesNotContain(plan.AllTweaks, t => t.Id == "onedrive");
            Assert.False(plan.HasIrreversibleChanges);
            Assert.Contains(plan.ModeTweaks, t => t.Id == "telemetry");
            Assert.Contains(plan.LookTweaks, t => t.Id == "file_ext");

            var pending = FirstRunPreset.ComputePendingTweaks(resolved, catalog, sys, targetApplied);
            Assert.DoesNotContain(pending, t => t.Id == "onedrive");
            Assert.Contains(pending, t => t.Id == "telemetry");
            Assert.Contains(pending, t => t.Id == "file_ext");
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    public void ExportWithLazyUnbuiltTweaksUi_SourceWithoutOneDriveOrEdge_DoesNotLeakIrreversibleIntoPreset()
    {
        var catalog = Catalog.All();
        var sys = Win11Pro();

        // Lazy startup: _tweakChecks is empty and wizard has not been built yet.
        var sourceStates = new Dictionary<string, (bool Applicable, bool Applied)>(StringComparer.Ordinal)
        {
            ["onedrive"] = (true, true),
            ["edge_remove"] = (true, true),
            ["debloat"] = (true, true),
            ["gamemode"] = (true, true),
            ["file_ext"] = (true, true)
        };

        var exported = FirstRunPreset.ForExport(
            catalog,
            checkedIds: sourceStates.Where(kv => kv.Value.Applied).Select(kv => kv.Key),
            explicitRemovals: Array.Empty<string>(),
            selectedRuntimes: Array.Empty<string>(),
            installedRuntimes: Array.Empty<string>(),
            selectedApps: Array.Empty<string>(),
            installedApps: Array.Empty<string>(),
            wizard: null);
        exported.Mode = "custom";
        exported.SourceAppliedTweaks = sourceStates.Where(kv => kv.Value.Applied).Select(kv => kv.Key)
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        exported.ExplicitIrreversibleTweaks = exported.SelectedDebloat
            .Where(id => catalog.Any(t => t.Id == id && !t.CanRevert))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        exported.SelectedLook = exported.SelectedTweaks.Where(FirstRunPreset.IsLookTweakId).ToList();

        Assert.Contains("onedrive", exported.SourceAppliedTweaks);
        Assert.Contains("edge_remove", exported.SourceAppliedTweaks);
        Assert.Contains("debloat", exported.SourceAppliedTweaks);

        Assert.DoesNotContain("onedrive", exported.SelectedTweaks);
        Assert.DoesNotContain("edge_remove", exported.SelectedTweaks);
        Assert.DoesNotContain("debloat", exported.SelectedTweaks);
        Assert.DoesNotContain("onedrive", exported.SelectedModeTweaks);
        Assert.Empty(exported.SelectedDebloat);
        Assert.Empty(exported.ExplicitIrreversibleTweaks);

        Assert.Contains("gamemode", exported.SelectedModeTweaks);
        Assert.Contains("file_ext", exported.SelectedLook);

        var loaded = FirstRunPreset.LoadFromJson(FirstRunPreset.Serialize(exported));
        Assert.NotNull(loaded);

        var targetApplied = new HashSet<string>(StringComparer.Ordinal);
        var resolved = FirstRunPreset.ResolveImport(loaded, catalog, sys, targetApplied);
        var plan = FirstRunPreset.BuildPlanFromImport(
            loaded, resolved, catalog, Array.Empty<AppItem>(), Array.Empty<AppItem>(),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase), hasGpuSoundOption: false, targetSysInfo: sys);
        var pending = FirstRunPreset.ComputePendingTweaks(resolved, catalog, sys, targetApplied);

        Assert.Empty(plan.DebloatTweaks);
        Assert.False(plan.HasIrreversibleChanges);
        Assert.DoesNotContain(pending, t => !t.CanRevert);
        Assert.Contains(pending, t => t.Id == "gamemode");
        Assert.Contains(pending, t => t.Id == "file_ext");
    }

    [Fact]
    public void LegacyV2ProfileWithPollutedSelectedTweaks_ImportOnPcWithOneDrive_SkipsIrreversibleAndSurfacesNotice()
    {
        var catalog = Catalog.All();
        var sys = Win11Pro();

        // Exact shape produced by old v2 Merno on a PC without OneDrive or Edge.
        const string legacyV2Json = """
            {
              "Version": 2,
              "Name": "Свой набор",
              "Mode": "custom",
              "SelectedModeTweaks": ["telemetry"],
              "SelectedTweaks": ["telemetry", "file_ext", "onedrive", "edge_remove"],
              "SelectedLook": ["file_ext"],
              "SelectedDebloat": []
            }
            """;

        var loaded = FirstRunPreset.LoadFromJson(legacyV2Json);
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded.Version);

        var targetApplied = new HashSet<string>(StringComparer.Ordinal);
        var resolved = FirstRunPreset.ResolveImport(loaded, catalog, sys, targetApplied);

        Assert.True(resolved.IsLegacyProfile);
        Assert.Empty(resolved.DebloatTweakIds);
        Assert.DoesNotContain("onedrive", resolved.PendingTweakIds);
        Assert.DoesNotContain("edge_remove", resolved.PendingTweakIds);
        Assert.Contains("onedrive", resolved.SkippedIrreversibleIds);
        Assert.Contains("edge_remove", resolved.SkippedIrreversibleIds);
        Assert.Contains("Удалить OneDrive", resolved.SkippedIrreversibleNames);
        Assert.Contains("Удалить Microsoft Edge", resolved.SkippedIrreversibleNames);

        // Reversible tweaks still import normally.
        Assert.Contains("telemetry", resolved.ModeTweakIds);
        Assert.Contains("file_ext", resolved.LookTweakIds);
        Assert.Contains("telemetry", resolved.PendingTweakIds);
        Assert.Contains("file_ext", resolved.PendingTweakIds);

        var plan = FirstRunPreset.BuildPlanFromImport(
            loaded, resolved, catalog, Array.Empty<AppItem>(), Array.Empty<AppItem>(),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase), hasGpuSoundOption: false, targetSysInfo: sys);
        Assert.Empty(plan.DebloatTweaks);
        Assert.False(plan.HasIrreversibleChanges);
        Assert.DoesNotContain(plan.AllTweaks, t => t.Id is "onedrive" or "edge_remove");
    }

    [Fact]
    public void LegacyV1TweaksOnlyJson_ImportOnPcWithOneDrive_KeepsReversibleAndSkipsIrreversible()
    {
        var catalog = Catalog.All();
        var sys = Win11Pro();

        const string legacyV1Json = """
            {
              "app": "Merno",
              "version": "2.0.0",
              "tweaks": ["gamemode", "file_ext", "onedrive", "debloat"]
            }
            """;

        var loaded = FirstRunPreset.LoadFromJson(legacyV1Json);
        Assert.NotNull(loaded);
        Assert.Equal(1, loaded.Version);

        var targetApplied = new HashSet<string>(StringComparer.Ordinal);
        var resolved = FirstRunPreset.ResolveImport(loaded, catalog, sys, targetApplied);

        Assert.True(resolved.IsLegacyProfile);
        Assert.Contains("gamemode", resolved.ModeTweakIds);
        Assert.Contains("file_ext", resolved.LookTweakIds);
        Assert.Empty(resolved.DebloatTweakIds);
        Assert.DoesNotContain("onedrive", resolved.PendingTweakIds);
        Assert.DoesNotContain("debloat", resolved.PendingTweakIds);
        Assert.Contains("onedrive", resolved.SkippedIrreversibleIds);
        Assert.Contains("debloat", resolved.SkippedIrreversibleIds);
    }

    [Fact]
    public void JsonMissingVersionProperty_DefaultsToLegacyV2_DoesNotAutoArmIrreversible()
    {
        var catalog = Catalog.All();
        var sys = Win11Pro();

        const string versionlessJson = """
            {
              "SelectedTweaks": ["gamemode", "onedrive"],
              "SelectedDebloat": ["onedrive"]
            }
            """;

        var loaded = FirstRunPreset.LoadFromJson(versionlessJson);
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded.Version);

        var resolved = FirstRunPreset.ResolveImport(loaded, catalog, sys, new HashSet<string>(StringComparer.Ordinal));
        Assert.True(resolved.IsLegacyProfile);
        Assert.Empty(resolved.DebloatTweakIds);
        Assert.DoesNotContain("onedrive", resolved.PendingTweakIds);
        Assert.Contains("onedrive", resolved.SkippedIrreversibleIds);
        Assert.Contains("gamemode", resolved.PendingTweakIds);
    }

    [Fact]
    public void V3ProfileWithIrreversibleOnlyInSelectedTweaks_DoesNotAutoArmIrreversible()
    {
        var catalog = Catalog.All();
        var sys = Win11Pro();

        const string ambiguousV3Json = """
            {
              "Version": 3,
              "Mode": "custom",
              "SelectedTweaks": ["telemetry", "onedrive"],
              "SelectedDebloat": [],
              "ExplicitIrreversibleTweaks": []
            }
            """;

        var loaded = FirstRunPreset.LoadFromJson(ambiguousV3Json);
        Assert.NotNull(loaded);
        Assert.Equal(3, loaded.Version);

        var resolved = FirstRunPreset.ResolveImport(loaded, catalog, sys, new HashSet<string>(StringComparer.Ordinal));
        Assert.False(resolved.IsLegacyProfile);
        Assert.Empty(resolved.DebloatTweakIds);
        Assert.DoesNotContain("onedrive", resolved.PendingTweakIds);
        Assert.Contains("onedrive", resolved.SkippedIrreversibleIds);
        Assert.Contains("telemetry", resolved.PendingTweakIds);
    }

    [Fact]
    public void V3ProfileWithExplicitUserSelectedDebloat_RoundTripsOnTargetWithOneDrive_AndSkipsWhenAlreadyAbsent()
    {
        var catalog = Catalog.All();
        var sys = Win11Pro();

        // Source PC HAS OneDrive (Applied == false), and the user explicitly checked OneDrive removal in wizard Step 2.
        var sourceStates = new Dictionary<string, (bool Applicable, bool Applied)>(StringComparer.Ordinal)
        {
            ["onedrive"] = (true, false),
            ["telemetry"] = (true, false)
        };
        var sourcePlan = FirstRunPlan.Build(
            modeTweaks: catalog.Where(t => t.Id == "telemetry"),
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: catalog.Where(t => t.Id == "onedrive"),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        var exported = FirstRunPreset.ForExport(
            catalog,
            checkedIds: Array.Empty<string>(),
            explicitRemovals: Array.Empty<string>(),
            selectedRuntimes: Array.Empty<string>(),
            installedRuntimes: Array.Empty<string>(),
            selectedApps: Array.Empty<string>(),
            installedApps: Array.Empty<string>(),
            sourcePlan);
        exported.Mode = "custom";
        exported.SourceAppliedTweaks = sourceStates.Where(kv => kv.Value.Applied).Select(kv => kv.Key)
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        exported.ExplicitIrreversibleTweaks = exported.SelectedDebloat
            .Where(id => catalog.Any(t => t.Id == id && !t.CanRevert))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        Assert.Contains("onedrive", exported.SelectedDebloat);
        Assert.Contains("onedrive", exported.ExplicitIrreversibleTweaks);
        Assert.DoesNotContain("onedrive", exported.SelectedTweaks);
        Assert.DoesNotContain("onedrive", exported.SourceAppliedTweaks);

        var loaded = FirstRunPreset.LoadFromJson(FirstRunPreset.Serialize(exported));
        Assert.NotNull(loaded);

        // Target PC WITH OneDrive -> explicit v3 debloat selection is respected.
        var withOneDrive = FirstRunPreset.ResolveImport(loaded, catalog, sys, new HashSet<string>(StringComparer.Ordinal));
        Assert.Contains("onedrive", withOneDrive.DebloatTweakIds);
        Assert.Empty(withOneDrive.SkippedIrreversibleIds);

        var planWithOneDrive = FirstRunPreset.BuildPlanFromImport(
            loaded, withOneDrive, catalog, Array.Empty<AppItem>(), Array.Empty<AppItem>(),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase), hasGpuSoundOption: false, targetSysInfo: sys);
        Assert.Contains(planWithOneDrive.DebloatTweaks, t => t.Id == "onedrive");
        Assert.True(planWithOneDrive.HasIrreversibleChanges);

        // Target PC WITHOUT OneDrive -> already absent on target, so not scheduled.
        var withoutOneDrive = FirstRunPreset.ResolveImport(
            loaded, catalog, sys, new HashSet<string>(StringComparer.Ordinal) { "onedrive" });
        Assert.Empty(withoutOneDrive.DebloatTweakIds);
        Assert.DoesNotContain("onedrive", withoutOneDrive.PendingTweakIds);
        Assert.Empty(withoutOneDrive.SkippedIrreversibleIds);
    }
}
