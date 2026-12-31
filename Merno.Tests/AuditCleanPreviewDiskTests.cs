// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable
#pragma warning disable CA5394

using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class AuditCleanPreviewDiskTests
{
    // =========================================================================
    // ITEM 1: Unified confirm/guard dispatch, snapshots & dedupe keys
    // =========================================================================

    [Fact]
    public async Task DiskOptimize_ImmediateAndQueued_BothConfirm_Decline0_Accept1()
    {
        var queue = new TaskQueue();
        var liveDrives = new List<string> { "C", "D" };
        var snapshot = CleanOperationDispatch.CreateDiskOptimizeSnapshot(liveDrives);

        int confirmCalls = 0;
        int execCalls = 0;
        bool nextConfirm = false;

        Task<CleanDispatchOutcome> UnifiedHandler() => CleanOperationDispatch.ExecuteGuardedAsync(
            isApplicable: () => CleanOperationDispatch.AreOptimizeDrivesApplicable(snapshot.Drives, liveDrives),
            isWindowsBusy: () => false,
            isBlockedByRunningProcesses: () => false,
            confirm: () => { confirmCalls++; return nextConfirm; },
            execute: () => { execCalls++; return Task.CompletedTask; });

        // 1. Immediate decline -> confirm 1, execute 0.
        nextConfirm = false;
        var immDecline = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: false, snapshot.Title, snapshot.DedupeKey, UnifiedHandler);
        Assert.True(immDecline.RanImmediately);
        Assert.Equal(CleanDispatchOutcome.DeclinedByUser, immDecline.ImmediateOutcome);
        Assert.Equal(1, confirmCalls);
        Assert.Equal(0, execCalls);

        // 2. Immediate accept -> confirm 2, execute 1.
        nextConfirm = true;
        var immAccept = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: false, snapshot.Title, snapshot.DedupeKey, UnifiedHandler);
        Assert.True(immAccept.RanImmediately);
        Assert.Equal(CleanDispatchOutcome.Executed, immAccept.ImmediateOutcome);
        Assert.Equal(2, confirmCalls);
        Assert.Equal(1, execCalls);

        // 3. Queued decline -> confirmation waits until dequeued, executor NOT called.
        nextConfirm = false;
        var qDecline = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: true, snapshot.Title, snapshot.DedupeKey, UnifiedHandler);
        Assert.False(qDecline.RanImmediately);
        Assert.True(qDecline.Queued);
        Assert.Equal(2, confirmCalls);
        Assert.Equal(1, execCalls);

        Assert.True(queue.TryDequeue(out _, out _, out var workDecline, out _));
        await workDecline!();
        Assert.Equal(3, confirmCalls);
        Assert.Equal(1, execCalls);

        // 4. Queued accept -> confirms after waiting, executor called +1.
        nextConfirm = true;
        var qAccept = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: true, snapshot.Title, snapshot.DedupeKey, UnifiedHandler);
        Assert.True(qAccept.Queued);
        Assert.True(queue.TryDequeue(out _, out _, out var workAccept, out _));
        await workAccept!();
        Assert.Equal(4, confirmCalls);
        Assert.Equal(2, execCalls);
    }

    [Fact]
    public async Task WinSxS_ImmediateAndQueued_BothConfirm_AndReCheckApplicability()
    {
        var queue = new TaskQueue();
        var snapshot = CleanOperationDispatch.CreateWinSxSSnapshot(@"C:\");

        bool systemDirExists = true;
        bool rebootRequired = false;
        bool nextConfirm = false;
        int confirmCalls = 0;
        int execCalls = 0;

        Task<CleanDispatchOutcome> UnifiedHandler() => CleanOperationDispatch.ExecuteGuardedAsync(
            isApplicable: () => CleanOperationDispatch.IsWinSxSApplicable(snapshot.TargetDrive, systemDirExists, rebootRequired),
            isWindowsBusy: () => false,
            isBlockedByRunningProcesses: () => false,
            confirm: () => { confirmCalls++; return nextConfirm; },
            execute: () => { execCalls++; return Task.CompletedTask; });

        // Immediate decline -> 0 executions.
        nextConfirm = false;
        var r1 = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: false, snapshot.Title, snapshot.DedupeKey, UnifiedHandler);
        Assert.Equal(CleanDispatchOutcome.DeclinedByUser, r1.ImmediateOutcome);
        Assert.Equal(1, confirmCalls);
        Assert.Equal(0, execCalls);

        // Immediate accept -> 1 execution.
        nextConfirm = true;
        var r2 = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: false, snapshot.Title, snapshot.DedupeKey, UnifiedHandler);
        Assert.Equal(CleanDispatchOutcome.Executed, r2.ImmediateOutcome);
        Assert.Equal(2, confirmCalls);
        Assert.Equal(1, execCalls);

        // Queued decline -> confirms on dequeue, 0 new executions.
        nextConfirm = false;
        var q1 = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: true, snapshot.Title, snapshot.DedupeKey, UnifiedHandler);
        Assert.True(q1.Queued);
        Assert.True(queue.TryDequeue(out _, out _, out var w1, out _));
        await w1!();
        Assert.Equal(3, confirmCalls);
        Assert.Equal(1, execCalls);

        // Queued accept -> confirms on dequeue, +1 execution.
        nextConfirm = true;
        var q2 = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: true, snapshot.Title, snapshot.DedupeKey, UnifiedHandler);
        Assert.True(q2.Queued);
        Assert.True(queue.TryDequeue(out _, out _, out var w2, out _));
        await w2!();
        Assert.Equal(4, confirmCalls);
        Assert.Equal(2, execCalls);

        // Queued, then reboot becomes required before dequeue -> NotApplicable, confirm NOT shown, 0 new executions.
        var q3 = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: true, snapshot.Title, snapshot.DedupeKey, UnifiedHandler);
        Assert.True(q3.Queued);
        rebootRequired = true;
        Assert.True(queue.TryDequeue(out _, out _, out var w3, out _));
        await w3!();
        Assert.Equal(4, confirmCalls);
        Assert.Equal(2, execCalls);
    }

    [Fact]
    public async Task DiskOptimize_QueuedReChecksApplicability_WhenDriveDisappearsWhileWaiting()
    {
        var queue = new TaskQueue();
        var liveDrives = new List<string> { "D" };
        var snapshot = CleanOperationDispatch.CreateDiskOptimizeSnapshot(liveDrives);

        int confirmCalls = 0;
        int execCalls = 0;
        int notApplicableCalls = 0;

        Task<CleanDispatchOutcome> UnifiedHandler() => CleanOperationDispatch.ExecuteGuardedAsync(
            isApplicable: () => CleanOperationDispatch.AreOptimizeDrivesApplicable(snapshot.Drives, liveDrives),
            isWindowsBusy: () => false,
            isBlockedByRunningProcesses: () => false,
            confirm: () => { confirmCalls++; return true; },
            execute: () => { execCalls++; return Task.CompletedTask; },
            onNotApplicable: () => notApplicableCalls++);

        var sub = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: true, snapshot.Title, snapshot.DedupeKey, UnifiedHandler);
        Assert.True(sub.Queued);

        // Drive D is removed before the queued task starts.
        liveDrives.Clear();
        liveDrives.Add("C");

        Assert.True(queue.TryDequeue(out _, out _, out var work, out _));
        await work!();

        Assert.Equal(1, notApplicableCalls);
        Assert.Equal(0, confirmCalls);
        Assert.Equal(0, execCalls);
    }

    [Fact]
    public async Task UnifiedDispatch_PreservesSeparateWindowsBusyAndRunningProcessChecks()
    {
        bool winBusy = true;
        bool procBlocked = false;
        int winBusyHits = 0, procHits = 0, confirmHits = 0, execHits = 0;

        Task<CleanDispatchOutcome> Run(Func<bool>? confirmOverride = null) => CleanOperationDispatch.ExecuteGuardedAsync(
            isApplicable: () => true,
            isWindowsBusy: () => winBusy,
            isBlockedByRunningProcesses: () => procBlocked,
            confirm: confirmOverride ?? (() => { confirmHits++; return true; }),
            execute: () => { execHits++; return Task.CompletedTask; },
            onWindowsBusy: () => winBusyHits++,
            onRunningProcesses: () => procHits++);

        // 1. Windows busy blocks independently.
        var o1 = await Run();
        Assert.Equal(CleanDispatchOutcome.BlockedByWindowsBusy, o1);
        Assert.Equal(1, winBusyHits);
        Assert.Equal(0, procHits);
        Assert.Equal(0, confirmHits);
        Assert.Equal(0, execHits);

        // 2. Running processes block independently when Windows is not busy.
        winBusy = false;
        procBlocked = true;
        var o2 = await Run();
        Assert.Equal(CleanDispatchOutcome.BlockedByRunningProcesses, o2);
        Assert.Equal(1, winBusyHits);
        Assert.Equal(1, procHits);
        Assert.Equal(0, confirmHits);
        Assert.Equal(0, execHits);

        // 3. Windows becomes busy while confirmation dialog is open -> re-checked after dialog, executor 0 times.
        procBlocked = false;
        var o3 = await Run(() => { confirmHits++; winBusy = true; return true; });
        Assert.Equal(CleanDispatchOutcome.BlockedByWindowsBusy, o3);
        Assert.Equal(2, winBusyHits);
        Assert.Equal(1, confirmHits);
        Assert.Equal(0, execHits);

        // 4. Process starts while confirmation dialog is open -> re-checked after dialog, executor 0 times.
        winBusy = false;
        var o4 = await Run(() => { confirmHits++; procBlocked = true; return true; });
        Assert.Equal(CleanDispatchOutcome.BlockedByRunningProcesses, o4);
        Assert.Equal(2, procHits);
        Assert.Equal(2, confirmHits);
        Assert.Equal(0, execHits);
    }

    [Fact]
    public async Task CleanQueue_DedupeKeysDistinguishOperationAndSortedTargets_AndSnapshotsAreImmutable()
    {
        Assert.Equal("clean:optimize:C,D", CleanOperationDispatch.BuildOptimizeDisksKey(new[] { @"d:\", "c:", "C" }));
        Assert.Equal("clean:optimize:C", CleanOperationDispatch.BuildOptimizeDisksKey(new[] { "c:\\" }));
        Assert.Equal("clean:winsxs:C", CleanOperationDispatch.BuildWinSxSKey(@"c:\"));
        Assert.Equal("clean:winsxs:online", CleanOperationDispatch.BuildWinSxSKey(null));
        Assert.Equal("clean:run:tmp,wu_cache", CleanOperationDispatch.BuildCleanRunKey(new[] { "WU_CACHE", "tmp", "TMP" }));
        Assert.NotEqual(
            CleanOperationDispatch.BuildOptimizeDisksKey(new[] { "C" }),
            CleanOperationDispatch.BuildWinSxSKey("C"));
        Assert.NotEqual(
            CleanOperationDispatch.BuildOptimizeDisksKey(new[] { "C", "D" }),
            CleanOperationDispatch.BuildOptimizeDisksKey(new[] { "C" }));

        var catalog = new List<CleanTarget>
        {
            new() { Id = "tmp", Name = "Временные файлы" },
            new() { Id = "wu_cache", Name = "Кэш обновлений Windows" },
            new() { Id = "recycle", Name = "Корзина" },
            new() { Id = "dumps_logs", Name = "Журналы" }
        };
        var liveCheckboxes = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["tmp"] = true,
            ["wu_cache"] = true,
            ["recycle"] = false,
            ["dumps_logs"] = false
        };

        var queue = new TaskQueue();
        var executedBatches = new List<string[]>();

        // Enqueue request A: [tmp, wu_cache]
        var snapA = CleanOperationDispatch.CreateCleanRunSnapshot(catalog.Where(c => liveCheckboxes[c.Id]));
        var subA = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: true, snapA.Title, snapA.DedupeKey, () =>
        {
            var resolved = CleanOperationDispatch.ResolveTargetsFromSnapshot(catalog, snapA);
            executedBatches.Add(resolved.Select(t => t.Id).ToArray());
            return Task.FromResult(CleanDispatchOutcome.Executed);
        });
        Assert.True(subA.Queued);
        Assert.Equal("clean:run:tmp,wu_cache", subA.DedupeKey);

        // Mutate checkboxes to [recycle] and enqueue request B -> stays alongside A!
        liveCheckboxes["tmp"] = false;
        liveCheckboxes["wu_cache"] = false;
        liveCheckboxes["recycle"] = true;

        var snapB = CleanOperationDispatch.CreateCleanRunSnapshot(catalog.Where(c => liveCheckboxes[c.Id]));
        var subB = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: true, snapB.Title, snapB.DedupeKey, () =>
        {
            var resolved = CleanOperationDispatch.ResolveTargetsFromSnapshot(catalog, snapB);
            executedBatches.Add(resolved.Select(t => t.Id).ToArray());
            return Task.FromResult(CleanDispatchOutcome.Executed);
        });
        Assert.True(subB.Queued);
        Assert.Equal("clean:run:recycle", subB.DedupeKey);
        Assert.Equal(2, queue.Count);

        // Duplicate A (different order / casing) is rejected!
        var dupA = CleanOperationDispatch.CreateCleanRunSnapshot(new[] { catalog[1], catalog[0] });
        var subDupA = await CleanOperationDispatch.SubmitOrEnqueueAsync(queue, isBusy: true, dupA.Title, dupA.DedupeKey,
            () => Task.FromResult(CleanDispatchOutcome.Executed));
        Assert.False(subDupA.Queued);
        Assert.True(subDupA.Duplicate);
        Assert.Equal(2, queue.Count);

        // Change checkboxes again to [dumps_logs] before draining!
        liveCheckboxes["recycle"] = false;
        liveCheckboxes["dumps_logs"] = true;

        // Drain A then B -> changing checkboxes after enqueue NEVER alters A or B!
        Assert.True(queue.TryDequeue(out _, out _, out var wA, out _));
        await wA!();
        Assert.True(queue.TryDequeue(out _, out _, out var wB, out _));
        await wB!();

        Assert.Equal(2, executedBatches.Count);
        Assert.Equal(new[] { "tmp", "wu_cache" }, executedBatches[0]);
        Assert.Equal(new[] { "recycle" }, executedBatches[1]);
    }

    // =========================================================================
    // ITEM 4: No green checkmarks for errors, skips, or unstarted actions
    // =========================================================================

    [Fact]
    public void CleanBatch_AllSucceeded_ShowsGreenCheckmarksAndOkBanner()
    {
        var targets = new List<CleanTarget>
        {
            new() { Id = "tmp", Name = "Временные файлы", Size = 10L << 20 },
            new() { Id = "browser_cache", Name = "Кэш браузеров", Size = 5L << 20 }
        };

        var summary = CleanBatchRunner.Execute(
            targets,
            isStopRequested: () => false,
            executeItem: (c, _, _) => new Cleaner.CleanOutcome(c.Size, Skipped: false, Failed: false, Message: null));

        Assert.True(summary.IsFullSuccess);
        Assert.False(summary.Stopped);
        Assert.Equal(2, summary.SucceededCount);
        Assert.Equal(0, summary.SkippedCount);
        Assert.Equal(0, summary.FailedCount);
        Assert.Equal(0, summary.UnstartedCount);
        Assert.Equal(15L << 20, summary.TotalFreedBytes);
        Assert.Equal("Ok", summary.BannerToneBrushKey);
        Assert.DoesNotContain("—", summary.BannerText);
        Assert.DoesNotContain("—", summary.StatusText);

        foreach (var item in summary.Items)
        {
            var row = CleanBatchRunner.FormatRowPresentation(item);
            Assert.True(row.HasGreenCheckmark);
            Assert.Equal("Ok", row.BrushKey);
            Assert.StartsWith("✓ ", row.Text);
        }
    }

    [Fact]
    public void CleanBatch_ErrorsAndSkips_NeverShowGreenCheckmarksOrOkBanner()
    {
        var targets = new List<CleanTarget>
        {
            new() { Id = "tmp", Name = "Временные файлы", Size = 4L << 20 },
            new() { Id = "browser_cache", Name = "Кэш браузеров", Size = 2L << 20 },
            new() { Id = "app_cache", Name = "Кэш Discord и Steam", Size = 0, Count = 0 },
            new() { Id = "recycle", Name = "Корзина", Size = 1L << 20 },
            new() { Id = "leftovers", Name = "Остатки программ", Size = 3L << 20 }
        };

        var summary = CleanBatchRunner.Execute(
            targets,
            isStopRequested: () => false,
            executeItem: (c, _, _) => c.Id switch
            {
                "tmp" => new Cleaner.CleanOutcome(4L << 20, Skipped: false, Failed: false, Message: null),
                "browser_cache" => new Cleaner.CleanOutcome(0, Skipped: true, Failed: false, Message: "Браузер запущен"),
                "app_cache" => new Cleaner.CleanOutcome(0, Skipped: false, Failed: false, Message: null),
                "recycle" => new Cleaner.CleanOutcome(0, Skipped: false, Failed: true, Message: "Нет доступа к корзине"),
                _ => throw new InvalidOperationException("Ошибка доступа к каталогу")
            });

        Assert.False(summary.IsFullSuccess);
        Assert.False(summary.Stopped);
        Assert.Equal(1, summary.SucceededCount);
        Assert.Equal(2, summary.SkippedCount);
        Assert.Equal(2, summary.FailedCount);
        Assert.Equal(0, summary.UnstartedCount);
        Assert.Equal(4L << 20, summary.TotalFreedBytes);
        Assert.Equal("Bad", summary.BannerToneBrushKey);

        // Item 0: Succeeded -> green checkmark allowed.
        var r0 = CleanBatchRunner.FormatRowPresentation(summary.Items[0]);
        Assert.True(r0.HasGreenCheckmark);
        Assert.Equal("Ok", r0.BrushKey);

        // Item 1: Skipped (browser running) -> NO green checkmark.
        Assert.Equal(CleanItemOutcomeKind.Skipped, summary.Items[1].Kind);
        var r1 = CleanBatchRunner.FormatRowPresentation(summary.Items[1]);
        Assert.False(r1.HasGreenCheckmark);
        Assert.Equal("Warn", r1.BrushKey);
        Assert.DoesNotContain("✓", r1.Text);
        Assert.Equal("Браузер запущен", r1.ToolTip);

        // Item 2: Nothing to clean (Size==0, Count==0, Freed==0) -> Skipped, NO green checkmark.
        Assert.Equal(CleanItemOutcomeKind.Skipped, summary.Items[2].Kind);
        var r2 = CleanBatchRunner.FormatRowPresentation(summary.Items[2]);
        Assert.False(r2.HasGreenCheckmark);
        Assert.Equal("Warn", r2.BrushKey);
        Assert.DoesNotContain("✓", r2.Text);
        Assert.Equal("Нечего очищать", r2.ToolTip);

        // Items 3 & 4: Failed & Exception -> NO green checkmark.
        for (int idx = 3; idx <= 4; idx++)
        {
            Assert.Equal(CleanItemOutcomeKind.Failed, summary.Items[idx].Kind);
            var rf = CleanBatchRunner.FormatRowPresentation(summary.Items[idx]);
            Assert.False(rf.HasGreenCheckmark);
            Assert.Equal("Bad", rf.BrushKey);
            Assert.DoesNotContain("✓", rf.Text);
        }

        Assert.Contains("ошибок: 2", summary.StatusText);
        Assert.Contains("пропущено: 2", summary.StatusText);
        Assert.DoesNotContain("—", summary.StatusText);
        Assert.DoesNotContain("—", summary.BannerText);
        Assert.Contains(summary.LogLines, l => l.Contains("ошибок 2") && l.Contains("пропущено 2") && l.Contains("готово 1"));
    }

    [Fact]
    public void CleanBatch_StoppedEarly_MarksRemainingItemsUnstartedWithoutGreenCheckmarks()
    {
        var targets = new List<CleanTarget>
        {
            new() { Id = "tmp", Name = "Временные файлы", Size = 8L << 20 },
            new() { Id = "wu_cache", Name = "Кэш обновлений Windows", Size = 12L << 20 },
            new() { Id = "recycle", Name = "Корзина", Size = 3L << 20 }
        };

        bool stop = false;
        int executedCount = 0;

        var summary = CleanBatchRunner.Execute(
            targets,
            isStopRequested: () => stop,
            executeItem: (c, _, _) =>
            {
                executedCount++;
                stop = true; // user stops batch during item 0
                return new Cleaner.CleanOutcome(8L << 20, Skipped: false, Failed: false, Message: null);
            });

        Assert.Equal(1, executedCount);
        Assert.True(summary.Stopped);
        Assert.False(summary.IsFullSuccess);
        Assert.Equal(1, summary.SucceededCount);
        Assert.Equal(0, summary.SkippedCount);
        Assert.Equal(0, summary.FailedCount);
        Assert.Equal(2, summary.UnstartedCount);
        Assert.Equal("Warn", summary.BannerToneBrushKey);

        Assert.Equal(CleanItemOutcomeKind.Succeeded, summary.Items[0].Kind);
        Assert.True(CleanBatchRunner.FormatRowPresentation(summary.Items[0]).HasGreenCheckmark);

        for (int idx = 1; idx <= 2; idx++)
        {
            Assert.Equal(CleanItemOutcomeKind.Unstarted, summary.Items[idx].Kind);
            var row = CleanBatchRunner.FormatRowPresentation(summary.Items[idx]);
            Assert.False(row.HasGreenCheckmark);
            Assert.Equal("Sub", row.BrushKey);
            Assert.Equal("Остановлено", row.Text);
            Assert.DoesNotContain("✓", row.Text);
        }

        Assert.Contains("не запущено: 2", summary.BannerText);
        Assert.Contains("Очистка остановлена", summary.StatusText);
        Assert.DoesNotContain("—", summary.BannerText);
        Assert.DoesNotContain("—", summary.StatusText);
        Assert.Contains(summary.LogLines, l => l.Contains("не запущено 2"));
    }

    [Fact]
    public void CleanBatch_SkippedOnly_HasWarnBannerAndZeroGreenCheckmarks()
    {
        var targets = new List<CleanTarget>
        {
            new() { Id = "wu_cache", Name = "Кэш обновлений Windows", Size = 50L << 20 }
        };

        var summary = CleanBatchRunner.Execute(
            targets,
            isStopRequested: () => false,
            executeItem: (_, _, _) => new Cleaner.CleanOutcome(0, Skipped: true, Failed: false, Message: "Идёт обновление Windows"));

        Assert.False(summary.IsFullSuccess);
        Assert.Equal(0, summary.SucceededCount);
        Assert.Equal(1, summary.SkippedCount);
        Assert.Equal("Warn", summary.BannerToneBrushKey);
        Assert.All(summary.Items, i => Assert.False(CleanBatchRunner.FormatRowPresentation(i).HasGreenCheckmark));
    }

    // =========================================================================
    // ITEM 6: Scan limits, concurrency, cancellation, generation & 200 vs 20,000
    // =========================================================================

    [Fact]
    public async Task CleanScanCoordinator_FiveRapidRecalculations_OnlyLatestCommits_AndRespectsConcurrencyLimit()
    {
        using var coordinator = new CleanScanCoordinator(maxConcurrency: 2);
        var committedByBatch = new ConcurrentDictionary<int, int>();
        var cache = new ConcurrentDictionary<string, int>();

        int active = 0;
        int peak = 0;

        void RecordEnter()
        {
            int cur = Interlocked.Increment(ref active);
            while (true)
            {
                int observed = Volatile.Read(ref peak);
                if (cur <= observed || Interlocked.CompareExchange(ref peak, cur, observed) == observed)
                    break;
            }
        }

        var allTasks = new List<Task>();
        var categories = new[] { "tmp", "wu_cache", "browser_cache", "app_cache", "dumps_logs", "leftovers" };
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        for (int b = 1; b <= 5; b++)
        {
            int batchNum = b;
            var batch = coordinator.BeginSizeBatch(resetCache: true);

            // Also fire a preview scan concurrently against the same shared coordinator to test shared semaphore.
            var previewTicket = coordinator.BeginPreview("tmp");
            allTasks.Add(Task.Run(async () =>
            {
                using (previewTicket)
                {
                    try
                    {
                        await coordinator.RunPreviewAsync(previewTicket, async ct =>
                        {
                            RecordEnter();
                            try
                            {
                                await startGate.Task.WaitAsync(ct);
                                await Task.Delay(15, ct);
                                return batchNum;
                            }
                            finally
                            {
                                Interlocked.Decrement(ref active);
                            }
                        });
                    }
                    catch (OperationCanceledException) { }
                }
            }));

            allTasks.Add(Task.Run(async () =>
            {
                using (batch)
                {
                    await Task.WhenAll(categories.Select(async cat =>
                    {
                        try
                        {
                            int value = await coordinator.RunSizeItemAsync(batch, async ct =>
                            {
                                RecordEnter();
                                try
                                {
                                    await startGate.Task.WaitAsync(ct);
                                    await Task.Delay(20, ct);
                                    return batchNum * 100;
                                }
                                finally
                                {
                                    Interlocked.Decrement(ref active);
                                }
                            });

                            if (coordinator.TryCommitSize(batch, () => cache[cat] = value))
                                committedByBatch.AddOrUpdate(batchNum, 1, (_, prev) => prev + 1);
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }));
                }
            }));
        }

        // Release only after all 5 rapid recalculations have been initiated so batches 1..4 are deterministically superseded.
        startGate.TrySetResult();
        await Task.WhenAll(allTasks);

        Assert.InRange(peak, 1, 2);
        for (int oldBatch = 1; oldBatch <= 4; oldBatch++)
            Assert.Equal(0, committedByBatch.GetValueOrDefault(oldBatch));
        Assert.Equal(categories.Length, committedByBatch.GetValueOrDefault(5));
        foreach (var cat in categories)
            Assert.Equal(500, cache[cat]);
    }

    [Fact]
    public async Task CleanScanCoordinator_TabSwitch_CancelsInFlightScansImmediately()
    {
        using var coordinator = new CleanScanCoordinator(maxConcurrency: 2);
        using var sizeBatch = coordinator.BeginSizeBatch(resetCache: false);
        using var previewTicket = coordinator.BeginPreview("tmp");

        var sizeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previewStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var sizeTask = coordinator.RunSizeItemAsync(sizeBatch, async ct =>
        {
            sizeStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return 123L;
        });
        var previewTask = coordinator.RunPreviewAsync(previewTicket, async ct =>
        {
            previewStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return "preview";
        });

        await Task.WhenAll(sizeStarted.Task, previewStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));

        // Simulate leaving PageClean (PageClean.IsVisibleChanged -> CancelCleanBackgroundScans -> CancelAll).
        coordinator.CancelAll();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sizeTask.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => previewTask.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.True(sizeBatch.Token.IsCancellationRequested);
        Assert.True(previewTicket.Token.IsCancellationRequested);
        Assert.False(coordinator.TryCommitSize(sizeBatch, () => throw new Exception("Must not commit after tab switch")));
        Assert.False(coordinator.TryCommitPreview(previewTicket, () => throw new Exception("Must not commit after tab switch")));
    }

    [Fact]
    public async Task CleanScanCoordinator_LateResponseAfterCacheReset_IsDiscardedAndDoesNotOverwriteCache()
    {
        using var coordinator = new CleanScanCoordinator(maxConcurrency: 2);
        var sizeCache = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var previewCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        using var staleSizeBatch = coordinator.BeginSizeBatch(resetCache: false);
        using var stalePreview = coordinator.BeginPreview("tmp");

        var releaseLateWorkers = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workersEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int entered = 0;

        // Deliberately ignore ct inside worker body to simulate a slow/late response arriving after cache reset.
        var lateSizeTask = coordinator.RunSizeItemAsync(staleSizeBatch, async _ =>
        {
            if (Interlocked.Increment(ref entered) == 2) workersEntered.TrySetResult();
            await releaseLateWorkers.Task;
            return 999_999L;
        });
        var latePreviewTask = coordinator.RunPreviewAsync(stalePreview, async _ =>
        {
            if (Interlocked.Increment(ref entered) == 2) workersEntered.TrySetResult();
            await releaseLateWorkers.Task;
            return "STALE_PREVIEW";
        });

        await workersEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Reset cache while old workers are still in-flight.
        coordinator.ResetAllCaches();
        sizeCache.Clear();
        previewCache.Clear();

        // Release late responses and verify both are rejected on commit.
        releaseLateWorkers.TrySetResult();
        long lateSize = await lateSizeTask.WaitAsync(TimeSpan.FromSeconds(5));
        string latePreview = await latePreviewTask.WaitAsync(TimeSpan.FromSeconds(5));

        bool sizeCommitted = coordinator.TryCommitSize(staleSizeBatch, () => sizeCache["tmp"] = lateSize);
        bool previewCommitted = coordinator.TryCommitPreview(stalePreview, () => previewCache["tmp"] = latePreview);

        Assert.False(sizeCommitted);
        Assert.False(previewCommitted);
        Assert.Empty(sizeCache);
        Assert.Empty(previewCache);
    }

    [Fact]
    public void CleanPreview_CancellationPropagatesIntoRealDirectoryEnumeration()
    {
        using var area = new TempCleanArea();
        for (int i = 0; i < 40; i++)
            area.AddOldFile($"f_{i:D3}.tmp", 64);

        var target = new CleanTarget { Id = "tmp", Name = "Temp", Paths = new[] { area.Root } };
        var allowedRoots = new[] { area.Root };

        using var cts = new CancellationTokenSource();
        int enumerated = 0;

        Assert.Throws<OperationCanceledException>(() =>
        {
            foreach (var _ in CleanPreview.EnumerateTargetFiles(area.Root, target, allowedRoots, cts.Token))
            {
                enumerated++;
                if (enumerated == 5)
                    cts.Cancel();
            }
        });

        Assert.Equal(5, enumerated);

        Assert.Throws<OperationCanceledException>(() =>
            CleanPreview.PreviewDirectories("tmp", "Temp", target, allowedRoots, maxItems: 200, maxScanFiles: 20_000, ct: cts.Token));
        Assert.Throws<OperationCanceledException>(() =>
            CleanPreview.MeasureDirectories(target, allowedRoots, ct: cts.Token, maxScanFiles: 20_000));
    }

    [Fact]
    public void CleanPreview_Distinguishes200ListCapFrom20000ScanCap_AndSummaryMarksIncompleteEstimate()
    {
        // 1. Display-capped at 200, full scan completed (ListTruncated = true, ScanTruncated = false).
        var entries500 = Enumerable.Range(1, 500)
            .Select(i => new CleanPreviewItem($@"C:\temp\file_{i:D4}.tmp", 1024L * i, false))
            .ToList();
        var listOnlyCapped = CleanPreview.BuildFromEntries("tmp", "Временные файлы", entries500, maxItems: 200, scanTruncated: false);

        Assert.True(listOnlyCapped.ListTruncated);
        Assert.False(listOnlyCapped.ScanTruncated);
        Assert.True(listOnlyCapped.Truncated);
        Assert.Equal(200, listOnlyCapped.Items.Count);
        Assert.Equal(500, listOnlyCapped.TotalCount);

        string listSummary = CleanPreview.FormatPreviewSummary(listOnlyCapped);
        Assert.Contains("Найдено: 500", listSummary);
        Assert.Contains("показаны 200 самых крупных", listSummary);
        Assert.DoesNotContain("неполная оценка", listSummary);
        Assert.DoesNotContain("20 000", listSummary);
        Assert.DoesNotContain("—", listSummary);

        // 2. Scan-capped at 20,000 AND display-capped at 200 (ListTruncated = true, ScanTruncated = true).
        var entries20k = Enumerable.Range(1, 20_000)
            .Select(i => new CleanPreviewItem($@"C:\temp\f_{i:D5}.tmp", 100L, false))
            .ToList();
        var scanAndListCapped = CleanPreview.BuildFromEntries("tmp", "Временные файлы", entries20k, maxItems: 200, scanTruncated: true);

        Assert.True(scanAndListCapped.ListTruncated);
        Assert.True(scanAndListCapped.ScanTruncated);
        Assert.True(scanAndListCapped.Truncated);
        Assert.Equal(200, scanAndListCapped.Items.Count);
        Assert.Equal(20_000, scanAndListCapped.TotalCount);
        Assert.Equal(2_000_000L, scanAndListCapped.TotalBytes);

        string scanSummary = CleanPreview.FormatPreviewSummary(scanAndListCapped);
        Assert.Contains("Проверено: 20000", scanSummary);
        Assert.Contains("от ", scanSummary);
        Assert.Contains("показаны 200 самых крупных", scanSummary);
        Assert.Contains("неполная оценка (достигнут лимит 20 000 файлов)", scanSummary);
        Assert.DoesNotContain("—", scanSummary);

        // 3. Scan-capped without list cap (e.g. leftovers folder hit 20,000 files, only 50 entries shown).
        var entries50 = Enumerable.Range(1, 50)
            .Select(i => new CleanPreviewItem($@"C:\leftovers\dir_{i}", 4096L, true))
            .ToList();
        var scanOnlyCapped = CleanPreview.BuildFromEntries("leftovers", "Остатки", entries50, maxItems: 200, scanTruncated: true);

        Assert.False(scanOnlyCapped.ListTruncated);
        Assert.True(scanOnlyCapped.ScanTruncated);
        Assert.True(scanOnlyCapped.Truncated);

        string scanOnlySummary = CleanPreview.FormatPreviewSummary(scanOnlyCapped);
        Assert.Contains("неполная оценка (достигнут лимит 20 000 файлов)", scanOnlySummary);
        Assert.DoesNotContain("самых крупных", scanOnlySummary);
        Assert.DoesNotContain("—", scanOnlySummary);

        // 4. Size label formatting in MainWindow.Clean marks incomplete estimate explicitly.
        var (truncLabel, truncTip) = CleanPreview.FormatSizeLabel(50L << 20, 0, scanTruncated: true);
        Assert.StartsWith("от ", truncLabel);
        Assert.NotNull(truncTip);
        Assert.Contains("Неполная оценка (достигнут лимит 20 000 файлов)", truncTip);
        Assert.DoesNotContain("—", truncTip);

        var (exactLabel, exactTip) = CleanPreview.FormatSizeLabel(50L << 20, 0, scanTruncated: false);
        Assert.False(exactLabel.StartsWith("от ", StringComparison.Ordinal));
        Assert.Null(exactTip);

        // 5. Real directory scan limit boundary: exact limit != truncated, limit+1 == ScanTruncated.
        using var area = new TempCleanArea();
        for (int i = 0; i < 5; i++)
            area.AddOldFile($"exact_{i}.tmp", 128);
        var target = new CleanTarget { Id = "tmp", Name = "Temp", Paths = new[] { area.Root } };
        var allowed = new[] { area.Root };

        var exactPreview = CleanPreview.PreviewDirectories("tmp", "Temp", target, allowed, maxItems: 200, maxScanFiles: 5);
        var exactMeasure = CleanPreview.MeasureDirectories(target, allowed, maxScanFiles: 5);
        Assert.False(exactPreview.ScanTruncated);
        Assert.Equal(5, exactPreview.TotalCount);
        Assert.False(exactMeasure.ScanTruncated);
        Assert.Equal(5 * 128, exactMeasure.Bytes);

        area.AddOldFile("sixth.tmp", 128);
        var overPreview = CleanPreview.PreviewDirectories("tmp", "Temp", target, allowed, maxItems: 200, maxScanFiles: 5);
        var overMeasure = CleanPreview.MeasureDirectories(target, allowed, maxScanFiles: 5);
        Assert.True(overPreview.ScanTruncated);
        Assert.True(overPreview.Truncated);
        Assert.Equal(5, overPreview.TotalCount);
        Assert.True(overMeasure.ScanTruncated);
        Assert.Equal(5 * 128, overMeasure.Bytes);
    }

    // =========================================================================
    // ITEM 7: CleanPreview.BuildFromEntries optimization & exhaustive tests
    // =========================================================================

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(199)]
    [InlineData(200)]
    [InlineData(201)]
    [InlineData(20_000)]
    [InlineData(20_001)]
    public void BuildFromEntries_HandlesBoundaryCountsAndTotalsAllValidEntries(int count)
    {
        var entries = Enumerable.Range(1, count)
            .Select(i => new CleanPreviewItem($@"C:\temp\item_{i:D5}.tmp", i, false));

        var result = CleanPreview.BuildFromEntries("tmp", "Временные файлы", entries, maxItems: CleanPreview.DefaultMaxItems);

        long expectedTotalBytes = (long)count * (count + 1) / 2;
        int expectedItems = Math.Min(count, CleanPreview.DefaultMaxItems);
        bool expectedListTruncated = count > CleanPreview.DefaultMaxItems;

        Assert.Equal(count, result.TotalCount);
        Assert.Equal(expectedTotalBytes, result.TotalBytes);
        Assert.Equal(expectedItems, result.Items.Count);
        Assert.Equal(expectedListTruncated, result.ListTruncated);
        Assert.False(result.ScanTruncated);
        Assert.Equal(expectedListTruncated, result.Truncated);

        if (expectedItems > 0)
        {
            Assert.Equal(count, result.Items[0].Bytes);
            Assert.Equal(count - expectedItems + 1, result.Items[^1].Bytes);
            for (int i = 1; i < result.Items.Count; i++)
                Assert.True(result.Items[i - 1].Bytes >= result.Items[i].Bytes);
        }
    }

    [Fact]
    public void BuildFromEntries_EnumeratesInputOnlyOnce()
    {
        var source = new SinglePassEnumerable<CleanPreviewItem>(
            Enumerable.Range(1, 350).Select(i => new CleanPreviewItem($@"C:\temp\file_{i}.tmp", i * 10L, false)));

        var result = CleanPreview.BuildFromEntries("tmp", "Temp", source, maxItems: 200);

        Assert.Equal(1, source.EnumerationCount);
        Assert.Equal(350, result.TotalCount);
        Assert.Equal(200, result.Items.Count);
        Assert.Equal(350L * 351L / 2L * 10L, result.TotalBytes);
    }

    [Fact]
    public void BuildFromEntries_PreservesTieStabilityAndCaseInsensitivePathOrdering()
    {
        var first = new CleanPreviewItem(@"C:\Cache\dup.bin", 500, false, "first");
        var second = new CleanPreviewItem(@"c:\cache\DUP.BIN", 500, false, "second");
        var third = new CleanPreviewItem(@"C:\CACHE\Dup.Bin", 500, false, "third");
        var alphaLower = new CleanPreviewItem(@"C:\Cache\alpha.bin", 500, false, "alpha");
        var zetaUpper = new CleanPreviewItem(@"C:\Cache\ZETA.BIN", 500, false, "zeta");

        var result = CleanPreview.BuildFromEntries(
            "cache",
            "Cache",
            new[] { zetaUpper, first, second, alphaLower, third },
            maxItems: 3);

        Assert.Equal(5, result.TotalCount);
        Assert.Equal(2500, result.TotalBytes);
        Assert.True(result.ListTruncated);
        Assert.Equal(3, result.Items.Count);
        Assert.Same(alphaLower, result.Items[0]);
        Assert.Same(first, result.Items[1]);
        Assert.Same(second, result.Items[2]);
    }

    [Fact]
    public void BuildFromEntries_FiltersNullsAndBlankPaths_ClampsNegativeSizesAndMaxItems()
    {
        var entries = new CleanPreviewItem?[]
        {
            null,
            new CleanPreviewItem("", 9999, false),
            new CleanPreviewItem("   \t\r\n", 8888, false),
            new CleanPreviewItem(@"C:\temp\neg_small.tmp", -100, false),
            new CleanPreviewItem(@"C:\temp\neg_one.tmp", -1, false),
            new CleanPreviewItem(@"C:\temp\zero.tmp", 0, false),
            new CleanPreviewItem(@"C:\temp\pos.tmp", 250, false)
        };

        // Cast away nullability to test defensive filtering of null entries at runtime.
        var all = CleanPreview.BuildFromEntries("tmp", "Temp", entries!, maxItems: 10);
        Assert.Equal(4, all.TotalCount);
        Assert.Equal(250, all.TotalBytes); // negative sizes clamped to 0 in TotalBytes
        Assert.False(all.ListTruncated);
        Assert.Equal(
            new[] { @"C:\temp\pos.tmp", @"C:\temp\zero.tmp", @"C:\temp\neg_one.tmp", @"C:\temp\neg_small.tmp" },
            all.Items.Select(x => x.Path).ToArray());

        foreach (int badCap in new[] { 0, -1, -500, int.MinValue })
        {
            var capped = CleanPreview.BuildFromEntries("tmp", "Temp", entries!, maxItems: badCap);
            Assert.Equal(4, capped.TotalCount);
            Assert.Equal(250, capped.TotalBytes);
            Assert.Single(capped.Items);
            Assert.Equal(@"C:\temp\pos.tmp", capped.Items[0].Path);
            Assert.True(capped.ListTruncated);
            Assert.True(capped.Truncated);
        }
    }

    [Theory]
    [InlineData(5, 10, false, false, false, false)]
    [InlineData(10, 10, false, false, false, false)]
    [InlineData(11, 10, false, true, false, true)]
    [InlineData(5, 10, true, false, true, true)]
    [InlineData(11, 10, true, true, true, true)]
    public void BuildFromEntries_TruncationFlagsTruthTable(
        int count,
        int maxItems,
        bool scanTruncated,
        bool expectedListTruncated,
        bool expectedScanTruncated,
        bool expectedTruncated)
    {
        var entries = Enumerable.Range(1, count).Select(i => new CleanPreviewItem($@"C:\t\{i}.tmp", i, false));
        var res = CleanPreview.BuildFromEntries("tmp", "Temp", entries, maxItems: maxItems, scanTruncated: scanTruncated);

        Assert.Equal(expectedListTruncated, res.ListTruncated);
        Assert.Equal(expectedScanTruncated, res.ScanTruncated);
        Assert.Equal(expectedTruncated, res.Truncated);
    }

    [Fact]
    public void BuildFromEntries_MatchesOriginalAlgorithm_And_PriorityQueueWithIndexTieBreaker()
    {
        var rng = new Random(20261231);
        var pathPool = new[]
        {
            @"C:\Temp\alpha.tmp",
            @"c:\temp\ALPHA.TMP",
            @"C:\Temp\Beta.tmp",
            @"C:\temp\beta.TMP",
            @"C:\Temp\gamma.log",
            @"C:\Temp\delta\sub.dat",
            @"c:\temp\DELTA\SUB.DAT",
            @"C:\Temp\omega.cache"
        };
        var sizePool = new long[] { -50, -1, 0, 0, 10, 10, 512, 512, 4096, 65536, 1_048_576 };

        var entries = new List<CleanPreviewItem?>(2500);
        for (int i = 0; i < 2500; i++)
        {
            int kind = rng.Next(20);
            if (kind == 0)
            {
                entries.Add(null);
                continue;
            }
            if (kind == 1)
            {
                entries.Add(new CleanPreviewItem("   ", 99_999, false, $"blank-{i}"));
                continue;
            }

            string path = rng.Next(3) == 0
                ? pathPool[rng.Next(pathPool.Length)]
                : $@"C:\Temp\u_{rng.Next(600):D4}_{(rng.Next(2) == 0 ? "a" : "A")}.tmp";
            long bytes = rng.Next(2) == 0 ? sizePool[rng.Next(sizePool.Length)] : rng.Next(-10, 50_000);
            entries.Add(new CleanPreviewItem(path, bytes, false, $"idx-{i}"));
        }

        foreach (int maxItems in new[] { 0, 1, 7, 50, 200, 1000, 5000 })
        {
            var actual = CleanPreview.BuildFromEntries("tmp", "Temp", entries!, maxItems: maxItems);
            var baseline = ReferenceOriginalBuildFromEntries("tmp", "Temp", entries!, maxItems: maxItems);
            var pqResult = ReferencePriorityQueueBuildFromEntries("tmp", "Temp", entries!, maxItems: maxItems);

            Assert.Equal(baseline.TotalCount, actual.TotalCount);
            Assert.Equal(baseline.TotalBytes, actual.TotalBytes);
            Assert.Equal(baseline.Truncated, actual.Truncated);
            Assert.Equal(baseline.Items.Count, actual.Items.Count);

            Assert.Equal(pqResult.TotalCount, actual.TotalCount);
            Assert.Equal(pqResult.TotalBytes, actual.TotalBytes);
            Assert.Equal(pqResult.Truncated, actual.Truncated);
            Assert.Equal(pqResult.Items.Count, actual.Items.Count);

            for (int i = 0; i < actual.Items.Count; i++)
            {
                Assert.Same(baseline.Items[i], actual.Items[i]);
                Assert.Same(pqResult.Items[i], actual.Items[i]);
            }
        }
    }

    private static CleanPreviewResult ReferenceOriginalBuildFromEntries(
        string targetId,
        string targetName,
        IEnumerable<CleanPreviewItem> entries,
        int maxItems)
    {
        int cap = Math.Max(1, maxItems);
        var list = entries
            .Where(e => e != null && !string.IsNullOrWhiteSpace(e.Path))
            .OrderByDescending(e => e.Bytes)
            .ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        long totalBytes = 0;
        foreach (var item in list)
            totalBytes += Math.Max(0, item.Bytes);

        int totalCount = list.Count;
        bool truncated = totalCount > cap;
        var capped = totalCount > cap ? list.Take(cap).ToList() : list;

        return new CleanPreviewResult(targetId, targetName, capped, totalCount, totalBytes, truncated);
    }

    private readonly record struct PreviewPriorityKey(long Bytes, string Path, int Index);

    private sealed class WorstFirstPreviewKeyComparer : IComparer<PreviewPriorityKey>
    {
        public static readonly WorstFirstPreviewKeyComparer Instance = new();

        public int Compare(PreviewPriorityKey x, PreviewPriorityKey y)
        {
            // Reverse of best-first so min-heap root holds the worst item among the top-K candidates.
            int cmp = x.Bytes.CompareTo(y.Bytes);
            if (cmp != 0) return cmp;
            cmp = StringComparer.OrdinalIgnoreCase.Compare(y.Path, x.Path);
            if (cmp != 0) return cmp;
            return y.Index.CompareTo(x.Index);
        }
    }

    private static CleanPreviewResult ReferencePriorityQueueBuildFromEntries(
        string targetId,
        string targetName,
        IEnumerable<CleanPreviewItem> entries,
        int maxItems)
    {
        int cap = Math.Max(1, maxItems);
        var pq = new PriorityQueue<CleanPreviewItem, PreviewPriorityKey>(cap + 1, WorstFirstPreviewKeyComparer.Instance);
        int totalCount = 0;
        long totalBytes = 0;
        int index = 0;

        foreach (var item in entries)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Path))
                continue;

            totalCount++;
            totalBytes += Math.Max(0, item.Bytes);

            var key = new PreviewPriorityKey(item.Bytes, item.Path, index++);
            if (pq.Count < cap)
            {
                pq.Enqueue(item, key);
            }
            else if (pq.TryPeek(out _, out var worstKey) && WorstFirstPreviewKeyComparer.Instance.Compare(key, worstKey) > 0)
            {
                pq.DequeueEnqueue(item, key);
            }
        }

        var top = new List<CleanPreviewItem>(pq.Count);
        while (pq.Count > 0)
            top.Add(pq.Dequeue());
        top.Reverse();

        return new CleanPreviewResult(targetId, targetName, top, totalCount, totalBytes, totalCount > cap);
    }

    private sealed class SinglePassEnumerable<T>(IEnumerable<T> inner) : IEnumerable<T>
    {
        public int EnumerationCount { get; private set; }

        public IEnumerator<T> GetEnumerator()
        {
            if (++EnumerationCount > 1)
                throw new InvalidOperationException("Entries sequence was enumerated more than once.");
            return inner.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class TempCleanArea : IDisposable
    {
        internal string Root { get; } = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "audit-clean-test-" + Guid.NewGuid().ToString("N")));

        internal TempCleanArea() => Directory.CreateDirectory(Root);

        internal string AddOldFile(string relative, int byteSize, int ageHours = 10)
        {
            string path = Path.GetFullPath(Path.Combine(Root, relative));
            if (!path.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(nameof(relative));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[byteSize]);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-ageHours));
            return path;
        }

        public void Dispose()
        {
            try
            {
                string? baseFinal = SafeFs.RootFinal(AppContext.BaseDirectory);
                if (baseFinal != null) SafeFs.DeleteTree(Root, baseFinal, true);
                else if (Directory.Exists(Root)) Directory.Delete(Root, true);
            }
            catch { }
        }
    }
}
