// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using System.Globalization;
using System.Text.Json;

namespace Merno.Tests;

public class WhatsNewTests
{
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
            .Single(v => v.GetProperty("version").GetString() == "next");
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

    private static string FindSourceRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Merno.csproj"))) return d.FullName;
        throw new DirectoryNotFoundException("Не найдена папка с Merno.csproj");
    }
}
