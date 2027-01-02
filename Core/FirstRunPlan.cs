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
    private readonly bool _step0Skipped;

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
        bool hasIrreversibleChanges,
        bool step0Skipped)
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
        _step0Skipped = step0Skipped;
    }

    // Карточка стандартного режима и переход из пустого набора используют одни значения.
    internal static FirstRunPlan StandardDefaults(IEnumerable<Tweak> mode, IEnumerable<Tweak> look,
        IEnumerable<AppItem> runtimes, IEnumerable<AppItem> apps,
        IReadOnlySet<string> applied, IReadOnlySet<string> installed) =>
        Build(mode,
            look.Where(t => !applied.Contains(t.Id) && t.Id is "file_ext" or "this_pc" or "classic_menu"),
            [], runtimes.Where(r => !installed.Contains(r.name)), apps,
            restorePointRequested: true, installDrivers: false, muteGpuSound: false, installWindowsUpdates: false);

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

        bool willCreateRestorePoint = restorePointRequested
            && (RestorePointPolicy.ShouldCreate(RestorePointOperation.Tweaks, allTweaks)
                || (activeDrivers && RestorePointPolicy.ShouldCreate(RestorePointOperation.DriverUpdate)));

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
            hasIrreversibleChanges,
            skip0);
    }

    public bool StepHasSelection(int step) => step switch
    {
        0 => !_step0Skipped && (ModeTweaks.Count > 0 || WillCreateRestorePoint),
        1 => LookTweaks.Count > 0 || DebloatTweaks.Count > 0,
        2 => Runtimes.Count > 0 || Apps.Count > 0,
        3 => InstallWindowsUpdates || InstallDrivers || MuteGpuSound,
        _ => false
    };

    public int TotalActionCount =>
        ModeTweaks.Count
        + (WillCreateRestorePoint ? 1 : 0)
        + LookTweaks.Count
        + DebloatTweaks.Count
        + Runtimes.Count
        + Apps.Count
        + (InstallWindowsUpdates ? 1 : 0)
        + (InstallDrivers ? 1 : 0)
        + (MuteGpuSound ? 1 : 0);

    public IReadOnlyList<FirstRunStageOverview> BuildOverview(IReadOnlySet<int>? skippedSteps = null)
    {
        bool skip0 = skippedSteps != null && skippedSteps.Contains(0);
        bool skip1 = skippedSteps != null && skippedSteps.Contains(1);
        bool skip2 = skippedSteps != null && skippedSteps.Contains(2);
        bool skip3 = skippedSteps != null && skippedSteps.Contains(3);

        var stage0Groups = new List<FirstRunActionGroup>();
        if (!skip0)
        {
            if (ModeTweaks.Count > 0)
                stage0Groups.Add(new FirstRunActionGroup(FirstRunActionKind.Optimize, "Оптимизация", ModeTweaks.Select(t => t.Name).ToList()));
            if (WillCreateRestorePoint)
                stage0Groups.Add(new FirstRunActionGroup(FirstRunActionKind.Safety, "Защита", new[] { "Точка восстановления системы" }));
        }

        var stage1Groups = new List<FirstRunActionGroup>();
        if (!skip1)
        {
            if (LookTweaks.Count > 0)
                stage1Groups.Add(new FirstRunActionGroup(FirstRunActionKind.Optimize, "Оптимизация", LookTweaks.Select(t => t.Name).ToList()));
            if (DebloatTweaks.Count > 0)
                stage1Groups.Add(new FirstRunActionGroup(FirstRunActionKind.Remove, "Удаление", DebloatTweaks.Select(t => t.Name).ToList()));
        }

        var stage2Groups = new List<FirstRunActionGroup>();
        if (!skip2)
        {
            if (Runtimes.Count > 0)
                stage2Groups.Add(new FirstRunActionGroup(FirstRunActionKind.Install, "Установка · компоненты", Runtimes.Select(r => r.name).ToList()));
            if (Apps.Count > 0)
                stage2Groups.Add(new FirstRunActionGroup(FirstRunActionKind.Install, "Установка · программы", Apps.Select(a => a.name).ToList()));
        }

        var stage3Groups = new List<FirstRunActionGroup>();
        if (!skip3)
        {
            var updates = new List<string>();
            if (InstallWindowsUpdates) updates.Add("Обновления Windows");
            if (InstallDrivers) updates.Add("Драйверы устройств через Windows Update");
            if (updates.Count > 0)
                stage3Groups.Add(new FirstRunActionGroup(FirstRunActionKind.Update, "Обновление", updates));

            if (MuteGpuSound)
                stage3Groups.Add(new FirstRunActionGroup(FirstRunActionKind.Optimize, "Оптимизация", new[] { "Отключить звук через монитор/ТВ (HDMI/DisplayPort)" }));
        }

        return new[]
        {
            new FirstRunStageOverview(0, "1. Оптимизация", skip0, stage0Groups),
            new FirstRunStageOverview(1, "2. Внешний вид и встроенные приложения", skip1, stage1Groups),
            new FirstRunStageOverview(2, "3. Компоненты и программы", skip2, stage2Groups),
            new FirstRunStageOverview(3, "4. Драйверы и обновления", skip3, stage3Groups)
        };
    }
}

public enum FirstRunActionKind
{
    Optimize,
    Remove,
    Install,
    Update,
    Safety
}

public sealed record FirstRunActionGroup(
    FirstRunActionKind Kind,
    string Label,
    IReadOnlyList<string> Items);

public sealed record FirstRunStageOverview(
    int StepIndex,
    string Title,
    bool IsSkipped,
    IReadOnlyList<FirstRunActionGroup> Groups)
{
    public int ItemCount => Groups.Sum(g => g.Items.Count);
}
