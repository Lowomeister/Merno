// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Merno;

public partial class MainWindow
{
    private const int MaxStatusLogEntries = 100;
    private readonly List<(DateTime Time, bool IsError, string Text)> _statusLog = new();
    private Popup? _statusLogPopup;
    private StackPanel? _statusLogList;

    private Brush StatusLogBrush(string key, Color fallback) =>
        TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    private void RecordStatusEntry(string text, bool isError)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return;

        if (_statusLog.Count > 0)
        {
            var last = _statusLog[^1];
            if (last.IsError == isError && string.Equals(last.Text, trimmed, StringComparison.Ordinal))
                return;
        }

        _statusLog.Add((DateTime.Now, isError, trimmed));
        while (_statusLog.Count > MaxStatusLogEntries)
            _statusLog.RemoveAt(0);

        if (_statusLogPopup?.IsOpen == true)
            RefreshStatusLogList();
    }

    private void InitStatusLogPopup()
    {
        if (Status == null) return;

        FrameworkElement trigger = Status.Parent as FrameworkElement ?? Status;
        trigger.Cursor = Cursors.Hand;
        trigger.ToolTip = "Открыть журнал уведомлений";

        _statusLogList = new StackPanel();

        var clearBtn = new Button
        {
            Content = "Очистить",
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 12,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (TryFindResource("ActionNeutral") is Style neutralStyle)
            clearBtn.Style = neutralStyle;
        clearBtn.Click += (_, _) =>
        {
            _statusLog.Clear();
            RefreshStatusLogList();
        };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(clearBtn, Dock.Right);
        header.Children.Add(clearBtn);
        header.Children.Add(new TextBlock
        {
            Text = "Журнал уведомлений",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = StatusLogBrush("Text", Color.FromRgb(0xF0, 0xF1, 0xF5)),
            VerticalAlignment = VerticalAlignment.Center,
        });

        var scroll = new ScrollViewer
        {
            MaxHeight = 280,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _statusLogList,
        };

        var content = new StackPanel();
        content.Children.Add(header);
        content.Children.Add(scroll);

        var card = new Border
        {
            Width = 380,
            Padding = new Thickness(16, 14, 16, 14),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Background = StatusLogBrush("Panel", Color.FromRgb(0x1C, 0x1E, 0x24)),
            BorderBrush = StatusLogBrush("Line", Color.FromRgb(0x2E, 0x32, 0x3C)),
            Child = content,
            Effect = new DropShadowEffect
            {
                BlurRadius = 22,
                ShadowDepth = 5,
                Direction = 270,
                Opacity = 0.45,
                Color = Colors.Black,
            },
        };

        _statusLogPopup = new Popup
        {
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Placement = PlacementMode.Top,
            PlacementTarget = Status,
            VerticalOffset = -10,
            Child = card,
        };

        trigger.MouseLeftButtonUp += (_, e) =>
        {
            if (_statusLogPopup == null) return;
            if (_statusLogPopup.IsOpen)
            {
                _statusLogPopup.IsOpen = false;
            }
            else
            {
                card.Background = StatusLogBrush("Panel", Color.FromRgb(0x1C, 0x1E, 0x24));
                card.BorderBrush = StatusLogBrush("Line", Color.FromRgb(0x2E, 0x32, 0x3C));
                RefreshStatusLogList();
                _statusLogPopup.IsOpen = true;
            }
            e.Handled = true;
        };
    }

    private void RefreshStatusLogList()
    {
        if (_statusLogList == null) return;
        _statusLogList.Children.Clear();

        var textBrush = StatusLogBrush("Text", Color.FromRgb(0xF0, 0xF1, 0xF5));
        var subBrush = StatusLogBrush("Sub", Color.FromRgb(0x9A, 0xA0, 0xAE));
        var lineBrush = StatusLogBrush("Line", Color.FromRgb(0x2E, 0x32, 0x3C));
        var badBrush = StatusLogBrush("Bad", Color.FromRgb(0xE0, 0x5C, 0x5C));
        var accentBrush = StatusLogBrush("Accent", Color.FromRgb(0x5B, 0x9B, 0xF5));
        var monoFont = TryFindResource("MonoFont") as FontFamily ?? new FontFamily("Consolas");

        if (_statusLog.Count == 0)
        {
            _statusLogList.Children.Add(new TextBlock
            {
                Text = "Пока нет сообщений.",
                Foreground = subBrush,
                FontSize = 12.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 14, 0, 14),
            });
            return;
        }

        for (int i = _statusLog.Count - 1; i >= 0; i--)
        {
            var entry = _statusLog[i];
            bool isLast = i == 0;

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var timeText = new TextBlock
            {
                Text = entry.Time.ToString("HH:mm:ss"),
                FontFamily = monoFont,
                FontSize = 11.5,
                Foreground = subBrush,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 8, 0),
            };
            Grid.SetColumn(timeText, 0);
            row.Children.Add(timeText);

            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = entry.IsError ? badBrush : accentBrush,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 6, 8, 0),
            };
            Grid.SetColumn(dot, 1);
            row.Children.Add(dot);

            var msgText = new TextBlock
            {
                Text = entry.Text,
                FontSize = 12.5,
                Foreground = entry.IsError ? badBrush : textBrush,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetColumn(msgText, 2);
            row.Children.Add(msgText);

            var itemBorder = new Border
            {
                Padding = new Thickness(0, 7, 0, 7),
                BorderBrush = lineBrush,
                BorderThickness = isLast ? new Thickness(0) : new Thickness(0, 0, 0, 1),
                Child = row,
            };
            _statusLogList.Children.Add(itemBorder);
        }
    }
}
