// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using System.Windows.Media;
using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Тема перекрашивается регуляркой по всему тексту Themes/Dark.xaml (Theme.MapXaml): «#» и 6–8 шестнадцатеричных цифр.
/// Если такое сочетание окажется не цветом (в тексте, комментарии, ключе), тема молча не применится или исказит строку.
/// </summary>
public class ThemeXamlTests
{
    private static string SourceRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Merno.csproj"))) return d.FullName;
        throw new DirectoryNotFoundException("Не найдена папка с Merno.csproj");
    }

    [Fact]
    public void Перекрашиваются_только_целые_значения_цветов()
    {
        string xaml = File.ReadAllText(Path.Combine(SourceRoot(), "Themes", "Dark.xaml"));
        var matches = Theme.Hex.Matches(xaml);
        Assert.NotEmpty(matches);
        var bad = matches.Where(m =>
        {
            char before = m.Index > 0 ? xaml[m.Index - 1] : ' ';
            int end = m.Index + m.Length;
            char after = end < xaml.Length ? xaml[end] : ' ';
            return !(before == '"' && after == '"' || before == '>' && after == '<');
        }).Select(m => m.Value + " (символ " + m.Index + ")");
        Assert.Empty(bad);
    }

    [Fact]
    public void Перекраска_не_трогает_значки_шрифта()
    {
        const string glyph = "<TextBlock Text=\"&#xEBE8;\" Foreground=\"#5CB8A7\"/>";
        string mapped = Theme.Get("black").MapXaml(glyph);
        Assert.Contains("&#xEBE8;", mapped);
    }

    [Fact]
    public void Все_темы_имеют_уникальные_id_и_читаемый_контраст()
    {
        var ids = new HashSet<string>();
        var bg = (Color)ColorConverter.ConvertFromString("#14191B");
        var panel = (Color)ColorConverter.ConvertFromString("#1A2124");
        var text = (Color)ColorConverter.ConvertFromString("#E7EDEB");
        var sub = (Color)ColorConverter.ConvertFromString("#A8B5B2");
        var accent = (Color)ColorConverter.ConvertFromString("#5CB8A7");
        var onAccent = (Color)ColorConverter.ConvertFromString("#0B1715");

        foreach (var t in Theme.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Id));
            Assert.False(string.IsNullOrWhiteSpace(t.Name));
            Assert.False(string.IsNullOrWhiteSpace(t.Hint));
            Assert.True(ids.Add(t.Id), $"Дубликат темы: {t.Id}");

            Assert.True(Contrast(t.Map(text), t.Map(bg)) >= 7.0, $"Низкий контраст Text/Bg в теме {t.Id}");
            Assert.True(Contrast(t.Map(sub), t.Map(panel)) >= 4.5, $"Низкий контраст Sub/Panel в теме {t.Id}");
            Assert.True(Contrast(t.Map(accent), t.Map(panel)) >= 4.5, $"Низкий контраст Accent/Panel в теме {t.Id}");
            Assert.True(Contrast(t.Map(onAccent), t.Map(accent)) >= 4.5, $"Низкий контраст OnAccent/Accent в теме {t.Id}");
        }
    }

    private static double Contrast(Color a, Color b)
    {
        static double Lum(Color c)
        {
            static double Ch(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        }
        double l1 = Lum(a), l2 = Lum(b);
        return l1 >= l2 ? (l1 + 0.05) / (l2 + 0.05) : (l2 + 0.05) / (l1 + 0.05);
    }
}
