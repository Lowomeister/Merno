// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class AuditCleanScanAndBudgetTests
{
    [Fact]
    public void Leftovers_TwoFoldersOf15000FilesEach_HitShared20000BudgetAndReportIncompleteEstimate()
    {
        var dirA = @"C:\FakeLeftovers\VendorA";
        var dirB = @"C:\FakeLeftovers\VendorB";
        int totalEnumeratedAcrossCategory = 0;

        IEnumerable<long> FakeFiles(string dir, CancellationToken ct)
        {
            for (int i = 0; i < 15_000; i++)
            {
                ct.ThrowIfCancellationRequested();
                yield return 100L;
            }
        }

        var result = CleanPreview.PreviewLeftovers(
            targetId: "leftovers",
            targetName: "Остатки удалённых программ",
            entries: Array.Empty<LeftoverEntry>(),
            dirs: new[] { dirA, dirB },
            maxItems: CleanPreview.DefaultMaxItems,
            maxScanFiles: CleanPreview.DefaultMaxScanFiles,
            ct: CancellationToken.None,
            measureDir: (dir, remainingBudget, ct) =>
            {
                var res = CleanPreview.SafeDirBytes(dir, remainingBudget, ct, FakeFiles);
                totalEnumeratedAcrossCategory += res.FilesVisited;
                return res;
            });

        Assert.Equal(20_000, totalEnumeratedAcrossCategory);
        Assert.True(result.ScanTruncated);
        Assert.True(result.Truncated);
        Assert.False(result.ListTruncated); // 2 folders < display limit 200
        Assert.Equal(2, result.TotalCount);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(20_000L * 100L, result.TotalBytes);

        string summary = CleanPreview.FormatPreviewSummary(result);
        Assert.Contains("неполная оценка (достигнут лимит 20 000 файлов)", summary);
        Assert.DoesNotContain("самых крупных", summary);
        Assert.DoesNotContain("—", summary);

        var (label, tip) = CleanPreview.FormatSizeLabel(result.TotalBytes, result.TotalCount, result.ScanTruncated);
        Assert.StartsWith("от ", label);
        Assert.NotNull(tip);
        Assert.Contains("20 000", tip);
    }

    [Fact]
    public void Leftovers_DisplayLimit200IsIndependentOfShared20000FileBudget()
    {
        // Case 1: 250 folders x 10 files = 2,500 files (< 20,000 budget), but > 200 display limit.
        var dirs250 = Enumerable.Range(1, 250).Select(i => $@"C:\FakeLeftovers\App_{i:D3}").ToArray();
        int visitedCase1 = 0;

        var listOnly = CleanPreview.PreviewLeftovers(
            "leftovers",
            "Остатки удалённых программ",
            Array.Empty<LeftoverEntry>(),
            dirs250,
            maxItems: 200,
            maxScanFiles: 20_000,
            measureDir: (dir, budget, ct) =>
            {
                var r = CleanPreview.SafeDirBytes(dir, budget, ct, (_, _) => Enumerable.Repeat(64L, 10));
                visitedCase1 += r.FilesVisited;
                return r;
            });

        Assert.Equal(2_500, visitedCase1);
        Assert.True(listOnly.ListTruncated);
        Assert.False(listOnly.ScanTruncated);
        Assert.True(listOnly.Truncated);
        Assert.Equal(200, listOnly.Items.Count);
        Assert.Equal(250, listOnly.TotalCount);

        // Case 2: 250 folders x 90 files = 22,500 files (> 20,000 budget) AND > 200 folders visited before hitting budget.
        int visitedCase2 = 0;
        var bothCapped = CleanPreview.PreviewLeftovers(
            "leftovers",
            "Остатки удалённых программ",
            Array.Empty<LeftoverEntry>(),
            dirs250,
            maxItems: 200,
            maxScanFiles: 20_000,
            measureDir: (dir, budget, ct) =>
            {
                var r = CleanPreview.SafeDirBytes(dir, budget, ct, (_, _) => Enumerable.Repeat(64L, 90));
                visitedCase2 += r.FilesVisited;
                return r;
            });

        Assert.Equal(20_000, visitedCase2);
        Assert.True(bothCapped.ListTruncated);
        Assert.True(bothCapped.ScanTruncated);
        Assert.True(bothCapped.Truncated);
        Assert.Equal(200, bothCapped.Items.Count);
        Assert.Equal(223, bothCapped.TotalCount); // 222 * 90 = 19,980; 223rd folder takes 20 files and hits cap.

        // Case 3: Exact boundary 10,000 + 10,000 = 20,000 is complete; 10,000 + 10,001 is ScanTruncated.
        var exact = CleanPreview.PreviewLeftovers(
            "leftovers",
            "Остатки",
            Array.Empty<LeftoverEntry>(),
            new[] { @"C:\Fake\A", @"C:\Fake\B" },
            maxItems: 200,
            maxScanFiles: 20_000,
            measureDir: (dir, budget, ct) =>
                CleanPreview.SafeDirBytes(dir, budget, ct, (_, _) => Enumerable.Repeat(10L, 10_000)));
        Assert.False(exact.ScanTruncated);
        Assert.Equal(200_000L, exact.TotalBytes);

        var overByOne = CleanPreview.PreviewLeftovers(
            "leftovers",
            "Остатки",
            Array.Empty<LeftoverEntry>(),
            new[] { @"C:\Fake\A", @"C:\Fake\B" },
            maxItems: 200,
            maxScanFiles: 20_000,
            measureDir: (dir, budget, ct) =>
                CleanPreview.SafeDirBytes(dir, budget, ct, (d, _) =>
                    Enumerable.Repeat(10L, d.EndsWith("A", StringComparison.Ordinal) ? 10_000 : 10_001)));
        Assert.True(overByOne.ScanTruncated);
        Assert.Equal(200_000L, overByOne.TotalBytes);
    }

    [Fact]
    public void Leftovers_RealTempDirectories_ShareSingleFileBudgetAcrossFolders()
    {
        using var area = new TempDirArea();
        string dir1 = area.CreateSubdir("FolderA");
        string dir2 = area.CreateSubdir("FolderB");
        for (int i = 0; i < 15; i++)
        {
            area.WriteFile(dir1, $"a_{i:D2}.dat", 128);
            area.WriteFile(dir2, $"b_{i:D2}.dat", 128);
        }

        var result = CleanPreview.PreviewLeftovers(
            "leftovers",
            "Остатки удалённых программ",
            Array.Empty<LeftoverEntry>(),
            new[] { dir1, dir2 },
            maxItems: 200,
            maxScanFiles: 20);

        Assert.True(result.ScanTruncated);
        Assert.False(result.ListTruncated);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(20L * 128L, result.TotalBytes);
    }

    [Fact]
    public async Task CleanScanQueue_FiveRapidRecalculations_CancelsOlderRunsAndPublishesOnlyLatest()
    {
        using var queue = new CleanScanQueue(concurrency: 2);
        string[] categories = { "tmp", "wu_cache", "browser_cache", "app_cache" };

        int active = 0;
        int maxActive = 0;
        var gates = new List<TaskCompletionSource<bool>>();
        var runTasks = new List<Task>();
        int stalePublishSuccesses = 0;
        int latestPublishSuccesses = 0;

        for (int recalc = 1; recalc <= 5; recalc++)
        {
            int currentRecalc = recalc;
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            gates.Add(gate);

            queue.Invalidate(categories);

            foreach (var id in categories)
            {
                string catId = id;
                long version = queue.GetVersion(catId);
                runTasks.Add(queue.RunScopedAsync(catId, CleanScanScopes.DiskMeasure, requiresComplete: false, async token =>
                {
                    int now = Interlocked.Increment(ref active);
                    int prevMax;
                    do
                    {
                        prevMax = Volatile.Read(ref maxActive);
                        if (now <= prevMax) break;
                    } while (Interlocked.CompareExchange(ref maxActive, now, prevMax) != prevMax);

                    try
                    {
                        // Simulate work that may finish even after cancellation to verify version rejection.
                        await gate.Task.ConfigureAwait(false);
                        bool published = queue.TryPublish(
                            catId,
                            expectedVersion: version,
                            bytes: currentRecalc * 1_000_000L,
                            count: currentRecalc,
                            isComplete: true,
                            preview: null,
                            out _);
                        if (published)
                        {
                            if (currentRecalc == 5) Interlocked.Increment(ref latestPublishSuccesses);
                            else Interlocked.Increment(ref stalePublishSuccesses);
                        }
                    }
                    finally
                    {
                        Interlocked.Decrement(ref active);
                    }
                }));
            }
        }

        // Release all 5 recalculations (including obsolete 1..4).
        foreach (var gate in gates) gate.TrySetResult(true);
        await Task.WhenAll(runTasks);

        Assert.InRange(maxActive, 1, 2);
        Assert.Equal(0, stalePublishSuccesses);
        Assert.Equal(categories.Length, latestPublishSuccesses);
        foreach (var id in categories)
        {
            Assert.True(queue.TryGetSnapshot(id, out var snap));
            Assert.NotNull(snap);
            Assert.Equal(5_000_000L, snap!.Bytes);
            Assert.True(snap.IsComplete);
        }
    }

    [Fact]
    public async Task CleanScanQueue_TabSwitchCancelsDiskScansWithoutDisruptingHomeScansAndSharesLimit()
    {
        using var queue = new CleanScanQueue(concurrency: 2);
        var diskStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var homeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHome = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDisk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        int active = 0;
        int maxActive = 0;
        CancellationToken diskToken = default;
        CancellationToken homeToken = default;
        bool diskPublished = false;
        bool homePublished = false;

        long diskVer = queue.GetVersion("browser_cache");
        var diskTask = queue.RunScopedAsync("browser_cache", CleanScanScopes.DiskMeasure, requiresComplete: false, async token =>
        {
            diskToken = token;
            int now = Interlocked.Increment(ref active);
            if (now > Volatile.Read(ref maxActive)) Volatile.Write(ref maxActive, now);
            diskStarted.TrySetResult();
            try
            {
                await releaseDisk.Task.ConfigureAwait(false);
                diskPublished = queue.TryPublish("browser_cache", diskVer, 999, 1, isComplete: true, preview: null, out _, ct: token);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

        long homeVer = queue.GetVersion("tmp");
        var homeTask = queue.RunScopedAsync("tmp", CleanScanScopes.HomeCheck, requiresComplete: true, async token =>
        {
            homeToken = token;
            int now = Interlocked.Increment(ref active);
            if (now > Volatile.Read(ref maxActive)) Volatile.Write(ref maxActive, now);
            homeStarted.TrySetResult();
            try
            {
                await releaseHome.Task.ConfigureAwait(false);
                homePublished = queue.TryPublish("tmp", homeVer, 123_456, 10, isComplete: true, preview: null, out _, ct: token);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

        // Third task waits on the shared 2-slot semaphore.
        bool thirdDiskRan = false;
        var queuedDiskTask = queue.RunScopedAsync("dumps_logs", CleanScanScopes.DiskPreview, requiresComplete: false, _ =>
        {
            thirdDiskRan = true;
            return Task.CompletedTask;
        });

        await Task.WhenAll(diskStarted.Task, homeStarted.Task);

        // User switches away from Disk tab -> cancel Disk scope only.
        queue.CancelScope(CleanScanScopes.Disk);

        Assert.True(diskToken.IsCancellationRequested);
        Assert.False(homeToken.IsCancellationRequested);

        releaseDisk.SetResult();
        releaseHome.SetResult();
        await Task.WhenAll(diskTask, homeTask, queuedDiskTask);

        Assert.True(maxActive <= 2);
        Assert.False(thirdDiskRan);
        Assert.False(diskPublished);
        Assert.False(queue.TryGetSnapshot("browser_cache", out _));
        Assert.True(homePublished);
        Assert.True(queue.TryGetSnapshot("tmp", out var homeSnap));
        Assert.Equal(123_456L, homeSnap!.Bytes);
    }

    [Fact]
    public async Task CleanScanQueue_LateResponseAfterInvalidationOrReset_IsRejected()
    {
        using var queue = new CleanScanQueue(concurrency: 2);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        long v1 = queue.GetVersion("tmp");
        bool lateAccepted = true;

        var task = queue.RunScopedAsync("tmp", CleanScanScopes.HomeAdvice, requiresComplete: true, async ct =>
        {
            _ = ct;
            started.TrySetResult();
            await finish.Task.ConfigureAwait(false);
            // Ignore cancellation token intentionally to simulate a late response arriving after invalidation.
            lateAccepted = queue.TryPublish("tmp", expectedVersion: v1, bytes: 777_000, count: 5, isComplete: true, preview: null, out _);
        });

        await started.Task;
        queue.Invalidate(new[] { "tmp" });
        finish.SetResult();
        await task;

        Assert.False(lateAccepted);
        Assert.False(queue.TryGetSnapshot("tmp", out _));
        Assert.True(queue.GetVersion("tmp") > v1);

        // Verify InvalidateAll also invalidates existing snapshots and rejects late responses.
        long v2 = queue.GetVersion("tmp");
        Assert.True(queue.TryPublish("tmp", v2, 50_000, 2, isComplete: true, preview: null, out _));
        queue.InvalidateAll();
        Assert.False(queue.TryGetSnapshot("tmp", out _));
        Assert.False(queue.TryPublish("tmp", v2, 60_000, 3, isComplete: true, preview: null, out _));
    }

    [Fact]
    public void CleanScanQueue_IncompleteEstimateNeverReplacesCompleteFullSize_ButCompleteUpgradesIncomplete()
    {
        using var queue = new CleanScanQueue(concurrency: 2);
        long ver = queue.GetVersion("tmp");

        // 1. Complete full measurement arrives first (e.g. from Home scan).
        Assert.True(queue.TryPublish(
            "tmp",
            expectedVersion: ver,
            bytes: 500_000_000L,
            count: 35_000,
            isComplete: true,
            preview: null,
            out var completeSnap));
        Assert.Equal(500_000_000L, completeSnap.Bytes);
        Assert.True(completeSnap.IsComplete);

        // 2. Bounded 20,000-file preview arrives later with smaller incomplete estimate.
        var truncPreview = CleanPreview.BuildFromEntries(
            "tmp",
            "Временные файлы",
            new[] { new CleanPreviewItem(@"C:\Temp\big.tmp", 120_000_000L, false) },
            maxItems: 200,
            scanTruncated: true);

        Assert.True(queue.TryPublish(
            "tmp",
            expectedVersion: ver,
            bytes: 120_000_000L,
            count: 20_000,
            isComplete: false,
            preview: truncPreview,
            out var afterIncomplete));

        // Authoritative size & completeness MUST NOT be downgraded.
        Assert.Equal(500_000_000L, afterIncomplete.Bytes);
        Assert.Equal(35_000, afterIncomplete.Count);
        Assert.True(afterIncomplete.IsComplete);
        Assert.Same(truncPreview, afterIncomplete.Preview);

        Assert.True(queue.TryGetSnapshot("tmp", out var stored));
        Assert.Equal(500_000_000L, stored!.Bytes);
        Assert.True(stored.IsComplete);

        // 3. Upgrade path: incomplete first, then complete full measurement upgrades it.
        long verB = queue.GetVersion("wu_cache");
        Assert.True(queue.TryPublish("wu_cache", verB, 100_000_000L, 20_000, isComplete: false, preview: null, out var incSnap));
        Assert.False(incSnap.IsComplete);
        Assert.Equal(100_000_000L, incSnap.Bytes);

        Assert.True(queue.TryPublish("wu_cache", verB, 420_000_000L, 42_000, isComplete: true, preview: null, out var upgradedSnap));
        Assert.True(upgradedSnap.IsComplete);
        Assert.Equal(420_000_000L, upgradedSnap.Bytes);
        Assert.Equal(42_000, upgradedSnap.Count);

        // 4. After explicit invalidation, a fresh incomplete estimate IS accepted for the new version.
        queue.Invalidate(new[] { "tmp" });
        long nextVer = queue.GetVersion("tmp");
        Assert.True(queue.TryPublish("tmp", nextVer, 80_000_000L, 20_000, isComplete: false, preview: truncPreview, out var freshInc));
        Assert.False(freshInc.IsComplete);
        Assert.Equal(80_000_000L, freshInc.Bytes);
    }

    [Fact]
    public async Task HomeQueueHandlers_PreserveCapturedProfileAndDriftSelectionsAndNeverReEnqueue()
    {
        var window = MainWindow.CreateQueueTestWindow();
        window.QueueBusyForTest = true;

        var executedProfiles = new List<MainWindow.HomeOptimizeRequestSnapshot>();

        var snapA = new MainWindow.HomeOptimizeRequestSnapshot("gaming", DoClean: true, RequestRestorePoint: false);
        var snapB = new MainWindow.HomeOptimizeRequestSnapshot("recommended", DoClean: false, RequestRestorePoint: true);

        // Enqueue A, B, and duplicate A while busy.
        Assert.False(await window.SubmitOrExecuteSnapshotForTestAsync(
            "Оптимизация Windows", "home:optimize", snapA, MainWindow.BuildHomeOptimizeTargetKeys(snapA),
            s => { executedProfiles.Add(s); return Task.CompletedTask; }));
        Assert.False(await window.SubmitOrExecuteSnapshotForTestAsync(
            "Оптимизация Windows", "home:optimize", snapB, MainWindow.BuildHomeOptimizeTargetKeys(snapB),
            s => { executedProfiles.Add(s); return Task.CompletedTask; }));
        Assert.False(await window.SubmitOrExecuteSnapshotForTestAsync(
            "Оптимизация Windows", "home:optimize", snapA, MainWindow.BuildHomeOptimizeTargetKeys(snapA),
            s => { executedProfiles.Add(s); return Task.CompletedTask; }));

        // Also enqueue ReapplyDriftedTweaks with captured IDs, then mutate live checkboxes and state.
        var drifted = new List<Tweak>
        {
            new() { Id = "tw_a", Name = "Tweak A" },
            new() { Id = "tw_b", Name = "Tweak B" },
            new() { Id = "tw_c", Name = "Tweak C" }
        };
        var liveChecks = new Dictionary<string, bool> { ["tw_a"] = true, ["tw_b"] = true, ["tw_c"] = false };
        var stillApplicable = new HashSet<string> { "tw_a", "tw_b", "tw_c" };
        var capturedIds = MainWindow.CaptureSelectedDriftedIds(drifted, id => liveChecks[id]);

        var reappliedIds = new List<string>();
        Assert.False(await window.SubmitOrExecuteSnapshotForTestAsync(
            $"Возврат настроек ({capturedIds.Length})", "home:reapply-drift", capturedIds, capturedIds,
            ids =>
            {
                var resolved = MainWindow.ResolveReapplyDriftedTweaks(drifted, ids, t => stillApplicable.Contains(t.Id));
                reappliedIds.AddRange(resolved.Select(t => t.Id));
                return Task.CompletedTask;
            }));

        // Mutate UI checkboxes after queueing: uncheck tw_a, check tw_c; mark tw_b already restored.
        liveChecks["tw_a"] = false;
        liveChecks["tw_c"] = true;
        stillApplicable.Remove("tw_b");

        Assert.Equal(3, window.QueuePendingCountForTest);

        window.QueueBusyForTest = false;
        int passes = await window.DrainQueuedTasksWithCapForTestAsync(maxPasses: 10);

        Assert.Equal(3, passes);
        Assert.Equal(0, window.QueuePendingCountForTest);
        Assert.Equal(new[] { snapA, snapB }, executedProfiles);
        // Only captured tw_a ran (tw_c was checked AFTER enqueue so excluded; tw_b became already applied).
        Assert.Equal(new[] { "tw_a" }, reappliedIds);
    }

    private sealed class TempDirArea : IDisposable
    {
        internal string Root { get; } = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "scan-budget-test-" + Guid.NewGuid().ToString("N")));

        internal TempDirArea() => Directory.CreateDirectory(Root);

        internal string CreateSubdir(string name)
        {
            string path = Path.Combine(Root, name);
            Directory.CreateDirectory(path);
            return path;
        }

        internal void WriteFile(string dir, string name, int size)
        {
            string path = Path.Combine(dir, name);
            File.WriteAllBytes(path, new byte[size]);
        }

        public void Dispose()
        {
            if (SafeFs.RootFinal(AppContext.BaseDirectory) is string rootFinal)
                SafeFs.DeleteTree(Root, rootFinal, true);
        }
    }
}
