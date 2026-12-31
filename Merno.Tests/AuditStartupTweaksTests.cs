// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;

namespace Merno.Tests;

public class AuditStartupTweaksTests
{
    // =========================================================================
    // ITEM 8.1: Lazy Banner (BannerLazyController)
    // =========================================================================

    [Fact]
    public void BannerLazyController_WhileHidden_CreatesZeroFramesAndDoesNotStartTimer()
    {
        int sceneCalls = 0;
        int frameCalls = 0;
        int timerStarts = 0;
        int timerStops = 0;

        var ctrl = new BannerLazyController<string, int>(
            frameCount: 16,
            createScene: () => { sceneCalls++; return "scene"; },
            createFrame: idx => { frameCalls++; return idx; },
            applyScene: _ => { },
            applyFrame: _ => { },
            startTimer: () => timerStarts++,
            stopTimer: () => timerStops++,
            allowAnimation: true);

        // Startup: HomeStateCard collapsed and window not yet shown.
        ctrl.Update(bannerVisible: false, windowVisible: false, isMinimized: false, isResizing: false);
        // Window shown, but HomeStateCard remains collapsed.
        ctrl.Update(bannerVisible: false, windowVisible: true, isMinimized: false, isResizing: false);
        // Banner visible flag true, but window minimized.
        ctrl.Update(bannerVisible: true, windowVisible: true, isMinimized: true, isResizing: false);

        Assert.False(ctrl.IsMaterialized);
        Assert.False(ctrl.IsRunning);
        Assert.Equal(0, ctrl.MaterializedFrameCount);
        Assert.Equal(0, sceneCalls);
        Assert.Equal(0, frameCalls);
        Assert.Equal(0, timerStarts);
    }

    [Fact]
    public void BannerLazyController_MaterializesOnceOnFirstVisibility_AndReusesFramesAcrossToggles()
    {
        int sceneCalls = 0;
        int frameCalls = 0;
        int timerStarts = 0;
        int timerStops = 0;
        string? appliedScene = null;
        int? appliedFrame = null;

        var ctrl = new BannerLazyController<string, int>(
            frameCount: 16,
            createScene: () => { sceneCalls++; return "scene-v1"; },
            createFrame: idx => { frameCalls++; return idx; },
            applyScene: s => appliedScene = s,
            applyFrame: f => appliedFrame = f,
            startTimer: () => timerStarts++,
            stopTimer: () => timerStops++,
            allowAnimation: true);

        // First visible state: materializes scene + 16 frames and starts timer.
        ctrl.Update(bannerVisible: true, windowVisible: true, isMinimized: false, isResizing: false);
        Assert.True(ctrl.IsMaterialized);
        Assert.True(ctrl.IsRunning);
        Assert.Equal(16, ctrl.MaterializedFrameCount);
        Assert.Equal(1, sceneCalls);
        Assert.Equal(16, frameCalls);
        Assert.Equal("scene-v1", appliedScene);
        Assert.Equal(0, appliedFrame);
        Assert.Equal(1, timerStarts);

        // Advance one animation tick.
        ctrl.Tick();
        Assert.Equal(1, appliedFrame);

        // Pause during window resize -> timer stops, frames preserved.
        ctrl.Update(bannerVisible: true, windowVisible: true, isMinimized: false, isResizing: true);
        Assert.False(ctrl.IsRunning);
        Assert.Equal(1, timerStops);

        // Hide banner and show it again repeatedly -> never recreates scene or frames.
        ctrl.Update(bannerVisible: false, windowVisible: true, isMinimized: false, isResizing: false);
        ctrl.Update(bannerVisible: true, windowVisible: true, isMinimized: false, isResizing: false);
        ctrl.Update(bannerVisible: false, windowVisible: true, isMinimized: false, isResizing: false);
        ctrl.Update(bannerVisible: true, windowVisible: true, isMinimized: false, isResizing: false);

        Assert.True(ctrl.IsRunning);
        Assert.Equal(1, sceneCalls);
        Assert.Equal(16, frameCalls);
        Assert.Equal(3, timerStarts);
        Assert.Equal(2, timerStops);

        // Closing stops timer and ignores future updates.
        ctrl.Close();
        Assert.False(ctrl.IsRunning);
        ctrl.Update(bannerVisible: true, windowVisible: true, isMinimized: false, isResizing: false);
        Assert.False(ctrl.IsRunning);
    }

    [Fact]
    public void BannerLazyController_ScreenshotMode_RendersStaticWithoutStartingTimer()
    {
        int sceneCalls = 0;
        int frameCalls = 0;
        int timerStarts = 0;
        int? appliedFrame = null;

        var ctrl = new BannerLazyController<string, int>(
            frameCount: 16,
            createScene: () => { sceneCalls++; return "shot-scene"; },
            createFrame: idx => { frameCalls++; return idx; },
            applyScene: _ => { },
            applyFrame: f => appliedFrame = f,
            startTimer: () => timerStarts++,
            stopTimer: () => { },
            allowAnimation: false);

        // Hidden -> 0 frames.
        ctrl.Update(bannerVisible: false, windowVisible: true, isMinimized: false, isResizing: false);
        Assert.Equal(0, sceneCalls);
        Assert.Equal(0, frameCalls);

        // Visible in screenshot mode -> renders scene + frame 0 once, never starts timer.
        ctrl.Update(bannerVisible: true, windowVisible: true, isMinimized: false, isResizing: false);
        Assert.True(ctrl.IsMaterialized);
        Assert.False(ctrl.IsRunning);
        Assert.Equal(1, sceneCalls);
        Assert.Equal(1, frameCalls);
        Assert.Equal(0, appliedFrame);
        Assert.Equal(0, timerStarts);

        // Re-showing does not re-render.
        ctrl.Update(bannerVisible: false, windowVisible: true, isMinimized: false, isResizing: false);
        ctrl.Update(bannerVisible: true, windowVisible: true, isMinimized: false, isResizing: false);
        Assert.Equal(1, sceneCalls);
        Assert.Equal(1, frameCalls);
        Assert.Equal(0, timerStarts);
    }

    // =========================================================================
    // ITEM 8.2: Lazy Tweaks UI + Eager Lightweight State (LazyTweaksCoordinator)
    // =========================================================================

    [Fact]
    public async Task LazyTweaksCoordinator_StartupDefersUiRows_KeepsStateForAdviceAndExport_AndReopensCleanly()
    {
        var coordinator = new LazyTweaksCoordinator<Dictionary<string, (bool ok, bool applied)>>();
        var sys = new SysInfo { Build = 22631 };

        int scanCalls = 0;
        int stateAppliedCalls = 0;
        int uiRenderCalls = 0;
        int invalidateHiddenUiCalls = 0;
        Dictionary<string, (bool ok, bool applied)>? adviceAndExportState = null;
        Dictionary<string, (bool ok, bool applied)>? renderedUiState = null;

        Task<(Dictionary<string, (bool ok, bool applied)>, bool)> ScanAsync()
        {
            scanCalls++;
            var snapshot = new Dictionary<string, (bool ok, bool applied)>
            {
                ["gamemode"] = (true, true),
                ["telemetry"] = (true, false)
            };
            return Task.FromResult((snapshot, false));
        }

        // 1. Startup warms lightweight state while PageTweaks is NOT opened.
        await coordinator.WarmStateAsync(
            scanState: ScanAsync,
            onStateApplied: (st, _) => { stateAppliedCalls++; adviceAndExportState = st; },
            onInvalidateHiddenUi: () => invalidateHiddenUiCalls++,
            stateTag: sys);

        Assert.True(coordinator.HasState);
        Assert.False(coordinator.UiBuilt);
        Assert.Equal(1, scanCalls);
        Assert.Equal(1, stateAppliedCalls);
        Assert.Equal(0, uiRenderCalls); // Zero WPF rows built during startup.
        Assert.NotNull(adviceAndExportState);
        Assert.True(adviceAndExportState!["gamemode"].applied);
        Assert.False(adviceAndExportState["telemetry"].applied);

        // 2. User opens PageTweaks for the first time -> renders from cached state without rescanning.
        await coordinator.EnsureUiBuiltAsync(
            scanState: ScanAsync,
            onStateApplied: (st, _) => { stateAppliedCalls++; adviceAndExportState = st; },
            renderUi: st => { uiRenderCalls++; renderedUiState = st; },
            isStillVisible: () => true,
            currentStateTag: sys);

        Assert.True(coordinator.UiBuilt);
        Assert.False(coordinator.UiDirty);
        Assert.Equal(1, scanCalls);     // Reused warmed snapshot!
        Assert.Equal(1, uiRenderCalls); // Built rows once.
        Assert.Same(adviceAndExportState, renderedUiState);

        // 3. Re-opening PageTweaks later with no changes -> no duplicate build or scan.
        await coordinator.EnsureUiBuiltAsync(
            scanState: ScanAsync,
            onStateApplied: (st, _) => { stateAppliedCalls++; adviceAndExportState = st; },
            renderUi: st => { uiRenderCalls++; renderedUiState = st; },
            isStillVisible: () => true,
            currentStateTag: sys);

        Assert.Equal(1, scanCalls);
        Assert.Equal(1, uiRenderCalls);

        // 4. External update (e.g. CheckAsync or Rollback) while PageTweaks is hidden -> updates state, invalidates stale UI, defers row rebuild.
        var updatedSnapshot = new Dictionary<string, (bool ok, bool applied)>
        {
            ["gamemode"] = (true, true),
            ["telemetry"] = (true, true)
        };
        coordinator.ApplyState(
            updatedSnapshot,
            chosen: true,
            isPageVisible: false,
            onStateApplied: (st, _) => { stateAppliedCalls++; adviceAndExportState = st; },
            renderUi: st => { uiRenderCalls++; renderedUiState = st; },
            onInvalidateHiddenUi: () => invalidateHiddenUiCalls++,
            stateTag: sys);

        Assert.True(coordinator.UiDirty);
        Assert.Equal(1, invalidateHiddenUiCalls);
        Assert.Equal(1, uiRenderCalls); // Still not rebuilt while hidden.
        Assert.True(adviceAndExportState["telemetry"].applied);

        // 5. Re-opening PageTweaks after background change -> rebuilds rows cleanly from fresh snapshot without rescanning.
        await coordinator.EnsureUiBuiltAsync(
            scanState: ScanAsync,
            onStateApplied: (st, _) => { stateAppliedCalls++; adviceAndExportState = st; },
            renderUi: st => { uiRenderCalls++; renderedUiState = st; },
            isStillVisible: () => true,
            currentStateTag: sys);

        Assert.False(coordinator.UiDirty);
        Assert.Equal(1, scanCalls);
        Assert.Equal(2, uiRenderCalls);
        Assert.Same(updatedSnapshot, renderedUiState);
    }

    [Fact]
    public async Task LazyTweaksCoordinator_CoalescesConcurrentWarmAndPageOpenIntoSingleScan()
    {
        var coordinator = new LazyTweaksCoordinator<Dictionary<string, (bool ok, bool applied)>>();
        var scanTcs = new TaskCompletionSource<(Dictionary<string, (bool ok, bool applied)>, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sys = new SysInfo { Build = 26100 };

        int scanCalls = 0;
        int stateAppliedCalls = 0;
        int uiRenderCalls = 0;
        int invalidateCalls = 0;

        Task<(Dictionary<string, (bool ok, bool applied)>, bool)> ScanAsync()
        {
            scanCalls++;
            return scanTcs.Task;
        }

        Task warmTask = coordinator.WarmStateAsync(
            scanState: ScanAsync,
            onStateApplied: (_, _) => stateAppliedCalls++,
            onInvalidateHiddenUi: () => invalidateCalls++,
            stateTag: sys);

        Task openTask = coordinator.EnsureUiBuiltAsync(
            scanState: ScanAsync,
            onStateApplied: (_, _) => stateAppliedCalls++,
            renderUi: _ => uiRenderCalls++,
            isStillVisible: () => true,
            currentStateTag: sys);

        scanTcs.SetResult((new Dictionary<string, (bool ok, bool applied)> { ["a"] = (true, false) }, false));
        await Task.WhenAll(warmTask, openTask);

        Assert.Equal(1, scanCalls);
        Assert.Equal(1, stateAppliedCalls);
        Assert.Equal(1, uiRenderCalls);
        Assert.Equal(0, invalidateCalls);
        Assert.True(coordinator.UiBuilt);
        Assert.False(coordinator.UiDirty);
    }

    // =========================================================================
    // ITEM 8.3: Late SysInfo Response After Timeout (StartupSysInfoCoordinator)
    // =========================================================================

    [Fact]
    public async Task StartupSysInfoCoordinator_LateResponseAfterTimeout_IsSafelyDeliveredOnUiThread()
    {
        var coordinator = new StartupSysInfoCoordinator<SysInfo>();
        var sysTcs = new TaskCompletionSource<SysInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeoutTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        SysInfo? initialReceived = null;
        SysInfo? lateReceived = null;
        int uiPosts = 0;

        // Trigger immediate timeout (simulating the 12-second threshold without sleeping).
        timeoutTcs.SetResult(true);

        var outcome = await coordinator.LoadAsync(
            sysInfoTask: sysTcs.Task,
            delayFactory: _ => timeoutTcs.Task,
            onInitial: s => initialReceived = s,
            postToUi: work => { uiPosts++; work(); },
            onLate: s => lateReceived = s);

        Assert.Equal(StartupSysInfoCoordinator<SysInfo>.InitialOutcome.TimedOut, outcome);
        Assert.Null(initialReceived);
        Assert.Null(lateReceived);

        // Now SysInfo arrives late (e.g. at 13s).
        var lateSys = new SysInfo { Cpu = "Late CPU", Build = 26100 };
        sysTcs.SetResult(lateSys);
        await coordinator.LateObservationTask!;

        Assert.Equal(1, uiPosts);
        Assert.Same(lateSys, lateReceived);
        Assert.Same(lateSys, coordinator.Current);
    }

    [Fact]
    public async Task StartupSysInfoCoordinator_LateResponseAfterClose_IsIgnoredWithoutPosting()
    {
        var coordinator = new StartupSysInfoCoordinator<SysInfo>();
        var sysTcs = new TaskCompletionSource<SysInfo>(TaskCreationOptions.RunContinuationsAsynchronously);

        int uiPosts = 0;
        int lateCalls = 0;

        var outcome = await coordinator.LoadAsync(
            sysInfoTask: sysTcs.Task,
            delayFactory: _ => Task.CompletedTask,
            onInitial: _ => { },
            postToUi: work => { uiPosts++; work(); },
            onLate: _ => lateCalls++);

        Assert.Equal(StartupSysInfoCoordinator<SysInfo>.InitialOutcome.TimedOut, outcome);

        // Window closes before late SysInfo arrives.
        coordinator.Dispose();
        sysTcs.SetResult(new SysInfo { Cpu = "Too Late CPU" });
        await coordinator.LateObservationTask!;

        Assert.Equal(0, uiPosts);
        Assert.Equal(0, lateCalls);
        Assert.Null(coordinator.Current);
    }

    [Fact]
    public async Task StartupSysInfoCoordinator_CloseWhileUiCallbackQueued_DoesNotInvokeOnLate()
    {
        var coordinator = new StartupSysInfoCoordinator<SysInfo>();
        var sysTcs = new TaskCompletionSource<SysInfo>(TaskCreationOptions.RunContinuationsAsynchronously);

        Action? queuedUiAction = null;
        int lateCalls = 0;

        var outcome = await coordinator.LoadAsync(
            sysInfoTask: sysTcs.Task,
            delayFactory: _ => Task.CompletedTask,
            onInitial: _ => { },
            postToUi: work => queuedUiAction = work,
            onLate: _ => lateCalls++);

        Assert.Equal(StartupSysInfoCoordinator<SysInfo>.InitialOutcome.TimedOut, outcome);

        sysTcs.SetResult(new SysInfo { Cpu = "Race CPU" });
        await coordinator.LateObservationTask!;
        Assert.NotNull(queuedUiAction);

        // Window closes after BeginInvoke queued the callback, before UI thread runs it.
        coordinator.Dispose();
        queuedUiAction!();

        Assert.Equal(0, lateCalls);
    }

    [Fact]
    public async Task StartupSysInfoCoordinator_FastCompletion_CancelsTimeoutAndDeliversInitial()
    {
        var coordinator = new StartupSysInfoCoordinator<SysInfo>();
        var fastSys = new SysInfo { Cpu = "Fast CPU", Build = 22631 };
        bool delayCancelled = false;
        SysInfo? initial = null;
        int lateCalls = 0;

        var outcome = await coordinator.LoadAsync(
            sysInfoTask: Task.FromResult(fastSys),
            delayFactory: ct =>
            {
                ct.Register(() => delayCancelled = true);
                return Task.Delay(Timeout.Infinite, ct);
            },
            onInitial: s => initial = s,
            postToUi: work => work(),
            onLate: _ => lateCalls++);

        Assert.Equal(StartupSysInfoCoordinator<SysInfo>.InitialOutcome.Completed, outcome);
        Assert.True(delayCancelled);
        Assert.Same(fastSys, initial);
        Assert.Equal(0, lateCalls);
    }

    [Fact]
    public async Task StartupSysInfoCoordinator_LateFaultAfterTimeout_ObservedSafelyAndRespectsDispose()
    {
        var coordinator = new StartupSysInfoCoordinator<SysInfo>();
        var sysTcs = new TaskCompletionSource<SysInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? observedLateError = null;

        var outcome = await coordinator.LoadAsync(
            sysInfoTask: sysTcs.Task,
            delayFactory: _ => Task.CompletedTask,
            onInitial: _ => { },
            postToUi: work => work(),
            onLate: _ => { },
            onLateError: ex => observedLateError = ex);

        Assert.Equal(StartupSysInfoCoordinator<SysInfo>.InitialOutcome.TimedOut, outcome);

        sysTcs.SetException(new InvalidOperationException("WMI stalled"));
        await coordinator.LateObservationTask!;

        Assert.IsType<InvalidOperationException>(observedLateError);
    }

    // =========================================================================
    // ITEM 2: TweakBatchRunner Stop, Backup, Skipped Already-Applied, Next Batch
    // =========================================================================

    private sealed class TrackingScope : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void TweakBatchRunner_StopDuringFirstOfThree_FinishesA_SkipsBAndC_SavesBackup_AndNextBatchRunsIndependently()
    {
        var a = new Tweak { Id = "a", Name = "Настройка A", Reboot = false };
        var b = new Tweak { Id = "b", Name = "Настройка B", Reboot = false };
        var c = new Tweak { Id = "c", Name = "Настройка C", Reboot = false };

        var appliedIds = new List<string>();
        var itemEvents = new List<(int Index, TweakBatchItemState State, string? Note)>();
        using var scope1 = new TrackingScope();
        int backupSaveCount = 0;

        using var cts1 = new CancellationTokenSource();

        var batch1 = TweakBatchRunner.Run(
            applyTweaks: new[] { a, b, c },
            undoTweaks: Array.Empty<Tweak>(),
            isApplied: t => appliedIds.Contains(t.Id),
            apply: t =>
            {
                // User clicks Stop while A is running -> A finishes cleanly, B and C must not start.
                if (t.Id == "a") cts1.Cancel();
                appliedIds.Add(t.Id);
            },
            undo: _ => (true, "ok"),
            beginBackupSession: () => scope1,
            saveBackup: () => backupSaveCount++,
            onItemState: (idx, st, note) => itemEvents.Add((idx, st, note)),
            stopToken: cts1.Token);

        Assert.True(batch1.WasStopped);
        Assert.Equal(new[] { "a" }, appliedIds);
        Assert.Equal(new[] { "a" }, batch1.Applied.Select(t => t.Id));
        Assert.Equal(new[] { "b", "c" }, batch1.StoppedTweaks.Select(t => t.Id));
        Assert.Empty(batch1.FailedApply);
        Assert.True(batch1.BackupSaved);
        Assert.Equal(1, backupSaveCount);
        Assert.True(scope1.Disposed);

        // Verify unstarted items B and C were marked Stopped (never Done, never Fail, never Now).
        Assert.Contains(itemEvents, e => e.Index == 0 && e.State == TweakBatchItemState.Done);
        Assert.DoesNotContain(itemEvents, e => (e.Index == 1 || e.Index == 2) && e.State is TweakBatchItemState.Done or TweakBatchItemState.Fail or TweakBatchItemState.Now);
        Assert.Contains(itemEvents, e => e.Index == 1 && e.State == TweakBatchItemState.Stopped);
        Assert.Contains(itemEvents, e => e.Index == 2 && e.State == TweakBatchItemState.Stopped);

        var summary1 = MainWindow.SummarizeBatchResult(batch1);
        Assert.Null(summary1.DialogMessage);
        Assert.Equal("Остановлено, выполнено 1 из 3", summary1.StatusText);
        Assert.False(summary1.ShouldAskReboot);

        // Next batch runs independently with a fresh uncancelled token.
        using var scope2 = new TrackingScope();
        using var cts2 = new CancellationTokenSource();

        var batch2 = TweakBatchRunner.Run(
            applyTweaks: new[] { b, c },
            undoTweaks: Array.Empty<Tweak>(),
            isApplied: t => appliedIds.Contains(t.Id),
            apply: t => appliedIds.Add(t.Id),
            undo: _ => (true, "ok"),
            beginBackupSession: () => scope2,
            saveBackup: () => backupSaveCount++,
            stopToken: cts2.Token);

        Assert.False(batch2.WasStopped);
        Assert.Equal(new[] { "a", "b", "c" }, appliedIds);
        Assert.Equal(new[] { "b", "c" }, batch2.Applied.Select(t => t.Id));
        Assert.Empty(batch2.StoppedTweaks);
        Assert.True(batch2.BackupSaved);
        Assert.Equal(2, backupSaveCount);
        Assert.True(scope2.Disposed);

        var summary2 = MainWindow.SummarizeBatchResult(batch2);
        Assert.Null(summary2.DialogMessage);
        Assert.Equal("Готово. Выполнено: 2.", summary2.StatusText);
        Assert.False(summary2.ShouldAskReboot);
    }

    [Fact]
    public void TweakBatchRunner_AlreadyAppliedTweaks_AreSkippedNotCountedAndDoNotTriggerReboot()
    {
        var already1 = new Tweak { Id = "r1", Name = "Уже включена 1", Reboot = true };
        var already2 = new Tweak { Id = "r2", Name = "Уже включена 2", Reboot = true };
        var already3 = new Tweak { Id = "r3", Name = "Уже включена 3", Reboot = true };
        var already4 = new Tweak { Id = "r4", Name = "Уже включена 4", Reboot = true };

        int applyCalls = 0;

        // Case 1: All selected tweaks are already applied (and require reboot if newly applied).
        var allSkipped = TweakBatchRunner.Run(
            applyTweaks: new[] { already1, already2, already3, already4 },
            undoTweaks: Array.Empty<Tweak>(),
            isApplied: _ => true,
            apply: _ => applyCalls++,
            undo: _ => (true, "ok"),
            saveBackup: () => { });

        Assert.Equal(0, applyCalls);
        Assert.Empty(allSkipped.Applied);
        Assert.Equal(4, allSkipped.SkippedApply.Count);
        Assert.Equal(0, allSkipped.DoneCount);
        Assert.False(allSkipped.AnyReboot);

        var allSkippedSummary = MainWindow.SummarizeBatchResult(allSkipped);
        Assert.Null(allSkippedSummary.DialogMessage);
        Assert.False(allSkippedSummary.ShouldAskReboot);
        Assert.Contains("Изменений нет", allSkippedSummary.StatusText);

        // Case 2: Mixed batch where skipped items have Reboot=true and would push total > 3 if miscounted.
        var fresh1 = new Tweak { Id = "f1", Name = "Новая 1", Reboot = false };
        var fresh2 = new Tweak { Id = "f2", Name = "Новая 2", Reboot = false };
        var appliedSet = new HashSet<string> { "r1", "r2" };
        var actuallyApplied = new List<string>();

        var mixed = TweakBatchRunner.Run(
            applyTweaks: new[] { already1, fresh1, already2, fresh2 },
            undoTweaks: Array.Empty<Tweak>(),
            isApplied: t => appliedSet.Contains(t.Id),
            apply: t => { actuallyApplied.Add(t.Id); appliedSet.Add(t.Id); },
            undo: _ => (true, "ok"),
            saveBackup: () => { });

        Assert.Equal(new[] { "f1", "f2" }, actuallyApplied);
        Assert.Equal(2, mixed.DoneCount);
        Assert.Equal(2, mixed.SkippedApply.Count);
        Assert.False(mixed.AnyReboot);

        var mixedSummary = MainWindow.SummarizeBatchResult(mixed);
        Assert.Null(mixedSummary.DialogMessage);
        Assert.Equal("Готово. Выполнено: 2.", mixedSummary.StatusText);
        Assert.False(mixedSummary.ShouldAskReboot);
    }

    [Fact]
    public void TweakBatchRunner_AlreadyRevertedTweaks_AreSkippedNotCountedAndDoNotTriggerReboot()
    {
        var alreadyOff = new Tweak { Id = "off1", Name = "Уже выключена", Reboot = true, CanRevert = true };
        int undoCalls = 0;

        var result = TweakBatchRunner.Run(
            applyTweaks: Array.Empty<Tweak>(),
            undoTweaks: new[] { alreadyOff },
            isApplied: _ => false,
            apply: _ => { },
            undo: _ => { undoCalls++; return (true, "ok"); });

        Assert.Equal(0, undoCalls);
        Assert.Empty(result.Reverted);
        Assert.Single(result.SkippedRevert);
        Assert.False(result.AnyReboot);

        var summary = MainWindow.SummarizeBatchResult(result);
        Assert.Null(summary.DialogMessage);
        Assert.False(summary.ShouldAskReboot);
    }

    [Fact]
    public void TweakBatchRunner_StopDuringUndoWithPendingApply_MarksRemainingStoppedAndFormatsSummary()
    {
        var u1 = new Tweak { Id = "u1", Name = "Откат 1", CanRevert = true };
        var u2 = new Tweak { Id = "u2", Name = "Откат 2", CanRevert = true };
        var a1 = new Tweak { Id = "a1", Name = "Включение 1" };

        var reverted = new List<string>();
        var applied = new List<string>();
        using var cts = new CancellationTokenSource();

        var result = TweakBatchRunner.Run(
            applyTweaks: new[] { a1 },
            undoTweaks: new[] { u1, u2 },
            isApplied: t => t.Id is "u1" or "u2",
            apply: t => applied.Add(t.Id),
            undo: t =>
            {
                if (t.Id == "u1") cts.Cancel();
                reverted.Add(t.Id);
                return (true, "ok");
            },
            stopToken: cts.Token);

        Assert.True(result.WasStopped);
        Assert.Equal(new[] { "u1" }, reverted);
        Assert.Empty(applied);
        Assert.Equal(new[] { "u2", "a1" }, result.StoppedTweaks.Select(t => t.Id));

        var summary = MainWindow.SummarizeBatchResult(result);
        Assert.Null(summary.DialogMessage);
        Assert.Equal("Остановлено, выполнено 1 из 3", summary.StatusText);
    }
}
