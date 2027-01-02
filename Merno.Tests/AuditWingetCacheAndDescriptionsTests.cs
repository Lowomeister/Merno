// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;
using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Audit item 5 tests:
/// - Detaching stale in-flight update-list requests on SetCachedUpdates and InvalidateUpdatesCache,
///   freshness checks preventing stale overwrites, and coalescing of normal concurrent reads.
/// - Viewport-based description loading with scroll buffer across 30 packages:
///   hidden tab (0 calls), visible viewport + buffer (off-screen untouched), scroll progression,
///   leave & return cancellation/resume, concurrency limit 2, retry after error, and (Id, Version) caching.
/// </summary>
public sealed class AuditWingetCacheAndDescriptionsTests
{
    private static List<Apps.WingetUpdate> MakePackages(int count, string versionPrefix = "2.0.") =>
        Enumerable.Range(1, count)
            .Select(i => new Apps.WingetUpdate($"Package {i:D2}", $"Vendor.Pkg{i:D2}", "1.0.0", $"{versionPrefix}{i}"))
            .ToList();

    // =========================================================================
    // Part 5A: Update list staleness detachment, invalidation, coalescing
    // =========================================================================

    [Fact]
    public async Task SetCachedUpdates_DetachesInFlightRequestA_AndNewReadersReceiveBEvenAfterALateCompletion()
    {
        int fetchCalls = 0;
        var tcsA = new TaskCompletionSource<UpdateListResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new WingetUpdateCoordinator(
            fetchUpdatesAsync: _ =>
            {
                Interlocked.Increment(ref fetchCalls);
                return tcsA.Task;
            });

        var listA = new List<Apps.WingetUpdate> { new("OldApp", "Vendor.Old", "1.0", "1.1") };
        var listB = new List<Apps.WingetUpdate> { new("FreshApp", "Vendor.Fresh", "2.0", "2.1") };

        // 1. Start in-flight request A.
        var taskA = coordinator.GetUpdatesAsync(forceRefresh: false);
        Assert.True(coordinator.IsListCheckInFlight);
        Assert.Equal(1, fetchCalls);

        // 2. Write newer cached list B while A is still in flight.
        coordinator.SetCachedUpdates(wingetAvailable: true, listB);
        Assert.False(coordinator.IsListCheckInFlight);

        // 3. New reader while A is STILL in flight must immediately receive B, NOT attach to A.
        var readerBeforeACompletes = await coordinator.GetUpdatesAsync(forceRefresh: false).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, fetchCalls);
        Assert.True(coordinator.IsListResultCurrent(readerBeforeACompletes));
        Assert.NotNull(readerBeforeACompletes.Updates);
        Assert.Equal(new[] { "Vendor.Fresh" }, readerBeforeACompletes.Updates!.Select(u => u.Id));

        // 4. Request A now completes late.
        tcsA.SetResult(new UpdateListResult(true, listA, DateTime.UtcNow));
        var staleResultA = await taskA.WaitAsync(TimeSpan.FromSeconds(5));

        // Home and Updates page must reject stale A via IsListResultCurrent.
        Assert.False(coordinator.IsListResultCurrent(staleResultA));
        Assert.True(coordinator.IsListResultCurrent(readerBeforeACompletes));

        // 5. New reader AFTER A completed must STILL receive B (A must not overwrite cache).
        var readerAfterACompletes = await coordinator.GetUpdatesAsync(forceRefresh: false).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, fetchCalls);
        Assert.True(coordinator.IsListResultCurrent(readerAfterACompletes));
        Assert.NotNull(readerAfterACompletes.Updates);
        Assert.Equal(new[] { "Vendor.Fresh" }, readerAfterACompletes.Updates!.Select(u => u.Id));

        var cached = coordinator.TryGetCachedList();
        Assert.NotNull(cached);
        Assert.Equal(new[] { "Vendor.Fresh" }, cached!.Updates!.Select(u => u.Id));
    }

    [Fact]
    public async Task InvalidateUpdatesCache_DetachesInFlightRequestAndStartsFreshRequest()
    {
        int fetchCalls = 0;
        var tcsA = new TaskCompletionSource<UpdateListResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcsB = new TaskCompletionSource<UpdateListResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcsC = new TaskCompletionSource<UpdateListResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new WingetUpdateCoordinator(
            fetchUpdatesAsync: _ =>
            {
                int n = Interlocked.Increment(ref fetchCalls);
                return n switch
                {
                    1 => tcsA.Task,
                    2 => tcsB.Task,
                    _ => tcsC.Task
                };
            });

        // 1. Start request A.
        var taskA = coordinator.GetUpdatesAsync(forceRefresh: false);
        Assert.Equal(1, fetchCalls);
        Assert.True(coordinator.IsListCheckInFlight);

        // 2. Invalidate while A is still in flight -> A is detached.
        coordinator.InvalidateUpdatesCache();
        Assert.False(coordinator.IsListCheckInFlight);
        Assert.Null(coordinator.TryGetCachedList());

        // 3. New reader starts a fresh request B instead of attaching to A.
        var taskB = coordinator.GetUpdatesAsync(forceRefresh: false);
        Assert.Equal(2, fetchCalls);
        Assert.True(coordinator.IsListCheckInFlight);

        // 4. Stale A completes late -> rejected as non-current and does not disturb B.
        tcsA.SetResult(new UpdateListResult(true, new List<Apps.WingetUpdate> { new("Stale", "Vendor.Stale", "1.0", "1.1") }, DateTime.UtcNow));
        var resA = await taskA.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(coordinator.IsListResultCurrent(resA));
        Assert.Null(coordinator.TryGetCachedList());
        Assert.True(coordinator.IsListCheckInFlight);

        // 5. Fresh B completes -> becomes current and cached.
        tcsB.SetResult(new UpdateListResult(true, new List<Apps.WingetUpdate> { new("FreshB", "Vendor.B", "1.0", "2.0") }, DateTime.UtcNow));
        var resB = await taskB.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(coordinator.IsListResultCurrent(resB));
        Assert.Equal(new[] { "Vendor.B" }, resB.Updates!.Select(u => u.Id));

        // 6. Invalidate after caching -> next reader starts fresh request C.
        coordinator.InvalidateUpdatesCache();
        Assert.False(coordinator.IsListResultCurrent(resB));
        var taskC = coordinator.GetUpdatesAsync(forceRefresh: false);
        Assert.Equal(3, fetchCalls);
        tcsC.SetResult(new UpdateListResult(true, new List<Apps.WingetUpdate> { new("FreshC", "Vendor.C", "1.0", "3.0") }, DateTime.UtcNow));
        var resC = await taskC.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(coordinator.IsListResultCurrent(resC));
        Assert.Equal(new[] { "Vendor.C" }, resC.Updates!.Select(u => u.Id));
    }

    [Fact]
    public async Task NormalConcurrentReads_StillCoalesceOntoSingleInFlightRequest()
    {
        int fetchCalls = 0;
        var gate = new TaskCompletionSource<UpdateListResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new WingetUpdateCoordinator(
            fetchUpdatesAsync: _ =>
            {
                Interlocked.Increment(ref fetchCalls);
                return gate.Task;
            });

        var t1 = coordinator.GetUpdatesAsync(forceRefresh: false);
        var t2 = coordinator.GetUpdatesAsync(forceRefresh: false);
        var t3 = coordinator.GetUpdatesAsync(forceRefresh: false);
        var t4 = coordinator.GetUpdatesAsync(forceRefresh: false);

        Assert.Equal(1, fetchCalls);
        Assert.True(coordinator.IsListCheckInFlight);

        gate.SetResult(new UpdateListResult(true, MakePackages(4), DateTime.UtcNow));
        var results = await Task.WhenAll(t1, t2, t3, t4).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, fetchCalls);
        Assert.All(results, r =>
        {
            Assert.True(coordinator.IsListResultCurrent(r));
            Assert.Equal(4, r.Updates!.Count);
        });

        // Subsequent read hits cache without another fetch.
        var cached = await coordinator.GetUpdatesAsync(forceRefresh: false);
        Assert.Equal(1, fetchCalls);
        Assert.True(coordinator.IsListResultCurrent(cached));
    }

    // =========================================================================
    // Part 5B: Viewport-based description loading across 30 fake packages
    // =========================================================================

    [Fact]
    public async Task ViewportDescriptions_30Packages_HiddenTabMakesZeroCalls()
    {
        int fetchCalls = 0;
        using var coordinator = new WingetUpdateCoordinator(
            fetchDescriptionAsync: (id, ver, _) =>
            {
                Interlocked.Increment(ref fetchCalls);
                return Task.FromResult(DescriptionFetchResult.Success($"Новое: {id} {ver}"));
            });

        var packages = MakePackages(30);
        var applied = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var loader = new UpdateDescriptionViewportLoader(coordinator, bufferPx: 112);
        loader.Reset(packages.Select(p => new UpdateDescriptionTarget(p.Id, p.To, text => applied[p.Id] = text)));

        // Updates tab is hidden -> 0 calls even when viewport bounds report rows in view.
        Assert.False(coordinator.IsUpdatesViewVisible);
        var tasks = loader.SyncViewport(
            viewportTop: 0,
            viewportHeight: 336,
            getRowBounds: i => new UpdateRowBounds(i * 56, (i + 1) * 56, IsRowVisible: true));

        await Task.WhenAll(tasks);
        Assert.Empty(tasks);
        Assert.Equal(0, fetchCalls);
        Assert.Empty(applied);
    }

    [Fact]
    public async Task ViewportDescriptions_30Packages_LoadsOnlyVisiblePlusBufferAndLoadsMoreOnScroll_NotUsingHiddenDescriptionVisibility()
    {
        const double rowHeight = 56.0;
        const double viewportHeight = 336.0; // 6 visible rows
        const double bufferPx = 112.0;       // 2 rows buffer above & below

        var fetchedIds = new ConcurrentBag<string>();
        int active = 0;
        int peakActive = 0;

        using var coordinator = new WingetUpdateCoordinator(
            fetchDescriptionAsync: async (id, ver, ct) =>
            {
                fetchedIds.Add(id);
                int now = Interlocked.Increment(ref active);
                int prev;
                while (now > (prev = Volatile.Read(ref peakActive)))
                    Interlocked.CompareExchange(ref peakActive, now, prev);

                try
                {
                    await Task.Delay(15, ct);
                    return DescriptionFetchResult.Success($"Новое: {id} {ver}");
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            });

        var packages = MakePackages(30);
        // Simulate WPF rows where the description TextBlock starts Collapsed (descVisible = false),
        // while the row container itself is visible (IsRowVisible = true).
        var descVisible = new bool[packages.Count];
        var applied = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var loader = new UpdateDescriptionViewportLoader(coordinator, bufferPx: bufferPx);
        loader.Reset(packages.Select((p, idx) => new UpdateDescriptionTarget(p.Id, p.To, text =>
        {
            applied[p.Id] = text;
            descVisible[idx] = true;
        })));

        coordinator.SetUpdatesViewVisible(true);

        // 1. Initial open at top (scrollY = 0): visible [0..336] + buffer [0..448] -> exact rows 0..7 (8 of 30).
        // Crucially, off-screen rows (8..29) MUST NOT be fetched on tab open!
        var topTasks = loader.SyncViewport(
            viewportTop: 0,
            viewportHeight: viewportHeight,
            getRowBounds: i => new UpdateRowBounds(i * rowHeight, (i + 1) * rowHeight, IsRowVisible: true));

        Assert.All(descVisible, v => Assert.False(v)); // description TextBlocks started hidden before completion
        await Task.WhenAll(topTasks).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(8, fetchedIds.Count);
        Assert.Equal(2, peakActive); // Concurrency strictly capped at 2 and utilized both slots.
        for (int i = 0; i < 8; i++)
        {
            Assert.True(descVisible[i], $"Visible/buffered row {i} should have its description applied");
            Assert.True(applied.ContainsKey(packages[i].Id));
        }
        for (int i = 8; i < 30; i++)
        {
            Assert.False(applied.ContainsKey(packages[i].Id), $"Off-screen row {i} must not be fetched before scrolling");
            Assert.False(descVisible[i]);
        }

        int callsAfterTop = fetchedIds.Count;

        // 2. Scroll to middle (scrollY = 784, rows 14..19 visible, buffer rows 12..21).
        var midTasks = loader.SyncViewport(
            viewportTop: 14 * rowHeight,
            viewportHeight: viewportHeight,
            getRowBounds: i => new UpdateRowBounds(i * rowHeight, (i + 1) * rowHeight, IsRowVisible: true));
        await Task.WhenAll(midTasks).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.InRange(peakActive, 1, 2);
        Assert.True(fetchedIds.Count > callsAfterTop);
        Assert.True(fetchedIds.Count < 25, $"Rows below middle buffer should remain unfetched, got {fetchedIds.Count}");
        for (int i = 14; i < 20; i++)
            Assert.True(applied.ContainsKey(packages[i].Id), $"Row {i} in middle viewport should be loaded");
        for (int i = 24; i < 30; i++)
            Assert.False(applied.ContainsKey(packages[i].Id), $"Bottom row {i} must still be unfetched");

        int callsAfterMid = fetchedIds.Count;

        // 3. Scroll back up to top -> 0 new fetch calls (served from cache / already resolved).
        var backToTopTasks = loader.SyncViewport(
            viewportTop: 0,
            viewportHeight: viewportHeight,
            getRowBounds: i => new UpdateRowBounds(i * rowHeight, (i + 1) * rowHeight, IsRowVisible: true));
        await Task.WhenAll(backToTopTasks);
        Assert.Equal(callsAfterMid, fetchedIds.Count);
    }

    [Fact]
    public async Task ViewportDescriptions_30Packages_LeaveTabCancelsAndIgnoresLateResults_ReturnResumesCleanly()
    {
        const double rowHeight = 56.0;
        const double viewportHeight = 280.0; // 5 visible rows
        const double bufferPx = 56.0;        // 1 buffer row -> rows 0..6 (<= 7 rows)

        var callsById = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var activeOnFirstPass = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLatePass1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateFinishedPass1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int pass1HeldCount = 0;
        int pass1LateDoneCount = 0;
        bool holdInFlight = true;

        using var coordinator = new WingetUpdateCoordinator(
            fetchDescriptionAsync: async (id, ver, ct) =>
            {
                callsById.AddOrUpdate(id, 1, (_, c) => c + 1);

                // Row 0 finishes immediately so we can verify cached rows are NOT re-fetched on return.
                if (string.Equals(id, "Vendor.Pkg01", StringComparison.OrdinalIgnoreCase))
                    return DescriptionFetchResult.Success($"Новое: {id} {ver}");

                // On pass 1, hold the first 2 slow rows (respecting concurrency cap 2) until after tab leave.
                if (Volatile.Read(ref holdInFlight))
                {
                    if (Interlocked.Increment(ref pass1HeldCount) == 2)
                        activeOnFirstPass.TrySetResult();

                    // Intentionally ignore ct here to simulate a winget process returning late after leaving tab.
                    await releaseLatePass1.Task;
                    if (Interlocked.Increment(ref pass1LateDoneCount) == 2)
                        lateFinishedPass1.TrySetResult();

                    return DescriptionFetchResult.Success($"Позднее: {id} {ver}");
                }

                await Task.Delay(10, ct);
                return DescriptionFetchResult.Success($"Свежее: {id} {ver}");
            });

        var packages = MakePackages(30);
        var applied = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var loader = new UpdateDescriptionViewportLoader(coordinator, bufferPx: bufferPx);
        loader.Reset(packages.Select(p => new UpdateDescriptionTarget(p.Id, p.To, text => applied[p.Id] = text)));

        // 1. Open Updates tab -> Pkg01 completes quickly, next 2 hold the 2 concurrency slots, rest wait in queue, off-screen untouched.
        coordinator.SetUpdatesViewVisible(true);
        var pass1Tasks = loader.SyncViewport(
            viewportTop: 0,
            viewportHeight: viewportHeight,
            getRowBounds: i => new UpdateRowBounds(i * rowHeight, (i + 1) * rowHeight, IsRowVisible: true));

        await activeOnFirstPass.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Wait briefly for Pkg01's continuation to mark itself applied.
        var spinLimit = DateTime.UtcNow.AddSeconds(2);
        while (!applied.ContainsKey("Vendor.Pkg01") && DateTime.UtcNow < spinLimit)
            await Task.Delay(10);
        Assert.Equal("Новое: Vendor.Pkg01 2.0.1", applied["Vendor.Pkg01"]);

        // 2. Leave Updates tab -> cancel pending requests.
        coordinator.SetUpdatesViewVisible(false);
        loader.CancelAllPending();
        await Task.WhenAll(pass1Tasks).WaitAsync(TimeSpan.FromSeconds(5));

        // 3. Late winget responses from pass 1 arrive while tab is hidden -> MUST be ignored and NOT cached.
        releaseLatePass1.SetResult();
        await lateFinishedPass1.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(25);

        Assert.Single(applied); // Only Pkg01 was applied before leaving.
        Assert.DoesNotContain(applied.Values, v => v.StartsWith("Позднее:", StringComparison.Ordinal));
        Assert.False(coordinator.TryGetCachedDescription("Vendor.Pkg02", "2.0.2", out _));
        Assert.False(coordinator.TryGetCachedDescription("Vendor.Pkg03", "2.0.3", out _));

        // 4. Return to Updates tab -> resumes cleanly; Pkg01 is NOT re-fetched, visible rows load fresh, off-screen stay untouched.
        Volatile.Write(ref holdInFlight, false);
        coordinator.SetUpdatesViewVisible(true);
        var pass2Tasks = loader.SyncViewport(
            viewportTop: 0,
            viewportHeight: viewportHeight,
            getRowBounds: i => new UpdateRowBounds(i * rowHeight, (i + 1) * rowHeight, IsRowVisible: true));
        await Task.WhenAll(pass2Tasks).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, callsById["Vendor.Pkg01"]); // Already cached/resolved -> 0 duplicate fetches!
        for (int i = 1; i < 5; i++)
        {
            Assert.True(applied.TryGetValue(packages[i].Id, out var text));
            Assert.StartsWith("Свежее:", text);
        }
        for (int i = 10; i < 30; i++)
            Assert.False(callsById.ContainsKey(packages[i].Id), $"Off-screen package {packages[i].Id} must remain unfetched");
    }

    [Fact]
    public async Task ViewportDescriptions_RetriesAfterError_AndCachesStrictlyByIdAndVersion()
    {
        var attempts = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        using var coordinator = new WingetUpdateCoordinator(
            fetchDescriptionAsync: (id, ver, _) =>
            {
                string key = WingetUpdateCoordinator.BuildDescriptionKey(id, ver);
                int attempt = attempts.AddOrUpdate(key, 1, (_, c) => c + 1);

                if (string.Equals(id, "Vendor.Pkg01", StringComparison.OrdinalIgnoreCase) && attempt == 1)
                    return Task.FromResult(DescriptionFetchResult.Failure());

                if (string.Equals(id, "Vendor.Pkg02", StringComparison.OrdinalIgnoreCase) && attempt == 1)
                    throw new TimeoutException("transient winget timeout");

                return Task.FromResult(DescriptionFetchResult.Success($"Описание {id}@{ver} (#{attempt})"));
            });

        var packages = MakePackages(30);
        var applied = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var loader = new UpdateDescriptionViewportLoader(coordinator, bufferPx: 0);
        loader.Reset(packages.Select(p => new UpdateDescriptionTarget(p.Id, p.To, text => applied[p.Id] = text)));

        coordinator.SetUpdatesViewVisible(true);

        // 1. First sync for rows 0..2: Pkg01 returns Failure, Pkg02 throws, Pkg03 succeeds.
        var firstPass = loader.SyncViewport(
            viewportTop: 0,
            viewportHeight: 168, // 3 rows of 56px
            getRowBounds: i => new UpdateRowBounds(i * 56, (i + 1) * 56, IsRowVisible: true));
        await Task.WhenAll(firstPass).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(applied.ContainsKey("Vendor.Pkg01"));
        Assert.False(applied.ContainsKey("Vendor.Pkg02"));
        Assert.Equal("Описание Vendor.Pkg03@2.0.3 (#1)", applied["Vendor.Pkg03"]);
        Assert.False(coordinator.TryGetCachedDescription("Vendor.Pkg01", "2.0.1", out _));
        Assert.False(coordinator.TryGetCachedDescription("Vendor.Pkg02", "2.0.2", out _));
        Assert.True(coordinator.TryGetCachedDescription("Vendor.Pkg03", "2.0.3", out _));

        // 2. Retry via next SyncViewport: Pkg01 and Pkg02 retry and succeed; Pkg03 is NOT re-fetched.
        var retryPass = loader.SyncViewport(
            viewportTop: 0,
            viewportHeight: 168,
            getRowBounds: i => new UpdateRowBounds(i * 56, (i + 1) * 56, IsRowVisible: true));
        await Task.WhenAll(retryPass).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("Описание Vendor.Pkg01@2.0.1 (#2)", applied["Vendor.Pkg01"]);
        Assert.Equal("Описание Vendor.Pkg02@2.0.2 (#2)", applied["Vendor.Pkg02"]);
        Assert.Equal(2, attempts["vendor.pkg01@2.0.1"]);
        Assert.Equal(2, attempts["vendor.pkg02@2.0.2"]);
        Assert.Equal(1, attempts["vendor.pkg03@2.0.3"]);

        // 3. Cache keyed by (Id, Version):
        //    - Same Id (different casing) + same Version -> cache hit (0 new fetches).
        //    - Same Id + newer Version -> cache miss (fetches new version).
        var rebuiltApplied = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var refreshedRows = new[]
        {
            new Apps.WingetUpdate("Package 03", "vendor.pkg03", "1.0.0", "2.0.3"), // same Id + version -> cached
            new Apps.WingetUpdate("Package 03", "Vendor.Pkg03", "1.0.0", "2.1.0")  // same Id + NEW version -> fetch
        };
        loader.Reset(refreshedRows.Select(p =>
            new UpdateDescriptionTarget(p.Id, p.To, text => rebuiltApplied[$"{p.Id}@{p.To}"] = text)));

        var versionPass = loader.SyncViewport(
            viewportTop: 0,
            viewportHeight: 168,
            getRowBounds: i => new UpdateRowBounds(i * 56, (i + 1) * 56, IsRowVisible: true));
        await Task.WhenAll(versionPass).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, attempts["vendor.pkg03@2.0.3"]); // Served from cache!
        Assert.Equal(1, attempts["vendor.pkg03@2.1.0"]); // Distinct version fetched!
        Assert.Equal("Описание Vendor.Pkg03@2.0.3 (#1)", rebuiltApplied["vendor.pkg03@2.0.3"]);
        Assert.Equal("Описание Vendor.Pkg03@2.1.0 (#1)", rebuiltApplied["Vendor.Pkg03@2.1.0"]);
    }
}
