// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public sealed class AppQueueAndSearchTests
{
    private static AppItem MakeApp(string name, string id) =>
        new() { name = name, winget = id };

    private static string TargetId(AppItem a) =>
        !string.IsNullOrWhiteSpace(a.winget) ? a.winget : a.name;

    [Fact]
    public void AppSearchCoordinator_SameInFlightQuery_IsIgnoredAsDuplicate()
    {
        var coordinator = new AppSearchCoordinator();
        using var cts1 = new CancellationTokenSource();
        using var cts2 = new CancellationTokenSource();

        var first = coordinator.TryBegin("  VLC ", cts1);
        Assert.Equal(AppSearchStartKind.Started, first.Kind);
        Assert.Equal("VLC", first.Query);
        Assert.Equal("VLC", coordinator.ActiveQuery);
        Assert.True(coordinator.IsCurrent(first.Generation));

        // Pressing Search again with the same query (case-insensitive) while still searching must be ignored.
        var dup = coordinator.TryBegin("vlc", cts2);
        Assert.Equal(AppSearchStartKind.DuplicateInFlight, dup.Kind);
        Assert.Equal(first.Generation, dup.Generation);
        Assert.False(cts1.IsCancellationRequested);
        Assert.False(cts2.IsCancellationRequested);

        coordinator.Complete(first.Generation);
        Assert.Null(coordinator.ActiveQuery);
    }

    [Fact]
    public void AppSearchCoordinator_NewQuery_CancelsPreviousImmediatelyAndAdvancesGeneration()
    {
        var coordinator = new AppSearchCoordinator();
        using var cts1 = new CancellationTokenSource();
        using var cts2 = new CancellationTokenSource();

        var first = coordinator.TryBegin("obs", cts1);
        Assert.Equal(AppSearchStartKind.Started, first.Kind);

        var second = coordinator.TryBegin("discord", cts2);
        Assert.Equal(AppSearchStartKind.Started, second.Kind);
        Assert.True(second.Generation > first.Generation);
        Assert.True(cts1.IsCancellationRequested);
        Assert.False(cts2.IsCancellationRequested);
        Assert.False(coordinator.IsCurrent(first.Generation));
        Assert.True(coordinator.IsCurrent(second.Generation));

        // Stale completion of the cancelled search must not clear the newer active query.
        coordinator.Complete(first.Generation);
        Assert.Equal("discord", coordinator.ActiveQuery);

        coordinator.Complete(second.Generation);
        Assert.Null(coordinator.ActiveQuery);
    }

    [Fact]
    public void AppSearchCoordinator_EmptyOrCompleted_AllowsFreshSearch()
    {
        var coordinator = new AppSearchCoordinator();
        using var cts1 = new CancellationTokenSource();
        using var cts2 = new CancellationTokenSource();
        using var cts3 = new CancellationTokenSource();

        var first = coordinator.TryBegin("7zip", cts1);
        Assert.Equal(AppSearchStartKind.Started, first.Kind);

        // Clearing search cancels in-flight request immediately.
        var reset = coordinator.TryBegin("   ", cts2);
        Assert.Equal(AppSearchStartKind.Empty, reset.Kind);
        Assert.True(cts1.IsCancellationRequested);
        Assert.Null(coordinator.ActiveQuery);

        // Same query can now run fresh.
        var again = coordinator.TryBegin("7zip", cts3);
        Assert.Equal(AppSearchStartKind.Started, again.Kind);
        Assert.False(cts3.IsCancellationRequested);
        coordinator.Complete(again.Generation);
    }

    [Fact]
    public void WingetRequests_InteractiveSearch_IsNotBlockedBySaturatedBackgroundQueries()
    {
        using var requests = new WingetRequests();
        Assert.True(WingetRequests.IsQuery("search \"vlc\" --source winget"));
        Assert.True(WingetRequests.IsSearchQuery("search \"vlc\" --source winget"));
        Assert.False(WingetRequests.IsSearchQuery("show --id VideoLAN.VLC"));

        // Saturate both background query slots (e.g. winget upgrade + winget show icon fetch).
        var searchResult = requests.Run("winget.exe", WingetRequests.UpgradeListArguments, 5000, false, _ =>
            requests.Run("winget.exe", "show --id Vendor.Icon", 5000, false, _ =>
            {
                // A 3rd background query times out on _queries...
                var thirdBg = requests.Run("winget.exe", "show --id Vendor.Icon2", 15, false, _ => (0, "blocked"));
                Assert.Equal((-1, Sh.TimedOut), thirdBg);

                // ...but interactive search uses its dedicated _searchQueries gate and runs immediately!
                return requests.Run("winget.exe", "search \"vlc\" --source winget", 5000, false, _ => (0, "vlc-found"));
            }));

        Assert.Equal((0, "vlc-found"), searchResult);
    }

    [Fact]
    public void WingetRequests_InstallMutation_DoesNotBlockOrInvalidateInteractiveSearch()
    {
        using var requests = new WingetRequests();
        const string query = "search \"obs\" --source winget";
        int launches = 0;
        var first = requests.Run("winget.exe", query, 5000, false, _ =>
        {
            launches++;
            // The first delegate cannot return until this probe has joined it.
            // A second launch would succeed immediately instead of timing out.
            void Probe()
            {
                var duplicate = requests.Run("winget.exe", query, 50, false, _ =>
                {
                    launches++;
                    return (0, "unexpected-second-launch");
                });
                Assert.Equal((-1, Sh.TimedOut), duplicate);
            }
            var install = requests.Run("winget.exe", "install --id Vendor.App", 5000, true, _ =>
            {
                Probe();
                return (0, "installed");
            });
            Assert.Equal((0, "installed"), install);
            Probe();
            return (0, "obs-result");
        });
        Assert.Equal((0, "obs-result"), first);
        Assert.Equal(1, launches);
    }

    [Fact]
    public async Task WingetRequests_OwnerCancellation_DoesNotPoisonNonCancelledWaiter()
    {
        using var requests = new WingetRequests();
        using var ownerStarted = new ManualResetEventSlim(false);
        using var ownerCts = new CancellationTokenSource();
        int launches = 0;

        var ownerTask = Task.Run(() =>
            requests.Run("winget.exe", "search \"firefox\" --source winget", 5000, false, _ =>
            {
                int n = Interlocked.Increment(ref launches);
                if (n == 1)
                {
                    ownerStarted.Set();
                    ownerCts.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                    return (-1, "Отменено.");
                }
                return (0, "firefox-ok");
            }, ct: ownerCts.Token));

        Assert.True(ownerStarted.Wait(TimeSpan.FromSeconds(5)));

        // Waiter joins without cancelling its own token.
        var waiterTask = Task.Run(() =>
            requests.Run("winget.exe", "search \"firefox\" --source winget", 5000, false, _ =>
            {
                Interlocked.Increment(ref launches);
                return (0, "firefox-ok");
            }));

        // Give waiter a moment to attach to the in-flight entry, then cancel the owner.
        await Task.Delay(50);
        ownerCts.Cancel();

        var ownerResult = await ownerTask;
        var waiterResult = await waiterTask;

        Assert.Equal((-1, "Отменено."), ownerResult);
        Assert.Equal((0, "firefox-ok"), waiterResult);
        Assert.Equal(2, launches);
    }

    [Fact]
    public async Task WingetRequests_WaiterCancellation_ReturnsImmediatelyWithoutStoppingOwner()
    {
        using var requests = new WingetRequests();
        using var ownerStarted = new ManualResetEventSlim(false);
        using var releaseOwner = new ManualResetEventSlim(false);
        using var waiterCts = new CancellationTokenSource();

        var ownerTask = Task.Run(() =>
            requests.Run("winget.exe", "search \"steam\" --source winget", 5000, false, _ =>
            {
                ownerStarted.Set();
                releaseOwner.Wait(TimeSpan.FromSeconds(5));
                return (0, "steam-ok");
            }));

        Assert.True(ownerStarted.Wait(TimeSpan.FromSeconds(5)));

        var waiterTask = Task.Run(() =>
            requests.Run("winget.exe", "search \"steam\" --source winget", 5000, false, _ => (0, "never"), ct: waiterCts.Token));

        await Task.Delay(40);
        waiterCts.Cancel();

        Assert.Equal((-1, "Отменено."), await waiterTask);
        Assert.False(ownerTask.IsCompleted);

        releaseOwner.Set();
        Assert.Equal((0, "steam-ok"), await ownerTask);
    }

    [Fact]
    public void AppInstallQueueState_LiveAppendAndDedupe_HandlesSingleClicksAndBatchesSmoothly()
    {
        var queue = new AppInstallQueueState();
        var appA = MakeApp("Discord", "Discord.Discord");
        var appB = MakeApp("7-Zip", "7zip.7zip");
        var appC = MakeApp("VLC", "VideoLAN.VLC");
        var appBUpper = MakeApp("7-Zip", "7ZIP.7ZIP");

        // 1. First single click enqueues Discord and starts session.
        var enq1 = queue.Enqueue(new[] { appA }, TargetId);
        Assert.False(enq1.AlreadyRunning);
        Assert.Single(enq1.Added);
        Assert.Equal(0, enq1.DuplicateCount);
        Assert.Equal(AppInstallItemState.Queued, queue.GetState("Discord.Discord"));

        Assert.True(queue.TryBeginSession());
        Assert.True(queue.IsSessionRunning);

        Assert.True(queue.TryDequeueNext(out var first));
        Assert.Equal("Discord.Discord", first!.TargetId);
        Assert.Equal(AppInstallItemState.Installing, queue.GetState("Discord.Discord"));

        // 2. While Discord is installing, user selects a batch containing Discord (active!), 7-Zip, VLC, and duplicate 7-Zip.
        var enqBatch = queue.Enqueue(new[] { appA, appB, appC, appBUpper }, TargetId);
        Assert.True(enqBatch.AlreadyRunning);
        Assert.Equal(2, enqBatch.Added.Count);
        Assert.Equal(2, enqBatch.DuplicateCount);
        Assert.Equal(new[] { "7-Zip", "VLC" }, enqBatch.Added.Select(x => x.App.name).ToArray());
        Assert.Equal(AppInstallItemState.Installing, queue.GetState("Discord.Discord"));
        Assert.Equal(AppInstallItemState.Queued, queue.GetState("7zip.7zip"));
        Assert.Equal(AppInstallItemState.Queued, queue.GetState("VideoLAN.VLC"));

        // 3. Complete Discord -> dequeue 7-Zip -> dequeue VLC -> end session cleanly.
        queue.CompleteActive();
        Assert.Equal(AppInstallItemState.Idle, queue.GetState("Discord.Discord"));
        Assert.False(queue.TryEndSessionIfEmpty());

        Assert.True(queue.TryDequeueNext(out var second));
        Assert.Equal("7zip.7zip", second!.TargetId);
        queue.CompleteActive();

        Assert.True(queue.TryDequeueNext(out var third));
        Assert.Equal("VideoLAN.VLC", third!.TargetId);
        queue.CompleteActive();

        Assert.False(queue.TryDequeueNext(out _));
        Assert.True(queue.TryEndSessionIfEmpty());
        Assert.False(queue.IsSessionRunning);
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public void AppInstallQueueState_ClearPending_ResetsQueuedItemsToIdleAndPreservesActiveUntilComplete()
    {
        var queue = new AppInstallQueueState();
        var appA = MakeApp("Chrome", "Google.Chrome");
        var appB = MakeApp("Firefox", "Mozilla.Firefox");
        var appC = MakeApp("Brave", "Brave.Brave");

        queue.Enqueue(new[] { appA, appB, appC }, TargetId);
        Assert.True(queue.TryBeginSession());
        Assert.True(queue.TryDequeueNext(out var active));
        Assert.Equal("Google.Chrome", active!.TargetId);

        // Cancelling queue clears pending Firefox & Brave immediately while Chrome winds down.
        var cleared = queue.ClearPending();
        Assert.Equal(new[] { "Firefox", "Brave" }, cleared.Select(x => x.App.name).ToArray());
        Assert.Equal(AppInstallItemState.Installing, queue.GetState("Google.Chrome"));
        Assert.Equal(AppInstallItemState.Idle, queue.GetState("Mozilla.Firefox"));
        Assert.Equal(AppInstallItemState.Idle, queue.GetState("Brave.Brave"));
        Assert.Equal(0, queue.PendingCount);

        queue.EndSession();
        Assert.False(queue.IsSessionRunning);
        Assert.Equal(AppInstallItemState.Idle, queue.GetState("Google.Chrome"));
    }
}
