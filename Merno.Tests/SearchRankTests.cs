// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;
using Xunit;

namespace Merno.Tests;

/// <summary>«Поиск»: «edge» должен находить сначала программу Microsoft Edge, а не настройку про него.</summary>
public class SearchRankTests
{
    [Theory]
    [InlineData("Edge", "edge", 0)]
    [InlineData("Microsoft Edge", "edge", 1)]
    [InlineData("Dota 2", "dota", 0)]
    [InlineData("Outlook (новый)", "outlook", 0)]
    [InlineData("Knowledge base", "edge", 2)]
    [InlineData("Chrome", "edge", 3)]
    public void WordStartBeatsMiddle(string title, string q, int rank) => Assert.Equal(rank, MainWindow.TitleRank(title, q));

    [Fact]
    public void InstalledBeforeTweaks() => Assert.True(MainWindow.KindRank("Установлена") < MainWindow.KindRank("Настройка Windows"));

    [Fact]
    public void CatalogBeforeWingetBeforeTweaks()
    {
        Assert.True(MainWindow.KindRank("Программа") < MainWindow.KindRank("winget"));
        Assert.True(MainWindow.KindRank("winget") < MainWindow.KindRank("Настройка Windows"));
    }

    [Fact]
    public void RecentQueriesDeduplicateAndCapAtFive()
    {
        var recent = new List<string>();
        MainWindow.AddRecentQuery(recent, "   ");
        MainWindow.AddRecentQuery(recent, null);
        Assert.Empty(recent);

        foreach (var q in new[] { "частота", "автозагрузка", "Opera", "ОЗУ", "масштаб", "драйвер" })
            MainWindow.AddRecentQuery(recent, q);

        Assert.Equal(5, recent.Count);
        Assert.Equal("драйвер", recent[0]);
        Assert.DoesNotContain("частота", recent);

        // Повторный ввод с другим регистром поднимает запрос наверх без дубля
        MainWindow.AddRecentQuery(recent, "  opera ");
        Assert.Equal(5, recent.Count);
        Assert.Equal("opera", recent[0]);
        Assert.Equal(1, recent.Count(x => x.Equals("opera", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void DeduplicateWingetResultsRemovesCatalogInstalledAndYandex()
    {
        var catalog = new List<AppItem>
        {
            new() { name = "7-Zip", winget = "7zip.7zip" },
            new() { name = "VLC", winget = "VideoLAN.VLC" }
        };
        var installed = new[] { "Mozilla Firefox" };
        var winget = new List<AppItem>
        {
            new() { name = "7-Zip (dup id)", winget = "7ZIP.7ZIP" },
            new() { name = "VLC", winget = "Other.VLC" },
            new() { name = "Mozilla Firefox", winget = "Mozilla.Firefox" },
            new() { name = "Яндекс Браузер", winget = "Yandex.Browser" },
            new() { name = "App1", winget = "Org.App1" },
            new() { name = "App2", winget = "Org.App2" },
            new() { name = "App3", winget = "Org.App3" },
            new() { name = "App4", winget = "Org.App4" },
            new() { name = "App5", winget = "Org.App5" },
            new() { name = "App6", winget = "Org.App6" },
            new() { name = "App7", winget = "Org.App7" }
        };

        var filtered = MainWindow.DeduplicateWingetResults(winget, catalog, installed, limit: 6);
        Assert.Equal(6, filtered.Count);
        Assert.Equal(new[] { "App1", "App2", "App3", "App4", "App5", "App6" }, filtered.Select(a => a.name).ToArray());
    }
}
