// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class AuditFirstRunStopTests
{
    private sealed class TrackedScope : IDisposable
    {
        private readonly Action _onDispose;
        public bool Disposed { get; private set; }
        public TrackedScope(Action onDispose) => _onDispose = onDispose;
        public void Dispose()
        {
            if (Disposed) return;
            Disposed = true;
            _onDispose();
        }
    }

    private static Tweak MakeTweak(string id, string name = null, int risk = 0, bool canRevert = true, bool reboot = false) =>
        new()
        {
            Id = id,
            Name = name ?? id,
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
    public void FirstRunRunner_StopRequestedDuringFirstTweakInBatchOfThree_FinishesA_SkipsBandC_SavesBackup_Reports1Of3()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: new[] { MakeTweak("a", "Твик A"), MakeTweak("b", "Твик B"), MakeTweak("c", "Твик C") },
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        using var cts = new CancellationTokenSource();
        var trace = new List<string>();
        var applied = new List<string>();
        var finalStages = new Dictionary<string, (FirstRunStageState State, string Detail)>();
        var finalQueue = new Dictionary<int, (FirstRunQueueState State, string Note)>();

        var ops = new FirstRunOps
        {
            BeginBackupSession = () =>
            {
                trace.Add("backup:begin");
                return new TrackedScope(() => trace.Add("backup:dispose"));
            },
            IsTweakApplied = _ => false,
            ApplyTweak = t =>
            {
                trace.Add("start:" + t.Id);
                if (t.Id == "a")
                {
                    // Stop requested while A is actively running: A must still finish cleanly.
                    cts.Cancel();
                }
                applied.Add(t.Id);
                trace.Add("finish:" + t.Id);
            },
            SaveBackup = () => trace.Add("backup:save"),
            RefreshAppx = _ => trace.Add("appx:refresh")
        };

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, detail) => finalStages[id] = (state, detail),
            OnQueue = (idx, state, note) => finalQueue[idx] = (state, note)
        };

        var result = FirstRunRunner.Run(plan, ops, callbacks, stop: cts.Token);

        Assert.Equal(new[] { "a" }, applied);
        Assert.Contains("start:a", trace);
        Assert.Contains("finish:a", trace);
        Assert.DoesNotContain("start:b", trace);
        Assert.DoesNotContain("start:c", trace);

        // Rollback backup MUST be saved in finally before disposing the backup session.
        Assert.Contains("backup:save", trace);
        Assert.True(trace.IndexOf("finish:a") < trace.IndexOf("backup:save"));
        Assert.True(trace.IndexOf("backup:save") < trace.IndexOf("backup:dispose"));

        Assert.True(result.Stopped);
        Assert.Equal(1, result.CompletedActions);
        Assert.Equal(3, result.PlannedActions);
        Assert.Equal(1, result.OptOk);
        Assert.True(result.AppliedTweaks);
        Assert.Empty(result.Errors);
        Assert.Equal("Остановлено, выполнено 1 из 3", result.SummaryMessage);

        Assert.Equal(FirstRunStageState.Stopped, finalStages["opt"].State);
        Assert.Contains("Остановлено, выполнено 1 из 3", finalStages["opt"].Detail);
        Assert.Equal(FirstRunQueueState.Done, finalQueue[0].State);
        Assert.Equal(FirstRunQueueState.Cancelled, finalQueue[1].State);
        Assert.Equal(FirstRunQueueState.Cancelled, finalQueue[2].State);
    }

    [Fact]
    public void FirstRunRunner_StopRequestedDuringFirstAppInBatchOfThree_FinishesA_LeavesBandCUnstarted_Reports1Of3()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: Array.Empty<Tweak>(),
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: new[] { MakeApp("AppA"), MakeApp("AppB"), MakeApp("AppC") },
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        using var cts = new CancellationTokenSource();
        var installed = new List<string>();
        var finalStages = new Dictionary<string, (FirstRunStageState State, string Detail)>();
        var finalQueue = new Dictionary<int, (FirstRunQueueState State, string Note)>();

        var ops = new FirstRunOps
        {
            WingetAvailable = () => true,
            InstallApp = a =>
            {
                if (a.name == "AppA")
                    cts.Cancel();
                installed.Add(a.name);
                return (true, null);
            }
        };

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, detail) => finalStages[id] = (state, detail),
            OnQueue = (idx, state, note) => finalQueue[idx] = (state, note)
        };

        var result = FirstRunRunner.Run(plan, ops, callbacks, stop: cts.Token);

        Assert.Equal(new[] { "AppA" }, installed);
        Assert.True(result.Stopped);
        Assert.Equal(1, result.CompletedActions);
        Assert.Equal(3, result.PlannedActions);
        Assert.Equal(1, result.AppsOk);
        Assert.Equal(0, result.AppsFailed);
        Assert.Empty(result.Errors);
        Assert.Equal("Остановлено, выполнено 1 из 3", result.SummaryMessage);

        Assert.Equal(FirstRunStageState.Stopped, finalStages["apps"].State);
        Assert.Equal(FirstRunQueueState.Done, finalQueue[0].State);
        // Unstarted items B and C are marked Cancelled (never Done or Fail).
        Assert.Equal(FirstRunQueueState.Cancelled, finalQueue[1].State);
        Assert.Equal(FirstRunQueueState.Cancelled, finalQueue[2].State);
    }

    [Fact]
    public void FirstRunRunner_StopAcrossStages_FinishesCurrentAction_SkipsLaterStages_SavesBackup()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: new[] { MakeTweak("a", "Твик A") },
            lookTweaks: new[] { MakeTweak("b", "Твик B") },
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: new[] { MakeApp("AppC") },
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        using var cts = new CancellationTokenSource();
        var applied = new List<string>();
        bool backupSaved = false;
        bool wingetChecked = false;
        bool appInstalled = false;
        var stagesSeen = new Dictionary<string, FirstRunStageState>();

        var ops = new FirstRunOps
        {
            IsTweakApplied = _ => false,
            ApplyTweak = t =>
            {
                if (t.Id == "a") cts.Cancel();
                applied.Add(t.Id);
            },
            SaveBackup = () => backupSaved = true,
            WingetAvailable = () => { wingetChecked = true; return true; },
            InstallApp = _ => { appInstalled = true; return (true, null); }
        };

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, _) => stagesSeen[id] = state
        };

        var result = FirstRunRunner.Run(plan, ops, callbacks, stop: cts.Token);

        Assert.Equal(new[] { "a" }, applied);
        Assert.True(backupSaved);
        Assert.False(wingetChecked);
        Assert.False(appInstalled);
        Assert.True(result.Stopped);
        Assert.Equal(1, result.CompletedActions);
        Assert.Equal(3, result.PlannedActions);
        Assert.Equal("Остановлено, выполнено 1 из 3", result.SummaryMessage);

        // Stage "opt" completed its single tweak; stages "look" and "apps" never started.
        Assert.Equal(FirstRunStageState.Done, stagesSeen["opt"]);
        Assert.False(stagesSeen.ContainsKey("look"));
        Assert.False(stagesSeen.ContainsKey("apps"));
    }

    [Fact]
    public void FirstRunRunner_SubsequentRunWithFreshToken_RunsIndependentlyAndCompletesAllThree()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: new[] { MakeTweak("a"), MakeTweak("b"), MakeTweak("c") },
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        // Run 1: stopped during A.
        using var cts1 = new CancellationTokenSource();
        var run1Applied = new List<string>();
        var ops1 = new FirstRunOps
        {
            IsTweakApplied = _ => false,
            ApplyTweak = t =>
            {
                if (t.Id == "a") cts1.Cancel();
                run1Applied.Add(t.Id);
            }
        };
        var res1 = FirstRunRunner.Run(plan, ops1, stop: cts1.Token);

        Assert.True(res1.Stopped);
        Assert.Equal(new[] { "a" }, run1Applied);
        Assert.Equal("Остановлено, выполнено 1 из 3", res1.SummaryMessage);

        // Run 2: completely independent with a fresh token -> finishes all 3.
        using var cts2 = new CancellationTokenSource();
        var run2Applied = new List<string>();
        var ops2 = new FirstRunOps
        {
            IsTweakApplied = _ => false,
            ApplyTweak = t => run2Applied.Add(t.Id)
        };
        var res2 = FirstRunRunner.Run(plan, ops2, stop: cts2.Token);

        Assert.False(res2.Stopped);
        Assert.Equal(new[] { "a", "b", "c" }, run2Applied);
        Assert.Equal(3, res2.CompletedActions);
        Assert.Equal(3, res2.PlannedActions);
        Assert.Equal(3, res2.OptOk);
        Assert.Equal("Настройка завершена", res2.SummaryMessage);
    }

    [Fact]
    public void FirstRunRunner_AlreadyAppliedTweaks_AreSkippedWithoutCountingChangesOrRequiringReboot()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: new[] { MakeTweak("t1", reboot: true), MakeTweak("t2", reboot: true) },
            lookTweaks: new[] { MakeTweak("file_ext") },
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        int applyCalls = 0;
        var finalStages = new Dictionary<string, FirstRunStageState>();

        var ops = new FirstRunOps
        {
            IsTweakApplied = _ => true,
            ApplyTweak = _ => applyCalls++
        };

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, _) => finalStages[id] = state
        };

        var result = FirstRunRunner.Run(plan, ops, callbacks);

        Assert.Equal(0, applyCalls);
        Assert.False(result.Stopped);
        Assert.Empty(result.Errors);
        Assert.Equal(0, result.OptOk);
        Assert.Equal(0, result.LookOk);
        Assert.Equal(2, result.OptSkipped);
        Assert.Equal(1, result.LookSkipped);
        Assert.False(result.AppliedTweaks);
        Assert.False(result.NeedsReboot);
        Assert.Equal(FirstRunStageState.Done, finalStages["opt"]);
        Assert.Equal(FirstRunStageState.Done, finalStages["look"]);
    }

    [Fact]
    public void FirstRunRunner_StopDuringDriverSearch_SkipsDriverInstallAndLaterStages()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: Array.Empty<Tweak>(),
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: false,
            installDrivers: true,
            muteGpuSound: true,
            installWindowsUpdates: true);

        using var cts = new CancellationTokenSource();
        bool driversInstalled = false;
        bool soundChecked = false;
        bool wuInstalled = false;
        var finalStages = new Dictionary<string, FirstRunStageState>();

        var ops = new FirstRunOps
        {
            FindDriverUpdates = () =>
            {
                cts.Cancel();
                return (new List<DriverUpdate> { new() { Id = "d1", Title = "Chipset" } }, null);
            },
            InstallDrivers = _ => { driversInstalled = true; return (1, true, null); },
            ListSoundDevices = () => { soundChecked = true; return Array.Empty<SoundDevice>(); },
            InstallWindowsUpdates = _ => { wuInstalled = true; return (1, true, null); }
        };

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, _) => finalStages[id] = state
        };

        var result = FirstRunRunner.Run(plan, ops, callbacks, stop: cts.Token);

        Assert.False(driversInstalled);
        Assert.False(soundChecked);
        Assert.False(wuInstalled);
        Assert.True(result.Stopped);
        Assert.Equal(0, result.CompletedActions);
        Assert.Equal(3, result.PlannedActions);
        Assert.Equal("Остановлено, выполнено 0 из 3", result.SummaryMessage);
        Assert.Equal(FirstRunStageState.Stopped, finalStages["drv"]);
        Assert.False(finalStages.ContainsKey("snd"));
        Assert.False(finalStages.ContainsKey("wu"));
    }

    [Fact]
    public void FirstRunResult_Legacy15ParameterConstructor_RemainsCompatible()
    {
        var res = new FirstRunResult(
            Array.Empty<string>(),
            Array.Empty<string>(),
            appliedTweaks: false,
            needsReboot: false,
            restorePointCreated: false,
            optOk: 0,
            lookOk: 0,
            runtimesOk: 0,
            runtimesFailed: 0,
            appsOk: 0,
            appsFailed: 0,
            driversInstalled: 0,
            gpuSoundMuted: false,
            windowsUpdatesInstalled: 0,
            noWinget: false);

        Assert.False(res.Stopped);
        Assert.Equal(0, res.CompletedActions);
        Assert.Equal(0, res.PlannedActions);
        Assert.Equal("Настройка завершена", res.SummaryMessage);
    }

    [Fact]
    public void TransferRunImport_StopDuringFirstOfThreeTweaks_FinishesFirst_SavesBackup_Reports1Of3()
    {
        var tweaks = new[] { MakeTweak("a", "A"), MakeTweak("b", "B"), MakeTweak("c", "C") };
        using var cts = new CancellationTokenSource();
        var applied = new List<string>();
        var trace = new List<string>();
        var queueStates = new Dictionary<int, FirstRunQueueState>();

        var ops = new TransferRunOps
        {
            BeginBackupSession = () =>
            {
                trace.Add("backup:begin");
                return new TrackedScope(() => trace.Add("backup:dispose"));
            },
            IsTweakApplied = _ => false,
            ApplyTweak = t =>
            {
                if (t.Id == "a") cts.Cancel();
                applied.Add(t.Id);
                trace.Add("apply:" + t.Id);
            },
            SaveBackup = () => trace.Add("backup:save"),
            RefreshAppx = () => trace.Add("appx:refresh"),
            OnQueue = (idx, st, _) => queueStates[idx] = st
        };

        var res = Transfer.RunImport(tweaks, Array.Empty<AppItem>(), new HashSet<string>(), ops, cts.Token);

        Assert.Equal(new[] { "a" }, applied);
        Assert.True(trace.IndexOf("apply:a") < trace.IndexOf("backup:save"));
        Assert.True(trace.IndexOf("backup:save") < trace.IndexOf("backup:dispose"));
        Assert.True(res.Stopped);
        Assert.Equal(1, res.TweaksApplied);
        Assert.Equal(1, res.CompletedActions);
        Assert.Equal(3, res.PlannedActions);
        Assert.Equal("Остановлено, выполнено 1 из 3", res.SummaryMessage);
        Assert.Equal(FirstRunQueueState.Stopped, queueStates[0]);
    }

    [Fact]
    public void TransferRunImport_AlreadyAppliedTweaks_DoesNotCountAsNewChangesOrRequireReboot()
    {
        var tweaks = new[] { MakeTweak("a", "A"), MakeTweak("b", "B") };
        int applyCalls = 0;

        var ops = new TransferRunOps
        {
            IsTweakApplied = _ => true,
            ApplyTweak = _ => applyCalls++
        };

        var res = Transfer.RunImport(tweaks, Array.Empty<AppItem>(), new HashSet<string>(), ops);

        Assert.Equal(0, applyCalls);
        Assert.False(res.Stopped);
        Assert.Equal(0, res.TweaksApplied);
        Assert.Equal(2, res.TweaksSkipped);
        Assert.Equal(0, res.TweaksFailed);
        Assert.False(res.NeedsReboot);
    }

    [Fact]
    public void TransferRunImport_SubsequentRunWithFreshToken_CompletesAllActions()
    {
        var tweaks = new[] { MakeTweak("a", "A") };
        var apps = new[] { MakeApp("AppB"), MakeApp("AppC") };

        using var cts1 = new CancellationTokenSource();
        var ops1 = new TransferRunOps
        {
            IsTweakApplied = _ => false,
            ApplyTweak = _ => cts1.Cancel(),
            WingetAvailable = () => true,
            InstallApp = _ => (true, null)
        };
        var res1 = Transfer.RunImport(tweaks, apps, new HashSet<string>(), ops1, cts1.Token);

        Assert.True(res1.Stopped);
        Assert.Equal(1, res1.CompletedActions);
        Assert.Equal(3, res1.PlannedActions);
        Assert.Equal("Остановлено, выполнено 1 из 3", res1.SummaryMessage);
        Assert.Empty(res1.AppsInstalled);

        using var cts2 = new CancellationTokenSource();
        var installed2 = new List<string>();
        var ops2 = new TransferRunOps
        {
            IsTweakApplied = _ => false,
            ApplyTweak = _ => { },
            WingetAvailable = () => true,
            InstallApp = a => { installed2.Add(a.name); return (true, null); }
        };
        var res2 = Transfer.RunImport(tweaks, apps, new HashSet<string>(), ops2, cts2.Token);

        Assert.False(res2.Stopped);
        Assert.Equal(1, res2.TweaksApplied);
        Assert.Equal(new[] { "AppB", "AppC" }, installed2);
        Assert.Equal(3, res2.CompletedActions);
        Assert.Equal(3, res2.PlannedActions);
        Assert.True(res2.NeedsReboot);
    }
}
