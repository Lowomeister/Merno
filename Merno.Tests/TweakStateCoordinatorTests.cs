// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class TweakStateCoordinatorTests
{
    private static readonly string[] ExpectedIds = { "a", "b" };

    private static Tweak MakeTweak(string id, bool canRevert = true, int risk = 0, string? confirm = null) =>
        new() { Id = id, Name = "Tweak " + id, CanRevert = canRevert, Risk = risk, Confirm = confirm };

    private static TweakLoadData MakeData(bool aApplied, bool bApplied, bool chosen = false, bool hasSysInfo = true) =>
        new(
            new Dictionary<string, TweakEntryState>(StringComparer.Ordinal)
            {
                ["a"] = new(true, aApplied),
                ["b"] = new(true, bApplied)
            },
            chosen,
            hasSysInfo);

    [Fact]
    public async Task EnsureLoadedAsync_ConcurrentCallers_ShareSingleInFlightLoad()
    {
        using var coordinator = new TweakStateCoordinator();
        var tcs = new TaskCompletionSource<TweakLoadData>(TaskCreationOptions.RunContinuationsAsynchronously);
        int invocations = 0;

        Task<TweakLoadData> Loader(CancellationToken _)
        {
            Interlocked.Increment(ref invocations);
            return tcs.Task;
        }

        var t1 = coordinator.EnsureLoadedAsync(ExpectedIds, Loader);
        var t2 = coordinator.EnsureLoadedAsync(ExpectedIds, Loader);
        var t3 = coordinator.EnsureLoadedAsync(ExpectedIds, Loader);

        Assert.Equal(1, Volatile.Read(ref invocations));
        Assert.False(t1.IsCompleted);
        Assert.False(t2.IsCompleted);
        Assert.False(t3.IsCompleted);

        tcs.SetResult(MakeData(aApplied: true, bApplied: false, chosen: true));
        var results = await Task.WhenAll(t1, t2, t3);

        Assert.Equal(1, Volatile.Read(ref invocations));
        Assert.All(results, r =>
        {
            Assert.Equal(TweakLoadStatus.Ready, r.Status);
            Assert.NotNull(r.Snapshot);
            Assert.Same(coordinator.Current, r.Snapshot);
            Assert.True(r.Snapshot!.Entries["a"].Applied);
            Assert.False(r.Snapshot.Entries["b"].Applied);
            Assert.True(r.Snapshot.TweaksChosen);
        });

        // Subsequent EnsureLoadedAsync reuses complete snapshot without reloading.
        var cached = await coordinator.EnsureLoadedAsync(ExpectedIds, Loader);
        Assert.Equal(1, Volatile.Read(ref invocations));
        Assert.Same(coordinator.Current, cached.Snapshot);
    }

    [Fact]
    public async Task EnsureLoadedAsync_AfterFault_ReturnsFailedAndAllowsCleanRetry()
    {
        using var coordinator = new TweakStateCoordinator();
        var first = new TaskCompletionSource<TweakLoadData>(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;

        var failedTask = coordinator.EnsureLoadedAsync(ExpectedIds, _ =>
        {
            Interlocked.Increment(ref attempts);
            return first.Task;
        });

        first.SetException(new InvalidOperationException("registry unavailable"));
        var failed = await failedTask;

        Assert.Equal(TweakLoadStatus.Failed, failed.Status);
        Assert.Null(failed.Snapshot);
        Assert.IsType<InvalidOperationException>(failed.Error);
        Assert.Null(coordinator.Current);

        var retry = await coordinator.EnsureLoadedAsync(ExpectedIds, _ =>
        {
            Interlocked.Increment(ref attempts);
            return Task.FromResult(MakeData(aApplied: false, bApplied: true));
        });

        Assert.Equal(2, attempts);
        Assert.Equal(TweakLoadStatus.Ready, retry.Status);
        Assert.NotNull(coordinator.Current);
        Assert.True(coordinator.Current!.Entries["b"].Applied);
    }

    [Fact]
    public async Task RefreshAsync_SupersedesOlderInFlightLoad_StaleCompletionIsDiscarded()
    {
        using var coordinator = new TweakStateCoordinator();
        var first = new TaskCompletionSource<TweakLoadData>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<TweakLoadData>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken firstToken = default;

        var t1 = coordinator.RefreshAsync(ct => { firstToken = ct; return first.Task; });
        var t2 = coordinator.RefreshAsync(_ => second.Task);

        Assert.True(firstToken.IsCancellationRequested);

        second.SetResult(MakeData(aApplied: true, bApplied: true));
        var r2 = await t2;
        Assert.Equal(TweakLoadStatus.Ready, r2.Status);
        Assert.True(coordinator.Current!.Entries["a"].Applied);

        // Stale gen 1 completes late ignoring CancellationToken: must NOT overwrite gen 2.
        first.SetResult(MakeData(aApplied: false, bApplied: false));
        var r1 = await t1;

        Assert.Equal(TweakLoadStatus.Cancelled, r1.Status);
        Assert.Null(r1.Snapshot);
        Assert.Equal(r2.Snapshot!.Generation, coordinator.Current.Generation);
        Assert.True(coordinator.Current.Entries["a"].Applied);
        Assert.True(coordinator.Current.Entries["b"].Applied);
    }

    [Fact]
    public async Task EnsureLoadedAsync_WhenSupersededByRefresh_WaitsForNewerGeneration()
    {
        using var coordinator = new TweakStateCoordinator();
        var gen1 = new TaskCompletionSource<TweakLoadData>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gen2 = new TaskCompletionSource<TweakLoadData>(TaskCreationOptions.RunContinuationsAsynchronously);

        var ensureTask = coordinator.EnsureLoadedAsync(ExpectedIds, _ => gen1.Task);
        var refreshTask = coordinator.RefreshAsync(_ => gen2.Task);

        // Gen 1 finishes superseded while gen 2 is still running.
        gen1.SetResult(MakeData(aApplied: false, bApplied: false));
        await Task.Delay(30);
        Assert.False(ensureTask.IsCompleted);

        gen2.SetResult(MakeData(aApplied: true, bApplied: false));
        var refreshResult = await refreshTask;
        var ensureResult = await ensureTask;

        Assert.Equal(TweakLoadStatus.Ready, ensureResult.Status);
        Assert.Same(refreshResult.Snapshot, ensureResult.Snapshot);
        Assert.True(ensureResult.Snapshot!.Entries["a"].Applied);
    }

    [Fact]
    public async Task RefreshSubsetAsync_CompetingFullRefresh_DoesNotOverwriteFreshState()
    {
        using var coordinator = new TweakStateCoordinator();
        await coordinator.RefreshAsync(_ => Task.FromResult(MakeData(aApplied: false, bApplied: false)));

        var subsetTcs = new TaskCompletionSource<TweakSubsetData>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken subsetToken = default;

        var subsetTask = coordinator.RefreshSubsetAsync(
            ExpectedIds,
            new[] { "a" },
            ct => { subsetToken = ct; return subsetTcs.Task; },
            _ => throw new InvalidOperationException("Full loader should not run when base snapshot is complete"));

        var fullResult = await coordinator.RefreshAsync(_ => Task.FromResult(MakeData(aApplied: true, bApplied: true)));
        Assert.True(subsetToken.IsCancellationRequested);
        Assert.Equal(TweakLoadStatus.Ready, fullResult.Status);

        // Late subset result with stale pre-refresh value must be discarded.
        subsetTcs.SetResult(new TweakSubsetData(
            new Dictionary<string, TweakEntryState> { ["a"] = new(true, false) },
            TweaksChosen: false));
        var subsetResult = await subsetTask;

        Assert.Equal(TweakLoadStatus.Cancelled, subsetResult.Status);
        Assert.True(coordinator.Current!.Entries["a"].Applied);
        Assert.True(coordinator.Current.Entries["b"].Applied);
    }

    [Fact]
    public async Task RefreshSubsetAsync_MergesUpdatesAndFallsBackWhenIncompleteOrEmpty()
    {
        using var coordinator = new TweakStateCoordinator();
        int fullCalls = 0;

        // No current snapshot -> falls back to full loader.
        var fallback = await coordinator.RefreshSubsetAsync(
            ExpectedIds,
            new[] { "a" },
            _ => throw new InvalidOperationException("Partial loader should not run without base snapshot"),
            _ => { fullCalls++; return Task.FromResult(MakeData(aApplied: false, bApplied: true)); });
        Assert.Equal(1, fullCalls);
        Assert.Equal(TweakLoadStatus.Ready, fallback.Status);

        // Complete snapshot -> partial loader merges only "a" while preserving "b".
        var merged = await coordinator.RefreshSubsetAsync(
            ExpectedIds,
            new[] { "a" },
            _ => Task.FromResult(new TweakSubsetData(
                new Dictionary<string, TweakEntryState> { ["a"] = new(true, true) },
                TweaksChosen: true)),
            _ => throw new InvalidOperationException("Full loader should not run"));
        Assert.Equal(TweakLoadStatus.Ready, merged.Status);
        Assert.True(coordinator.Current!.Entries["a"].Applied);
        Assert.True(coordinator.Current.Entries["b"].Applied);
        Assert.True(coordinator.Current.TweaksChosen);

        // Empty subset -> falls back to full loader.
        var emptyFallback = await coordinator.RefreshSubsetAsync(
            ExpectedIds,
            Array.Empty<string>(),
            _ => throw new InvalidOperationException("Partial loader should not run for empty subset"),
            _ => { fullCalls++; return Task.FromResult(MakeData(aApplied: false, bApplied: false)); });
        Assert.Equal(2, fullCalls);
        Assert.False(emptyFallback.Snapshot!.Entries["a"].Applied);
    }

    [Fact]
    public async Task PublishPrecomputed_CancelsInFlightLoadAndPublishesImmediately()
    {
        using var coordinator = new TweakStateCoordinator();
        var pending = new TaskCompletionSource<TweakLoadData>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken pendingToken = default;

        var loadTask = coordinator.EnsureLoadedAsync(ExpectedIds, ct => { pendingToken = ct; return pending.Task; });
        var published = coordinator.PublishPrecomputed(
            MakeData(aApplied: true, bApplied: false, chosen: true).Entries,
            tweaksChosen: true,
            hasSystemInfo: true);

        Assert.True(pendingToken.IsCancellationRequested);
        Assert.Equal(TweakLoadStatus.Ready, published.Status);
        Assert.True(coordinator.Current!.Entries["a"].Applied);

        // Late old load completes with opposite values -> discarded, caller receives published snapshot.
        pending.SetResult(MakeData(aApplied: false, bApplied: true));
        var loadOutcome = await loadTask;

        Assert.Equal(TweakLoadStatus.Ready, loadOutcome.Status);
        Assert.Same(published.Snapshot, loadOutcome.Snapshot);
        Assert.True(coordinator.Current.Entries["a"].Applied);
        Assert.False(coordinator.Current.Entries["b"].Applied);
    }

    [Fact]
    public async Task Dispose_WhileLoadInFlight_CancelsAndSuppressesLatePublication()
    {
        var coordinator = new TweakStateCoordinator();
        var pending = new TaskCompletionSource<TweakLoadData>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observedToken = default;

        var loadTask = coordinator.EnsureLoadedAsync(ExpectedIds, ct => { observedToken = ct; return pending.Task; });
        coordinator.Dispose();

        Assert.True(coordinator.IsDisposed);
        Assert.True(observedToken.IsCancellationRequested);

        pending.SetResult(MakeData(aApplied: true, bApplied: true));
        var outcome = await loadTask;

        Assert.Equal(TweakLoadStatus.Cancelled, outcome.Status);
        Assert.Null(outcome.Snapshot);
        Assert.Null(coordinator.Current);

        // Further operations after disposal return Cancelled without invoking loader.
        bool called = false;
        var afterEnsure = await coordinator.EnsureLoadedAsync(ExpectedIds, _ => { called = true; return Task.FromResult(MakeData(true, true)); });
        var afterRefresh = await coordinator.RefreshAsync(_ => { called = true; return Task.FromResult(MakeData(true, true)); });
        var afterPrecomputed = coordinator.PublishPrecomputed(MakeData(true, true).Entries, false, true);

        Assert.False(called);
        Assert.Equal(TweakLoadStatus.Cancelled, afterEnsure.Status);
        Assert.Equal(TweakLoadStatus.Cancelled, afterRefresh.Status);
        Assert.Equal(TweakLoadStatus.Cancelled, afterPrecomputed.Status);
    }

    [Fact]
    public async Task Dispose_WhenInFlightLoadFaultsLate_ReturnsCancelledWithoutPublishingError()
    {
        var coordinator = new TweakStateCoordinator();
        var pending = new TaskCompletionSource<TweakLoadData>(TaskCreationOptions.RunContinuationsAsynchronously);

        var loadTask = coordinator.EnsureLoadedAsync(ExpectedIds, _ => pending.Task);
        coordinator.Dispose();
        pending.SetException(new IOException("late failure"));

        var outcome = await loadTask;
        Assert.Equal(TweakLoadStatus.Cancelled, outcome.Status);
        Assert.Null(outcome.Error);
        Assert.Null(coordinator.Current);
    }

    [Fact]
    public async Task Invalidate_WhenMissingSystemInfo_TriggersReloadOnNextEnsure()
    {
        using var coordinator = new TweakStateCoordinator();
        int loads = 0;

        var first = await coordinator.EnsureLoadedAsync(ExpectedIds, _ =>
        {
            loads++;
            return Task.FromResult(MakeData(aApplied: false, bApplied: false, hasSysInfo: false));
        });
        Assert.Equal(1, loads);
        Assert.False(first.Snapshot!.HasSystemInfo);

        coordinator.Invalidate(onlyIfMissingSystemInfo: true);
        Assert.Null(coordinator.Current);

        var second = await coordinator.EnsureLoadedAsync(ExpectedIds, _ =>
        {
            loads++;
            return Task.FromResult(MakeData(aApplied: true, bApplied: false, hasSysInfo: true));
        });
        Assert.Equal(2, loads);
        Assert.True(second.Snapshot!.HasSystemInfo);

        // Once HasSystemInfo is true, conditional invalidation is a no-op.
        coordinator.Invalidate(onlyIfMissingSystemInfo: true);
        Assert.Same(second.Snapshot, coordinator.Current);
    }

    [Fact]
    public void SelectExtraImportTweaks_IncompleteOrNullSnapshot_ReturnsIncompleteStateWithoutDropping()
    {
        var catalog = new[] { MakeTweak("a"), MakeTweak("b") };
        var extraIds = new HashSet<string>(StringComparer.Ordinal) { "a" };
        var pendingSel = new HashSet<string>(StringComparer.Ordinal) { "b" };

        var nullResult = TweakStateCoordinator.SelectExtraImportTweaks(catalog, extraIds, snapshot: null, pendingSel);
        Assert.Equal(ExtraTweaksStatus.IncompleteState, nullResult.Status);
        Assert.Empty(nullResult.Tweaks);
        Assert.Contains("b", pendingSel); // caller selection untouched

        var partialSnapshot = new TweakSnapshot(
            Generation: 1,
            Entries: new Dictionary<string, TweakEntryState> { ["a"] = new(true, false) },
            TweaksChosen: false,
            HasSystemInfo: true);
        var partialResult = TweakStateCoordinator.SelectExtraImportTweaks(catalog, extraIds, partialSnapshot, pendingSel);
        Assert.Equal(ExtraTweaksStatus.IncompleteState, partialResult.Status);
        Assert.Empty(partialResult.Tweaks);

        // Empty extraIds does not require a snapshot.
        var emptyExtra = TweakStateCoordinator.SelectExtraImportTweaks(
            catalog, new HashSet<string>(StringComparer.Ordinal), snapshot: null, pendingSel);
        Assert.Equal(ExtraTweaksStatus.Ready, emptyExtra.Status);
        Assert.Empty(emptyExtra.Tweaks);
    }

    [Fact]
    public void SelectExtraImportTweaks_CompleteSnapshot_RespectsEligibilityAppliedAndPendingSelection()
    {
        var catalog = new[]
        {
            MakeTweak("eligible"),
            MakeTweak("already_applied"),
            MakeTweak("applied_but_user_unchecked"),
            MakeTweak("already_pending_on"),
            MakeTweak("not_applicable"),
            MakeTweak("high_risk", risk: 2),
            MakeTweak("irreversible", canRevert: false),
            MakeTweak("confirm_gated", confirm: "Are you sure?"),
            MakeTweak("not_requested")
        };

        var snapshot = new TweakSnapshot(
            Generation: 1,
            Entries: new Dictionary<string, TweakEntryState>(StringComparer.Ordinal)
            {
                ["eligible"] = new(Applicable: true, Applied: false),
                ["already_applied"] = new(Applicable: true, Applied: true),
                ["applied_but_user_unchecked"] = new(Applicable: true, Applied: true),
                ["already_pending_on"] = new(Applicable: true, Applied: false),
                ["not_applicable"] = new(Applicable: false, Applied: false),
                ["high_risk"] = new(Applicable: true, Applied: false),
                ["irreversible"] = new(Applicable: true, Applied: false),
                ["confirm_gated"] = new(Applicable: true, Applied: false),
                ["not_requested"] = new(Applicable: true, Applied: false)
            },
            TweaksChosen: false,
            HasSystemInfo: true);

        var extraIds = new HashSet<string>(StringComparer.Ordinal)
        {
            "eligible",
            "already_applied",
            "applied_but_user_unchecked",
            "already_pending_on",
            "not_applicable",
            "high_risk",
            "irreversible",
            "confirm_gated"
        };

        // User already manually selected "already_pending_on" (to enable) and unchecked "applied_but_user_unchecked" (to disable).
        var pendingSel = new HashSet<string>(StringComparer.Ordinal)
        {
            "already_pending_on",
            "applied_but_user_unchecked"
        };

        var result = TweakStateCoordinator.SelectExtraImportTweaks(catalog, extraIds, snapshot, pendingSel);

        Assert.Equal(ExtraTweaksStatus.Ready, result.Status);
        var selected = Assert.Single(result.Tweaks);
        Assert.Equal("eligible", selected.Id);
    }
}
