// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class PresetDescriptionTests
{
    [Fact]
    public void FormatPresetTooltip_WhenEmpty_ReturnsNull()
    {
        Assert.Null(MainWindow.FormatPresetTooltip(Array.Empty<string>()));
        Assert.Null(MainWindow.FormatPresetTooltip(new[] { "", "   " }));
    }

    [Fact]
    public void FormatPresetTooltip_OneItem_UsesSingularAndListsItem()
    {
        var result = MainWindow.FormatPresetTooltip(new[] { "Включить игровой режим" });

        Assert.Equal("Отметит ещё 1 настройку:\n• Включить игровой режим", result);
    }

    [Fact]
    public void FormatPresetTooltip_TwoToThreeItems_UsesFewPluralAndListsAll()
    {
        var two = MainWindow.FormatPresetTooltip(new[]
        {
            "Включить игровой режим",
            "Отключить фоновую запись игр"
        });
        Assert.Equal(
            "Отметит ещё 2 настройки:\n• Включить игровой режим\n• Отключить фоновую запись игр",
            two);

        var three = MainWindow.FormatPresetTooltip(new[]
        {
            "Включить игровой режим",
            "Отключить фоновую запись игр",
            "Отключить ускорение мыши"
        });
        Assert.Equal(
            "Отметит ещё 3 настройки:\n• Включить игровой режим\n• Отключить фоновую запись игр\n• Отключить ускорение мыши",
            three);
    }

    [Fact]
    public void FormatPresetTooltip_SixItems_ListsAllWithoutTruncation()
    {
        var items = new[] { "Пункт 1", "Пункт 2", "Пункт 3", "Пункт 4", "Пункт 5", "Пункт 6" };
        var result = MainWindow.FormatPresetTooltip(items);

        Assert.NotNull(result);
        Assert.StartsWith("Отметит ещё 6 настроек:\n", result);
        foreach (var item in items)
            Assert.Contains("• " + item, result);
        Assert.DoesNotContain("и ещё", result);
    }

    [Fact]
    public void FormatPresetTooltip_MoreThanSixItems_TruncatesWithRemainingCount()
    {
        var items = new[]
        {
            "Пункт 1", "Пункт 2", "Пункт 3", "Пункт 4",
            "Пункт 5", "Пункт 6", "Пункт 7", "Пункт 8"
        };
        var result = MainWindow.FormatPresetTooltip(items);

        Assert.NotNull(result);
        var lines = result.Split('\n');
        Assert.Equal(8, lines.Length);
        Assert.Equal("Отметит ещё 8 настроек:", lines[0]);
        Assert.Equal("• Пункт 1", lines[1]);
        Assert.Equal("• Пункт 6", lines[6]);
        Assert.Equal("… и ещё 2", lines[7]);
        Assert.DoesNotContain("Пункт 7", result);
        Assert.DoesNotContain("Пункт 8", result);
    }

    [Fact]
    public void FormatPresetTooltip_WithGamingPresetCatalogNames_FormatsExpectedSummary()
    {
        var all = Catalog.All();
        var namesById = all.ToDictionary(t => t.Id, t => t.Name, StringComparer.Ordinal);
        var gamingNames = Catalog.Preset("gaming", all).Select(id => namesById[id]).ToList();

        var result = MainWindow.FormatPresetTooltip(gamingNames);

        Assert.NotNull(result);
        Assert.StartsWith($"Отметит ещё {gamingNames.Count} ", result);
        Assert.Contains("• " + gamingNames[0], result);
        if (gamingNames.Count > 6)
            Assert.EndsWith($"… и ещё {gamingNames.Count - 6}", result);
    }
}
