// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Merno.Core;
using Merno.UI;

namespace Merno;

public partial class MainWindow
{
    // ==================== 1. TASKBAR ====================

    private (FrameworkElement, Action<bool, bool>) BuildTaskbarScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Верхняя область рабочего стола (вспомогательные всплывающие элементы)
        var desktopArea = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        Grid.SetRow(desktopArea, 0);
        root.Children.Add(desktopArea);

        // Декоративное окно на рабочем столе
        var bgWin = new Border
        {
            Background = TintBrush("Panel", 0x99),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Width = 176,
            Height = 76,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6, 4, 0, 0),
            Padding = new Thickness(8, 6, 8, 6),
            Child = new StackPanel
            {
                Children =
                {
                    new Border { Height = 6, Width = 72, CornerRadius = new CornerRadius(3), Background = B("Line"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 7) },
                    new Border { Height = 5, Width = 142, CornerRadius = new CornerRadius(2.5), Background = TintBrush("Sub", 0x35), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 5) },
                    new Border { Height = 5, Width = 114, CornerRadius = new CornerRadius(2.5), Background = TintBrush("Sub", 0x26), HorizontalAlignment = HorizontalAlignment.Left }
                }
            }
        };
        desktopArea.Children.Add(bgWin);

        // Элементы панели задач
        var widgetsPill = new Border
        {
            Background = B("Surface2"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 2, 5, 2),
            Width = 48,
            Height = 22,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    SceneGlyph("\uE706", 9.5, B("Warn")),
                    new TextBlock { Text = " 12°", FontSize = 9.5, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) }
                }
            }
        };

        var startBtn = TaskbarIconTile("\uE80F", B("Accent"), active: false);
        startBtn.Background = B("AccentSoft");
        startBtn.BorderBrush = TintBrush("Accent", 0x66);
        startBtn.BorderThickness = new Thickness(1);

        var searchPill = new Border
        {
            Background = B("Bg"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Width = 58,
            Height = 22,
            Margin = new Thickness(2, 0, 2, 0),
            Padding = new Thickness(6, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    SceneGlyph("\uE721", 9, B("Sub")),
                    new TextBlock { Text = " Поиск", FontSize = 9, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) }
                }
            }
        };

        var taskViewBtn = TaskbarIconTile("\uE7C4", B("Sub"));
        taskViewBtn.Width = 24;
        taskViewBtn.ClipToBounds = true;

        var explorerBtn = TaskbarIconTile("\uE8B7", B("Warn"));
        var activeAppBtn = TaskbarIconTile("\uE756", B("Text"), active: true);

        var copilotBtn = TaskbarIconTile("\uE945", B("Accent"));
        copilotBtn.Width = 24;
        copilotBtn.BorderBrush = TintBrush("Accent", 0x77);
        copilotBtn.BorderThickness = new Thickness(1);
        copilotBtn.ClipToBounds = true;

        var centerTransform = new TranslateTransform(0, 0);
        var centerGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = centerTransform
        };
        centerGroup.Children.Add(startBtn);
        centerGroup.Children.Add(searchPill);
        centerGroup.Children.Add(taskViewBtn);
        centerGroup.Children.Add(explorerBtn);
        centerGroup.Children.Add(activeAppBtn);
        if (id == "copilot") centerGroup.Children.Add(copilotBtn);

        var tray = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        tray.Children.Add(SceneGlyph("\uE701", 9.5, B("Sub"), 0.8));
        tray.Children.Add(new TextBlock
        {
            Text = "14:20",
            FontFamily = MonoFont,
            FontSize = 10,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 0, 0)
        });

        var taskbarGrid = new Grid();
        taskbarGrid.Children.Add(widgetsPill);
        taskbarGrid.Children.Add(centerGroup);
        taskbarGrid.Children.Add(tray);

        var taskbar = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Height = 36,
            Padding = new Thickness(8, 0, 10, 0),
            Child = taskbarGrid
        };
        Grid.SetRow(taskbar, 1);
        root.Children.Add(taskbar);

        // Специфичные всплывающие оверлеи по ID
        Border? extraCard = null;
        TranslateTransform? extraTransform = null;
        Border? endTaskRow = null;
        Border? shortcutBadge = null;

        if (id == "widgets")
        {
            extraTransform = new TranslateTransform(0, 0);
            extraCard = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Width = 148,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(8, 6, 8, 6),
                RenderTransform = extraTransform,
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "Виджеты · Погода и новости", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text") },
                        new TextBlock { Text = "Облачно +12° · Лента дня", FontSize = 9.5, Foreground = B("Sub"), Margin = new Thickness(0, 3, 0, 0) }
                    }
                }
            };
            desktopArea.Children.Add(extraCard);
        }
        else if (id == "copilot")
        {
            extraTransform = new TranslateTransform(0, 0);
            extraCard = new Border
            {
                Background = B("Surface2"),
                BorderBrush = TintBrush("Accent", 0x88),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Width = 128,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch,
                Padding = new Thickness(8, 7, 8, 7),
                RenderTransform = extraTransform,
                Child = new StackPanel
                {
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Children =
                            {
                                SceneGlyph("\uE945", 11, B("Accent")),
                                new TextBlock { Text = " Copilot / Recall", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center }
                            }
                        },
                        new TextBlock { Text = "Панель ИИ и снимки экрана", FontSize = 9.5, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) }
                    }
                }
            };
            desktopArea.Children.Add(extraCard);
        }
        else if (id == "end_task")
        {
            endTaskRow = new Border
            {
                Background = TintBrush("Bad", 0x26),
                BorderBrush = TintBrush("Bad", 0x80),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 3, 6, 3),
                Margin = new Thickness(0, 3, 0, 0),
                Height = 22,
                ClipToBounds = true,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        SceneGlyph("\uE711", 9, B("Bad")),
                        new TextBlock { Text = " Завершить задачу", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Bad"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0) }
                    }
                }
            };

            var popup = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Width = 152,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(64, 0, 0, 0),
                Padding = new Thickness(6, 5, 6, 5),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "Закрепить на панели", FontSize = 10, Foreground = B("Sub"), Margin = new Thickness(4, 1, 4, 3) },
                        new TextBlock { Text = "Закрыть окно", FontSize = 10, Foreground = B("Text"), Margin = new Thickness(4, 1, 4, 1) },
                        endTaskRow
                    }
                }
            };
            desktopArea.Children.Add(popup);
        }
        else if (id == "conv_hide_taskview")
        {
            shortcutBadge = ScenePill("Win + Tab работает", "Ok", fontSize: 10);
            shortcutBadge.HorizontalAlignment = HorizontalAlignment.Right;
            shortcutBadge.VerticalAlignment = VerticalAlignment.Bottom;
            desktopArea.Children.Add(shortcutBadge);
        }
        else if (id == "conv_start_left")
        {
            shortcutBadge = ScenePill("Пуск слева", "Accent", fontSize: 10);
            shortcutBadge.HorizontalAlignment = HorizontalAlignment.Right;
            shortcutBadge.VerticalAlignment = VerticalAlignment.Top;
            shortcutBadge.Margin = new Thickness(0, 6, 4, 0);
            desktopArea.Children.Add(shortcutBadge);
        }

        void Apply(bool after, bool animate)
        {
            switch (id)
            {
                case "conv_start_left":
                    AnimDouble(widgetsPill, UIElement.OpacityProperty, after ? 0 : 0.9, animate);
                    AnimDouble(centerTransform, TranslateTransform.XProperty, after ? -68 : 0, animate, 320);
                    if (shortcutBadge != null)
                        AnimDouble(shortcutBadge, UIElement.OpacityProperty, after ? 1 : 0, animate);
                    break;
                case "conv_hide_search":
                    AnimDouble(searchPill, FrameworkElement.WidthProperty, after ? 0 : 58, animate, 280);
                    AnimDouble(searchPill, UIElement.OpacityProperty, after ? 0 : 1, animate, 220);
                    break;
                case "conv_hide_taskview":
                    AnimDouble(taskViewBtn, FrameworkElement.WidthProperty, after ? 0 : 24, animate, 260);
                    AnimDouble(taskViewBtn, UIElement.OpacityProperty, after ? 0 : 1, animate, 200);
                    if (shortcutBadge != null)
                        AnimDouble(shortcutBadge, UIElement.OpacityProperty, after ? 1 : 0.2, animate);
                    break;
                case "widgets":
                    AnimDouble(widgetsPill, FrameworkElement.WidthProperty, after ? 0 : 48, animate, 260);
                    AnimDouble(widgetsPill, UIElement.OpacityProperty, after ? 0 : 1, animate, 200);
                    if (extraCard != null && extraTransform != null)
                    {
                        AnimDouble(extraCard, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                        AnimDouble(extraTransform, TranslateTransform.YProperty, after ? 18 : 0, animate, 260);
                    }
                    break;
                case "copilot":
                    AnimDouble(copilotBtn, FrameworkElement.WidthProperty, after ? 0 : 24, animate, 260);
                    AnimDouble(copilotBtn, UIElement.OpacityProperty, after ? 0 : 1, animate, 200);
                    if (extraCard != null && extraTransform != null)
                    {
                        AnimDouble(extraCard, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                        AnimDouble(extraTransform, TranslateTransform.XProperty, after ? 36 : 0, animate, 260);
                    }
                    break;
                case "end_task":
                    if (endTaskRow != null)
                    {
                        AnimDouble(endTaskRow, FrameworkElement.HeightProperty, after ? 22 : 0, animate, 260);
                        AnimDouble(endTaskRow, UIElement.OpacityProperty, after ? 1 : 0, animate, 220);
                    }
                    break;
            }
        }

        return (root, Apply);
    }

    // ==================== 2. EXPLORER ====================

    private (FrameworkElement, Action<bool, bool>) BuildExplorerScene(string id)
    {
        var contentHost = new Grid { Margin = new Thickness(8, 6, 8, 6) };
        string winTitle = id switch
        {
            "this_pc" => "Проводник",
            "no_recent" => "Проводник · Недавние",
            "hidden_files" => "Проводник · Пользователь",
            _ => "Проводник · Документы"
        };
        var window = MiniWindow(winTitle, "\uE8B7", contentHost);
        window.Margin = new Thickness(12, 10, 12, 8);

        if (id == "this_pc")
        {
            var homeLayer = new StackPanel();
            homeLayer.Children.Add(new TextBlock { Text = "Главная · Недавние файлы", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"), Margin = new Thickness(0, 0, 0, 5) });
            foreach (var name in new[] { "Отчёт_квартал.docx", "Скриншот_14.png", "Архив_проекта.zip" })
            {
                var r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
                r.Children.Add(SceneGlyph("\uE8A5", 10.5, B("Sub")));
                r.Children.Add(new TextBlock { Text = name, FontSize = 11, Foreground = B("Text"), Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                homeLayer.Children.Add(r);
            }

            var drivesLayer = new StackPanel { Opacity = 0 };
            drivesLayer.Children.Add(new TextBlock { Text = "Этот компьютер · Устройства и диски", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Accent"), Margin = new Thickness(0, 0, 0, 6) });
            var driveGrid = new UniformGrid { Columns = 2 };
            driveGrid.Children.Add(MiniDriveCard("Локальный диск (C:)", "142 ГБ свободно", 0.58, "Accent"));
            driveGrid.Children.Add(MiniDriveCard("Данные (D:)", "410 ГБ свободно", 0.34, "Ok"));
            drivesLayer.Children.Add(driveGrid);

            contentHost.Children.Add(homeLayer);
            contentHost.Children.Add(drivesLayer);

            return (window, (after, animate) =>
            {
                AnimDouble(homeLayer, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(drivesLayer, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            });
        }

        if (id == "no_recent")
        {
            var recentList = new StackPanel();
            recentList.Children.Add(new TextBlock { Text = "Недавние файлы", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"), Margin = new Thickness(0, 0, 0, 5) });
            foreach (var item in new[] { ("Договор.pdf", "Сегодня"), ("Смета.xlsx", "Вчера"), ("Фото_отпуск.jpg", "2 дн. назад") })
            {
                var dp = new DockPanel { Margin = new Thickness(0, 2.5, 0, 2.5) };
                var when = new TextBlock { Text = item.Item2, FontSize = 10, Foreground = B("Sub"), Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(when, Dock.Right);
                dp.Children.Add(when);
                var left = new StackPanel { Orientation = Orientation.Horizontal };
                left.Children.Add(SceneGlyph("\uE8A5", 10.5, B("Accent")));
                left.Children.Add(new TextBlock { Text = item.Item1, FontSize = 11, Foreground = B("Text"), Margin = new Thickness(7, 0, 0, 0) });
                dp.Children.Add(left);
                recentList.Children.Add(dp);
            }

            var emptyState = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0 };
            emptyState.Children.Add(SceneGlyph("\uE73E", 16, B("Ok")));
            emptyState.Children.Add(new TextBlock
            {
                Text = "Список недавних файлов очищен и не ведётся",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                Margin = new Thickness(0, 5, 0, 0)
            });

            contentHost.Children.Add(recentList);
            contentHost.Children.Add(emptyState);

            return (window, (after, animate) =>
            {
                AnimDouble(recentList, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(emptyState, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            });
        }

        // Общая таблица файлов для file_ext, checkboxes, hidden_files
        var fileStack = new StackPanel();
        var animatedTargets = new List<(UIElement El, double HiddenW, double ShownW, double ShownOp)>();

        if (id == "file_ext")
        {
            var files = new[]
            {
                ("Договор", ".pdf", "Accent", "\uE8A5"),
                ("Фото_2026", ".png", "Ok", "\uEB9F"),
                ("Счёт_оплата", ".exe", "Warn", "\uE756")
            };
            foreach (var (stem, ext, tone, glyph) in files)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 4.5, 2, 4.5) };
                row.Children.Add(SceneGlyph(glyph, 11.5, B(tone)));
                row.Children.Add(new TextBlock { Text = stem, FontSize = 11.5, Foreground = B("Text"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                var extBadge = new Border
                {
                    Background = TintBrush(tone, 0x26),
                    BorderBrush = TintBrush(tone, 0x80),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 0.5, 4, 0.5),
                    Margin = new Thickness(2, 0, 0, 0),
                    Child = new TextBlock { Text = ext, FontFamily = MonoFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B(tone) }
                };
                row.Children.Add(extBadge);
                fileStack.Children.Add(row);
                animatedTargets.Add((extBadge, 0, 42, 1));
            }
            contentHost.Children.Add(fileStack);

            return (window, (after, animate) =>
            {
                foreach (var (el, _, _, shownOp) in animatedTargets)
                    AnimDouble(el, UIElement.OpacityProperty, after ? shownOp : 0, animate, 240);
            });
        }

        if (id == "checkboxes")
        {
            var items = new[] { ("Документы", "\uE8B7", true), ("Отчёт.pdf", "\uE8A5", true), ("Фото.png", "\uEB9F", false) };
            foreach (var (name, glyph, isChecked) in items)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 4.5, 2, 4.5) };
                var box = new Border
                {
                    Width = 14,
                    Height = 14,
                    CornerRadius = new CornerRadius(3),
                    Background = isChecked ? B("Accent") : Brushes.Transparent,
                    BorderBrush = isChecked ? B("Accent") : B("Sub"),
                    BorderThickness = new Thickness(1.5),
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = isChecked ? SceneGlyph("\uE73E", 8.5, B("OnAccent")) : null
                };
                var boxHost = new Border { Width = 22, ClipToBounds = true, Child = box };
                row.Children.Add(boxHost);
                row.Children.Add(SceneGlyph(glyph, 11.5, isChecked ? B("Accent") : B("Sub")));
                row.Children.Add(new TextBlock { Text = name, FontSize = 11.5, Foreground = B("Text"), Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                fileStack.Children.Add(row);
                animatedTargets.Add((boxHost, 0, 22, 1));
            }
            contentHost.Children.Add(fileStack);

            return (window, (after, animate) =>
            {
                foreach (var (el, hiddenW, shownW, shownOp) in animatedTargets)
                {
                    AnimDouble((FrameworkElement)el, FrameworkElement.WidthProperty, after ? shownW : hiddenW, animate, 260);
                    AnimDouble(el, UIElement.OpacityProperty, after ? shownOp : 0, animate, 200);
                }
            });
        }

        // hidden_files
        var normalRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 4, 2, 4) };
        normalRow.Children.Add(SceneGlyph("\uE8B7", 11.5, B("Warn")));
        normalRow.Children.Add(new TextBlock { Text = "Документы", FontSize = 11.5, Foreground = B("Text"), Margin = new Thickness(8, 0, 0, 0) });
        fileStack.Children.Add(normalRow);

        var hiddenRows = new List<Border>();
        foreach (var (name, glyph, tag) in new[] { ("AppData", "\uE8B7", "скрытая папка"), (".env", "\uE8A5", "скрытый файл") })
        {
            var dp = new DockPanel();
            var pill = ScenePill(tag, "Sub", fontSize: 9.5);
            DockPanel.SetDock(pill, Dock.Right);
            dp.Children.Add(pill);
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(SceneGlyph(glyph, 11.5, B("Accent"), 0.72));
            left.Children.Add(new TextBlock { Text = name, FontFamily = MonoFont, FontSize = 11, Foreground = B("Text"), Opacity = 0.78, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            dp.Children.Add(left);

            var r = new Border
            {
                Height = 26,
                ClipToBounds = true,
                Padding = new Thickness(2, 3, 2, 3),
                Child = dp
            };
            hiddenRows.Add(r);
            fileStack.Children.Add(r);
        }
        contentHost.Children.Add(fileStack);

        return (window, (after, animate) =>
        {
            foreach (var r in hiddenRows)
            {
                AnimDouble(r, FrameworkElement.HeightProperty, after ? 26 : 0, animate, 260);
                AnimDouble(r, UIElement.OpacityProperty, after ? 0.82 : 0, animate, 220);
            }
        });
    }

    private Border MiniDriveCard(string name, string free, double ratio, string brushKey)
    {
        var barGrid = new Grid { Height = 5, Margin = new Thickness(0, 5, 0, 0) };
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - ratio, GridUnitType.Star) });
        barGrid.Children.Add(new Border { Background = B("Bg"), CornerRadius = new CornerRadius(2.5) });
        Grid.SetColumnSpan(barGrid.Children[0], 2);
        var fill = new Border { Background = B(brushKey), CornerRadius = new CornerRadius(2.5) };
        Grid.SetColumn(fill, 0);
        barGrid.Children.Add(fill);

        var headLine = new Grid();
        headLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var driveGlyph = SceneGlyph("\uEDA2", 11, B(brushKey));
        Grid.SetColumn(driveGlyph, 0);
        headLine.Children.Add(driveGlyph);
        var driveName = new TextBlock { Text = name, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), Margin = new Thickness(5, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(driveName, 1);
        headLine.Children.Add(driveName);

        return new Border
        {
            Background = B("Surface2"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 6, 0),
            Child = new StackPanel
            {
                Children =
                {
                    headLine,
                    barGrid,
                    new TextBlock { Text = free, FontSize = 9.5, Foreground = B("Sub"), Margin = new Thickness(0, 4, 0, 0) }
                }
            }
        };
    }

    // ==================== 3. WINDOW VISUAL ====================

    private (FrameworkElement, Action<bool, bool>) BuildWindowVisualScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };

        if (id == "conv_dark_theme")
        {
            // Светлый макет (используем только ресурсы темы: Text как светлая бумага, Side как тёмный текст)
            var lightBody = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
            lightBody.Children.Add(new TextBlock { Text = "Параметры Windows", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B("Side") });
            lightBody.Children.Add(new Border { Height = 6, Width = 140, CornerRadius = new CornerRadius(3), Background = TintBrush("Side", 0x35), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 5) });
            lightBody.Children.Add(new Border { Height = 18, CornerRadius = new CornerRadius(4), Background = TintBrush("Side", 0x16), BorderBrush = TintBrush("Side", 0x35), BorderThickness = new Thickness(1), Child = new TextBlock { Text = "  Светлая тема", FontSize = 10, Foreground = B("Side"), VerticalAlignment = VerticalAlignment.Center } });
            var lightWin = MiniWindow("Проводник", "\uE790", lightBody, bg: B("Text"), headerBg: B("Sub"), borderBrush: B("Line"), titleFg: B("Side"));

            var darkBody = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
            darkBody.Children.Add(new TextBlock { Text = "Параметры Windows", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text") });
            darkBody.Children.Add(new Border { Height = 6, Width = 140, CornerRadius = new CornerRadius(3), Background = B("Line"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 5) });
            darkBody.Children.Add(new Border { Height = 18, CornerRadius = new CornerRadius(4), Background = B("AccentSoft"), BorderBrush = TintBrush("Accent", 0x77), BorderThickness = new Thickness(1), Child = new TextBlock { Text = "  Тёмная тема активна", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Accent"), VerticalAlignment = VerticalAlignment.Center } });
            var darkWin = MiniWindow("Проводник", "\uE790", darkBody);

            root.Children.Add(lightWin);
            root.Children.Add(darkWin);

            return (root, (after, animate) =>
            {
                AnimDouble(darkWin, UIElement.OpacityProperty, after ? 1 : 0, animate, 300);
                AnimDouble(lightWin, UIElement.OpacityProperty, after ? 0 : 1, animate, 300);
            });
        }

        if (id == "transparency")
        {
            // Фоновые цветные геометрические пятна, видимые сквозь полупрозрачную панель
            var bgArt = new Grid { ClipToBounds = true };
            bgArt.Children.Add(new Ellipse { Width = 110, Height = 110, Fill = TintBrush("Accent", 0x55), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(18, -12, 0, 0) });
            bgArt.Children.Add(new Ellipse { Width = 96, Height = 96, Fill = TintBrush("Warn", 0x44), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 24, -14) });
            root.Children.Add(bgArt);

            var glassBadge = ScenePill("Полупрозрачность", "Accent", fontSize: 10);
            var solidBadge = ScenePill("Сплошной фон", "Ok", fontSize: 10);
            solidBadge.Opacity = 0;

            var badgeHost = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
            badgeHost.Children.Add(glassBadge);
            badgeHost.Children.Add(solidBadge);

            var panelContent = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
            var head = new DockPanel();
            DockPanel.SetDock(badgeHost, Dock.Right);
            head.Children.Add(badgeHost);
            head.Children.Add(new TextBlock { Text = "Меню и панели Windows", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });
            panelContent.Children.Add(head);
            panelContent.Children.Add(new TextBlock { Text = "Эффекты Mica / Акрил на фоне окна", FontSize = 10.5, Foreground = B("Sub"), Margin = new Thickness(0, 6, 0, 0) });
            panelContent.Children.Add(new Border { Height = 6, Width = 150, CornerRadius = new CornerRadius(3), Background = B("Line"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) });

            var panelBgSolid = new Border
            {
                Background = B("Panel"),
                CornerRadius = new CornerRadius(8),
                Opacity = 0
            };
            var panelBgGlass = new Border
            {
                Background = TintBrush("Panel", 0x8A),
                CornerRadius = new CornerRadius(8)
            };

            var overlayGrid = new Grid();
            overlayGrid.Children.Add(panelBgGlass);
            overlayGrid.Children.Add(panelBgSolid);
            overlayGrid.Children.Add(panelContent);

            var card = new Border
            {
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(14, 12, 14, 12),
                Child = overlayGrid
            };
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(panelBgSolid, UIElement.OpacityProperty, after ? 1 : 0, animate, 280);
                AnimDouble(glassBadge, UIElement.OpacityProperty, after ? 0 : 1, animate, 220);
                AnimDouble(solidBadge, UIElement.OpacityProperty, after ? 1 : 0, animate, 220);
            });
        }

        if (id == "visual_fx")
        {
            var ghost1 = new Border
            {
                Background = TintBrush("Accent", 0x16),
                BorderBrush = TintBrush("Accent", 0x45),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Width = 176,
                Height = 76,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(-34, 18, 0, 0)
            };
            var ghost2 = new Border
            {
                Background = TintBrush("Accent", 0x22),
                BorderBrush = TintBrush("Accent", 0x60),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Width = 176,
                Height = 76,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(-16, 9, 0, 0)
            };

            var mainBody = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };
            var modeText = new TextBlock { Text = "Без анимаций", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Accent") };
            mainBody.Children.Add(modeText);
            mainBody.Children.Add(new TextBlock { Text = "Анимация сворачивания отключена", FontSize = 9.5, Foreground = B("Sub"), Margin = new Thickness(0, 3, 0, 0) });

            var mainWin = MiniWindow("Окно приложения", "\uE737", mainBody);
            mainWin.Width = 192;
            mainWin.Height = 78;
            mainWin.HorizontalAlignment = HorizontalAlignment.Center;
            mainWin.VerticalAlignment = VerticalAlignment.Center;
            var winTransform = new TranslateTransform(0, 0);
            mainWin.RenderTransform = winTransform;

            root.Children.Add(ghost1);
            root.Children.Add(ghost2);
            root.Children.Add(mainWin);

            return (root, (after, animate) =>
            {
                modeText.Text = after ? "Без анимаций" : "Плавная анимация окна";
                modeText.Foreground = after ? B("Ok") : B("Sub");
                AnimDouble(ghost1, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(ghost2, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(winTransform, TranslateTransform.XProperty, after ? 0 : 14, animate, 220);
                AnimDouble(winTransform, TranslateTransform.YProperty, after ? 0 : -6, animate, 220);
            });
        }

        if (id == "classic_menu")
        {
            var win11Menu = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Width = 228,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 6, 8, 6),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "Открыть", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), Margin = new Thickness(0, 1, 0, 3) },
                        new TextBlock { Text = "Свойства", FontSize = 11, Foreground = B("Sub"), Margin = new Thickness(0, 1, 0, 4) },
                        new Border { Height = 1, Background = B("Line"), Margin = new Thickness(0, 2, 0, 4) },
                        new Border
                        {
                            Background = TintBrush("Warn", 0x20),
                            CornerRadius = new CornerRadius(4),
                            Padding = new Thickness(6, 3, 6, 3),
                            Child = new TextBlock { Text = "Показать дополнительные параметры", FontSize = 10, Foreground = B("Warn") }
                        }
                    }
                }
            };

            var classicMenu = new Border
            {
                Background = B("Surface2"),
                BorderBrush = TintBrush("Accent", 0x80),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Width = 228,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 5, 8, 5),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "Открыть", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), Margin = new Thickness(0, 1, 0, 2) },
                        new TextBlock { Text = "7-Zip  ▸   /   Отправить  ▸", FontSize = 10.5, Foreground = B("Accent"), Margin = new Thickness(0, 1, 0, 2) },
                        new TextBlock { Text = "Вырезать  ·  Копировать  ·  Удалить", FontSize = 10.5, Foreground = B("Text"), Margin = new Thickness(0, 1, 0, 2) },
                        new TextBlock { Text = "Свойства", FontSize = 10.5, Foreground = B("Sub"), Margin = new Thickness(0, 1, 0, 1) }
                    }
                }
            };

            root.Children.Add(win11Menu);
            root.Children.Add(classicMenu);

            return (root, (after, animate) =>
            {
                AnimDouble(win11Menu, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(classicMenu, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            });
        }

        // menu_delay
        var delayGrid = new Grid();
        delayGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        delayGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var cascade = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var parentMenu = new Border
        {
            Background = B("Surface2"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Width = 104,
            Child = new StackPanel
            {
                Children =
                {
                    new Border
                    {
                        Background = B("AccentSoft"),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(5, 2.5, 5, 2.5),
                        Child = new TextBlock { Text = "Вид          ▸", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Accent") }
                    },
                    new TextBlock { Text = "Сортировка", FontSize = 10.5, Foreground = B("Sub"), Margin = new Thickness(5, 4, 0, 0) },
                    new TextBlock { Text = "Обновить", FontSize = 10.5, Foreground = B("Sub"), Margin = new Thickness(5, 3, 0, 0) }
                }
            }
        };
        var subTransform = new TranslateTransform(0, 0);
        var subMenu = new Border
        {
            Background = B("Panel"),
            BorderBrush = TintBrush("Accent", 0x80),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(6, 0, 0, 0),
            Width = 106,
            RenderTransform = subTransform,
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "Крупные значки", FontSize = 10, Foreground = B("Text"), Margin = new Thickness(0, 1, 0, 3) },
                    new TextBlock { Text = "Таблица", FontSize = 10, Foreground = B("Text"), Margin = new Thickness(0, 1, 0, 3) },
                    new TextBlock { Text = "Плитка", FontSize = 10, Foreground = B("Sub"), Margin = new Thickness(0, 1, 0, 1) }
                }
            }
        };
        cascade.Children.Add(parentMenu);
        cascade.Children.Add(subMenu);
        Grid.SetRow(cascade, 0);
        delayGrid.Children.Add(cascade);

        var delayBarFill = new Border { Height = 6, Width = 54, CornerRadius = new CornerRadius(3), Background = B("Ok"), HorizontalAlignment = HorizontalAlignment.Left };
        var delayLabel = new TextBlock { FontFamily = MonoFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Ok"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var barHost = new Border { Width = 160, Height = 6, Background = B("Panel"), CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center, Child = delayBarFill };
        var barRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 2) };
        barRow.Children.Add(barHost);
        barRow.Children.Add(delayLabel);
        Grid.SetRow(barRow, 1);
        delayGrid.Children.Add(barRow);

        root.Children.Add(delayGrid);

        return (root, (after, animate) =>
        {
            delayLabel.Text = after ? "100 мс" : "400 мс";
            delayLabel.Foreground = after ? B("Ok") : B("Warn");
            delayBarFill.Background = after ? B("Ok") : B("Warn");
            AnimDouble(delayBarFill, FrameworkElement.WidthProperty, after ? 40 : 152, animate, 280);
            AnimDouble(subMenu, UIElement.OpacityProperty, after ? 1 : 0.45, animate, 240);
            AnimDouble(subTransform, TranslateTransform.XProperty, after ? 0 : 10, animate, 240);
        });
    }

    // ==================== 4. DESKTOP AND START ====================

    private (FrameworkElement, Action<bool, bool>) BuildDesktopAndStartScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };

        if (id == "conv_desktop_pc")
        {
            var icons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 8, 0, 0) };
            icons.Children.Add(DesktopIconTile("\uE74D", "Корзина", "Sub"));

            var pcScale = new ScaleTransform(1, 1);
            var pcTile = DesktopIconTile("\uE7F4", "Этот ПК", "Accent", highlight: true);
            pcTile.Margin = new Thickness(10, 0, 0, 0);
            pcTile.RenderTransformOrigin = new Point(0.5, 0.5);
            pcTile.RenderTransform = pcScale;
            icons.Children.Add(pcTile);

            var deskFrame = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Child = icons
            };
            root.Children.Add(deskFrame);

            return (root, (after, animate) =>
            {
                AnimDouble(pcTile, UIElement.OpacityProperty, after ? 1 : 0, animate, 260);
                AnimDouble(pcScale, ScaleTransform.ScaleXProperty, after ? 1 : 0.72, animate, 260);
                AnimDouble(pcScale, ScaleTransform.ScaleYProperty, after ? 1 : 0.72, animate, 260);
            });
        }

        if (id == "ads")
        {
            var startBody = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };
            startBody.Children.Add(new TextBlock { Text = "Закреплённые", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"), Margin = new Thickness(0, 0, 0, 5) });
            var pinnedRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7) };
            foreach (var g in new[] { "\uE8B7", "\uE756", "\uE713", "\uEB9F" })
                pinnedRow.Children.Add(TaskbarIconTile(g, B("Text")));
            startBody.Children.Add(pinnedRow);

            var adBlock = new Border
            {
                Background = TintBrush("Warn", 0x1E),
                BorderBrush = TintBrush("Warn", 0x70),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 5, 8, 5),
                Height = 40,
                ClipToBounds = true,
                Child = new DockPanel
                {
                    Children =
                    {
                        SetDockRight(ScenePill("Реклама", "Warn", fontSize: 9.5)),
                        new StackPanel
                        {
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new TextBlock { Text = "Рекомендации и советы", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text") },
                                new TextBlock { Text = "Попробуйте приложение", FontSize = 9.5, Foreground = B("Sub") }
                            }
                        }
                    }
                }
            };
            var cleanNote = new TextBlock
            {
                Text = "Часть рекламных блоков отключена",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Ok"),
                Opacity = 0,
                Margin = new Thickness(2, 4, 0, 0)
            };
            startBody.Children.Add(adBlock);
            startBody.Children.Add(cleanNote);

            root.Children.Add(MiniWindow("Меню «Пуск»", "\uE80F", startBody));

            return (root, (after, animate) =>
            {
                AnimDouble(adBlock, FrameworkElement.HeightProperty, after ? 0 : 40, animate, 260);
                AnimDouble(adBlock, UIElement.OpacityProperty, after ? 0 : 1, animate, 200);
                AnimDouble(cleanNote, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            });
        }

        if (id == "bing")
        {
            var body = new Grid { Margin = new Thickness(8, 6, 8, 6) };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var localCol = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            localCol.Children.Add(new TextBlock { Text = "На компьютере", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Accent"), Margin = new Thickness(0, 0, 0, 4) });
            localCol.Children.Add(new TextBlock { Text = "▪ Калькулятор", FontSize = 11, Foreground = B("Text"), Margin = new Thickness(0, 1, 0, 2) });
            localCol.Children.Add(new TextBlock { Text = "▪ Отчёт_кальк.xlsx", FontSize = 10.5, Foreground = B("Sub") });
            Grid.SetColumn(localCol, 0);
            body.Children.Add(localCol);

            var bingCol = new Border
            {
                Width = 132,
                Background = TintBrush("Warn", 0x18),
                BorderBrush = TintBrush("Warn", 0x60),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 5, 7, 5),
                ClipToBounds = true,
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "Веб · Bing", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Warn"), Margin = new Thickness(0, 0, 0, 3) },
                        new TextBlock { Text = "Поиск в сети", FontSize = 10, Foreground = B("Sub") },
                        new TextBlock { Text = "Новости и ссылки", FontSize = 9.5, Foreground = B("Sub"), Opacity = 0.75, Margin = new Thickness(0, 2, 0, 0) }
                    }
                }
            };
            Grid.SetColumn(bingCol, 1);
            body.Children.Add(bingCol);

            root.Children.Add(MiniWindow("Поиск: «кальк»", "\uE721", body));

            return (root, (after, animate) =>
            {
                AnimDouble(bingCol, FrameworkElement.WidthProperty, after ? 0 : 132, animate, 280);
                AnimDouble(bingCol, UIElement.OpacityProperty, after ? 0 : 1, animate, 200);
            });
        }

        if (id == "debloat")
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var keepRow = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var app in new[] { "Калькулятор", "Блокнот", "Фото", "Store" })
                keepRow.Children.Add(AppMiniTile(app, "Ok", kept: true));

            var bloatTiles = new List<Border>();
            var bloatRow = new UniformGrid { Columns = 4 };
            foreach (var app in new[] { "Новости", "Погода", "Clipchamp", "TikTok" })
            {
                var tile = AppMiniTile(app, "Warn", kept: false);
                bloatTiles.Add(tile);
                bloatRow.Children.Add(tile);
            }

            stack.Children.Add(new TextBlock { Text = "ОСТАЮТСЯ", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Ok"), Margin = new Thickness(2, 0, 0, 4) });
            stack.Children.Add(keepRow);
            stack.Children.Add(new TextBlock { Text = "УДАЛЯЮТСЯ", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"), Margin = new Thickness(2, 0, 0, 4) });
            stack.Children.Add(bloatRow);
            root.Children.Add(stack);

            return (root, (after, animate) =>
            {
                foreach (var tile in bloatTiles)
                {
                    AnimDouble(tile, UIElement.OpacityProperty, after ? 0.28 : 1, animate, 260);
                    if (tile.Child is TextBlock tb)
                        tb.TextDecorations = after ? TextDecorations.Strikethrough : null;
                }
            });
        }

        if (id == "xbox_bar")
        {
            var frame = new Grid();
            var gameBg = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 8, 10, 8),
                Child = new DockPanel
                {
                    Children =
                    {
                        SetDockRight(ScenePill("Xbox и Game Pass остаются", "Ok", fontSize: 9.5)),
                        new StackPanel
                        {
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Children =
                            {
                                new TextBlock { Text = "Игровой экран", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Text") },
                                new TextBlock { Text = "Без наложения Win+G", FontSize = 9.5, Foreground = B("Sub") }
                            }
                        }
                    }
                }
            };
            frame.Children.Add(gameBg);

            var overlayT = new TranslateTransform(0, 0);
            var xboxOverlay = new Border
            {
                Background = B("Surface2"),
                BorderBrush = TintBrush("Accent", 0x99),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(10, 8, 10, 0),
                VerticalAlignment = VerticalAlignment.Top,
                RenderTransform = overlayT,
                Child = new DockPanel
                {
                    Children =
                    {
                        SetDockRight(ScenePill("Win+G", "Warn", fontSize: 9.5)),
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                SceneGlyph("\uE7FC", 12, B("Accent")),
                                new TextBlock { Text = " Xbox Game Bar · Оверлей", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) }
                            }
                        }
                    }
                }
            };
            frame.Children.Add(xboxOverlay);
            root.Children.Add(frame);

            return (root, (after, animate) =>
            {
                AnimDouble(xboxOverlay, UIElement.OpacityProperty, after ? 0 : 1, animate, 260);
                AnimDouble(overlayT, TranslateTransform.YProperty, after ? -18 : 0, animate, 260);
            });
        }

        if (id == "onedrive")
        {
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 10, 12, 10)
            };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var odRow = new Border
            {
                Background = B("Surface2"),
                BorderBrush = TintBrush("Accent", 0x70),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Child = new DockPanel
                {
                    Children =
                    {
                        SetDockRight(ScenePill("В трее · Синхр.", "Warn", fontSize: 9.5)),
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                SceneGlyph("\uE753", 14, B("Accent")),
                                new TextBlock { Text = " Microsoft OneDrive", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) }
                            }
                        }
                    }
                }
            };
            var status = new TextBlock
            {
                Text = "OneDrive удалён из автозапуска и трея",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Ok"),
                Margin = new Thickness(2, 8, 0, 0),
                Opacity = 0
            };
            stack.Children.Add(odRow);
            stack.Children.Add(status);
            card.Child = stack;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(odRow, UIElement.OpacityProperty, after ? 0.25 : 1, animate, 260);
                AnimDouble(status, UIElement.OpacityProperty, after ? 1 : 0, animate, 260);
            });
        }

        // edge_remove
        var browsers = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var edgeScale = new ScaleTransform(1, 1);
        var edgeCard = new Border
        {
            Background = B("Surface2"),
            BorderBrush = TintBrush("Warn", 0x77),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Width = 118,
            Padding = new Thickness(10, 10, 10, 10),
            Margin = new Thickness(0, 0, 12, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = edgeScale,
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    SceneGlyph("\uE774", 18, B("Warn")),
                    new TextBlock { Text = "Microsoft Edge", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) },
                    new TextBlock { Text = "Будет удалён", FontSize = 9.5, Foreground = B("Warn"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) }
                }
            }
        };
        var altBrowser = new Border
        {
            Background = B("Panel"),
            BorderBrush = TintBrush("Ok", 0x88),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Width = 128,
            Padding = new Thickness(10, 10, 10, 10),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    SceneGlyph("\uE774", 18, B("Ok")),
                    new TextBlock { Text = "Ваш браузер", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) },
                    new TextBlock { Text = "Остаётся основным", FontSize = 9.5, Foreground = B("Ok"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) }
                }
            }
        };
        browsers.Children.Add(edgeCard);
        browsers.Children.Add(altBrowser);
        root.Children.Add(browsers);

        return (root, (after, animate) =>
        {
            AnimDouble(edgeCard, UIElement.OpacityProperty, after ? 0.2 : 1, animate, 260);
            AnimDouble(edgeScale, ScaleTransform.ScaleXProperty, after ? 0.88 : 1, animate, 260);
            AnimDouble(edgeScale, ScaleTransform.ScaleYProperty, after ? 0.88 : 1, animate, 260);
        });
    }

    private Border DesktopIconTile(string glyph, string label, string brushKey, bool highlight = false) =>
        new()
        {
            Width = 74,
            Background = highlight ? B("AccentSoft") : Brushes.Transparent,
            BorderBrush = highlight ? TintBrush("Accent", 0x88) : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 7, 6, 7),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    SceneGlyph(glyph, 20, B(brushKey)),
                    new TextBlock { Text = label, FontSize = 10, Foreground = B("Text"), TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 0) }
                }
            }
        };

    private Border AppMiniTile(string name, string brushKey, bool kept) =>
        new()
        {
            Background = kept ? TintBrush(brushKey, 0x1E) : B("Surface2"),
            BorderBrush = kept ? TintBrush(brushKey, 0x70) : B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(5, 6, 5, 6),
            Margin = new Thickness(2, 0, 2, 0),
            Child = new TextBlock
            {
                Text = name,
                FontSize = 9.5,
                FontWeight = kept ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = kept ? B("Text") : B("Sub"),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            }
        };

}
