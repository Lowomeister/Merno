// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Merno.Core;

namespace Merno.Tests;

[CollectionDefinition("WPF UI", DisableParallelization = true)]
public class WpfUiTestCollection
{
}

/// <summary>
/// Тема перекрашивается регуляркой по всему тексту Themes/Dark.xaml (Theme.MapXaml): «#» и 6–8 шестнадцатеричных цифр.
/// Если такое сочетание окажется не цветом (в тексте, комментарии, ключе), тема молча не применится или исказит строку.
/// </summary>
[Collection("WPF UI")]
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

    [Fact]
    public void Teal_xaml_соответствует_перекрашенному_Dark_xaml()
    {
        string root = SourceRoot();
        string darkXaml = File.ReadAllText(Path.Combine(root, "Themes", "Dark.xaml"));
        string tealXaml = File.ReadAllText(Path.Combine(root, "Themes", "Teal.xaml"));

        string expected = Theme.Get("teal").MapXaml(darkXaml);
        Assert.Equal(expected, tealXaml);
        Assert.Contains("x:Key=\"AccentGrad\"", tealXaml, StringComparison.Ordinal);
        Assert.Contains("<x:Null x:Key=\"PrimaryGlow\"/>", tealXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("TextTrimming", tealXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Все_темы_применяются_и_переключаются_на_ходу_в_STA()
    {
        Exception failure = null;
        var thread = new Thread(() =>
        {
            Merno.App app = null;
            try
            {
                app = new Merno.App();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                app.InitializeComponent();

                Assert.Single(app.Resources.MergedDictionaries);
                var initialDict = app.Resources.MergedDictionaries[0];

                // Startup short-circuit for base teal theme (and unknown fallback like "dark") reuses precompiled BAML.
                Assert.True(Theme.Apply(app, "teal", live: false));
                Assert.Single(app.Resources.MergedDictionaries);
                Assert.Same(initialDict, app.Resources.MergedDictionaries[0]);

                Assert.True(Theme.Apply(app, "dark", live: false));
                Assert.Single(app.Resources.MergedDictionaries);
                Assert.Same(initialDict, app.Resources.MergedDictionaries[0]);

                AssertThemeDictionary(app, Theme.Get("teal"));

                // Every theme in Theme.All loads cleanly via Theme.Apply.
                foreach (var theme in Theme.All)
                {
                    Assert.True(Theme.Apply(app, theme.Id, live: true), $"Theme.Apply failed for {theme.Id}");
                    Assert.Single(app.Resources.MergedDictionaries);
                    AssertThemeDictionary(app, theme);
                }

                // Live theme switching sequence ending back on precompiled BAML teal.
                string[] liveSequence =
                {
                    "teal", "newyear", "black", "ocean", "lavender",
                    "plasma", "sakura", "peach", "graphite", "teal"
                };
                foreach (var id in liveSequence)
                {
                    var expected = Theme.Get(id);
                    Assert.True(Theme.Apply(app, id, live: true), $"Live Theme.Apply failed for {id}");
                    Assert.Single(app.Resources.MergedDictionaries);
                    AssertThemeDictionary(app, expected);
                }

                // Final teal dictionary came from compiled BAML, not XamlReader.Parse.
                Assert.NotNull(app.Resources.MergedDictionaries[0].Source);
                Assert.EndsWith("/Themes/Teal.xaml", app.Resources.MergedDictionaries[0].Source.OriginalString, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                app?.Resources.MergedDictionaries.Clear();
                app?.Resources.Clear();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "WPF theme verification did not finish");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void AssertThemeDictionary(Application app, Theme theme)
    {
        var dict = app.Resources.MergedDictionaries[0];
        var expectedAccent = theme.Map((Color)ColorConverter.ConvertFromString("#5CB8A7"));
        var expectedAccentDeep = theme.Map((Color)ColorConverter.ConvertFromString("#347F73"));

        Assert.Equal(expectedAccent, Assert.IsType<Color>(dict["AccentColor"]));
        Assert.Equal(expectedAccentDeep, Assert.IsType<Color>(dict["AccentDeepColor"]));

        var grad = Assert.IsType<LinearGradientBrush>(dict["AccentGrad"]);
        Assert.Equal(new Point(0, 0), grad.StartPoint);
        Assert.Equal(new Point(0, 1), grad.EndPoint);
        Assert.Equal(2, grad.GradientStops.Count);
        Assert.Equal(expectedAccent, grad.GradientStops[0].Color);
        Assert.Equal(0.0, grad.GradientStops[0].Offset);
        Assert.Equal(expectedAccentDeep, grad.GradientStops[1].Color);
        Assert.Equal(1.0, grad.GradientStops[1].Offset);

        Assert.True(dict.Contains("PrimaryGlow"));
        if (theme.GlowAccent)
        {
            var glow = Assert.IsType<DropShadowEffect>(dict["PrimaryGlow"]);
            Assert.Equal(expectedAccent, glow.Color);
            Assert.Equal(14, glow.BlurRadius);
            Assert.Equal(0, glow.ShadowDepth);
            Assert.Equal(0.38, glow.Opacity, 3);
        }
        else
        {
            Assert.Null(dict["PrimaryGlow"]);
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
