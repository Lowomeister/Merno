// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

/// <summary>
/// Execution plan computed once from the First-Run wizard selections.
/// Single source of truth for step badges, side summary, stage count, and execution.
/// </summary>
public sealed class FirstRunPlan
{
    public IReadOnlyList<Tweak> ModeTweaks { get; }
    public IReadOnlyList<Tweak> LookTweaks { get; }
    public IReadOnlyList<Tweak> DebloatTweaks { get; }
    public IReadOnlyList<Tweak> AllTweaks { get; }
    public IReadOnlyList<AppItem> Runtimes { get; }
    public IReadOnlyList<AppItem> Apps { get; }
    public bool InstallDrivers { get; }
    public bool MuteGpuSound { get; }
    public bool InstallWindowsUpdates { get; }
    public bool WillCreateRestorePoint { get; }
    public int StageCount { get; }
    public bool NeedsReboot { get; }
    public bool HasIrreversibleChanges { get; }

    private FirstRunPlan(
        IReadOnlyList<Tweak> modeTweaks,
        IReadOnlyList<Tweak> lookTweaks,
        IReadOnlyList<Tweak> debloatTweaks,
        IReadOnlyList<Tweak> allTweaks,
        IReadOnlyList<AppItem> runtimes,
        IReadOnlyList<AppItem> apps,
        bool installDrivers,
        bool muteGpuSound,
        bool installWindowsUpdates,
        bool willCreateRestorePoint,
        int stageCount,
        bool needsReboot,
        bool hasIrreversibleChanges)
    {
        ModeTweaks = modeTweaks;
        LookTweaks = lookTweaks;
        DebloatTweaks = debloatTweaks;
        AllTweaks = allTweaks;
        Runtimes = runtimes;
        Apps = apps;
        InstallDrivers = installDrivers;
        MuteGpuSound = muteGpuSound;
        InstallWindowsUpdates = installWindowsUpdates;
        WillCreateRestorePoint = willCreateRestorePoint;
        StageCount = stageCount;
        NeedsReboot = needsReboot;
        HasIrreversibleChanges = hasIrreversibleChanges;
    }

    public static FirstRunPlan Build(
        IEnumerable<Tweak>? modeTweaks,
        IEnumerable<Tweak>? lookTweaks,
        IEnumerable<Tweak>? debloatTweaks,
        IEnumerable<AppItem>? runtimes,
        IEnumerable<AppItem>? apps,
        bool restorePointRequested,
        bool installDrivers,
        bool muteGpuSound,
        bool installWindowsUpdates,
        IReadOnlySet<int>? skippedSteps = null)
    {
        bool skip0 = skippedSteps != null && skippedSteps.Contains(0);
        bool skip1 = skippedSteps != null && skippedSteps.Contains(1);
        bool skip2 = skippedSteps != null && skippedSteps.Contains(2);
        bool skip3 = skippedSteps != null && skippedSteps.Contains(3);

        var activeMode = !skip0 && modeTweaks != null ? modeTweaks.ToList() : new List<Tweak>();
        var activeLook = !skip1 && lookTweaks != null ? lookTweaks.ToList() : new List<Tweak>();
        var activeDebloat = !skip1 && debloatTweaks != null ? debloatTweaks.ToList() : new List<Tweak>();
        var allTweaks = activeMode
            .Concat(activeLook)
            .Concat(activeDebloat)
            .GroupBy(t => t.Id)
            .Select(g => g.First())
            .ToList();

        var activeRuntimes = !skip2 && runtimes != null ? runtimes.ToList() : new List<AppItem>();
        var activeApps = !skip2 && apps != null ? apps.ToList() : new List<AppItem>();
        bool activeDrivers = !skip3 && installDrivers;
        bool activeMuteGpu = !skip3 && muteGpuSound;
        bool activeWinUpdates = !skip3 && installWindowsUpdates;

        bool willCreateRestorePoint = !skip0
            && restorePointRequested
            && (allTweaks.Any(t => t.Risk >= 1 || !t.CanRevert) || activeDrivers);

        int stages = 0;
        if (willCreateRestorePoint) stages++;
        if (activeMode.Count > 0) stages++;
        if (activeLook.Count + activeDebloat.Count > 0) stages++;
        if (activeRuntimes.Count > 0) stages++;
        if (activeApps.Count > 0) stages++;
        if (activeDrivers) stages++;
        if (activeMuteGpu) stages++;
        if (activeWinUpdates) stages++;

        bool needsReboot = activeMode.Count > 0
            || allTweaks.Any(t => t.Reboot)
            || activeWinUpdates
            || activeDrivers;
        bool hasIrreversibleChanges = allTweaks.Any(t => !t.CanRevert);

        return new FirstRunPlan(
            activeMode,
            activeLook,
            activeDebloat,
            allTweaks,
            activeRuntimes,
            activeApps,
            activeDrivers,
            activeMuteGpu,
            activeWinUpdates,
            willCreateRestorePoint,
            stages,
            needsReboot,
            hasIrreversibleChanges);
    }

    public bool StepHasSelection(int step) => step switch
    {
        0 => ModeTweaks.Count > 0 || WillCreateRestorePoint,
        1 => LookTweaks.Count > 0 || DebloatTweaks.Count > 0,
        2 => Runtimes.Count > 0 || Apps.Count > 0,
        3 => InstallWindowsUpdates || InstallDrivers || MuteGpuSound,
        _ => false
    };
}
