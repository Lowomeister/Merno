// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Deterministic stop-token tests for Apps.RunRuntimeBatchAsync:
/// verifies cancellation checked after await isStillNeededAsync and right before starting the installer,
/// no interruption of an already-started installer, and complete independence of subsequent runs.
/// </summary>
public class AuditRuntimeStopTests
{
    private static AppItem MakeRuntime(string name, string wingetId) =>
        new()
        {
            name = name,
            winget = wingetId,
            rec = true
        };

    [Fact]
    public async Task RunRuntimeBatch_StopClickedDuringBCheck_InstallsOnlyA_NeverStartsBOrC_AndNextRunIsIndependent()
    {
        var compA = MakeRuntime("Runtime A", "Vendor.RuntimeA");
        var compB = MakeRuntime("Runtime B", "Vendor.RuntimeB");
        var compC = MakeRuntime("Runtime C", "Vendor.RuntimeC");
        var batch = new[] { compA, compB, compC };

        using var run1Cts = new CancellationTokenSource();
        var bCheckEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBCheck = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var checkedApps = new List<string>();
        var startedApps = new List<string>();
        var installedApps = new List<string>();
        var completedCallbacks = new List<string>();
        var visualStates = new Dictionary<int, (Apps.RuntimeQueueVisualState State, string? Note)>();

        Task<Apps.RuntimeBatchInstallSummary> run1Task = Apps.RunRuntimeBatchAsync(
            batch,
            isStillNeededAsync: async app =>
            {
                checkedApps.Add(app.name);
                if (app == compB)
                {
                    bCheckEntered.TrySetResult();
                    return await releaseBCheck.Task;
                }
                return true;
            },
            canAutoInstall: _ => true,
            installOneAsync: (_, app) =>
            {
                installedApps.Add(app.name);
                return Task.FromResult<(bool Ran, bool Ok, string? Message)>((true, true, null));
            },
            isStopRequested: () => run1Cts.IsCancellationRequested,
            onItemVisualState: (idx, state, note) => visualStates[idx] = (state, note),
            onItemStarting: (_, app) => startedApps.Add(app.name),
            onItemInstalled: app => completedCallbacks.Add(app.name),
            stop: run1Cts.Token);

        // Wait until A has finished and B's availability check is paused mid-flight.
        await bCheckEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "Runtime A" }, installedApps);

        // User clicks "Stop" while B's check is in progress, then the check returns true ("needs install").
        run1Cts.Cancel();
        releaseBCheck.SetResult(true);

        var summary1 = await run1Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Only A was started and installed; B and C were never started.
        Assert.Equal(new[] { "Runtime A", "Runtime B" }, checkedApps);
        Assert.Equal(new[] { "Runtime A" }, startedApps);
        Assert.Equal(new[] { "Runtime A" }, installedApps);
        Assert.Equal(new[] { "Runtime A" }, completedCallbacks);

        Assert.Equal(1, summary1.InstalledCount);
        Assert.Equal(2, summary1.NotStartedCount);
        Assert.Equal(0, summary1.FailedCount);
        Assert.Equal(0, summary1.SkippedCount);
        Assert.False(summary1.IsGreenSuccess);
        Assert.Equal("Warn", summary1.NoteBrushKey);

        Assert.Equal(Apps.RuntimeItemInstallState.Installed, summary1.Items[0].State);
        Assert.Equal(Apps.RuntimeQueueVisualState.Done, visualStates[0].State);

        Assert.Equal(Apps.RuntimeItemInstallState.NotStarted, summary1.Items[1].State);
        Assert.Equal(Apps.RuntimeQueueVisualState.Wait, visualStates[1].State);
        Assert.Equal("остановлено", visualStates[1].Note);

        Assert.Equal(Apps.RuntimeItemInstallState.NotStarted, summary1.Items[2].State);
        Assert.Equal(Apps.RuntimeQueueVisualState.Wait, visualStates[2].State);
        Assert.Equal("остановлено", visualStates[2].Note);

        // Next batch run with its own fresh token is completely independent of run1Cts.
        using var run2Cts = new CancellationTokenSource();
        var run2Installed = new List<string>();
        var summary2 = await Apps.RunRuntimeBatchAsync(
            batch,
            isStillNeededAsync: _ => Task.FromResult(true),
            canAutoInstall: _ => true,
            installOneAsync: (_, app) =>
            {
                run2Installed.Add(app.name);
                return Task.FromResult<(bool Ran, bool Ok, string? Message)>((true, true, null));
            },
            isStopRequested: () => run2Cts.IsCancellationRequested,
            stop: run2Cts.Token);

        Assert.True(run1Cts.IsCancellationRequested);
        Assert.Equal(new[] { "Runtime A", "Runtime B", "Runtime C" }, run2Installed);
        Assert.Equal(3, summary2.InstalledCount);
        Assert.Equal(0, summary2.NotStartedCount);
        Assert.True(summary2.IsGreenSuccess);
        Assert.Equal("Ok", summary2.NoteBrushKey);
    }

    [Fact]
    public async Task RunRuntimeBatch_StopClickedWhileAIsInstalling_LetsAFinishWithoutInterruption_SkipsBAndC()
    {
        var compA = MakeRuntime("Runtime A", "Vendor.RuntimeA");
        var compB = MakeRuntime("Runtime B", "Vendor.RuntimeB");
        var compC = MakeRuntime("Runtime C", "Vendor.RuntimeC");

        using var cts = new CancellationTokenSource();
        var aInstallEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseAInstall = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var checkedApps = new List<string>();
        var startedApps = new List<string>();
        var finishedApps = new List<string>();

        var runTask = Apps.RunRuntimeBatchAsync(
            new[] { compA, compB, compC },
            isStillNeededAsync: app =>
            {
                checkedApps.Add(app.name);
                return Task.FromResult(true);
            },
            canAutoInstall: _ => true,
            installOneAsync: async (_, app) =>
            {
                startedApps.Add(app.name);
                if (app == compA)
                {
                    aInstallEntered.TrySetResult();
                    await releaseAInstall.Task;
                }
                finishedApps.Add(app.name);
                return (true, true, null);
            },
            isStopRequested: () => cts.IsCancellationRequested,
            stop: cts.Token);

        await aInstallEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Stop requested while A's installer is already running: A must NOT be interrupted.
        cts.Cancel();
        Assert.False(runTask.IsCompleted);

        releaseAInstall.SetResult();
        var summary = await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { "Runtime A" }, checkedApps);
        Assert.Equal(new[] { "Runtime A" }, startedApps);
        Assert.Equal(new[] { "Runtime A" }, finishedApps);
        Assert.Equal(1, summary.InstalledCount);
        Assert.Equal(2, summary.NotStartedCount);
        Assert.Equal(Apps.RuntimeItemInstallState.Installed, summary.Items[0].State);
        Assert.Equal(Apps.RuntimeItemInstallState.NotStarted, summary.Items[1].State);
        Assert.Equal(Apps.RuntimeItemInstallState.NotStarted, summary.Items[2].State);
    }

    [Fact]
    public async Task RunRuntimeBatch_StopFlagSetAfterCheckBeforeInstall_PreventsStartingBAndC()
    {
        var compA = MakeRuntime("Runtime A", "Vendor.RuntimeA");
        var compB = MakeRuntime("Runtime B", "Vendor.RuntimeB");
        var compC = MakeRuntime("Runtime C", "Vendor.RuntimeC");

        bool stopFlag = false;
        var installed = new List<string>();

        var summary = await Apps.RunRuntimeBatchAsync(
            new[] { compA, compB, compC },
            isStillNeededAsync: app =>
            {
                if (app == compB)
                    stopFlag = true; // stop toggled during B check, before install starts
                return Task.FromResult(true);
            },
            canAutoInstall: _ => true,
            installOneAsync: (_, app) =>
            {
                installed.Add(app.name);
                return Task.FromResult<(bool, bool, string?)>((true, true, null));
            },
            isStopRequested: () => stopFlag);

        Assert.Equal(new[] { "Runtime A" }, installed);
        Assert.Equal(1, summary.InstalledCount);
        Assert.Equal(2, summary.NotStartedCount);
        Assert.False(summary.IsGreenSuccess);
    }
}
