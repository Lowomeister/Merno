// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Behavioral tests for unified immediate/queued execution, uninstall confirmation & applicability re-checks,
/// snapshot capture at enqueue time, and operation+target deduplication keys.
/// </summary>
public class AuditQueueUninstallTests
{
    private sealed record BatchUninstallRequest(IReadOnlyList<string> TargetIds, bool ScanLeftovers);

    [Fact]
    public void BuildKey_DistinguishesOperationAndTargetsAndNormalizesOrderAndCase()
    {
        string uninstallA = TaskQueue.BuildKey("apps:uninstall", new[] { "Vendor.AppA" });
        string uninstallB = TaskQueue.BuildKey("apps:uninstall", new[] { "Vendor.AppB" });
        string installA = TaskQueue.BuildKey("apps:install", new[] { "Vendor.AppA" });

        Assert.NotEqual(uninstallA, uninstallB);
        Assert.NotEqual(uninstallA, installA);

        string batch1 = TaskQueue.BuildKey("APPS:UNINSTALL", new[] { "Vendor.B", "vendor.a", "VENDOR.B" });
        string batch2 = TaskQueue.BuildKey("apps:uninstall", new[] { " vendor.a ", "Vendor.B" });
        Assert.Equal(batch1, batch2);

        // Pipe/backslash characters inside target keys must not collide with multi-target separators.
        string singleWithPipe = TaskQueue.BuildKey("uninstall:app", new[] { "a|b" });
        string twoSeparate = TaskQueue.BuildKey("uninstall:app", new[] { "a", "b" });
        Assert.NotEqual(singleWithPipe, twoSeparate);

        Assert.Equal(uninstallA, TaskQueue.BuildTargetKey("apps:uninstall", "vendor.appa"));
    }

    [Theory]
    [InlineData(false)] // immediate execution (idle)
    [InlineData(true)]  // queued execution (submitted while busy, drained later)
    public async Task UnifiedUninstallHandler_ConfirmAndApplicable_CallsExecutorOnce(bool startBusy)
    {
        bool busy = startBusy;
        var coordinator = new QueuedActionCoordinator(isBusy: () => busy);
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Vendor.Firefox" };

        int handlerCalls = 0;
        int applicabilityChecks = 0;
        int confirmPrompts = 0;
        int processChecks = 0;
        int executorCalls = 0;
        var executedTargets = new List<string>();

        Task<QueuedActionOutcome> UnifiedUninstallAsync(string targetId)
        {
            handlerCalls++;
            return TaskQueue.ExecuteGuardedAsync(
                targetId,
                isApplicableAsync: id =>
                {
                    applicabilityChecks++;
                    return Task.FromResult(installed.Contains(id));
                },
                confirmAsync: _ =>
                {
                    confirmPrompts++;
                    return Task.FromResult(true);
                },
                executeAsync: id =>
                {
                    executorCalls++;
                    executedTargets.Add(id);
                    installed.Remove(id);
                    return Task.CompletedTask;
                },
                isBlockedByWindowsAsync: () => Task.FromResult(false),
                ensureProcessesClosedAsync: _ =>
                {
                    processChecks++;
                    return Task.FromResult(true);
                });
        }

        var submit = await coordinator.SubmitAsync(
            title: "Удаление Firefox",
            operation: "apps:uninstall",
            captureSnapshot: () => "Vendor.Firefox",
            getTargetIds: id => new[] { id },
            unifiedHandler: UnifiedUninstallAsync);

        if (startBusy)
        {
            Assert.Equal(QueuedSubmitStatus.Queued, submit.Status);
            Assert.Equal(0, handlerCalls);
            Assert.Equal(0, confirmPrompts);
            Assert.Equal(0, executorCalls);

            busy = false;
            int drained = await coordinator.DrainAllAsync();
            Assert.Equal(1, drained);
        }
        else
        {
            Assert.Equal(QueuedSubmitStatus.StartedImmediately, submit.Status);
            Assert.Equal(QueuedActionOutcome.Executed, submit.ImmediateOutcome);
        }

        Assert.Equal(1, handlerCalls);
        Assert.Equal(1, applicabilityChecks);
        Assert.Equal(1, confirmPrompts);
        Assert.Equal(1, processChecks);
        Assert.Equal(1, executorCalls);
        Assert.Equal(new[] { "Vendor.Firefox" }, executedTargets);
    }

    [Theory]
    [InlineData(false)] // immediate decline
    [InlineData(true)]  // queued decline (wasQueued must NOT bypass confirmation!)
    public async Task UnifiedUninstallHandler_UserDeclines_CallsExecutorZeroTimes(bool startBusy)
    {
        bool busy = startBusy;
        var coordinator = new QueuedActionCoordinator(isBusy: () => busy);

        int applicabilityChecks = 0;
        int confirmPrompts = 0;
        int processChecks = 0;
        int executorCalls = 0;
        QueuedActionOutcome? lastOutcome = null;

        async Task<QueuedActionOutcome> UnifiedUninstallAsync(string targetId)
        {
            var outcome = await TaskQueue.ExecuteGuardedAsync(
                targetId,
                isApplicableAsync: _ => { applicabilityChecks++; return Task.FromResult(true); },
                confirmAsync: _ => { confirmPrompts++; return Task.FromResult(false); },
                executeAsync: _ => { executorCalls++; return Task.CompletedTask; },
                isBlockedByWindowsAsync: () => Task.FromResult(false),
                ensureProcessesClosedAsync: _ => { processChecks++; return Task.FromResult(true); });
            lastOutcome = outcome;
            return outcome;
        }

        var submit = await coordinator.SubmitAsync(
            title: "Удаление 7-Zip",
            operation: "uninstall:app",
            captureSnapshot: () => "7zip.7zip",
            getTargetIds: id => new[] { id },
            unifiedHandler: UnifiedUninstallAsync);

        if (startBusy)
        {
            Assert.Equal(QueuedSubmitStatus.Queued, submit.Status);
            busy = false;
            Assert.Equal(1, await coordinator.DrainAllAsync());
        }
        else
        {
            Assert.Equal(QueuedSubmitStatus.StartedImmediately, submit.Status);
        }

        Assert.Equal(QueuedActionOutcome.Declined, lastOutcome);
        Assert.Equal(1, applicabilityChecks);
        Assert.Equal(1, confirmPrompts);
        Assert.Equal(0, processChecks);
        Assert.Equal(0, executorCalls);
    }

    [Fact]
    public async Task QueuedUninstall_NotApplicableAtExecutionTime_SkipsConfirmAndCallsExecutorZeroTimes()
    {
        bool busy = true;
        var coordinator = new QueuedActionCoordinator(isBusy: () => busy);
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Vendor.AppA" };

        int applicabilityChecks = 0;
        int confirmPrompts = 0;
        int executorCalls = 0;
        int notApplicableCallbacks = 0;
        QueuedActionOutcome? outcome = null;

        var submit = await coordinator.SubmitAsync(
            title: "Удаление AppA",
            operation: "uninstall:app",
            captureSnapshot: () => "Vendor.AppA",
            getTargetIds: id => new[] { id },
            unifiedHandler: async id =>
            {
                outcome = await TaskQueue.ExecuteGuardedAsync(
                    id,
                    isApplicableAsync: x => { applicabilityChecks++; return Task.FromResult(installed.Contains(x)); },
                    confirmAsync: _ => { confirmPrompts++; return Task.FromResult(true); },
                    executeAsync: _ => { executorCalls++; return Task.CompletedTask; },
                    onNotApplicableAsync: _ => { notApplicableCallbacks++; return Task.CompletedTask; });
                return outcome.Value;
            });

        Assert.Equal(QueuedSubmitStatus.Queued, submit.Status);

        // AppA gets uninstalled by an earlier task or externally before this queued item executes.
        installed.Remove("Vendor.AppA");
        busy = false;

        Assert.Equal(1, await coordinator.DrainAllAsync());
        Assert.Equal(QueuedActionOutcome.NotApplicable, outcome);
        Assert.Equal(1, applicabilityChecks);
        Assert.Equal(1, notApplicableCallbacks);
        Assert.Equal(0, confirmPrompts);
        Assert.Equal(0, executorCalls);
    }

    [Fact]
    public async Task GuardedExecution_PreservesSeparateWindowsBusyAndRunningProcessChecks()
    {
        int applicabilityChecks = 0;
        int confirmPrompts = 0;
        int processChecks = 0;
        int executorCalls = 0;

        // 1. Blocked by Windows installer state -> exits before applicability, confirm, or executor.
        var winBlocked = await TaskQueue.ExecuteGuardedAsync(
            "Vendor.App",
            isApplicableAsync: _ => { applicabilityChecks++; return Task.FromResult(true); },
            confirmAsync: _ => { confirmPrompts++; return Task.FromResult(true); },
            executeAsync: _ => { executorCalls++; return Task.CompletedTask; },
            isBlockedByWindowsAsync: () => Task.FromResult(true),
            ensureProcessesClosedAsync: _ => { processChecks++; return Task.FromResult(true); });

        Assert.Equal(QueuedActionOutcome.BlockedByWindows, winBlocked);
        Assert.Equal(0, applicabilityChecks);
        Assert.Equal(0, confirmPrompts);
        Assert.Equal(0, processChecks);
        Assert.Equal(0, executorCalls);

        // 2. Running process close declined -> confirm ran, process check ran, executor called 0 times.
        var procDeclined = await TaskQueue.ExecuteGuardedAsync(
            "Vendor.App",
            isApplicableAsync: _ => { applicabilityChecks++; return Task.FromResult(true); },
            confirmAsync: _ => { confirmPrompts++; return Task.FromResult(true); },
            executeAsync: _ => { executorCalls++; return Task.CompletedTask; },
            isBlockedByWindowsAsync: () => Task.FromResult(false),
            ensureProcessesClosedAsync: _ => { processChecks++; return Task.FromResult(false); });

        Assert.Equal(QueuedActionOutcome.ProcessesNotClosed, procDeclined);
        Assert.Equal(1, applicabilityChecks);
        Assert.Equal(1, confirmPrompts);
        Assert.Equal(1, processChecks);
        Assert.Equal(0, executorCalls);
    }

    [Fact]
    public async Task Queue_KeepsDistinctAAndB_RejectsDuplicateA_AndPreservesSnapshotWhenSelectionMutates()
    {
        bool busy = true;
        var coordinator = new QueuedActionCoordinator(isBusy: () => busy);

        // Mutable UI checkbox selection and option state.
        var uiSelectedCheckboxes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "App.A1", "App.A2" };
        bool uiScanLeftovers = true;

        var executedRequests = new List<BatchUninstallRequest>();

        Task<QueuedActionOutcome> HandlerAsync(BatchUninstallRequest snapshot) =>
            TaskQueue.ExecuteGuardedAsync(
                snapshot,
                isApplicableAsync: req => Task.FromResult(req.TargetIds.Count > 0),
                confirmAsync: _ => Task.FromResult(true),
                executeAsync: req =>
                {
                    executedRequests.Add(req);
                    return Task.CompletedTask;
                });

        BatchUninstallRequest CaptureSelection() =>
            new(uiSelectedCheckboxes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(), uiScanLeftovers);

        // 1. Enqueue request A while busy.
        var submitA = await coordinator.SubmitAsync(
            "Удаление A",
            "apps:uninstall",
            CaptureSelection,
            req => req.TargetIds,
            HandlerAsync);
        Assert.Equal(QueuedSubmitStatus.Queued, submitA.Status);
        Assert.Equal(1, submitA.Position);

        // 2. Duplicate of A (same IDs in different case/order) is rejected.
        uiSelectedCheckboxes.Clear();
        uiSelectedCheckboxes.Add("app.a2");
        uiSelectedCheckboxes.Add("APP.A1");
        var dupA = await coordinator.SubmitAsync(
            "Удаление A (повтор)",
            "apps:uninstall",
            CaptureSelection,
            req => req.TargetIds,
            HandlerAsync);
        Assert.Equal(QueuedSubmitStatus.Duplicate, dupA.Status);
        Assert.Equal(1, coordinator.Queue.Count);

        // 3. Different operation on the same target IDs is NOT a duplicate and stays in queue.
        var installSameIds = await coordinator.SubmitAsync(
            "Установка A",
            "apps:install",
            CaptureSelection,
            req => req.TargetIds,
            HandlerAsync);
        Assert.Equal(QueuedSubmitStatus.Queued, installSameIds.Status);
        Assert.Equal(2, coordinator.Queue.Count);

        // 4. User changes UI checkboxes and parameters to B and enqueues request B -> distinct from A, stays in queue.
        uiSelectedCheckboxes.Clear();
        uiSelectedCheckboxes.Add("App.B1");
        uiScanLeftovers = false;
        var submitB = await coordinator.SubmitAsync(
            "Удаление B",
            "apps:uninstall",
            CaptureSelection,
            req => req.TargetIds,
            HandlerAsync);
        Assert.Equal(QueuedSubmitStatus.Queued, submitB.Status);
        Assert.Equal(3, submitB.Position);
        Assert.Equal(3, coordinator.Queue.Count);

        // 5. User mutates UI checkboxes again BEFORE the queue drains.
        uiSelectedCheckboxes.Clear();
        uiSelectedCheckboxes.Add("App.UnrelatedZ");
        uiScanLeftovers = true;

        busy = false;
        int drained = await coordinator.DrainAllAsync();
        Assert.Equal(3, drained);
        Assert.Equal(3, executedRequests.Count);

        // Request A executed with its exact enqueue-time snapshot, unaffected by later checkbox edits.
        Assert.Equal(new[] { "App.A1", "App.A2" }, executedRequests[0].TargetIds);
        Assert.True(executedRequests[0].ScanLeftovers);

        // Install request on same IDs executed second in FIFO order.
        Assert.Equal(new[] { "app.a1", "app.a2" }, executedRequests[1].TargetIds.Select(x => x.ToLowerInvariant()));

        // Request B executed third with its own enqueue-time snapshot.
        Assert.Equal(new[] { "App.B1" }, executedRequests[2].TargetIds);
        Assert.False(executedRequests[2].ScanLeftovers);
    }
}
