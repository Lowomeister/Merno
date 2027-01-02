// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;
using Merno.Core;

namespace Merno.Tests;

public class AuditTrayAndRecycleBinTests
{
    private const long Gb = 1L << 30;

    [Fact]
    public void RecycleBin_FiveGbFreedOnlyOnD_WhileCUnchanged_ReportsFiveGbNotZero()
    {
        string[] volumes = { @"C:\", @"D:\" };
        bool emptied = false;

        var outcome = Cleaner.CleanRecycleBinCore(
            targetName: "Корзина",
            enumerateVolumes: () => volumes,
            queryRecycleBin: root => root.StartsWith("D", StringComparison.OrdinalIgnoreCase)
                ? (emptied ? 0L : 5 * Gb)
                : 0L,
            queryFreeSpace: root => root.StartsWith("D", StringComparison.OrdinalIgnoreCase)
                ? (emptied ? 205 * Gb : 200 * Gb)
                : 100 * Gb, // C: stays completely unchanged
            emptyRecycleBin: () => { emptied = true; return (true, null); },
            logOk: _ => { },
            logWarn: _ => { });

        Assert.False(outcome.Failed);
        Assert.False(outcome.Skipped);
        Assert.False(outcome.FreedUnavailable);
        Assert.Equal(5 * Gb, outcome.Freed);

        // Also works when only per-volume free space deltas are available (SHQueryRecycleBin unavailable).
        emptied = false;
        var freeSpaceOnly = Cleaner.CleanRecycleBinCore(
            targetName: "Корзина",
            enumerateVolumes: () => volumes,
            queryRecycleBin: _ => null,
            queryFreeSpace: root => root.StartsWith("D", StringComparison.OrdinalIgnoreCase)
                ? (emptied ? 205 * Gb : 200 * Gb)
                : 100 * Gb,
            emptyRecycleBin: () => { emptied = true; return (true, null); },
            logOk: _ => { },
            logWarn: _ => { });

        Assert.False(freeSpaceOnly.Failed);
        Assert.False(freeSpaceOnly.FreedUnavailable);
        Assert.Equal(5 * Gb, freeSpaceOnly.Freed);

        // Unrelated background free-space jump on C: does not pollute Recycle Bin accounting when C: Recycle Bin was 0->0.
        emptied = false;
        var isolatedC = Cleaner.CleanRecycleBinCore(
            targetName: "Корзина",
            enumerateVolumes: () => volumes,
            queryRecycleBin: root => root.StartsWith("D", StringComparison.OrdinalIgnoreCase)
                ? (emptied ? 0L : 5 * Gb)
                : 0L,
            queryFreeSpace: root => root.StartsWith("D", StringComparison.OrdinalIgnoreCase)
                ? (emptied ? 205 * Gb : 200 * Gb)
                : (emptied ? 102 * Gb : 100 * Gb),
            emptyRecycleBin: () => { emptied = true; return (true, null); },
            logOk: _ => { },
            logWarn: _ => { });

        Assert.Equal(5 * Gb, isolatedC.Freed);
    }

    [Fact]
    public void RecycleBin_VolumeMeasurementUnavailable_ReportsExplicitlyInsteadOfZeroBytes()
    {
        var outcome = Cleaner.CleanRecycleBinCore(
            targetName: "Корзина",
            enumerateVolumes: () => new[] { @"C:\", @"D:\" },
            queryRecycleBin: _ => null,
            queryFreeSpace: _ => null,
            emptyRecycleBin: () => (true, null),
            logOk: _ => { },
            logWarn: _ => { });

        Assert.False(outcome.Failed);
        Assert.False(outcome.Skipped);
        Assert.True(outcome.FreedUnavailable);
        Assert.Equal(0, outcome.Freed);
        Assert.NotNull(outcome.Message);
        Assert.Contains("измерить", outcome.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0 Б", outcome.Message);

        // Main batch cleanup runner must NOT misclassify unmeasurable Recycle Bin as Skipped ("Нечего очищать") or show "0 Б".
        var target = new CleanTarget { Id = "recycle", Name = "Корзина", Recycle = true, Size = 0 };
        var summary = CleanBatchRunner.Execute(
            new[] { target },
            isStopRequested: () => false,
            executeItem: (_, _, _) => outcome);

        Assert.Equal(1, summary.SucceededCount);
        Assert.Equal(0, summary.SkippedCount);
        Assert.True(summary.AnyFreedUnavailable);
        Assert.Contains("Измерить освобождённое место не удалось", summary.BannerText);
        Assert.DoesNotContain("0 Б", summary.BannerText);
        Assert.DoesNotContain("—", summary.BannerText);
        Assert.DoesNotContain("0 Б", summary.StatusText);

        var row = CleanBatchRunner.FormatRowPresentation(summary.Items[0]);
        Assert.True(row.HasGreenCheckmark);
        Assert.Equal("✓ Очищено", row.Text);
        Assert.DoesNotContain("0 Б", row.Text);

        // Tray recycle message also explicitly reports unavailable measurement instead of "Корзина уже пустая" / "0 Б".
        string trayMsg = CleanBatchRunner.FormatTrayRecycleMessage(summary);
        Assert.Contains("измерить освобождённое место не удалось", trayMsg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0 Б", trayMsg);
        Assert.DoesNotContain("уже пустая", trayMsg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RecycleBin_PartiallyUnavailableVolumes_ReportsFreedAndListsUnmeasuredVolume()
    {
        bool emptied = false;
        var outcome = Cleaner.CleanRecycleBinCore(
            targetName: "Корзина",
            enumerateVolumes: () => new[] { @"C:\", @"D:\", @"E:\" },
            queryRecycleBin: root => root[0] switch
            {
                'C' => 0L,
                'D' => emptied ? 0L : 5 * Gb,
                _ => null
            },
            queryFreeSpace: root => root[0] switch
            {
                'C' => 100 * Gb,
                'D' => emptied ? 205 * Gb : 200 * Gb,
                _ => null
            },
            emptyRecycleBin: () => { emptied = true; return (true, null); },
            logOk: _ => { },
            logWarn: _ => { });

        Assert.False(outcome.Failed);
        Assert.True(outcome.FreedUnavailable);
        Assert.Equal(5 * Gb, outcome.Freed);
        Assert.Contains("E:", outcome.Message);

        var target = new CleanTarget { Id = "recycle", Name = "Корзина", Recycle = true, Size = 5 * Gb };
        var summary = CleanBatchRunner.Execute(new[] { target }, () => false, (_, _, _) => outcome);
        Assert.True(summary.AnyFreedUnavailable);
        Assert.Contains("часть томов не удалось измерить", summary.BannerText, StringComparison.OrdinalIgnoreCase);

        string trayMsg = CleanBatchRunner.FormatTrayRecycleMessage(summary);
        Assert.Contains("5", trayMsg);
        Assert.Contains("часть томов не удалось измерить", trayMsg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RecycleBin_EstimateAndPreview_SeparatesPerVolumeAndExplicitlyFlagsUnavailable()
    {
        var estimate = Cleaner.MeasureRecycleBinEstimateCore(
            enumerateVolumes: () => new[] { @"C:\", @"D:\" },
            queryVolumeRecycleBin: root => root.StartsWith("D", StringComparison.OrdinalIgnoreCase)
                ? (true, 5 * Gb, 12)
                : (true, 0, 0));

        Assert.False(estimate.MeasurementUnavailable);
        Assert.False(estimate.AnyUnavailable);
        Assert.Equal(5 * Gb, estimate.TotalBytes);
        Assert.Equal(2, estimate.Volumes.Count);

        var preview = CleanPreview.PreviewRecycleBin("recycle", "Корзина", estimate);
        Assert.False(preview.SizeUnavailable);
        Assert.Equal(5 * Gb, preview.TotalBytes);
        Assert.Single(preview.Items);
        Assert.Equal("Корзина (D:)", preview.Items[0].Path);
        Assert.Equal(5 * Gb, preview.Items[0].Bytes);

        // When all volumes fail measurement -> SizeUnavailable = true, never says "Корзина Windows пуста."
        var unavailableEstimate = Cleaner.MeasureRecycleBinEstimateCore(
            enumerateVolumes: () => new[] { @"C:\", @"D:\" },
            queryVolumeRecycleBin: _ => (false, 0, 0));

        Assert.True(unavailableEstimate.MeasurementUnavailable);
        Assert.Null(unavailableEstimate.TotalBytes);

        var unavailablePreview = CleanPreview.PreviewRecycleBin("recycle", "Корзина", unavailableEstimate);
        Assert.True(unavailablePreview.SizeUnavailable);
        Assert.Contains("Не удалось измерить", unavailablePreview.Note);
        Assert.DoesNotContain("Корзина Windows пуста", unavailablePreview.Note);

        // When C: is 0 and D: is unavailable -> never claims the whole Recycle Bin is empty.
        var partialEmpty = Cleaner.MeasureRecycleBinEstimateCore(
            enumerateVolumes: () => new[] { @"C:\", @"D:\" },
            queryVolumeRecycleBin: root => root.StartsWith("C", StringComparison.OrdinalIgnoreCase)
                ? (true, 0, 0)
                : (false, 0, 0));
        var partialPreview = CleanPreview.PreviewRecycleBin("recycle", "Корзина", partialEmpty);
        Assert.Contains("D:", partialPreview.Note);
        Assert.DoesNotContain("Корзина Windows пуста.", partialPreview.Note);
    }

    [Fact]
    public void TrayQuickClean_ReportsErrorsAndSkipsConsistently_AndExcludesNonDefaultCategories()
    {
        var catalog = new List<CleanTarget>
        {
            new() { Id = "tmp", Name = "Временные файлы", Default = true, Size = 10L << 20 },
            new() { Id = "wu_cache", Name = "Кэш обновлений Windows", Default = true, StopWU = true, Size = 50L << 20 },
            new() { Id = "extra_default", Name = "Дополнительный кэш", Default = true, Size = 4L << 20 },
            new() { Id = "recycle", Name = "Корзина", Default = false, Recycle = true, Size = 5 * Gb },
            new() { Id = "leftovers", Name = "Остатки программ", Default = false, Leftovers = true, Size = 1L << 20 }
        };

        var executedIds = new List<string>();
        var (summary, affectedIds, message) = CleanBatchRunner.RunTrayQuickClean(
            catalog,
            executeTarget: c =>
            {
                executedIds.Add(c.Id);
                return c.Id switch
                {
                    "tmp" => new Cleaner.CleanOutcome(10L << 20, Skipped: false, Failed: false, Message: null),
                    "wu_cache" => new Cleaner.CleanOutcome(0, Skipped: true, Failed: false, Message: "Идёт обновление Windows"),
                    _ => new Cleaner.CleanOutcome(0, Skipped: false, Failed: true, Message: "Нет доступа к папке")
                };
            });

        Assert.Equal(new[] { "tmp", "wu_cache", "extra_default" }, executedIds);
        Assert.DoesNotContain("recycle", executedIds);
        Assert.DoesNotContain("leftovers", executedIds);

        Assert.False(summary.IsFullSuccess);
        Assert.Equal(1, summary.SucceededCount);
        Assert.Equal(1, summary.SkippedCount);
        Assert.Equal(1, summary.FailedCount);
        Assert.Equal(10L << 20, summary.TotalFreedBytes);

        Assert.Contains("ошибок: 1", message);
        Assert.Contains("пропущено: 1", message);
        Assert.DoesNotContain("—", message);
        Assert.Contains(summary.LogLines, l => l.Contains("пропущено (Идёт обновление Windows)"));
        Assert.Contains(summary.LogLines, l => l.Contains("ошибка (Нет доступа к папке)"));

        // Succeeded and Failed categories are invalidated; Skipped category is untouched.
        Assert.Contains("tmp", affectedIds);
        Assert.Contains("extra_default", affectedIds);
        Assert.DoesNotContain("wu_cache", affectedIds);
    }

    [Fact]
    public void TrayQuickClean_InvalidatesCachedSizeAndPreviewCacheForAffectedCategoriesOnly()
    {
        using var scans = new CleanScanQueue(concurrency: 2);
        var measuredAt = new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var previewCache = new Dictionary<string, CleanPreviewResult>(StringComparer.OrdinalIgnoreCase);

        var tmp = new CleanTarget { Id = "tmp", Name = "Временные файлы", Default = true, Size = 20L << 20 };
        var wu = new CleanTarget { Id = "wu_cache", Name = "Кэш обновлений Windows", Default = true, StopWU = true, Size = 40L << 20 };
        var recycle = new CleanTarget { Id = "recycle", Name = "Корзина", Default = false, Recycle = true, Size = 5 * Gb };

        var catalog = new[] { tmp, wu, recycle };
        foreach (var c in catalog)
        {
            long v = scans.GetVersion(c.Id);
            var preview = CleanPreview.BuildFromEntries(c.Id, c.Name, new[] { new CleanPreviewItem(@"C:\fake\" + c.Id, c.Size, false) });
            Assert.True(scans.TryPublish(c.Id, v, c.Size, 1, isComplete: true, preview: preview, out var snap));
            measuredAt[c.Id] = snap.MeasuredAt;
            previewCache[c.Id] = preview;
        }

        long tmpPreCleanVersion = scans.GetVersion("tmp");

        var (_, affectedIds, _) = CleanBatchRunner.RunTrayQuickClean(
            catalog,
            executeTarget: c => c.Id == "tmp"
                ? new Cleaner.CleanOutcome(20L << 20, Skipped: false, Failed: false, Message: null)
                : new Cleaner.CleanOutcome(0, Skipped: true, Failed: false, Message: "Занято"));

        Assert.Equal(new[] { "tmp" }, affectedIds);

        // Apply post-change invalidation (same steps as MainWindow.InvalidateCleanCategoriesAfterChanges).
        scans.Invalidate(affectedIds);
        var affectedTargets = catalog.Where(c => affectedIds.Contains(c.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        MainWindow.ResetCleanedTargets(affectedTargets, measuredAt);
        foreach (var id in affectedIds)
            previewCache.Remove(id);

        // Affected category ("tmp") has both cached size and preview cleared, and late pre-clean responses are rejected.
        Assert.Equal(-2, tmp.Size);
        Assert.False(measuredAt.ContainsKey("tmp"));
        Assert.False(previewCache.ContainsKey("tmp"));
        Assert.False(scans.TryGetSnapshot("tmp", out _));
        Assert.False(scans.TryPublish("tmp", tmpPreCleanVersion, 20L << 20, 1, isComplete: true, preview: null, out _));

        // Skipped ("wu_cache") and untouched ("recycle") retain their valid caches.
        Assert.Equal(40L << 20, wu.Size);
        Assert.True(measuredAt.ContainsKey("wu_cache"));
        Assert.True(previewCache.ContainsKey("wu_cache"));
        Assert.True(scans.TryGetSnapshot("wu_cache", out _));

        Assert.Equal(5 * Gb, recycle.Size);
        Assert.True(measuredAt.ContainsKey("recycle"));
        Assert.True(previewCache.ContainsKey("recycle"));
        Assert.True(scans.TryGetSnapshot("recycle", out _));
    }

    [Fact]
    public void TrayRecycle_FreesFiveGbOnD_ReportsFiveGbAndInvalidatesRecycleCache()
    {
        using var scans = new CleanScanQueue(concurrency: 2);
        var recycle = new CleanTarget { Id = "recycle", Name = "Корзина", Recycle = true, Size = -2 };
        var preview = CleanPreview.BuildFromEntries("recycle", "Корзина", new[] { new CleanPreviewItem("Корзина (D:)", 5 * Gb, true) });
        long preVersion = scans.GetVersion("recycle");
        Assert.True(scans.TryPublish("recycle", preVersion, 5 * Gb, 1, isComplete: true, preview: preview, out _));

        bool emptied = false;
        var (summary, affectedIds, message) = CleanBatchRunner.RunTrayRecycle(
            recycle,
            measureEstimate: () => Cleaner.MeasureRecycleBinEstimateCore(
                () => new[] { @"C:\", @"D:\" },
                root => root.StartsWith("D", StringComparison.OrdinalIgnoreCase) ? (true, 5 * Gb, 3) : (true, 0, 0)),
            executeTarget: c => Cleaner.CleanRecycleBinCore(
                c.Name,
                () => new[] { @"C:\", @"D:\" },
                root => root.StartsWith("D", StringComparison.OrdinalIgnoreCase) ? (emptied ? 0L : 5 * Gb) : 0L,
                root => root.StartsWith("D", StringComparison.OrdinalIgnoreCase) ? (emptied ? 205 * Gb : 200 * Gb) : 100 * Gb,
                () => { emptied = true; return (true, null); },
                _ => { },
                _ => { }));

        Assert.True(summary.IsFullSuccess);
        Assert.Equal(5 * Gb, summary.TotalFreedBytes);
        Assert.Equal(new[] { "recycle" }, affectedIds);
        Assert.Contains("5", message);
        Assert.DoesNotContain("0 Б", message);
        Assert.DoesNotContain("уже пустая", message, StringComparison.OrdinalIgnoreCase);

        scans.Invalidate(affectedIds);
        Assert.False(scans.TryGetSnapshot("recycle", out _));
        Assert.False(scans.TryPublish("recycle", preVersion, 5 * Gb, 1, isComplete: true, preview: preview, out _));
    }
}
