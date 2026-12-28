// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Merno.Tests;

public class UiFitTests
{
    private static string SourceRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Merno.csproj"))) return d.FullName;
        throw new DirectoryNotFoundException("Не найдена папка с Merno.csproj");
    }

    [Fact]
    public void CatalogDescriptionsAndQuickInfoStayWithinTheVisibleLengthBudget()
    {
        string root = SourceRoot();
        var tooLong = new List<string>();
        using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Assets", "apps.json"))))
        foreach (var app in doc.RootElement.EnumerateArray())
        {
            string desc = app.GetProperty("desc").GetString() ?? "";
            if (desc.Length > 38) tooLong.Add($"apps.json: {app.GetProperty("name").GetString()} ({desc.Length})");
        }

        string quickSource = File.ReadAllText(Path.Combine(root, "MainWindow", "Tools", "MainWindow.Quick.cs"));
        var quickBlock = Regex.Match(quickSource, @"QuickInfo\s*=\s*new\(\)\s*\{(?<b>.*?)\n    \};", RegexOptions.Singleline).Groups["b"].Value;
        var quickItems = Regex.Matches(quickBlock, @"\[""(?<id>[^""]+)""\]\s*=\s*""(?<text>[^""]+)""");
        Assert.Equal(44, quickItems.Count);
        foreach (Match item in quickItems)
        {
            string text = item.Groups["text"].Value;
            if (text.Length > 38) tooLong.Add($"QuickInfo[{item.Groups["id"].Value}] ({text.Length})");
        }

        Assert.Empty(tooLong);
    }

    [Theory]
    [InlineData(820, 2, 1)]
    [InlineData(1010, 2, 2)]
    [InlineData(820, 3, 1)]
    [InlineData(1010, 3, 2)]
    [InlineData(1076, 3, 2)]
    [InlineData(1519, 3, 2)]
    [InlineData(1520, 3, 3)]
    [InlineData(1920, 1, 1)]
    public void CatalogCardColumnsRespectMinimumCardWidth(double width, int mode, int expected)
        => Assert.Equal(expected, MainWindow.CalcShowcaseColumns(mode, width));

    [Theory]
    [InlineData(730, 1)]
    [InlineData(789, 1)]
    [InlineData(790, 2)]
    [InlineData(1189, 2)]
    [InlineData(1190, 3)]
    [InlineData(1589, 3)]
    [InlineData(1590, 4)]
    [InlineData(2560, 4)]
    public void QuickTileColumnsRespectMinimumTileWidth(double width, int expected)
        => Assert.Equal(expected, QuickTilePanel.ColumnsFor(width));

    [Theory]
    [InlineData(623, 1)]
    [InlineData(709, 1)]
    [InlineData(710, 2)]
    [InlineData(1069, 2)]
    [InlineData(1070, 3)]
    [InlineData(1920, 3)]
    public void ToolsTileColumnsRespectMinimumTileWidth(double width, int expected)
        => Assert.Equal(expected, MainWindow.ToolColumns(width));

    [Theory]
    [InlineData(835, 1)]
    [InlineData(1009, 1)]
    [InlineData(1010, 2)]
    [InlineData(1519, 2)]
    [InlineData(1520, 3)]
    [InlineData(1920, 3)]
    public void FlowColumnsFitRequestedModesWithoutNarrowColumns(double width, int expected)
        => Assert.Equal(expected, FlowColumns.FitColumns(width, 500, 10, 3));

    [Fact]
    public void VisibleUiSourcesDoNotUseCharacterEllipsis()
    {
        string root = SourceRoot();
        var files = new List<string>
        {
            Path.Combine(root, "MainWindow.xaml"),
            Path.Combine(root, "Themes", "Dark.xaml")
        };
        files.AddRange(Directory.GetFiles(root, "MainWindow*.cs", SearchOption.TopDirectoryOnly));
        string mainWindowDir = Path.Combine(root, "MainWindow");
        if (Directory.Exists(mainWindowDir))
            files.AddRange(Directory.GetFiles(mainWindowDir, "MainWindow*.cs", SearchOption.AllDirectories));

        var offenders = files
            .Where(file => File.ReadAllText(file).Contains("TextTrimming", StringComparison.Ordinal))
            .Select(file => Path.GetFileName(file))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void ReleaseHighlightWrapsLongNotableLineInsteadOfCuttingIt()
    {
        string line = "Added support for a very long release-note line that must remain completely readable in the updates list " + new string('x', 80);

        string highlight = Merno.Core.Apps.FilterReleaseHighlight(line);

        Assert.Equal("Новое: " + line, highlight);
        Assert.DoesNotContain("…", highlight);
    }
}
