// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;
using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Behavioral tests for:
/// - Item 4: Upgrade batch accounting (stop after A, unverified scan, identical display names with distinct IDs)
///   and runtime component installation status honesty (no green success for errors, skips, or unstarted items).
/// - Item 5: WingetUpdateCoordinator lazy description loading (visibility gating, <= 2 concurrency on 30 packages,
///   (Id, Version) coalescing, cancellation & stale discard on page switch, success-only caching & retry,
///   and shared in-flight update list across fast Home -> Updates transitions).
/// </summary>
public class AuditUpgradesWingetTests
{
    // =========================================================================
    // ITEM 4: UpgradeBatchRunner
    // =========================================================================

    [Fact]
    public void UpgradeBatch_StopAfterAInABC_KeepsBAndCAvailableAndNotInUpdStuck()
    {
        var pkgA = new Apps.WingetUpdate("Alpha", "Vendor.Alpha", "1.0", "2.0");
        var pkgB = new Apps.WingetUpdate("Beta", "Vendor.Beta", "1.0", "2.0");
        var pkgC = new Apps.WingetUpdate("Gamma", "Vendor.Gamma", "1.0", "2.0");

        var stuckMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool stopRequested = false;
        var upgradedIds = new List<string>();

        var result = UpgradeBatchRunner.Run(
            new[] { pkgA, pkgB, pkgC },
            upgradeOne: u =>
            {
                upgradedIds.Add(u.Id);
                stopRequested = true; // stop after A completes
                return true;
            },
            isStopRequested: () => stopRequested,
            // Post-scan shows A upgraded (gone), while B and C are still available at 1.0 -> 2.0.
            verifyPostUpdates: () => new List<Apps.WingetUpdate> { pkgB, pkgC },
            stuckMap: stuckMap);

        Assert.Equal(new[] { "Vendor.Alpha" }, upgradedIds);
        Assert.Single(result.Started);
        Assert.Equal("Vendor.Alpha", result.Started[0].Id);
        Assert.Single(result.VerifiedSucceeded);
        Assert.Empty(result.Failed);
        Assert.Empty(result.Stuck);
        Assert.Equal(new[] { "Vendor.Beta", "Vendor.Gamma" }, result.NotStarted.Select(x => x.Id));

        // B and C MUST remain available and MUST NOT be added to UpdStuck.
        Assert.Empty(stuckMap);
        Assert.False(result.StuckMapChanged);
        var filtered = Apps.FilterUpdates(result.PostUpdates, stuckMap, null, null);
        Assert.Equal(new[] { "Vendor.Beta", "Vendor.Gamma" }, filtered.Available.Select(x => x.Id));
        Assert.Empty(filtered.Stuck);

        // Counters, status line, and log must agree and must NOT report full success.
        Assert.False(result.IsFullSuccess);
        Assert.True(result.VerificationAvailable);
        Assert.Equal(result.Ordered.Count, result.Started.Count + result.NotStarted.Count);
        Assert.Contains("1 из 3", result.StatusText);
        Assert.Contains("Beta", result.StatusText);
        Assert.Contains("Gamma", result.StatusText);
        Assert.Contains("1 из 3", result.LogSummary);
        Assert.Contains("Beta", result.LogSummary);
        Assert.Contains("Gamma", result.LogSummary);
    }

    [Fact]
    public void UpgradeBatch_WhenPostVerificationUnavailable_ReportsUnverifiedAndNotFullSuccess()
    {
        var pkgA = new Apps.WingetUpdate("AppA", "Vendor.AppA", "1.0", "2.0");
        var pkgB = new Apps.WingetUpdate("AppB", "Vendor.AppB", "3.0", "4.0");
        var stuckMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var nullScanResult = UpgradeBatchRunner.Run(
            new[] { pkgA, pkgB },
            upgradeOne: _ => true,
            isStopRequested: () => false,
            verifyPostUpdates: () => null,
            stuckMap: stuckMap);

        Assert.False(nullScanResult.VerificationAvailable);
        Assert.False(nullScanResult.IsFullSuccess);
        Assert.Equal(2, nullScanResult.Started.Count);
        Assert.Equal(2, nullScanResult.UnverifiedSucceeded.Count);
        Assert.Empty(nullScanResult.VerifiedSucceeded);
        Assert.Empty(nullScanResult.Stuck);
        Assert.Empty(stuckMap);
        Assert.Contains("проверить", nullScanResult.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Программы обновлены", nullScanResult.StatusText);
        Assert.Contains("Проверка версий недоступна", nullScanResult.LogSummary);

        // Throwing verification provider must be handled identically (never declared full success).
        var throwingScanResult = UpgradeBatchRunner.Run(
            new[] { pkgA },
            upgradeOne: _ => true,
            isStopRequested: () => false,
            verifyPostUpdates: () => throw new InvalidOperationException("winget failed"),
            stuckMap: stuckMap);

        Assert.False(throwingScanResult.VerificationAvailable);
        Assert.False(throwingScanResult.IsFullSuccess);
        Assert.Single(throwingScanResult.UnverifiedSucceeded);
        Assert.Contains("проверить", throwingScanResult.StatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UpgradeBatch_IdenticalDisplayNamesWithDifferentIds_TrackedDistinctlyById()
    {
        var py311 = new Apps.WingetUpdate("Python", "Python.Python.3.11", "3.11.8", "3.11.9");
        var py312 = new Apps.WingetUpdate("Python", "Python.Python.3.12", "3.12.4", "3.12.5");
        var py313 = new Apps.WingetUpdate("Python", "Python.Python.3.13", "3.13.0", "3.13.1");

        var stuckMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var result = UpgradeBatchRunner.Run(
            new[] { py311, py312, py313 },
            upgradeOne: u => !string.Equals(u.Id, "Python.Python.3.11", StringComparison.OrdinalIgnoreCase),
            isStopRequested: () => false,
            // 3.11 failed (still listed), 3.12 returned ok but stayed at 3.12.4 (stuck), 3.13 upgraded (gone).
            verifyPostUpdates: () => new List<Apps.WingetUpdate> { py311, py312 },
            stuckMap: stuckMap);

        Assert.Equal(3, result.Started.Count);
        Assert.Equal(new[] { "Python.Python.3.11" }, result.Failed.Select(x => x.Id));
        Assert.Equal(new[] { "Python.Python.3.12" }, result.Stuck.Select(x => x.Id));
        Assert.Equal(new[] { "Python.Python.3.13" }, result.VerifiedSucceeded.Select(x => x.Id));
        Assert.Empty(result.NotStarted);
        Assert.False(result.IsFullSuccess);

        // Only 3.12 is stuck (NOT 3.11 which failed, and NOT 3.13 which succeeded).
        Assert.Single(stuckMap);
        Assert.Equal("3.12.4", stuckMap["Python.Python.3.12"]);

        // Status and log disambiguate identical display names using their package IDs.
        Assert.Contains("Python (Python.Python.3.11)", result.StatusText);
        Assert.Contains("Python (Python.Python.3.12)", result.StatusText);
        Assert.Contains("Python (Python.Python.3.11)", result.LogSummary);
        Assert.Contains("Python (Python.Python.3.12)", result.LogSummary);
    }

    [Fact]
    public void UpgradeBatch_PreviouslyStuckPackageThatSucceeds_RemovedFromUpdStuck()
    {
        var pkg = new Apps.WingetUpdate("ChatGPT", "OpenAI.ChatGPT", "1.0.0", "1.1.0");
        var stuckMap = new Dictionary<string, string> { ["openai.chatgpt"] = "1.0.0" };

        var result = UpgradeBatchRunner.Run(
            new[] { pkg },
            upgradeOne: _ => true,
            isStopRequested: () => false,
            verifyPostUpdates: () => new List<Apps.WingetUpdate>(),
            stuckMap: stuckMap);

        Assert.True(result.IsFullSuccess);
        Assert.True(result.StuckMapChanged);
        Assert.Empty(stuckMap);
        Assert.Equal("Обновлено: ChatGPT", result.StatusText);
    }

    [Fact]
    public void UpgradeBatch_RunItems_UnverifiedHaltsRemainingAndSkippedIsNotStuck()
    {
        var a = new Apps.WingetUpdate("App A", "Vendor.A", "1.0", "2.0");
        var b = new Apps.WingetUpdate("App B", "Vendor.B", "1.0", "2.0");
        var started = new List<string>();
        var states = new List<(int Index, QState State)>();

        var result = UpgradeBatchRunner.RunItems(
            new[] { a, b },
            upgradeItem: u => { started.Add(u.Id); return QState.Unverified; },
            isStopRequested: () => false,
            verifyPostUpdates: () => throw new InvalidOperationException("must not run verify on unverified timeout"),
            onItemState: (i, _, st, _) => states.Add((i, st)));

        Assert.Equal(new[] { "Vendor.A" }, started);
        Assert.True(result.InstallerMayBeRunning);
        Assert.False(result.IsFullSuccess);
        Assert.True(result.IsErrorStatus);
        Assert.Contains((0, QState.Unverified), states);
        Assert.Contains((1, QState.Skipped), states);

        var skippedResult = UpgradeBatchRunner.RunItems(
            new[] { a },
            upgradeItem: _ => QState.Skipped,
            isStopRequested: () => false,
            verifyPostUpdates: () => new List<Apps.WingetUpdate> { a });

        Assert.True(skippedResult.IsFullSuccess);
        Assert.Empty(skippedResult.Stuck);
        Assert.Equal(UpgradeItemOutcome.Skipped, skippedResult.Items[0].Outcome);

        var uiStates = new List<QState>();
        var verifyingResult = UpgradeBatchRunner.RunItems(
            new[] { a },
            upgradeItem: _ => QState.Verifying,
            isStopRequested: () => false,
            verifyPostUpdates: () => new List<Apps.WingetUpdate>(),
            onItemState: (_, _, st, _) => uiStates.Add(st));

        Assert.True(verifyingResult.IsFullSuccess);
        Assert.Equal(new[] { QState.Verifying }, uiStates);
    }

    // =========================================================================
    // ITEM 4: Runtime Component Installation Statuses
    // =========================================================================

    [Fact]
    public async Task RuntimeBatch_ErrorsSkipsAndUnstartedItems_NeverGetGreenSuccessStatus()
    {
        var appOk = new AppItem { name = "VC++ 2022", winget = "Microsoft.VCRedist.2015+.x64", rec = true };
        var appManualSkip = new AppItem { name = "Manual Tool", winget = null, rec = true };
        var appAlreadySkip = new AppItem { name = "DirectX", winget = "Microsoft.DirectX", rec = true };
        var appFail = new AppItem { name = "Java 21", winget = "EclipseAdoptium.Temurin.21.JRE", rec = true };
        var appStopped = new AppItem { name = "OpenAL", winget = "OpenAL.OpenAL", rec = true };

        var snapshot = new[] { appOk, appManualSkip, appAlreadySkip, appFail, appStopped };
        bool stop = false;
        var visualStates = new Dictionary<int, Apps.RuntimeQueueVisualState>();
        var installedCallbacks = new List<string>();

        var summary = await Apps.RunRuntimeBatchAsync(
            snapshot,
            isStillNeededAsync: app => Task.FromResult(app != appAlreadySkip),
            canAutoInstall: app => !string.IsNullOrWhiteSpace(app.winget),
            installOneAsync: (_, app) =>
            {
                if (app == appOk) return Task.FromResult<(bool, bool, string?)>((true, true, null));
                stop = true; // stop after appFail fails
                return Task.FromResult<(bool, bool, string?)>((true, false, "код 1603"));
            },
            isStopRequested: () => stop,
            onItemVisualState: (idx, state, _) => visualStates[idx] = state,
            onItemInstalled: app => installedCallbacks.Add(app.name));

        // Item 0: Installed -> ONLY item with green Done state.
        Assert.Equal(Apps.RuntimeItemInstallState.Installed, summary.Items[0].State);
        Assert.Equal(Apps.RuntimeQueueVisualState.Done, summary.Items[0].QueueVisualState);
        Assert.True(summary.Items[0].IsGreenSuccess);
        Assert.Equal(Apps.RuntimeQueueVisualState.Done, visualStates[0]);
        Assert.Equal(new[] { "VC++ 2022" }, installedCallbacks);

        // Item 1: Skipped (manual only) -> Wait, NOT Done, NOT green.
        Assert.Equal(Apps.RuntimeItemInstallState.Skipped, summary.Items[1].State);
        Assert.Equal(Apps.RuntimeQueueVisualState.Wait, summary.Items[1].QueueVisualState);
        Assert.False(summary.Items[1].IsGreenSuccess);
        Assert.Equal(Apps.RuntimeQueueVisualState.Wait, visualStates[1]);

        // Item 2: Skipped (already installed) -> Wait, NOT Done, NOT green.
        Assert.Equal(Apps.RuntimeItemInstallState.Skipped, summary.Items[2].State);
        Assert.Equal(Apps.RuntimeQueueVisualState.Wait, summary.Items[2].QueueVisualState);
        Assert.False(summary.Items[2].IsGreenSuccess);
        Assert.Equal(Apps.RuntimeQueueVisualState.Wait, visualStates[2]);

        // Item 3: Failed -> Fail, NOT Done, NOT green.
        Assert.Equal(Apps.RuntimeItemInstallState.Failed, summary.Items[3].State);
        Assert.Equal(Apps.RuntimeQueueVisualState.Fail, summary.Items[3].QueueVisualState);
        Assert.False(summary.Items[3].IsGreenSuccess);
        Assert.Equal(Apps.RuntimeQueueVisualState.Fail, visualStates[3]);

        // Item 4: NotStarted (stopped) -> Wait, NOT Done, NOT green.
        Assert.Equal(Apps.RuntimeItemInstallState.NotStarted, summary.Items[4].State);
        Assert.Equal(Apps.RuntimeQueueVisualState.Wait, summary.Items[4].QueueVisualState);
        Assert.False(summary.Items[4].IsGreenSuccess);
        Assert.Equal(Apps.RuntimeQueueVisualState.Wait, visualStates[4]);

        // Batch summary is NOT green.
        Assert.False(summary.IsGreenSuccess);
        Assert.Equal("Bad", summary.NoteBrushKey);
        Assert.True(summary.IsErrorStatus);
        Assert.Equal(1, summary.InstalledCount);
        Assert.Equal(2, summary.SkippedCount);
        Assert.Equal(1, summary.FailedCount);
        Assert.Equal(1, summary.NotStartedCount);
    }

    [Fact]
    public async Task RuntimeBatch_StoppedWithoutErrorsAndAllSkipped_NeverGreen_FullSuccessIsGreen()
    {
        var a = new AppItem { name = "Comp A", winget = "Vendor.CompA", rec = true };
        var b = new AppItem { name = "Comp B", winget = "Vendor.CompB", rec = true };

        // Case 1: Stopped after Comp A succeeds -> NOT green.
        bool stopAfterFirst = false;
        var stoppedSummary = await Apps.RunRuntimeBatchAsync(
            new[] { a, b },
            isStillNeededAsync: _ => Task.FromResult(true),
            canAutoInstall: _ => true,
            installOneAsync: (_, _) => { stopAfterFirst = true; return Task.FromResult<(bool, bool, string?)>((true, true, null)); },
            isStopRequested: () => stopAfterFirst);

        Assert.False(stoppedSummary.IsGreenSuccess);
        Assert.Equal("Warn", stoppedSummary.NoteBrushKey);
        Assert.Equal(Apps.RuntimeQueueVisualState.Done, stoppedSummary.Items[0].QueueVisualState);
        Assert.Equal(Apps.RuntimeQueueVisualState.Wait, stoppedSummary.Items[1].QueueVisualState);
        Assert.False(stoppedSummary.Items[1].IsGreenSuccess);
        Assert.Contains("остановлена", stoppedSummary.NoteText, StringComparison.OrdinalIgnoreCase);

        // Case 2: All skipped -> NOT green.
        var skippedSummary = await Apps.RunRuntimeBatchAsync(
            new[] { a, b },
            isStillNeededAsync: _ => Task.FromResult(false),
            canAutoInstall: _ => true,
            installOneAsync: (_, _) => Task.FromResult<(bool, bool, string?)>((true, true, null)),
            isStopRequested: () => false);

        Assert.False(skippedSummary.IsGreenSuccess);
        Assert.Equal("Warn", skippedSummary.NoteBrushKey);
        Assert.All(skippedSummary.Items, item =>
        {
            Assert.False(item.IsGreenSuccess);
            Assert.NotEqual(Apps.RuntimeQueueVisualState.Done, item.QueueVisualState);
        });

        // Case 3: All installed -> green success.
        var okSummary = await Apps.RunRuntimeBatchAsync(
            new[] { a, b },
            isStillNeededAsync: _ => Task.FromResult(true),
            canAutoInstall: _ => true,
            installOneAsync: (_, _) => Task.FromResult<(bool, bool, string?)>((true, true, null)),
            isStopRequested: () => false);

        Assert.True(okSummary.IsGreenSuccess);
        Assert.Equal("Ok", okSummary.NoteBrushKey);
        Assert.All(okSummary.Items, item =>
        {
            Assert.True(item.IsGreenSuccess);
            Assert.Equal(Apps.RuntimeQueueVisualState.Done, item.QueueVisualState);
        });
    }

    // =========================================================================
    // ITEM 5: WingetUpdateCoordinator (Lazy Descriptions & Shared Update List)
    // =========================================================================

    private static List<Apps.WingetUpdate> MakePackages(int count) =>
        Enumerable.Range(1, count)
            .Select(i => new Apps.WingetUpdate($"Package {i}", $"Vendor.Pkg{i:D2}", "1.0.0", $"2.0.{i}"))
            .ToList();

    [Fact]
    public async Task Coordinator_WhenUpdatesViewHidden_IssuesZeroDescriptionRequestsFor30Packages()
    {
        int descriptionCalls = 0;
        using var coordinator = new WingetUpdateCoordinator(
            fetchDescriptionAsync: async (id, ver, ct) =>
            {
                Interlocked.Increment(ref descriptionCalls);
                await Task.Delay(10, ct);
                return DescriptionFetchResult.Success($"Новое: {id} {ver}");
            });

        Assert.False(coordinator.IsUpdatesViewVisible);
        var packages = MakePackages(30);
        var delivered = new ConcurrentBag<string>();

        var outcomes = await Task.WhenAll(packages.Select(p =>
            coordinator.RequestDescriptionAsync(p.Id, p.To, text => delivered.Add(text))));

        Assert.Equal(0, descriptionCalls);
        Assert.Empty(delivered);
        Assert.All(outcomes, o => Assert.False(o.Applied));
    }

    [Fact]
    public async Task Coordinator_WhenUpdatesViewVisible_CapsConcurrencyAtThreeAcross30Packages()
    {
        int active = 0;
        int peakActive = 0;
        int totalCalls = 0;

        using var coordinator = new WingetUpdateCoordinator(
            fetchDescriptionAsync: async (id, ver, ct) =>
            {
                Interlocked.Increment(ref totalCalls);
                int now = Interlocked.Increment(ref active);
                int prev;
                while (now > (prev = Volatile.Read(ref peakActive)))
                    Interlocked.CompareExchange(ref peakActive, now, prev);

                try
                {
                    await Task.Delay(20, ct);
                    return DescriptionFetchResult.Success($"Новое: {id} {ver}");
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            });

        coordinator.SetUpdatesViewVisible(true);
        var packages = MakePackages(30);
        var delivered = new ConcurrentBag<string>();

        var outcomes = await Task.WhenAll(packages.Select(p =>
            coordinator.RequestDescriptionAsync(p.Id, p.To, text => delivered.Add(text))));

        Assert.Equal(30, totalCalls);
        Assert.InRange(peakActive, 1, 3);
        Assert.Equal(30, delivered.Count);
        Assert.All(outcomes, o =>
        {
            Assert.True(o.Applied);
            Assert.False(o.FromCache);
            Assert.False(string.IsNullOrWhiteSpace(o.Description));
        });
    }

    [Fact]
    public async Task Coordinator_CoalescesDuplicateIdAndVersionRequestsCaseInsensitively()
    {
        int fetchCalls = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new WingetUpdateCoordinator(
            fetchDescriptionAsync: async (id, ver, ct) =>
            {
                Interlocked.Increment(ref fetchCalls);
                await gate.Task.WaitAsync(ct);
                return DescriptionFetchResult.Success($"Новое: {id}@{ver}");
            });

        coordinator.SetUpdatesViewVisible(true);

        var t1 = coordinator.RequestDescriptionAsync("Vendor.App", "2.0.0");
        var t2 = coordinator.RequestDescriptionAsync("vendor.app", "2.0.0");
        var t3 = coordinator.RequestDescriptionAsync("VENDOR.APP", " 2.0.0 ");
        var t4 = coordinator.RequestDescriptionAsync("Vendor.App", "2.0.0");

        gate.SetResult();
        var results = await Task.WhenAll(t1, t2, t3, t4);

        Assert.Equal(1, fetchCalls);
        Assert.All(results, r =>
        {
            Assert.True(r.Applied);
            Assert.Equal("Новое: Vendor.App@2.0.0", r.Description);
        });

        // A different version for the same Id is a distinct key and triggers a new fetch.
        var newer = await coordinator.RequestDescriptionAsync("Vendor.App", "2.1.0");
        Assert.True(newer.Applied);
        Assert.Equal("Новое: Vendor.App@2.1.0", newer.Description);
        Assert.Equal(2, fetchCalls);
    }

    [Fact]
    public async Task Coordinator_SwitchingAwayCancelsPendingRequestsAndDiscardsStaleResponses()
    {
        int startedCount = 0;
        int cancelledCount = 0;
        int lateFinishedCount = 0;
        int cap = WingetUpdateCoordinator.DefaultMaxDescriptionConcurrency;
        var capStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allLateFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new WingetUpdateCoordinator(
            fetchDescriptionAsync: async (id, ver, ct) =>
            {
                int n = Interlocked.Increment(ref startedCount);
                using var reg = ct.Register(() => Interlocked.Increment(ref cancelledCount));
                if (n == cap)
                    capStarted.TrySetResult();

                // Intentionally wait for lateRelease (ignoring ct) to verify stale response discard even if winget returns late.
                await lateRelease.Task;
                try
                {
                    return DescriptionFetchResult.Success($"Новое: {id} {ver}");
                }
                finally
                {
                    if (Interlocked.Increment(ref lateFinishedCount) == cap)
                        allLateFinished.TrySetResult();
                }
            });

        coordinator.SetUpdatesViewVisible(true);
        var packages = MakePackages(30);
        int deliveredCallbacks = 0;

        var tasks = packages
            .Select(p => coordinator.RequestDescriptionAsync(p.Id, p.To, _ => Interlocked.Increment(ref deliveredCallbacks)))
            .ToArray();

        await capStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Switch away from Updates page while `cap` are active and the rest are waiting on the concurrency semaphore.
        coordinator.SetUpdatesViewVisible(false);

        var outcomes = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));

        // Let the non-cooperative fetchers finish late and verify their results are still discarded and not cached.
        lateRelease.SetResult();
        await allLateFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(20);

        Assert.Equal(cap, startedCount);
        Assert.Equal(cap, cancelledCount);
        Assert.Equal(0, deliveredCallbacks);
        Assert.All(outcomes, o => Assert.False(o.Applied));

        // Stale responses must NOT have been cached.
        foreach (var p in packages)
            Assert.False(coordinator.TryGetCachedDescription(p.Id, p.To, out _));
    }

    [Fact]
    public async Task Coordinator_CachesSuccesses_DoesNotCacheTransientFailuresAndAllowsRetry()
    {
        var callsById = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        using var coordinator = new WingetUpdateCoordinator(
            fetchDescriptionAsync: (id, ver, _) =>
            {
                int attempt = callsById.AddOrUpdate(id, 1, (_, c) => c + 1);
                if (string.Equals(id, "Vendor.Success", StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(DescriptionFetchResult.Success("Новое: тёмная тема"));
                if (string.Equals(id, "Vendor.EmptyNotes", StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(DescriptionFetchResult.Success(null));
                if (string.Equals(id, "Vendor.TransientFail", StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(attempt == 1
                        ? DescriptionFetchResult.Failure()
                        : DescriptionFetchResult.Success("Новое: загрузилось со второй попытки"));
                if (string.Equals(id, "Vendor.Throwing", StringComparison.OrdinalIgnoreCase))
                {
                    if (attempt == 1) throw new TimeoutException("transient timeout");
                    return Task.FromResult(DescriptionFetchResult.Success("Новое: восстановилось"));
                }
                return Task.FromResult(DescriptionFetchResult.Failure());
            });

        coordinator.SetUpdatesViewVisible(true);

        // 1. Successful non-empty description is cached.
        var ok1 = await coordinator.RequestDescriptionAsync("Vendor.Success", "1.0");
        var ok2 = await coordinator.RequestDescriptionAsync("vendor.success", "1.0");
        Assert.True(ok1.Applied && !ok1.FromCache);
        Assert.True(ok2.Applied && ok2.FromCache);
        Assert.Equal("Новое: тёмная тема", ok2.Description);
        Assert.Equal(1, callsById["Vendor.Success"]);

        // 2. Successful response with no notable release notes is also cached.
        var empty1 = await coordinator.RequestDescriptionAsync("Vendor.EmptyNotes", "1.0");
        var empty2 = await coordinator.RequestDescriptionAsync("Vendor.EmptyNotes", "1.0");
        Assert.True(empty1.Applied && !empty1.FromCache);
        Assert.Null(empty1.Description);
        Assert.True(empty2.Applied && empty2.FromCache);
        Assert.Equal(1, callsById["Vendor.EmptyNotes"]);

        // 3. Transient failure is NOT cached and succeeds on retry, then caches.
        var fail1 = await coordinator.RequestDescriptionAsync("Vendor.TransientFail", "1.0");
        Assert.False(fail1.Applied);
        Assert.False(coordinator.TryGetCachedDescription("Vendor.TransientFail", "1.0", out _));

        var retry2 = await coordinator.RequestDescriptionAsync("Vendor.TransientFail", "1.0");
        Assert.True(retry2.Applied && !retry2.FromCache);
        Assert.Equal("Новое: загрузилось со второй попытки", retry2.Description);

        var cached3 = await coordinator.RequestDescriptionAsync("Vendor.TransientFail", "1.0");
        Assert.True(cached3.Applied && cached3.FromCache);
        Assert.Equal(2, callsById["Vendor.TransientFail"]);

        // 4. Exception is NOT cached and succeeds on retry.
        var throw1 = await coordinator.RequestDescriptionAsync("Vendor.Throwing", "1.0");
        Assert.False(throw1.Applied);
        var throwRetry = await coordinator.RequestDescriptionAsync("Vendor.Throwing", "1.0");
        Assert.True(throwRetry.Applied);
        Assert.Equal("Новое: восстановилось", throwRetry.Description);
        Assert.Equal(2, callsById["Vendor.Throwing"]);
    }

    [Fact]
    public async Task Coordinator_FastHomeToUpdatesTransition_SharesInFlightListAndDisplaysImmediately()
    {
        int listFetchCalls = 0;
        int descriptionCalls = 0;
        var listGate = new TaskCompletionSource<UpdateListResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new WingetUpdateCoordinator(
            fetchUpdatesAsync: _ =>
            {
                Interlocked.Increment(ref listFetchCalls);
                return listGate.Task;
            },
            fetchDescriptionAsync: (id, ver, _) =>
            {
                Interlocked.Increment(ref descriptionCalls);
                return Task.FromResult(DescriptionFetchResult.Success($"Новое: {id} {ver}"));
            });

        // 1. Home initiates update-list check on startup (Updates view is hidden).
        var homeTask = coordinator.GetUpdatesAsync(forceRefresh: false);
        Assert.True(coordinator.IsListCheckInFlight);
        Assert.Equal(1, listFetchCalls);
        Assert.Equal(0, descriptionCalls);

        // 2. User immediately switches from Home to Updates while the list query is still in flight.
        coordinator.SetUpdatesViewVisible(true);
        var updatesTask = coordinator.GetUpdatesAsync(forceRefresh: false);

        // Must reuse the exact same in-flight request (no duplicate winget upgrade query!).
        Assert.Equal(1, listFetchCalls);
        Assert.Equal(0, descriptionCalls);

        // 3. The single shared list request completes -> both Home and Updates immediately receive all items.
        var expected = MakePackages(3);
        listGate.SetResult(new UpdateListResult(true, expected, DateTime.UtcNow));

        var homeResult = await homeTask.WaitAsync(TimeSpan.FromSeconds(5));
        var updatesResult = await updatesTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(homeResult.WingetAvailable);
        Assert.True(updatesResult.WingetAvailable);
        Assert.NotNull(homeResult.Updates);
        Assert.NotNull(updatesResult.Updates);
        Assert.Equal(3, homeResult.Updates!.Count);
        Assert.Equal(3, updatesResult.Updates!.Count);
        Assert.Equal(expected.Select(x => x.Id), updatesResult.Updates.Select(x => x.Id));

        // 4. Subsequent navigation reuses cached list without re-querying winget upgrade.
        var cachedResult = await coordinator.GetUpdatesAsync(forceRefresh: false);
        Assert.Equal(1, listFetchCalls);
        Assert.Equal(3, cachedResult.Updates!.Count);

        // 5. Only after Updates view renders rows do lazy descriptions run.
        var descOutcomes = await Task.WhenAll(updatesResult.Updates.Select(u =>
            coordinator.RequestDescriptionAsync(u.Id, u.To)));
        Assert.Equal(3, descriptionCalls);
        Assert.All(descOutcomes, o => Assert.True(o.Applied));
    }
}
