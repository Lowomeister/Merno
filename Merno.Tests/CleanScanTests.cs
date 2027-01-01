// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class CleanScanTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(200)]
    [InlineData(50000)]
    public void StreamingPreviewMatchesStableSortWithTiesAndLateLargeFiles(int limit)
    {
        var files = Enumerable.Range(0, 25_000)
            .Select(i => new CleanPreviewItem(i % 2 == 0 ? "Test" : "test", i % 53 - 1, false, i.ToString()))
            .Append(new("last", 500_000, false))
            .ToArray();
        int passes = 0;
        IEnumerable<CleanPreviewItem> Read()
        {
            Assert.Equal(1, ++passes);
            yield return null;
            yield return new("  ", long.MaxValue, false);
            foreach (var item in files) yield return item;
        }

        var result = CleanPreview.BuildFromEntries("test", "Test", Read(), limit);
        Assert.Equal(files.OrderByDescending(f => f.Bytes).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(limit, 1)), result.Items);
        Assert.Equal(files.Length, result.TotalCount);
        Assert.Equal(files.Sum(f => Math.Max(0, f.Bytes)), result.TotalBytes);
        Assert.Equal(files.Length > limit, result.Truncated);
    }

    [Fact]
    public void PathBreaksSizeTiesEvenAcrossHeapBoundary()
    {
        var result = CleanPreview.BuildFromEntries("test", "Test",
            new[] { "z", "m", "D", "a" }.Select(p => new CleanPreviewItem(p, 1, true)), 2);
        Assert.Equal(new[] { "a", "D" }, result.Items.Select(x => x.Path));
    }

    [Fact]
    public void CancelBeforeEnumerationDoesNotTouchTheSystem()
    {
        var ct = new CancellationToken(canceled: true);
        var target = new CleanTarget { Id = "tmp" };
        Assert.Throws<OperationCanceledException>(() => CleanPreview.Preview(target, ct: ct));
        Assert.Throws<OperationCanceledException>(() => Cleaner.Files("", target, [], ct: ct).ToArray());
        Assert.Throws<OperationCanceledException>(() => Leftovers.Scan(ct));
    }

    [Fact]
    public async Task SharedPreviewContinuesForMeasurementWhenPanelCollapses()
    {
        using var queue = new CleanScanQueue(1);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observed = default;
        var preview = queue.RunAsync("tmp", false, ct => { observed = ct; return finish.Task; });
        var measure = queue.RunAsync("tmp", true, _ => throw new InvalidOperationException("Duplicate"));
        queue.Cancel("tmp", previewOnly: true);
        Assert.False(observed.IsCancellationRequested);
        Assert.Same(preview, measure);
        finish.SetResult();
        await measure;
    }

    [Fact]
    public async Task StaleRequestCannotRemoveItsReplacementOrStartQueuedWork()
    {
        using var queue = new CleanScanQueue(1);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken old = default;
        var first = queue.RunAsync("tmp", false, ct => { old = ct; return finish.Task; });
        var other = queue.RunAsync("app_cache", true, _ => throw new InvalidOperationException("Cancelled"));
        queue.CancelAll();
        Assert.True(old.IsCancellationRequested);
        await other;
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacement = queue.RunAsync("tmp", true, _ => next.Task);
        finish.SetResult();
        await first;
        Assert.Same(replacement, queue.RunAsync("tmp", true, _ => throw new InvalidOperationException("Duplicate")));
        next.SetResult();
        await replacement;
    }

    [Fact]
    public async Task DisposalWhileRunningCancelsWorkAndDefersSlotDisposal()
    {
        using var queue = new CleanScanQueue(1);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observed = default;
        var active = queue.RunAsync("tmp", true, ct => { observed = ct; return finish.Task; });
        var pending = queue.RunAsync("apps", false, _ => throw new InvalidOperationException("Must not start"));
        queue.Dispose();
        Assert.True(observed.IsCancellationRequested);
        finish.SetResult();
        await Task.WhenAll(active, pending);
        Assert.Throws<ObjectDisposedException>(() => { _ = queue.RunAsync("tmp", true, _ => Task.CompletedTask); });
    }

    [Fact]
    public void DismTimeoutDoesNotStartConcurrentRepairOrReportSuccess()
    {
        var result = Tools.RepairCore(() => (-1, Sh.TimedOut),
            () => throw new InvalidOperationException("SFC must not start"), (_, _) => { });
        Assert.False(result.Ok);
        Assert.Contains("DISM", result.Message);
        Assert.Contains("может ещё выполняться", Cleaner.WinSxSError(-1, Sh.TimedOut));
        Assert.Contains("87", Cleaner.WinSxSError(87, "private output"));
        Assert.Null(Cleaner.WinSxSError(0, ""));
    }

    [Fact]
    public void SfcTimeoutDoesNotSuggestRestartWhileItMayStillBeRunning()
    {
        var result = Tools.RepairCore(() => (0, ""), () => (-1, Sh.TimedOut), (_, _) => { });
        Assert.False(result.Ok);
        Assert.Contains("SFC", result.Message);
        Assert.Contains("Не выключайте", result.Message);
    }
}
