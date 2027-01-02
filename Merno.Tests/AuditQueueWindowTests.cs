// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Behavioral tests exercising the actual MainWindow request queue runtime (MainWindow.Queue.cs)
/// and real window entry/execution paths (MainWindow.Batch.cs, MainWindow.FirstRun.Run.cs,
/// MainWindow.Transfer.cs) without launching real installers, uninstallers, or Windows changes.
/// </summary>
public class AuditQueueWindowTests
{
    private static InstalledApp MakeInstalledApp(string name, string uninstallCmd) =>
        new()
        {
            Name = name,
            UninstallCmd = uninstallCmd,
            System = false
        };

    [Fact]
    public async Task WindowQueue_WhileBusy_EnqueueABAndDuplicateA_MutateCheckboxes_Confirm_RunsAAndBOnceWithOriginalSelectionAndEmptiesQueue()
    {
        var statuses = new List<string>();
        var errors = new List<string>();
        var win = MainWindow.CreateQueueTestWindow(
            statusSink: (msg, _) => statuses.Add(msg),
            errorSink: err => errors.Add(err));

        var appA1 = MakeInstalledApp("App A1", "uninst-a1.exe");
        var appA2 = MakeInstalledApp("App A2", "uninst-a2.exe");
        var appB1 = MakeInstalledApp("App B1", "uninst-b1.exe");
        var appZ1 = MakeInstalledApp("App Z1", "uninst-z1.exe");
        var liveApps = new List<InstalledApp> { appA1, appA2, appB1, appZ1 };

        string keyA1 = MainWindow.UnKeyForTest(appA1);
        string keyA2 = MainWindow.UnKeyForTest(appA2);
        string keyB1 = MainWindow.UnKeyForTest(appB1);
        string keyZ1 = MainWindow.UnKeyForTest(appZ1);

        var confirmedBatches = new List<string[]>();
        var removedApps = new List<string>();
        var observedDrainingFlags = new List<(bool Draining, bool ShouldEnqueue)>();

        win.BatchUninstallTestBridgeForTest = new MainWindow.BatchUninstallTestBridge
        {
            IsBlockedByWindows = () => false,
            GetLiveInstalledApps = () => liveApps.ToList(),
            Confirm = todo =>
            {
                observedDrainingFlags.Add((win.QueueDrainingForTest, win.QueueShouldEnqueueForTest));
                confirmedBatches.Add(todo.Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
                return true;
            },
            ConfirmCloseProcessesAsync = _ => Task.FromResult(true),
            RemoveAppAsync = app =>
            {
                removedApps.Add(app.Name);
                liveApps.Remove(app);
                return Task.FromResult<(bool Ok, string? Error)>((true, null));
            }
        };

        // Simulate Merno busy executing another task.
        win.QueueBusyForTest = true;

        // 1. Enqueue batch A (App A1 + App A2).
        win.UnSelForTest.Clear();
        win.UnSelForTest.Add(keyA1);
        win.UnSelForTest.Add(keyA2);
        await win.BatchUninstallForTestAsync();
        Assert.Equal(1, win.QueuePendingCountForTest);

        // 2. Enqueue batch B (App B1).
        win.UnSelForTest.Clear();
        win.UnSelForTest.Add(keyB1);
        await win.BatchUninstallForTestAsync();
        Assert.Equal(2, win.QueuePendingCountForTest);

        // 3. Enqueue duplicate of A (reversed order & different casing) -> must deduplicate.
        win.UnSelForTest.Clear();
        win.UnSelForTest.Add(keyA2.ToUpperInvariant());
        win.UnSelForTest.Add(keyA1.ToLowerInvariant());
        await win.BatchUninstallForTestAsync();
        Assert.Equal(2, win.QueuePendingCountForTest);
        Assert.Contains(statuses, s => s.Contains("уже в очереди", StringComparison.OrdinalIgnoreCase));

        // 4. Mutate UI checkboxes to unrelated App Z1 before busy ends.
        win.UnSelForTest.Clear();
        win.UnSelForTest.Add(keyZ1);
        Assert.Empty(confirmedBatches);
        Assert.Empty(removedApps);

        // 5. Release busy and drain with a strict loop cap (regression 74d70f3 looped 10/10 passes with 0 executions).
        win.QueueBusyForTest = false;
        int passes = await win.DrainQueuedTasksWithCapForTestAsync(maxPasses: 10);

        Assert.Equal(2, passes);
        Assert.Equal(0, win.QueuePendingCountForTest);
        Assert.False(win.QueueDrainingForTest);
        Assert.False(win.QueueRunningRequestForTest);
        Assert.Empty(errors);

        // Confirm & executor saw original captured selections in FIFO order (A then B), never mutated Z.
        Assert.Equal(2, confirmedBatches.Count);
        Assert.Equal(new[] { "App A1", "App A2" }, confirmedBatches[0]);
        Assert.Equal(new[] { "App B1" }, confirmedBatches[1]);
        Assert.Equal(new[] { "App A1", "App A2", "App B1" }, removedApps);
        Assert.DoesNotContain("App Z1", removedApps);

        // Protection against new external requests stayed active while each queued item executed.
        Assert.Equal(2, observedDrainingFlags.Count);
        Assert.All(observedDrainingFlags, f =>
        {
            Assert.True(f.Draining);
            Assert.True(f.ShouldEnqueue);
        });
    }

    [Fact]
    public async Task WindowQueue_BatchUninstall_UserDeclines_CallsExecutorZeroTimesAndEmptiesQueue()
    {
        var win = MainWindow.CreateQueueTestWindow();
        var appA = MakeInstalledApp("App A", "uninst-a.exe");
        string keyA = MainWindow.UnKeyForTest(appA);

        int confirmCalls = 0;
        int processChecks = 0;
        int executorCalls = 0;

        win.BatchUninstallTestBridgeForTest = new MainWindow.BatchUninstallTestBridge
        {
            IsBlockedByWindows = () => false,
            GetLiveInstalledApps = () => new[] { appA },
            Confirm = _ => { confirmCalls++; return false; },
            ConfirmCloseProcessesAsync = _ => { processChecks++; return Task.FromResult(true); },
            RemoveAppAsync = _ => { executorCalls++; return Task.FromResult<(bool, string?)>((true, null)); }
        };

        win.QueueBusyForTest = true;
        win.UnSelForTest.Add(keyA);
        await win.BatchUninstallForTestAsync();
        Assert.Equal(1, win.QueuePendingCountForTest);

        win.QueueBusyForTest = false;
        int passes = await win.DrainQueuedTasksWithCapForTestAsync(maxPasses: 10);

        Assert.Equal(1, passes);
        Assert.Equal(0, win.QueuePendingCountForTest);
        Assert.Equal(1, confirmCalls);
        Assert.Equal(0, processChecks);
        Assert.Equal(0, executorCalls);
    }

    [Fact]
    public async Task WindowQueue_BatchUninstall_ReChecksWindowsBusyApplicabilityAndProcessesAtExecutionTime()
    {
        // Case 1: Windows installer busy at execution time -> exits before confirm or executor.
        {
            var win = MainWindow.CreateQueueTestWindow();
            var appA = MakeInstalledApp("App A", "uninst-a.exe");
            bool winBusy = false;
            int confirms = 0, execs = 0;

            win.BatchUninstallTestBridgeForTest = new MainWindow.BatchUninstallTestBridge
            {
                IsBlockedByWindows = () => winBusy,
                GetLiveInstalledApps = () => new[] { appA },
                Confirm = _ => { confirms++; return true; },
                RemoveAppAsync = _ => { execs++; return Task.FromResult<(bool, string?)>((true, null)); }
            };

            win.QueueBusyForTest = true;
            win.UnSelForTest.Add(MainWindow.UnKeyForTest(appA));
            await win.BatchUninstallForTestAsync();

            winBusy = true;
            win.QueueBusyForTest = false;
            Assert.Equal(1, await win.DrainQueuedTasksWithCapForTestAsync(10));
            Assert.Equal(0, win.QueuePendingCountForTest);
            Assert.Equal(0, confirms);
            Assert.Equal(0, execs);
        }

        // Case 2: App already uninstalled before drain -> not applicable, exits before confirm or executor.
        {
            var win = MainWindow.CreateQueueTestWindow();
            var appA = MakeInstalledApp("App A", "uninst-a.exe");
            var live = new List<InstalledApp> { appA };
            int confirms = 0, execs = 0, infoCalls = 0;

            win.BatchUninstallTestBridgeForTest = new MainWindow.BatchUninstallTestBridge
            {
                IsBlockedByWindows = () => false,
                GetLiveInstalledApps = () => live.ToList(),
                Confirm = _ => { confirms++; return true; },
                RemoveAppAsync = _ => { execs++; return Task.FromResult<(bool, string?)>((true, null)); },
                OnInfo = _ => infoCalls++
            };

            win.QueueBusyForTest = true;
            win.UnSelForTest.Add(MainWindow.UnKeyForTest(appA));
            await win.BatchUninstallForTestAsync();

            live.Clear(); // removed externally while waiting in queue
            win.QueueBusyForTest = false;
            Assert.Equal(1, await win.DrainQueuedTasksWithCapForTestAsync(10));
            Assert.Equal(0, win.QueuePendingCountForTest);
            Assert.Equal(1, infoCalls);
            Assert.Equal(0, confirms);
            Assert.Equal(0, execs);
        }

        // Case 3: Running processes close declined -> confirm runs, process check runs, executor called 0 times.
        {
            var win = MainWindow.CreateQueueTestWindow();
            var appA = MakeInstalledApp("App A", "uninst-a.exe");
            int confirms = 0, procChecks = 0, execs = 0;

            win.BatchUninstallTestBridgeForTest = new MainWindow.BatchUninstallTestBridge
            {
                IsBlockedByWindows = () => false,
                GetLiveInstalledApps = () => new[] { appA },
                Confirm = _ => { confirms++; return true; },
                ConfirmCloseProcessesAsync = _ => { procChecks++; return Task.FromResult(false); },
                RemoveAppAsync = _ => { execs++; return Task.FromResult<(bool, string?)>((true, null)); }
            };

            win.QueueBusyForTest = true;
            win.UnSelForTest.Add(MainWindow.UnKeyForTest(appA));
            await win.BatchUninstallForTestAsync();

            win.QueueBusyForTest = false;
            Assert.Equal(1, await win.DrainQueuedTasksWithCapForTestAsync(10));
            Assert.Equal(0, win.QueuePendingCountForTest);
            Assert.Equal(1, confirms);
            Assert.Equal(1, procChecks);
            Assert.Equal(0, execs);
        }
    }

    [Fact]
    public async Task WindowQueue_SingleAppUpdate_DeferredRequiresConfirm_AcceptRunsOnce_DeclineSkipsExecutor()
    {
        var win = MainWindow.CreateQueueTestWindow();
        var latestUpdates = new Dictionary<string, Apps.WingetUpdate>(StringComparer.OrdinalIgnoreCase)
        {
            ["Vendor.Alpha"] = new("Alpha", "Vendor.Alpha", "1.0", "2.0"),
            ["Vendor.Beta"] = new("Beta", "Vendor.Beta", "1.0", "2.0")
        };

        bool confirmDecision = true;
        int confirmPrompts = 0;
        var upgradedIds = new List<string>();

        Task<bool> SubmitSingleUpgradeAsync(Apps.WingetUpdate item)
        {
            var snapshot = UpgradeBatchRunner.PrepareBatch(new[] { item });
            return win.SubmitOrExecuteSnapshotForTestAsync(
                $"Обновление {snapshot[0].Name}",
                "apps:upgrade",
                snapshot,
                snapshot.Select(u => u.Id),
                ExecuteUpgradeAsync);
        }

        async Task ExecuteUpgradeAsync(List<Apps.WingetUpdate> snapshot)
        {
            await TaskQueue.ExecuteGuardedAsync(
                snapshot,
                isApplicableAsync: list => Task.FromResult(list.Any(u => latestUpdates.ContainsKey(u.Id))),
                confirmAsync: list =>
                {
                    var applicable = list.Where(u => latestUpdates.ContainsKey(u.Id)).ToList();
                    if (!AppUpdateBatch.RequiresConfirmation(applicable.Count, win.QueueDrainingForTest))
                        return Task.FromResult(true);
                    confirmPrompts++;
                    return Task.FromResult(confirmDecision);
                },
                executeAsync: list =>
                {
                    foreach (var u in list.Where(x => latestUpdates.ContainsKey(x.Id)))
                    {
                        upgradedIds.Add(u.Id);
                        latestUpdates.Remove(u.Id);
                    }
                    return Task.CompletedTask;
                });
        }

        // 1. Immediate single-app update when idle -> runs immediately without extra confirmation.
        bool startedImmediately = await SubmitSingleUpgradeAsync(latestUpdates["Vendor.Alpha"]);
        Assert.True(startedImmediately);
        Assert.Equal(0, confirmPrompts);
        Assert.Equal(new[] { "Vendor.Alpha" }, upgradedIds);
        Assert.Equal(0, win.QueuePendingCountForTest);

        // 2. Queued single-app update while busy, declined at drain time -> confirmation asked, executor NOT called.
        win.QueueBusyForTest = true;
        confirmDecision = false;
        bool startedQueuedDecline = await SubmitSingleUpgradeAsync(latestUpdates["Vendor.Beta"]);
        Assert.False(startedQueuedDecline);
        Assert.Equal(1, win.QueuePendingCountForTest);

        win.QueueBusyForTest = false;
        int declinePasses = await win.DrainQueuedTasksWithCapForTestAsync(10);
        Assert.Equal(1, declinePasses);
        Assert.Equal(0, win.QueuePendingCountForTest);
        Assert.Equal(1, confirmPrompts);
        Assert.Equal(new[] { "Vendor.Alpha" }, upgradedIds);

        // 3. Queued single-app update + duplicate while busy, confirmed at drain time -> runs once and empties queue.
        win.QueueBusyForTest = true;
        confirmDecision = true;
        await SubmitSingleUpgradeAsync(latestUpdates["Vendor.Beta"]);
        await SubmitSingleUpgradeAsync(latestUpdates["Vendor.Beta"]); // duplicate must be ignored
        Assert.Equal(1, win.QueuePendingCountForTest);

        win.QueueBusyForTest = false;
        int acceptPasses = await win.DrainQueuedTasksWithCapForTestAsync(10);
        Assert.Equal(1, acceptPasses);
        Assert.Equal(0, win.QueuePendingCountForTest);
        Assert.Equal(2, confirmPrompts);
        Assert.Equal(new[] { "Vendor.Alpha", "Vendor.Beta" }, upgradedIds);
    }

    [Fact]
    public async Task WindowQueue_EnqueueNewRequestWhileExecutingImmediateAndDrainedActions_PreservesFifoAndPreventsConcurrency()
    {
        var win = MainWindow.CreateQueueTestWindow();
        var order = new List<string>();
        int concurrent = 0;
        int maxConcurrent = 0;

        var aEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task RunTrackedAsync(string label, TaskCompletionSource? entered = null, TaskCompletionSource? release = null)
        {
            int active = Interlocked.Increment(ref concurrent);
            if (active > maxConcurrent) maxConcurrent = active;
            try
            {
                order.Add("start:" + label);
                entered?.TrySetResult();
                if (release != null) await release.Task;
                order.Add("end:" + label);
            }
            finally
            {
                Interlocked.Decrement(ref concurrent);
            }
        }

        // 1. Start A immediately while idle (note: _busy is false, only _runningRequest protects against re-entry!).
        var taskA = win.SubmitOrExecuteSnapshotForTestAsync(
            "Task A", "op:test", "A", new[] { "A" },
            snap => RunTrackedAsync(snap, aEntered, aRelease));
        await aEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(win.QueueRunningRequestForTest);
        Assert.False(win.QueueDrainingForTest);
        Assert.True(win.QueueShouldEnqueueForTest);

        // 2. While A is running, submit B, duplicate B, and C -> B and C are queued, NOT started concurrently.
        Assert.False(await win.SubmitOrExecuteSnapshotForTestAsync(
            "Task B", "op:test", "B", new[] { "B" },
            snap => RunTrackedAsync(snap, bEntered, bRelease)));
        Assert.False(await win.SubmitOrExecuteSnapshotForTestAsync(
            "Task B dup", "op:test", "B", new[] { "b" },
            snap => RunTrackedAsync(snap)));
        Assert.False(await win.SubmitOrExecuteSnapshotForTestAsync(
            "Task C", "op:test", "C", new[] { "C" },
            snap => RunTrackedAsync(snap)));

        Assert.Equal(2, win.QueuePendingCountForTest);
        Assert.Equal(new[] { "start:A" }, order);

        // 3. Finish A -> _runningRequest clears and drain is scheduled.
        aRelease.SetResult();
        Assert.True(await taskA);
        Assert.False(win.QueueRunningRequestForTest);
        Assert.True(win.QueueDrainScheduleCountForTest >= 1);

        // 4. Start draining B -> while B is draining (_drainingQueue == true), enqueue D!
        var drainBTask = win.DrainNextQueuedTaskForTestAsync();
        await bEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(win.QueueDrainingForTest);
        Assert.True(win.QueueShouldEnqueueForTest);
        Assert.False(await win.SubmitOrExecuteSnapshotForTestAsync(
            "Task D", "op:test", "D", new[] { "D" },
            snap => RunTrackedAsync(snap)));
        Assert.Equal(2, win.QueuePendingCountForTest); // C then D

        // 5. Complete B and drain remaining C and D with loop cap.
        bRelease.SetResult();
        Assert.True(await drainBTask);
        int restPasses = await win.DrainQueuedTasksWithCapForTestAsync(maxPasses: 10);

        Assert.Equal(2, restPasses);
        Assert.Equal(0, win.QueuePendingCountForTest);
        Assert.Equal(1, maxConcurrent);
        Assert.Equal(
            new[] { "start:A", "end:A", "start:B", "end:B", "start:C", "end:C", "start:D", "end:D" },
            order);
    }

    [Fact]
    public async Task WindowQueue_RemoveAndClear_CancelsPendingEntriesAndInvokesCallbacks()
    {
        var win = MainWindow.CreateQueueTestWindow();
        var executed = new List<string>();
        var cancelled = new List<string>();

        win.QueueBusyForTest = true;
        await win.SubmitOrExecuteForTestAsync("A", () => { executed.Add("A"); return Task.CompletedTask; }, "k:a", () => cancelled.Add("A"));
        await win.SubmitOrExecuteForTestAsync("B", () => { executed.Add("B"); return Task.CompletedTask; }, "k:b", () => cancelled.Add("B"));
        await win.SubmitOrExecuteForTestAsync("C", () => { executed.Add("C"); return Task.CompletedTask; }, "k:c", () => cancelled.Add("C"));

        var snap = win.QueueSnapshotForTest();
        Assert.Equal(3, snap.Count);

        // Cancel middle item B.
        win.QueueRemoveForTest(snap[1].Id);
        Assert.Equal(new[] { "B" }, cancelled);
        Assert.Equal(2, win.QueuePendingCountForTest);

        // Drain remaining A and C in FIFO order.
        win.QueueBusyForTest = false;
        Assert.Equal(2, await win.DrainQueuedTasksWithCapForTestAsync(10));
        Assert.Equal(new[] { "A", "C" }, executed);
        Assert.Equal(0, win.QueuePendingCountForTest);

        // Clear all pending items while busy.
        win.QueueBusyForTest = true;
        await win.SubmitOrExecuteForTestAsync("D", () => { executed.Add("D"); return Task.CompletedTask; }, "k:d", () => cancelled.Add("D"));
        await win.SubmitOrExecuteForTestAsync("E", () => { executed.Add("E"); return Task.CompletedTask; }, "k:e", () => cancelled.Add("E"));
        win.QueueClearForTest();

        Assert.Equal(0, win.QueuePendingCountForTest);
        Assert.Equal(new[] { "B", "D", "E" }, cancelled);

        win.QueueBusyForTest = false;
        Assert.Equal(0, await win.DrainQueuedTasksWithCapForTestAsync(10));
        Assert.Equal(new[] { "A", "C" }, executed);
    }

    [Fact]
    public async Task WindowQueue_FirstRunAndTransfer_PreserveCapturedPlansAndDrainOnceWithoutReEnqueue()
    {
        var win = MainWindow.CreateQueueTestWindow();

        var planA = FirstRunPlan.Build(
            modeTweaks: new[] { new Tweak { Id = "t_a", Name = "Tweak A" } },
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: new[] { new AppItem { name = "AppA", winget = "Vendor.AppA" } },
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        var planB = FirstRunPlan.Build(
            modeTweaks: new[] { new Tweak { Id = "t_b", Name = "Tweak B" } },
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: new[] { new AppItem { name = "AppB", winget = "Vendor.AppB" } },
            restorePointRequested: false,
            installDrivers: true,
            muteGpuSound: false,
            installWindowsUpdates: false);

        var planZ = FirstRunPlan.Build(
            modeTweaks: new[] { new Tweak { Id = "t_z", Name = "Tweak Z" } },
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        FirstRunPlan currentWizardPlan = planA;
        win.FirstRunPlanBuilderForTest = () => currentWizardPlan;

        var executedFirstRuns = new List<(string Mode, string[] Tweaks, string[] Apps, bool Draining)>();
        win.FirstRunExecutorForTest = (plan, mode, draining) =>
        {
            executedFirstRuns.Add((
                mode,
                plan.ModeTweaks.Select(t => t.Id).ToArray(),
                plan.Apps.Select(a => a.name).ToArray(),
                draining));
            return Task.CompletedTask;
        };

        int transferRuns = 0;
        win.TransferImportExecutorForTest = draining =>
        {
            Assert.True(draining);
            transferRuns++;
            return Task.CompletedTask;
        };

        win.QueueBusyForTest = true;

        // 1. Enqueue FirstRun Plan A + duplicate Plan A.
        win.FirstRunModeForTest = "rec";
        currentWizardPlan = planA;
        await win.FirstRunGoForTestAsync();
        await win.FirstRunGoForTestAsync(); // duplicate -> ignored
        Assert.Equal(1, win.QueuePendingCountForTest);

        // 2. Switch wizard to Plan B (gaming) and enqueue -> distinct snapshot.
        win.FirstRunModeForTest = "gaming";
        currentWizardPlan = planB;
        await win.FirstRunGoForTestAsync();
        Assert.Equal(2, win.QueuePendingCountForTest);

        // 3. Mutate wizard state to Plan Z BEFORE draining.
        win.FirstRunModeForTest = "custom";
        currentWizardPlan = planZ;

        // 4. Enqueue Transfer import + duplicate Transfer import.
        await win.ImportTransferForTestAsync();
        await win.ImportTransferForTestAsync(); // duplicate -> ignored
        Assert.Equal(3, win.QueuePendingCountForTest);

        // 5. Release busy and drain with strict loop cap.
        win.QueueBusyForTest = false;
        int passes = await win.DrainQueuedTasksWithCapForTestAsync(maxPasses: 10);

        Assert.Equal(3, passes);
        Assert.Equal(0, win.QueuePendingCountForTest);
        Assert.Equal(2, executedFirstRuns.Count);

        Assert.Equal("rec", executedFirstRuns[0].Mode);
        Assert.Equal(new[] { "t_a" }, executedFirstRuns[0].Tweaks);
        Assert.Equal(new[] { "AppA" }, executedFirstRuns[0].Apps);
        Assert.True(executedFirstRuns[0].Draining);

        Assert.Equal("gaming", executedFirstRuns[1].Mode);
        Assert.Equal(new[] { "t_b" }, executedFirstRuns[1].Tweaks);
        Assert.Equal(new[] { "AppB" }, executedFirstRuns[1].Apps);
        Assert.True(executedFirstRuns[1].Draining);

        Assert.Equal(1, transferRuns);
    }
}
