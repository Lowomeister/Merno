// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;

namespace Merno.Tests;

public class DiskAnalyzerViewTests
{
    private static DiskFolderInfo Folder(string path, string label, long bytes) => new(path, label, bytes);

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("C:", @"C:\")]
    [InlineData("  d:  ", @"d:\")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"E:\Games", @"E:\Games")]
    public void NormalizeDriveRoot_HandlesBareLetterTrailingSlashAndWhitespace(string? input, string expected)
    {
        Assert.Equal(expected, DiskAnalyzerView.NormalizeDriveRoot(input));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("C:", @"C:\")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:\Windows\", @"C:\Windows")]
    [InlineData(@"D:\Games\Steam\", @"D:\Games\Steam")]
    public void NormalizeFolderPath_PreservesDriveRootAndTrimsSubfolderSeparators(string input, string expected)
    {
        Assert.Equal(expected, DiskAnalyzerView.NormalizeFolderPath(input));
    }

    [Fact]
    public void IsAtDriveRoot_MatchesNullEmptyAndEquivalentCaseInsensitiveRoots()
    {
        Assert.True(DiskAnalyzerView.IsAtDriveRoot(null, @"C:\"));
        Assert.True(DiskAnalyzerView.IsAtDriveRoot("", @"C:\"));
        Assert.True(DiskAnalyzerView.IsAtDriveRoot("c:", @"C:\"));
        Assert.True(DiskAnalyzerView.IsAtDriveRoot(@"C:\", "c:"));
        Assert.False(DiskAnalyzerView.IsAtDriveRoot(@"C:\Windows", @"C:\"));
    }

    [Fact]
    public void GetParentFolderPath_ClampsAtDriveRootAndNavigatesUpSubfolders()
    {
        Assert.Equal(@"C:\", DiskAnalyzerView.GetParentFolderPath(@"C:\", @"C:\"));
        Assert.Equal(@"C:\", DiskAnalyzerView.GetParentFolderPath(@"C:\Users", "C:"));
        Assert.Equal(@"C:\Users", DiskAnalyzerView.GetParentFolderPath(@"C:\Users\Admin\", @"C:\"));
        Assert.Equal(@"D:\", DiskAnalyzerView.GetParentFolderPath("", "D:"));
    }

    [Fact]
    public void GetFolderDisplayName_ReturnsLeafOrDriveRoot()
    {
        Assert.Equal("Steam", DiskAnalyzerView.GetFolderDisplayName(@"D:\Games\Steam\"));
        Assert.Equal(@"C:\", DiskAnalyzerView.GetFolderDisplayName("C:"));
        Assert.Equal("", DiskAnalyzerView.GetFolderDisplayName("   "));
    }

    [Fact]
    public void BuildBreadcrumbSegments_SplitsDriveAndSubfoldersDeterministically()
    {
        var rootOnly = DiskAnalyzerView.BuildBreadcrumbSegments("C:", @"C:\");
        Assert.Single(rootOnly);
        Assert.Equal((@"C:\", @"C:\"), rootOnly[0]);

        var nested = DiskAnalyzerView.BuildBreadcrumbSegments(@"C:\", @"C:\Users\Admin\Downloads\");
        Assert.Equal(new (string, string)[]
        {
            (@"C:\", @"C:\"),
            ("Users", @"C:\Users"),
            ("Admin", @"C:\Users\Admin"),
            ("Downloads", @"C:\Users\Admin\Downloads")
        }, nested);

        // Folder on another drive falls back to folder's own root.
        var otherDrive = DiskAnalyzerView.BuildBreadcrumbSegments(@"C:\", @"D:\Games\Mods");
        Assert.Equal(new (string, string)[]
        {
            (@"D:\", @"D:\"),
            ("Games", @"D:\Games"),
            ("Mods", @"D:\Games\Mods")
        }, otherDrive);
    }

    [Fact]
    public void FormatRelativePath_StripsMatchingDriveRootAndFallsBackToLabel()
    {
        Assert.Equal(@"Users\Admin", DiskAnalyzerView.FormatRelativePath(@"C:\Users\Admin", @"C:\", "Admin"));
        Assert.Equal(@"Users\Admin", DiskAnalyzerView.FormatRelativePath(@"c:\Users\Admin", @"C:\", "Admin"));
        Assert.Equal("RootLabel", DiskAnalyzerView.FormatRelativePath(@"C:\", @"C:\", "RootLabel"));
        Assert.Equal(@"D:\Other", DiskAnalyzerView.FormatRelativePath(@"D:\Other", @"C:\", "Other"));
        Assert.Equal("", DiskAnalyzerView.FormatRelativePath("   ", @"C:\", "Fallback"));
    }

    [Theory]
    [InlineData(256L * 1024 * 1024 * 1024, "256 ГБ")]
    [InlineData(512L * 1024 * 1024 * 1024, "512 ГБ")]
    [InlineData(1024L * 1024 * 1024 * 1024, "1 ТБ")]
    [InlineData(1536L * 1024 * 1024 * 1024, "1,5 ТБ")]
    [InlineData(2048L * 1024 * 1024 * 1024, "2 ТБ")]
    public void FormatDriveCapacity_FormatsRuGbAndTbLabels(long bytes, string expected)
    {
        Assert.Equal(expected, DiskAnalyzerView.FormatDriveCapacity(bytes));
    }

    [Fact]
    public void GetLimitShortLabel_MatchesRussianUiLabels()
    {
        Assert.Equal("Топ 10", DiskAnalyzerView.GetLimitShortLabel(DiskAnalyzeLimitMode.Top10));
        Assert.Equal("Топ 30", DiskAnalyzerView.GetLimitShortLabel(DiskAnalyzeLimitMode.Top30));
        Assert.Equal("Все", DiskAnalyzerView.GetLimitShortLabel(DiskAnalyzeLimitMode.All));
    }

    [Fact]
    public void FilterFolders_Top10AndTop30SliceWithoutTinyCount()
    {
        var items = Enumerable.Range(1, 40)
            .Select(i => Folder($@"C:\F{i}", $"F{i}", (50 - i) * 1024L * 1024))
            .ToList();

        var top10 = DiskAnalyzerView.FilterFolders(items, DiskAnalyzeLimitMode.Top10, includeTiny: false);
        Assert.Equal(10, top10.Items.Count);
        Assert.Equal(0, top10.HiddenTinyCount);

        var top30 = DiskAnalyzerView.FilterFolders(items, DiskAnalyzeLimitMode.Top30, includeTiny: false);
        Assert.Equal(30, top30.Items.Count);
        Assert.Equal(0, top30.HiddenTinyCount);
    }

    [Fact]
    public void FilterFolders_AllModeHidesTinyFoldersAfterIndex30UnlessIncluded()
    {
        const long mb = 1024L * 1024;
        var items = new List<DiskFolderInfo>();
        // First 30 items always kept even if below 10 MB threshold.
        for (int i = 0; i < 30; i++)
            items.Add(Folder($@"C:\Top{i}", $"Top{i}", 1 * mb));
        // Beyond index 30: one at threshold (10 MB), one above (15 MB), two below (9 MB, 1 MB).
        items.Add(Folder(@"C:\KeepAtThreshold", "KeepAtThreshold", DiskAnalyzerView.NoiseThresholdBytes));
        items.Add(Folder(@"C:\KeepAbove", "KeepAbove", 15 * mb));
        items.Add(Folder(@"C:\Tiny1", "Tiny1", 9 * mb));
        items.Add(Folder(@"C:\Tiny2", "Tiny2", 1 * mb));

        var filtered = DiskAnalyzerView.FilterFolders(items, DiskAnalyzeLimitMode.All, includeTiny: false);
        Assert.Equal(32, filtered.Items.Count);
        Assert.Equal(2, filtered.HiddenTinyCount);
        Assert.Contains(filtered.Items, x => x.Label == "KeepAtThreshold");
        Assert.DoesNotContain(filtered.Items, x => x.Label == "Tiny1");

        var withTiny = DiskAnalyzerView.FilterFolders(items, DiskAnalyzeLimitMode.All, includeTiny: true);
        Assert.Equal(34, withTiny.Items.Count);
        Assert.Equal(0, withTiny.HiddenTinyCount);
    }

    [Fact]
    public void SliceRootPageAndDrillPage_ComputePaginationCountsAndSums()
    {
        var items = Enumerable.Range(1, 65)
            .Select(i => Folder($@"C:\F{i}", $"F{i}", i * 100L))
            .ToList();

        var rootFirst = DiskAnalyzerView.SliceRootPage(items, DiskAnalyzeLimitMode.All, DiskAnalyzerView.AnalyzeChunkSize, hiddenTinyCount: 3);
        Assert.Equal(50, rootFirst.RenderCount);
        Assert.Equal(15, rootFirst.Remaining);
        Assert.Equal(15, rootFirst.NextBatch);
        Assert.True(rootFirst.HasMoreFooter);
        Assert.Equal(Enumerable.Range(1, 50).Sum(i => i * 100L), rootFirst.ShownBytes);

        int nextCap = DiskAnalyzerView.NextChunkCap(rootFirst.RenderCount, items.Count, DiskAnalyzerView.AnalyzeChunkSize);
        Assert.Equal(65, nextCap);

        var rootSecond = DiskAnalyzerView.SliceRootPage(items, DiskAnalyzeLimitMode.All, nextCap, hiddenTinyCount: 3);
        Assert.Equal(65, rootSecond.RenderCount);
        Assert.Equal(0, rootSecond.Remaining);
        Assert.True(rootSecond.HasMoreFooter); // hiddenTinyCount > 0 keeps footer

        var rootNoMore = DiskAnalyzerView.SliceRootPage(items, DiskAnalyzeLimitMode.Top10, allRenderCap: 5, hiddenTinyCount: 0);
        Assert.Equal(65, rootNoMore.RenderCount); // Top10 ignores allRenderCap
        Assert.False(rootNoMore.HasMoreFooter);

        var drill = DiskAnalyzerView.SliceDrillPage(items, DiskAnalyzerView.DrillChunkSize);
        Assert.Equal(25, drill.RenderCount);
        Assert.Equal(40, drill.Remaining);
        Assert.Equal(25, drill.NextBatch);
        Assert.True(drill.HasMoreFooter);
        Assert.Equal(50, DiskAnalyzerView.NextChunkCap(25, 65, DiskAnalyzerView.DrillChunkSize));
    }
}
