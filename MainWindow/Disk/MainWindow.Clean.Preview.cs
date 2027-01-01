// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// Предпросмотр конкретных папок и файлов перед очисткой (в стиле BleachBit).
public partial class MainWindow
{
    private const int CleanPreviewPageSize = 40;

    private readonly Dictionary<string, Border> _cleanPreviewPanels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _cleanPreviewChevrons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime MeasuredAt, CleanPreviewResult Result)> _cleanPreviewCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _cleanPreviewVisibleLimit = new(StringComparer.OrdinalIgnoreCase);
    private readonly CleanScanQueue _cleanScans = new(Math.Clamp(Environment.ProcessorCount, 1, 4));
    private readonly HashSet<string> _cleanExpandedIds = new(StringComparer.OrdinalIgnoreCase);

    private void ClearCleanPreviewUi()
    {
        _cleanPreviewPanels.Clear();
        _cleanPreviewChevrons.Clear();
    }

    private void InvalidateCleanPreviewCache(IEnumerable<string>? ids = null)
    {
        if (ids == null)
        {
            _cleanScans.CancelAll();
            _cleanPreviewCache.Clear();
            return;
        }

        foreach (var id in ids)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            _cleanScans.Cancel(id, previewOnly: true);
            _cleanPreviewCache.Remove(id);
        }
    }

    private void RefreshExpandedCleanPreviews()
    {
        if (!PageClean.IsVisible || _cleaning) return;
        foreach (var c in _clean)
        {
            if (!_cleanExpandedIds.Contains(c.Id)) continue;
            if (!_cleanPreviewPanels.TryGetValue(c.Id, out var panel)) continue;
            if (!_cleanPreviewCache.ContainsKey(c.Id))
                RenderCleanPreviewState(c, panel);
        }
    }

    private Button MakeCleanPreviewToggle(CleanTarget c)
    {
        bool expanded = _cleanExpandedIds.Contains(c.Id);
        var chev = new TextBlock
        {
            Text = expanded ? "\uE70D" : "\uE76C",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 10,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _cleanPreviewChevrons[c.Id] = chev;

        var btn = new Button
        {
            Style = (Style)FindResource("GhostCompact"),
            Content = chev,
            Width = 24,
            Height = 24,
            MinHeight = 24,
            Padding = new Thickness(0),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Показать файлы и папки для очистки"
        };
        btn.Click += (_, e) =>
        {
            e.Handled = true;
            ToggleCleanPreview(c);
        };
        return btn;
    }

    private Border BuildCleanPreviewHost(CleanTarget c, bool showBottomBorder)
    {
        bool expanded = _cleanExpandedIds.Contains(c.Id);
        var panel = new Border
        {
            Background = B("Side"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 0, 0, showBottomBorder ? 1 : 0),
            Padding = new Thickness(42, 8, 14, 10),
            Visibility = expanded ? Visibility.Visible : Visibility.Collapsed,
            SnapsToDevicePixels = true
        };
        _cleanPreviewPanels[c.Id] = panel;
        if (expanded)
            RenderCleanPreviewState(c, panel);
        return panel;
    }

    private void ToggleCleanPreview(CleanTarget c)
    {
        if (!_cleanPreviewPanels.TryGetValue(c.Id, out var panel)) return;

        if (_cleanExpandedIds.Contains(c.Id))
        {
            _cleanExpandedIds.Remove(c.Id);
            _cleanScans.Cancel(c.Id, previewOnly: true);
            panel.Child = null;
            panel.Visibility = Visibility.Collapsed;
            if (_cleanPreviewChevrons.TryGetValue(c.Id, out var ch)) ch.Text = "\uE76C";
            return;
        }

        if (_cleaning) return;
        _cleanExpandedIds.Add(c.Id);
        panel.Visibility = Visibility.Visible;
        if (_cleanPreviewChevrons.TryGetValue(c.Id, out var chev)) chev.Text = "\uE70D";
        RenderCleanPreviewState(c, panel);
    }

    private CleanPreviewResult? CachedCleanPreview(string id) =>
        _cleanPreviewCache.TryGetValue(id, out var cached) &&
        _cleanMeasuredAt.TryGetValue(id, out var at) && cached.MeasuredAt == at &&
        DateTime.Now - at <= TimeSpan.FromMinutes(2) ? cached.Result : null;

    private void RenderCleanPreviewState(CleanTarget c, Border panel)
    {
        if (CachedCleanPreview(c.Id) is { } cached)
        {
            RenderCleanPreviewResult(c, panel, cached);
            return;
        }

        if (!PageClean.IsVisible || _cleaning) return;
        ShowCleanScanning(panel);
        Fire(() => ScanCleanTargetAsync(c, measuring: false), "Предпросмотр очистки");
    }

    private void ShowCleanScanning(Border panel)
    {
        panel.Child = new TextBlock
        {
            Text = "Сканирую файлы и папки для предпросмотра…",
            FontSize = 12,
            Foreground = B("Sub"),
            Margin = new Thickness(0, 2, 0, 2)
        };
    }

    // Размер и крупнейшие файлы получаем за один обход.
    private Task ScanCleanTargetAsync(CleanTarget c, bool measuring) =>
        _cleanScans.RunAsync(c.Id, measuring, async token =>
        {
            CleanPreviewResult? result = null;
            try
            {
                result = await Task.Run(() => CleanPreview.Preview(c, ct: token, maxScanFiles: CleanPreview.DefaultMaxScanFiles), token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Log.Warn($"Предпросмотр очистки ({c.Id}): {ex.GetType().Name}");
            }

            token.ThrowIfCancellationRequested();
            if (_isClosed) return;
            c.Size = result == null || c.Dism ? -1 : result.TotalBytes;
            if (c.Leftovers) c.Count = result?.TotalCount ?? 0;
            if (result?.ScanTruncated == true) _cleanScanTruncated.Add(c.Id);
            else _cleanScanTruncated.Remove(c.Id);
            if (result != null)
            {
                var measuredAt = DateTime.Now;
                _cleanMeasuredAt[c.Id] = measuredAt;
                _cleanPreviewCache[c.Id] = (measuredAt, result);
            }
            else
            {
                _cleanMeasuredAt.TryRemove(c.Id, out _);
                _cleanPreviewCache.Remove(c.Id);
            }

            SetCleanSize(c);
            HighlightBiggestClean();
            UpdateCleanSummary(allowAnimation: false);
            if (!_cleanExpandedIds.Contains(c.Id) || !_cleanPreviewPanels.TryGetValue(c.Id, out var panel)) return;
            if (result != null)
                RenderCleanPreviewResult(c, panel, result);
            else
                panel.Child = new TextBlock
                {
                    Text = "Не удалось получить список файлов для предпросмотра.",
                    FontSize = 12,
                    Foreground = B("Warn"),
                    TextWrapping = TextWrapping.Wrap
                };
        });

    private void RenderCleanPreviewResult(CleanTarget c, Border panel, CleanPreviewResult result)
    {
        var stack = new StackPanel();

        string summaryText = CleanPreview.FormatPreviewSummary(result);
        if (!string.IsNullOrEmpty(summaryText))
        {
            stack.Children.Add(new TextBlock
            {
                Text = summaryText,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = result.ScanTruncated ? B("Warn") : B("Sub"),
                TextWrapping = TextWrapping.Wrap,
                ToolTip = result.ScanTruncated ? CleanPreview.ScanLimitToolTip : null,
                Margin = new Thickness(0, 0, 0, 6)
            });
        }

        if (!string.IsNullOrWhiteSpace(result.Note))
        {
            stack.Children.Add(new TextBlock
            {
                Text = result.Note,
                FontSize = 12,
                Foreground = B("Sub"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, result.Items.Count > 0 ? 6 : 0)
            });
        }

        int limit = _cleanPreviewVisibleLimit.TryGetValue(c.Id, out var savedLimit)
            ? savedLimit
            : CleanPreviewPageSize;
        int showCount = Math.Min(result.Items.Count, limit);

        for (int i = 0; i < showCount; i++)
        {
            var item = result.Items[i];
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var pathTb = new TextBlock
            {
                Text = item.Note != null ? $"{item.Path} ({item.Note})" : item.Path,
                FontSize = 11.5,
                Foreground = B("Text"),
                Opacity = 0.9,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = item.Path
            };
            Grid.SetColumn(pathTb, 0);

            var sizeTb = new TextBlock
            {
                Text = item.Bytes > 0 ? Sh.Size(item.Bytes) : "",
                FontFamily = MonoFont,
                FontSize = 11.5,
                Foreground = B("Sub"),
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Right
            };
            Grid.SetColumn(sizeTb, 1);

            row.Children.Add(pathTb);
            row.Children.Add(sizeTb);
            stack.Children.Add(row);
        }

        if (result.Items.Count > showCount)
        {
            int remaining = result.Items.Count - showCount;
            var moreBtn = new Button
            {
                Style = (Style)FindResource("GhostCompact"),
                Content = $"Показать ещё ({Math.Min(remaining, CleanPreviewPageSize)} из {remaining})",
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(-6, 6, 0, 0)
            };
            moreBtn.Click += (_, _) =>
            {
                _cleanPreviewVisibleLimit[c.Id] = showCount + CleanPreviewPageSize;
                RenderCleanPreviewResult(c, panel, result);
            };
            stack.Children.Add(moreBtn);
        }

        panel.Child = stack;
    }
}
