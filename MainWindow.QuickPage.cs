// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// «Быстрый доступ»: значки программ, адаптивная сетка плиток и вспомогательные элементы.
public partial class MainWindow
{
    // ---------- быстрый доступ к Windows ----------
    private void BuildQuick()
    {
        EnsureQuickUiWired();
        QuickAdvList.Children.Clear();
        BuildQuickAdv();   // окна Windows — MainWindow.Quick.cs
    }

    /// <summary>Calm empty-state block for «Быстрый доступ» when a filter or search yields no tiles.</summary>
    private Border BuildQuickEmptyState(string title, string subtitle, string? actionText = null, Action? onAction = null)
    {
        var box = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(22, 20, 22, 20),
            Margin = new Thickness(0, 6, 0, 0)
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            TextWrapping = TextWrapping.Wrap
        });
        sp.Children.Add(new TextBlock
        {
            Text = subtitle,
            Style = (Style)FindResource("SubText"),
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrEmpty(actionText) && onAction != null)
        {
            var btn = new Button
            {
                Content = actionText,
                Style = (Style)FindResource("Link"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 12, 0, 0)
            };
            btn.Click += (_, _) => onAction();
            sp.Children.Add(btn);
        }
        box.Child = sp;
        return box;
    }

    /// <summary>Значок программы из её файла; пока грузится (или если его нет) — плашка с первой буквой.</summary>
    private FrameworkElement FileIconBox(string name, string spec)
    {
        var tones = new[] { "Surface2", "AccentSoft", "Panel", "Card" };
        int h = 0; foreach (var c in name ?? "?") h = h * 31 + c;
        var letter = (name ?? "?").TrimStart('.', ' ').FirstOrDefault(char.IsLetterOrDigit);
        var box = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
                               Background = B(tones[Math.Abs(h % tones.Length)]),
                               Child = new TextBlock { Text = char.ToUpper(letter == default ? '?' : letter).ToString(), FontWeight = FontWeights.SemiBold, FontSize = 14,
                                                       Foreground = B("Text"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        if (!string.IsNullOrWhiteSpace(spec))
        {
            if (FileIcons.TryGetCached(spec, out var cached))
            {
                if (cached != null)
                {
                    box.Background = Brushes.Transparent;
                    var img = new Image { Source = cached, Width = 28, Height = 28 };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    box.Child = img;
                }
            }
            else
            {
                _ = FileIcons.GetAsync(spec).ContinueWith(t =>
                {
                    if (t.Status != TaskStatus.RanToCompletion || t.Result == null) return;
                    box.Background = Brushes.Transparent;
                    var img = new Image { Source = t.Result, Width = 28, Height = 28 };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    box.Child = img;
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }
        }
        return box;
    }

    private void SetBoxIcon(Border box, ImageSource src, bool isWeb)
    {
        double sz = double.IsNaN(box.Width) || box.Width <= 0 ? 24 : Math.Max(16, box.Width - 4);
        box.Background = isWeb ? B("Surface2") : Brushes.Transparent;   // светлая подложка: тёмные веб-значки не тонут в фоне
        var img = new Image { Source = src, Width = sz, Height = sz, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        box.Child = img;
    }

    private async Task LoadIcon(AppItem a, Border box)
    {
        try
        {
            var mem = Apps.TryGetMemoryCachedIcon(a);
            if (mem != null)
            {
                SetBoxIcon(box, mem, isWeb: true);
                return;
            }

            string? preSpec = FindLocalCatalogIconSpec(a);
            if (preSpec != null && string.IsNullOrEmpty(a.url) && FileIcons.TryGetCached(preSpec, out var preLocal) && preLocal != null)
            {
                SetBoxIcon(box, preLocal, isWeb: false);
                return;
            }

            var (src, isWeb) = await Task.Run<(ImageSource? Src, bool IsWeb)>(async () =>
            {
                var file = await Apps.IconAsync(a).ConfigureAwait(false);
                if (file != null)
                {
                    var webBmp = Apps.LoadCachedBitmap(file);
                    if (webBmp != null) return (webBmp, true);
                }
                var localSpec = preSpec ?? Uninstall.FindLocalIcon(a.name, a.match);
                if (!string.IsNullOrWhiteSpace(localSpec))
                {
                    var localBmp = await FileIcons.GetAsync(localSpec).ConfigureAwait(false);
                    if (localBmp != null) return (localBmp, false);
                }
                return (null, false);
            });

            if (src != null)
                SetBoxIcon(box, src, isWeb);
        }
        catch { }
    }

    private string? FindLocalCatalogIconSpec(AppItem a)
    {
        if (!_unLoaded || _unApps.Count == 0) return null;
        var match = _unApps.FirstOrDefault(u => !string.IsNullOrEmpty(u.Icon) &&
            ((!string.IsNullOrWhiteSpace(a.match) && u.Name.StartsWith(a.match, StringComparison.OrdinalIgnoreCase)) ||
             (!string.IsNullOrWhiteSpace(a.name) && (string.Equals(u.Name, a.name, StringComparison.OrdinalIgnoreCase) ||
                                                     u.Name.StartsWith(a.name + " ", StringComparison.OrdinalIgnoreCase))) ||
             (!string.IsNullOrWhiteSpace(a.winget) && !string.IsNullOrEmpty(u.Pkg) &&
              a.winget.Contains(u.Pkg, StringComparison.OrdinalIgnoreCase))));
        return match?.Icon;
    }

    /// <summary>Меняет строку списка на новую на том же месте.</summary>
    private static void SwapRow(Border oldRow, Border newRow)
    {
        if (oldRow.Parent is not Panel p) return;
        int i = p.Children.IndexOf(oldRow);
        if (i < 0) return;
        newRow.Tag = oldRow.Tag;
        p.Children.RemoveAt(i); p.Children.Insert(i, newRow);
    }
}

/// <summary>Responsive launcher tile grid: 1 col (&lt;640px), 2 cols (640-1139px), 3 cols (1140-1679px), 4 cols (&gt;=1680px).</summary>
internal sealed class QuickTilePanel : Panel
{
    public double GapX { get; set; } = 10;
    public double GapY { get; set; } = 8;

    private static int ColumnsFor(double width)
    {
        if (double.IsInfinity(width) || double.IsNaN(width) || width < 640) return 1;
        if (width < 1140) return 2;
        if (width < 1680) return 3;
        return 4;
    }

    protected override Size MeasureOverride(Size avail)
    {
        int visible = 0;
        foreach (UIElement c in InternalChildren)
            if (c.Visibility != Visibility.Collapsed) visible++;
        if (visible == 0) return new Size(0, 0);

        int cols = ColumnsFor(avail.Width);
        double colW = double.IsInfinity(avail.Width)
            ? double.PositiveInfinity
            : Math.Max(0, (avail.Width - GapX * (cols - 1)) / cols);

        double y = 0, rowH = 0, maxW = 0;
        int col = 0, rows = 0;
        foreach (UIElement c in InternalChildren)
        {
            if (c.Visibility == Visibility.Collapsed) { c.Measure(new Size(0, 0)); continue; }
            c.Measure(new Size(colW, double.PositiveInfinity));
            rowH = Math.Max(rowH, c.DesiredSize.Height);
            maxW = Math.Max(maxW, c.DesiredSize.Width);
            if (++col == cols)
            {
                if (rows > 0) y += GapY;
                y += rowH;
                rowH = 0; col = 0; rows++;
            }
        }
        if (col > 0)
        {
            if (rows > 0) y += GapY;
            y += rowH;
        }
        double totalW = double.IsInfinity(avail.Width) ? maxW : avail.Width;
        return new Size(totalW, y);
    }

    protected override Size ArrangeOverride(Size final)
    {
        int cols = ColumnsFor(final.Width);
        double colW = Math.Max(0, (final.Width - GapX * (cols - 1)) / cols);
        double y = 0, rowH = 0;
        int col = 0, rows = 0;
        var row = new List<UIElement>(cols);

        void Flush()
        {
            if (rows > 0) y += GapY;
            for (int i = 0; i < row.Count; i++)
                row[i].Arrange(new Rect(i * (colW + GapX), y, colW, rowH));
            y += rowH;
            rowH = 0; col = 0; rows++;
            row.Clear();
        }

        foreach (UIElement c in InternalChildren)
        {
            if (c.Visibility == Visibility.Collapsed) { c.Arrange(new Rect()); continue; }
            row.Add(c);
            rowH = Math.Max(rowH, c.DesiredSize.Height);
            if (++col == cols) Flush();
        }
        if (col > 0) Flush();
        return new Size(final.Width, Math.Max(y, final.Height));
    }
}
