// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using System.Globalization;
using System.Text.Json;

namespace Merno.Tests;

public class WhatsNewTests
{
    [Theory]
    [InlineData("next:2.5.2", "next:2.5.2", null, false)]
    [InlineData("next:2.5.2", "2.5.2", null, true)]
    [InlineData("2.5.2", "", null, true)]
    [InlineData("2.5.2", "2.5.1", null, true)]
    [InlineData("2.5.2.2", "2.5.2.1", "2.5.2.1", false)]
    [InlineData("2.5.2.2", "2.5.2.1", "2.5.2.2", true)]
    [InlineData("2.5.2.2", "2.5.2.1", "invalid", false)]
    public void NewsUsesExactDraftMarkerOrNewerRevision(string current, string seen, string? since, bool expected)
    {
        Assert.Equal(expected, MainWindow.ShouldShowNews(current, seen, [null, since]));
    }

    [Fact]
    public void ReadSeenWhatsNewVersionPrefersHighestParsedVersionAcrossUserAndCommonDirs()
    {
        string dir = Path.Combine(Path.GetTempPath(), "merno-wn-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string userFile = Path.Combine(dir, "user", "whatsnew-seen.txt");
            string commonFile = Path.Combine(dir, "common", "whatsnew-seen.txt");

            // Missing files return empty string.
            Assert.Equal("", MainWindow.ReadSeenWhatsNewVersion(userFile, commonFile));

            // Legacy common file only (e.g. from older admin run).
            MainWindow.WriteSeenWhatsNewVersion(commonFile, "1.0.1");
            Assert.Equal("1.0.1", MainWindow.ReadSeenWhatsNewVersion(userFile, commonFile));

            // Newer version written to per-user writable dir wins over older common file.
            MainWindow.WriteSeenWhatsNewVersion(userFile, "2.0.0");
            Assert.Equal("2.0.0", MainWindow.ReadSeenWhatsNewVersion(userFile, commonFile));

            // Newer version in common dir also wins over older user dir.
            MainWindow.WriteSeenWhatsNewVersion(commonFile, "2.0.1");
            Assert.Equal("2.0.1", MainWindow.ReadSeenWhatsNewVersion(userFile, commonFile));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void DraftWhatsNewItemsAreDatedAndNewestFirst()
    {
        string root = FindSourceRoot();
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Assets", "whatsnew.json")));
        var next = doc.RootElement.EnumerateArray()
            .SingleOrDefault(v => v.GetProperty("version").GetString() == "next");
        if (next.ValueKind == JsonValueKind.Undefined)
            return; // Release commits replace the "next" draft block with a concrete version number.
        var items = next.GetProperty("items").EnumerateArray().ToList();
        Assert.NotEmpty(items);

        DateTime? previous = null;
        foreach (var item in items)
        {
            Assert.True(item.TryGetProperty("date", out var dateEl), "У пункта next нет даты: " + item);
            string date = dateEl.GetString() ?? "";
            Assert.True(DateTime.TryParseExact(date, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed),
                "Дата пункта next должна быть в формате ДД.ММ.ГГГГ: " + date);
            Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("text").GetString()));
            if (previous != null) Assert.True(parsed <= previous.Value, "Свежие пункты next должны идти первыми: " + date);
            previous = parsed;
        }
    }

    [Fact]
    public void WhatsNewShowsNewestItemsFirstEvenWhenStagesAreMixed()
    {
        var items = new List<MainWindow.WnItem>
        {
            new() { Text = "старое сделанное", Date = "20.12.2026" },
            new() { Text = "свежее в работе", Date = "22.12.2026", Stage = "wip" },
            new() { Text = "сделанное той же датой", Date = "22.12.2026" },
            new() { Text = "без даты" }
        };

        Assert.Equal(
            new[] { "свежее в работе", "сделанное той же датой", "старое сделанное", "без даты" },
            MainWindow.WnNewestFirst(items).Select(it => it.Text));
        Assert.Equal(new DateTime(2026, 12, 22), MainWindow.WnItemDate("22.12.2026"));
        Assert.Equal(DateTime.MinValue, MainWindow.WnItemDate("не дата"));
    }

    [Fact]
    public void BuildNextDraftLayoutUsesSingleIntroAndStableNewestFirstOrderWithoutStageHeaders()
    {
        var interleaved = new List<MainWindow.WnItem>
        {
            new() { Text = "сделано 19", Date = "19.12.2026" },
            new() { Text = "wip 20", Date = "20.12.2026", Stage = "wip" },
            new() { Text = "сделано 21а", Date = "21.12.2026" },
            new() { Text = "wip 21б", Date = "21.12.2026", Stage = "WIP" },
            new() { Text = "wip 22", Date = "22.12.2026", Stage = "wip" }
        };

        var layout = MainWindow.BuildNextDraftLayout(interleaved, "2.2.0", "20.12.2026");

        Assert.NotNull(layout.Intro);
        Assert.Contains("2.2.0", layout.Intro);
        Assert.Contains("20.12.2026", layout.Intro);
        Assert.Contains("в работе", layout.Intro);
        Assert.Equal(
            new[] { "wip 22", "сделано 21а", "wip 21б", "wip 20", "сделано 19" },
            layout.Rows.Select(r => r.Item.Text));
        Assert.Equal(
            new[] { true, false, true, true, false },
            layout.Rows.Select(r => r.IsWip));

        var doneOnly = new List<MainWindow.WnItem>
        {
            new() { Text = "сделано 22", Date = "22.12.2026" }
        };
        var doneLayout = MainWindow.BuildNextDraftLayout(doneOnly, "2.2.0", "20.12.2026");
        Assert.NotNull(doneLayout.Intro);
        Assert.DoesNotContain("в работе", doneLayout.Intro);
        Assert.All(doneLayout.Rows, r => Assert.False(r.IsWip));

        var emptyLayout = MainWindow.BuildNextDraftLayout(Array.Empty<MainWindow.WnItem>(), "2.2.0", "20.12.2026");
        Assert.Null(emptyLayout.Intro);
        Assert.Empty(emptyLayout.Rows);
    }

    private static string FindSourceRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Merno.csproj"))) return d.FullName;
        throw new DirectoryNotFoundException("Не найдена папка с Merno.csproj");
    }
}
