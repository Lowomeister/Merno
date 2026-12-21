// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Reflection;
using System.Text.Json;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Merno.Core;

namespace Merno;

// Окно «Что нового»: список изменений по версиям со ссылками на разделы
public partial class MainWindow
{
    /// Since — номер доработки (например, 1.0.0.1), с которой пункт появился: только такие пункты открывают окно после доработки.
    /// Stage — только для блока next: "wip" у незакоммиченного пункта; у закоммиченного поля нет.
    /// Date — дата изменения (ДД.ММ.ГГГГ): показывается справа от пункта в окне «Что нового».
    internal sealed class WnItem { public string Text = ""; public string? Page; public string? Target; public bool Removed; public string? Since; public string? Stage; public string? Date; }
    private sealed class WnVersion { public string Version = ""; public string Date = ""; public List<WnItem> Items = new(); }

    private static string WnSeenFile => System.IO.Path.Combine(Log.WritableDataDir, "whatsnew-seen.txt");
    private static string WnUserSeenFile => System.IO.Path.Combine(Log.UserDataDir, "whatsnew-seen.txt");
    private static string WnCommonSeenFile => System.IO.Path.Combine(Log.DataDir, "whatsnew-seen.txt");

    internal static string ReadSeenWhatsNewVersion(params string[] files)
    {
        string bestRaw = "";
        System.Version? bestVer = null;
        foreach (var file in files)
        {
            if (string.IsNullOrWhiteSpace(file)) continue;
            string text;
            try
            {
                if (!File.Exists(file)) continue;
                text = File.ReadAllText(file).Trim();
            }
            catch { continue; }
            if (string.IsNullOrEmpty(text)) continue;
            if (System.Version.TryParse(text, out var parsed))
            {
                if (bestVer == null || parsed > bestVer)
                {
                    bestVer = parsed;
                    bestRaw = text;
                }
            }
            else if (string.IsNullOrEmpty(bestRaw))
            {
                bestRaw = text;
            }
        }
        return bestRaw;
    }

    internal static void WriteSeenWhatsNewVersion(string path, string version)
    {
        string? dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        AtomicFile.Write(path, version);
    }

    private string CurrentWhatsNewKey() =>
        LoadWhatsNew().Any(v => string.Equals(v.Version, "next", StringComparison.OrdinalIgnoreCase))
            ? "next:" + App.Version
            : App.Version;

    private static bool HasExactSeenMarker(string marker, params string[] files)
    {
        foreach (var file in files)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(file) && File.Exists(file) && File.ReadAllText(file).Trim() == marker)
                    return true;
            }
            catch { }
        }
        return false;
    }

    private void InitWhatsNew()
    {
        BtnWhatsNew.Click += (_, _) => ShowWhatsNew();
        // On the very first launch, suppress "What's new" so it does not pop over the interactive tour.
        if (!_settings.Onboarded && ShotDir == null)
        {
            try { WriteSeenWhatsNewVersion(WnSeenFile, CurrentWhatsNewKey()); } catch { }
            return;
        }
        string currentKey = CurrentWhatsNewKey();
        if (currentKey.StartsWith("next:", StringComparison.Ordinal) && HasExactSeenMarker(currentKey, WnUserSeenFile, WnCommonSeenFile))
            return;
        string seen = ReadSeenWhatsNewVersion(WnUserSeenFile, WnCommonSeenFile);
        if (seen == currentKey) return;
        // доработка той же версии (1.0.0 → 1.0.0.2) — окно не открываем, если в ней нет пункта, помеченного "since" новее виденного
        if (!currentKey.StartsWith("next:", StringComparison.Ordinal)
            && System.Version.TryParse(seen, out var sv) && System.Version.TryParse(App.Version, out var cv)
            && sv.Major == cv.Major && sv.Minor == cv.Minor && sv.Build == cv.Build
            && !LoadWhatsNew().SelectMany(x => x.Items).Any(it => System.Version.TryParse(it.Since, out var iv) && iv > sv))
        {
            try { WriteSeenWhatsNewVersion(WnSeenFile, currentKey); } catch { }
            return;
        }
        _wnPending = true;
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (_splashRoot != null) return;   // откроем сразу после завершения стартовой заставки
            ShowPendingWhatsNew();
        }));
    }

    private void ShowPendingWhatsNew()
    {
        if (!_wnPending) return;
        _wnPending = false;
        try { WriteSeenWhatsNewVersion(WnSeenFile, CurrentWhatsNewKey()); } catch { }
        ShowWhatsNew();
    }

    private static List<WnVersion> LoadWhatsNew()
    {
        var res = new List<WnVersion>();
        try
        {
            using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("whatsnew.json");
            if (st == null) return res;
            using var doc = JsonDocument.Parse(st);
            foreach (var v in doc.RootElement.EnumerateArray())
            {
                var ver = new WnVersion
                {
                    Version = v.TryGetProperty("version", out var a) ? a.GetString() ?? "" : "",
                    Date = v.TryGetProperty("date", out var d) ? d.GetString() ?? "" : ""
                };
                if (v.TryGetProperty("items", out var its))
                    foreach (var it in its.EnumerateArray())
                        ver.Items.Add(new WnItem
                        {
                            Text = it.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "",
                            Page = it.TryGetProperty("page", out var p) ? p.GetString() : null,
                            Target = it.TryGetProperty("target", out var g) ? g.GetString() : null,
                            Removed = it.TryGetProperty("removed", out var r) && r.ValueKind == JsonValueKind.True,
                            Since = it.TryGetProperty("since", out var sn) ? sn.GetString() : null,
                            Stage = it.TryGetProperty("stage", out var sg) ? sg.GetString() : null,
                            Date = it.TryGetProperty("date", out var dt) ? dt.GetString() : null
                        });
                res.Add(ver);
            }
        }
        catch (Exception ex) { Log.Warn("Что нового: " + ex.Message); }
        return res;
    }

    private void ShowWhatsNew()
    {
        if (_wnWindow != null)
        {
            try
            {
                if (_wnWindow.WindowState == WindowState.Minimized) _wnWindow.WindowState = WindowState.Normal;
                _wnWindow.Activate();
                return;
            }
            catch { _wnWindow = null; }
        }
        var versions = LoadWhatsNew();
        var win = new Window
        {
            Title = "Что нового", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 640, Height = 600, MinWidth = 420, MinHeight = 300, ShowInTaskbar = false,
            Background = B("Bg"), Foreground = B("Text"), FontFamily = FontFamily, FontSize = 14
        };
        if (IsLoaded && IsVisible) win.Owner = this; else win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        win.SourceInitialized += (_, _) => DarkTitleBar(win);
        win.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; win.Close(); } };

        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        root.Children.Add(new TextBlock { Text = "Что нового", Style = (Style)FindResource("H1"), Margin = new Thickness(0, 0, 0, 14) });

        var lastRelease = versions.FirstOrDefault(x => !string.Equals(x.Version, "next", StringComparison.OrdinalIgnoreCase));
        bool first = true;
        foreach (var v in versions)
        {
            bool isNext = string.Equals(v.Version, "next", StringComparison.OrdinalIgnoreCase);
            var list = new StackPanel { Margin = new Thickness(4, 6, 4, 6) };
            if (isNext)
            {
                // The draft is ordered by each item's date, including items still in progress: newest first,
                // with one intro line and an inline badge on WIP items instead of repeating stage headers.
                var layout = BuildNextDraftLayout(v.Items, lastRelease?.Version, lastRelease?.Date);
                if (!string.IsNullOrWhiteSpace(layout.Intro))
                    list.Children.Add(WnIntroHeader(layout.Intro));
                foreach (var row in layout.Rows)
                    list.Children.Add(WnRow(win, row.Item, row.IsWip));
            }
            else
            {
                foreach (var it in WnNewestFirst(v.Items)) list.Children.Add(WnRow(win, it));
            }
            // «next» — черновик до выпуска (номер ставится при выпуске)
            string head = (isNext ? "Готовится к выпуску" : "Версия " + v.Version + " · выпущена").ToUpperInvariant();
            var headerDock = new DockPanel();
            if (!string.IsNullOrWhiteSpace(v.Date))
            {
                var dateTb = new TextBlock { Text = v.Date, FontFamily = MonoFont, FontSize = 11, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                DockPanel.SetDock(dateTb, Dock.Right);
                headerDock.Children.Add(dateTb);
            }
            headerDock.Children.Add(new TextBlock { Text = head, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = first ? B("Accent") : B("Sub"), VerticalAlignment = VerticalAlignment.Center });

            var exp = new Expander
            {
                Header = headerDock,
                Content = list,
                IsExpanded = first
            };
            var surface = new Border
            {
                Style = (Style)FindResource("GroupedSurface"),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 10),
                Child = exp
            };
            root.Children.Add(surface);
            first = false;
        }

        win.Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = root
        };
        _wnOpen = true;
        _wnWindow = win;
        win.Closed += (_, _) =>
        {
            _wnOpen = false;
            if (ReferenceEquals(_wnWindow, win)) _wnWindow = null;
            // предложение отчёта о сбое ждало, пока окно закроют
            if (_crashOfferDeferred) { _crashOfferDeferred = false; OfferCrashReport(); }
        };
        try { win.Show(); }
        catch (Exception ex) { _wnOpen = false; _wnWindow = null; Log.Warn("Что нового: " + ex.Message); }
    }

    /// <summary>Открыто окно «Что нового».</summary>
    private bool _wnOpen;
    private Window? _wnWindow;
    /// <summary>«Что нового» откроется само после запуска, но ещё не открылось.</summary>
    private bool _wnPending;
    /// <summary>Предложение отчёта о сбое отложено до закрытия «Что нового».</summary>
    private bool _crashOfferDeferred;

    internal sealed record WnDraftRow(WnItem Item, bool IsWip);
    internal sealed record WnDraftLayout(string? Intro, IReadOnlyList<WnDraftRow> Rows);

    private static bool IsWip(WnItem it) => string.Equals(it.Stage, "wip", StringComparison.OrdinalIgnoreCase);

    /// <summary>Дата пункта в формате ДД.ММ.ГГГГ; без корректной даты пункт уходит в конец списка.</summary>
    internal static DateTime WnItemDate(string? date) =>
        DateTime.TryParseExact(date, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : DateTime.MinValue;

    /// <summary>Свежие пункты сверху, при равных датах сохраняется исходный порядок.</summary>
    internal static List<WnItem> WnNewestFirst(IEnumerable<WnItem> items) =>
        items.OrderByDescending(it => WnItemDate(it.Date)).ToList();

    /// <summary>Раскладка черновика next: единый список от свежих к старым и одна поясняющая строка.</summary>
    internal static WnDraftLayout BuildNextDraftLayout(IEnumerable<WnItem> items, string? lastReleaseVersion, string? lastReleaseDate)
    {
        var rows = WnNewestFirst(items)
            .Select(it => new WnDraftRow(it, IsWip(it)))
            .ToList();
        if (rows.Count == 0)
            return new WnDraftLayout(null, rows);

        string since = string.IsNullOrWhiteSpace(lastReleaseVersion)
            ? ""
            : " после версии " + lastReleaseVersion + (string.IsNullOrWhiteSpace(lastReleaseDate) ? "" : " от " + lastReleaseDate);
        bool hasWip = rows.Any(r => r.IsWip);
        string intro = hasWip
            ? $"Сделано{since} — новые пункты сверху; незавершённые отмечены «в работе»."
            : $"Сделано{since}, войдёт в следующую версию — новые пункты сверху.";
        return new WnDraftLayout(intro, rows);
    }

    private UIElement WnIntroHeader(string text) => new TextBlock
    {
        Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"),
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
    };

    private UIElement WnRow(Window win, WnItem it, bool showWipBadge = false)
    {
        var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock { Text = IsWip(it) ? "◦" : "•", Foreground = it.Removed || IsWip(it) ? B("Sub") : B("Accent") });

        if (!string.IsNullOrWhiteSpace(it.Date))
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dateTb = new TextBlock
            {
                Text = it.Date, FontFamily = MonoFont, FontSize = 11, Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 2, 0, 0), ToolTip = "Дата изменения"
            };
            Grid.SetColumn(dateTb, 2);
            row.Children.Add(dateTb);
        }

        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
        Grid.SetColumn(tb, 1);
        if (it.Removed)
        {
            var removedRun = new Run(it.Text + " (убрано)")
            {
                Foreground = B("Sub"),
                TextDecorations = TextDecorations.Strikethrough
            };
            tb.Inlines.Add(removedRun);
        }
        else if (!string.IsNullOrEmpty(it.Page))
        {
            var run = new Run(it.Text);
            var link = new Hyperlink(run)
            {
                Foreground = B("Accent"), TextDecorations = null, Cursor = Cursors.Hand
            };
            link.MouseEnter += (_, _) => link.TextDecorations = TextDecorations.Underline;
            link.MouseLeave += (_, _) => link.TextDecorations = null;
            link.Click += (_, _) => WnGo(win, it);
            tb.Inlines.Add(link);
        }
        else
        {
            tb.Inlines.Add(new Run(it.Text) { Foreground = B("Text") });
        }
        if (showWipBadge)
        {
            tb.Inlines.Add(new Run(" · в работе")
            {
                Foreground = B("Sub"),
                FontSize = 12
            });
        }
        row.Children.Add(tb);
        return row;
    }

    private void WnGo(Window win, WnItem it)
    {
        if (string.IsNullOrEmpty(it.Page)) return;
        if (it.Page == "tour") { win.Close(); StartTour(); return; }   // «пройти обучение заново»
        try { ShowPageByName(it.Page); } catch (Exception ex) { Log.Warn("Что нового: " + ex.Message); return; }
        if (string.IsNullOrEmpty(it.Target)) return;
        string target = it.Target;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try { if (FindName(target) is FrameworkElement el) Highlight(el); } catch { }
        };
        timer.Start();
    }
}
