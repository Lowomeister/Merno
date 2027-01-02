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
    // ==================== 5. INPUT AND GAMING ====================

    private (FrameworkElement, Action<bool, bool>) BuildInputAndGamingScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };

        if (id == "mouse_accel")
        {
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 8, 12, 8)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var canvas = new Canvas { Width = 172, Height = 92, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            // Оси
            canvas.Children.Add(new Line { X1 = 10, Y1 = 82, X2 = 162, Y2 = 82, Stroke = B("Line"), StrokeThickness = 1 });
            canvas.Children.Add(new Line { X1 = 10, Y1 = 10, X2 = 10, Y2 = 82, Stroke = B("Line"), StrokeThickness = 1 });

            // Кривая ускорения (До)
            var accelCurve = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 10,82 Q 100,76 158,14"),
                Stroke = B("Warn"),
                StrokeThickness = 2.2,
                StrokeDashArray = new DoubleCollection { 4, 3 }
            };
            // Линейная прямая 1:1 (После)
            var linearLine = new Line
            {
                X1 = 10, Y1 = 82, X2 = 158, Y2 = 14,
                Stroke = B("Accent"),
                StrokeThickness = 2.6
            };
            var dotTransform = new TranslateTransform(0, 0);
            var dot = new Ellipse { Width = 9, Height = 9, Fill = B("Accent"), Stroke = B("Bg"), StrokeThickness = 1.5, RenderTransform = dotTransform };
            Canvas.SetLeft(dot, 80);
            Canvas.SetTop(dot, 44);

            canvas.Children.Add(accelCurve);
            canvas.Children.Add(linearLine);
            canvas.Children.Add(dot);
            Grid.SetColumn(canvas, 0);
            grid.Children.Add(canvas);

            var badge = ScenePill("Без ускорения", "Accent", fontSize: 10);
            var sub = new TextBlock { Text = "Точнее повторяет мышь", FontSize = 10, Foreground = B("Sub"), Margin = new Thickness(0, 6, 0, 0) };
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            right.Children.Add(badge);
            right.Children.Add(sub);
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);

            card.Child = grid;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(linearLine, UIElement.OpacityProperty, after ? 1 : 0.22, animate, 260);
                AnimDouble(accelCurve, UIElement.OpacityProperty, after ? 0.22 : 1, animate, 260);
                AnimDouble(dotTransform, TranslateTransform.YProperty, after ? 0 : 14, animate, 260);
                dot.Fill = after ? B("Accent") : B("Warn");
                if (badge.Child is TextBlock tb)
                {
                    tb.Text = after ? "Без ускорения" : "Ускорение вкл.";
                    tb.Foreground = after ? B("Accent") : B("Warn");
                }
                badge.Background = TintBrush(after ? "Accent" : "Warn", 0x26);
                badge.BorderBrush = TintBrush(after ? "Accent" : "Warn", 0x77);
                sub.Text = after ? "Точнее повторяет мышь" : "Зависит от скорости";
            });
        }

        if (id == "mouse_speed_default")
        {
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(14, 12, 14, 12)
            };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var pill = ScenePill("10 / 20 · 1:1", "Accent", fontSize: 10);
            DockPanel.SetDock(pill, Dock.Right);
            head.Children.Add(pill);
            head.Children.Add(new TextBlock
            {
                Text = "Скорость указателя",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(head);

            var trackHost = new Canvas { Width = 240, Height = 30, HorizontalAlignment = HorizontalAlignment.Center };
            trackHost.Children.Add(new Line { X1 = 10, Y1 = 15, X2 = 230, Y2 = 15, Stroke = B("Line"), StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            for (int tick = 0; tick <= 10; tick++)
            {
                double tx = 10 + tick * 22;
                bool mid = tick == 5;
                trackHost.Children.Add(new Line
                {
                    X1 = tx, Y1 = mid ? 6 : 11,
                    X2 = tx, Y2 = mid ? 24 : 19,
                    Stroke = mid ? B("Accent") : B("Line"),
                    StrokeThickness = mid ? 2 : 1
                });
            }
            var knobTx = new TranslateTransform(0, 0);
            var knob = new Ellipse
            {
                Width = 14, Height = 14,
                Fill = B("Accent"),
                Stroke = B("Bg"),
                StrokeThickness = 2,
                RenderTransform = knobTx
            };
            Canvas.SetLeft(knob, 113); // center at x = 120 (6th notch = 10/20)
            Canvas.SetTop(knob, 8);
            trackHost.Children.Add(knob);
            stack.Children.Add(trackHost);

            var sub = new TextBlock
            {
                Text = "6-е деление: без программного масштабирования",
                FontSize = 10.5,
                Foreground = B("Sub"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0)
            };
            stack.Children.Add(sub);
            card.Child = stack;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(knobTx, TranslateTransform.XProperty, after ? 0 : 66, animate, 260);
                knob.Fill = after ? B("Accent") : B("Warn");
                if (pill.Child is TextBlock tb)
                {
                    tb.Text = after ? "10 / 20 · 1:1" : "16 / 20 · смещено";
                    tb.Foreground = after ? B("Accent") : B("Warn");
                }
                pill.Background = TintBrush(after ? "Accent" : "Warn", 0x26);
                pill.BorderBrush = TintBrush(after ? "Accent" : "Warn", 0x77);
                sub.Text = after ? "6-е деление: 1:1 без масштабирования" : "Смещённая скорость (пропуск пикселей)";
            });
        }

        if (id == "mouse_no_snap")
        {
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 10, 12, 10)
            };
            var canvas = new Canvas { Width = 250, Height = 96, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

            // Mini dialog window
            var dlg = new Border
            {
                Width = 166, Height = 72,
                Background = B("Side"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8)
            };
            var dlgStack = new StackPanel();
            dlgStack.Children.Add(new TextBlock { Text = "Подтверди действие", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text") });
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            btnRow.Children.Add(new Border
            {
                Background = B("Panel"), BorderBrush = B("Line"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 0),
                Child = new TextBlock { Text = "Отмена", FontSize = 9.5, Foreground = B("Sub") }
            });
            btnRow.Children.Add(new Border
            {
                Background = B("AccentSoft"), BorderBrush = B("Accent"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 2, 10, 2),
                Child = new TextBlock { Text = "ОК", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Accent") }
            });
            dlgStack.Children.Add(btnRow);
            dlg.Child = dlgStack;
            Canvas.SetLeft(dlg, 72);
            Canvas.SetTop(dlg, 10);
            canvas.Children.Add(dlg);

            // Jump trajectory dashed arc (visible in Before)
            var jumpArc = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 26,40 Q 112,4 198,60"),
                Stroke = B("Warn"),
                StrokeThickness = 1.6,
                StrokeDashArray = new DoubleCollection { 4, 3 }
            };
            canvas.Children.Add(jumpArc);

            // Vector cursor
            var curTx = new TranslateTransform(0, 0);
            var cursor = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 0,0 L 0,14 L 3.5,11 L 6,16 L 8,15 L 5.5,10 L 10,10 Z"),
                Fill = B("Text"),
                Stroke = B("Bg"),
                StrokeThickness = 1.1,
                RenderTransform = curTx
            };
            Canvas.SetLeft(cursor, 24);
            Canvas.SetTop(cursor, 34);
            canvas.Children.Add(cursor);

            var pill = ScenePill("Курсор на месте", "Accent", fontSize: 10);
            Canvas.SetLeft(pill, 4);
            Canvas.SetTop(pill, 72);
            canvas.Children.Add(pill);

            card.Child = canvas;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(curTx, TranslateTransform.XProperty, after ? 0 : 174, animate, 280);
                AnimDouble(curTx, TranslateTransform.YProperty, after ? 0 : 24, animate, 280);
                AnimDouble(jumpArc, UIElement.OpacityProperty, after ? 0.0 : 0.9, animate, 240);
                if (pill.Child is TextBlock tb)
                {
                    tb.Text = after ? "Курсор на месте" : "Прыгает на «ОК»";
                    tb.Foreground = after ? B("Accent") : B("Warn");
                }
                pill.Background = TintBrush(after ? "Accent" : "Warn", 0x26);
                pill.BorderBrush = TintBrush(after ? "Accent" : "Warn", 0x77);
            });
        }

        if (id == "sticky_keys")
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var keys = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
            for (int i = 0; i < 5; i++)
            {
                keys.Children.Add(new Border
                {
                    Background = B("Surface2"),
                    BorderBrush = B("Line"),
                    BorderThickness = new Thickness(1, 1, 1, 2.5),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 3, 7, 3),
                    Margin = new Thickness(2.5, 0, 2.5, 0),
                    Child = new TextBlock { Text = "Shift", FontFamily = MonoFont, FontSize = 9.5, Foreground = B("Text") }
                });
            }
            stack.Children.Add(keys);

            var popupHost = new Grid { Height = 56 };
            var popup = new Border
            {
                Background = B("Surface2"),
                BorderBrush = TintBrush("Warn", 0x88),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        SceneGlyph("\uE7BA", 14, B("Warn")),
                        new TextBlock { Text = " Включить залипание клавиш?", FontSize = 10.5, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) }
                    }
                }
            };
            var okNote = ScenePill("Вызов клавишами отключён", "Ok", fontSize: 10.5);
            okNote.HorizontalAlignment = HorizontalAlignment.Center;
            okNote.VerticalAlignment = VerticalAlignment.Center;
            okNote.Opacity = 0;

            popupHost.Children.Add(popup);
            popupHost.Children.Add(okNote);
            stack.Children.Add(popupHost);
            root.Children.Add(stack);

            return (root, (after, animate) =>
            {
                AnimDouble(popup, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(okNote, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            });
        }

        if (id == "gamedvr_off")
        {
            var gameCard = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 10, 12, 10)
            };
            var grid = new Grid();
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            left.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    SceneGlyph("\uE7FC", 16, B("Accent")),
                    new TextBlock { Text = " Игровой процесс", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) }
                }
            });
            left.Children.Add(new TextBlock { Text = "Кодировщик видеокарты и диск", FontSize = 10, Foreground = B("Sub"), Margin = new Thickness(0, 4, 0, 0) });

            var recPill = new Border
            {
                Background = TintBrush("Bad", 0x26),
                BorderBrush = TintBrush("Bad", 0x99),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "● REC  Фон", FontFamily = MonoFont, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Bad") }
            };
            var offPill = ScenePill("Запись выключена", "Ok", fontSize: 10);
            offPill.HorizontalAlignment = HorizontalAlignment.Right;
            offPill.VerticalAlignment = VerticalAlignment.Center;
            offPill.Opacity = 0;

            grid.Children.Add(left);
            grid.Children.Add(recPill);
            grid.Children.Add(offPill);
            gameCard.Child = grid;
            root.Children.Add(gameCard);

            return (root, (after, animate) =>
            {
                AnimDouble(recPill, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(offPill, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            });
        }

        // Игровой/графический конвейер: gamemode, hags, windowed_opt, mmcss
        if (id == "hags" || id == "windowed_opt")
        {
            bool isHags = id == "hags";
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 10, 10, 10)
            };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var pipe = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

            var node1 = PipelineBox(isHags ? "CPU" : "DX10/11", isHags ? "Очередь" : "Окно", "Sub");
            var middle = PipelineBox(isHags ? "Шина" : "Буфер DWM", isHags ? "Ожидание" : "Копия", "Warn");
            middle.Width = 84;
            middle.ClipToBounds = true;
            var node3 = PipelineBox(isHags ? "GPU" : "Экран", isHags ? "HAGS" : "Прямой кадр", "Accent");

            pipe.Children.Add(node1);
            pipe.Children.Add(new TextBlock { Text = " → ", Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center });
            pipe.Children.Add(middle);
            pipe.Children.Add(new TextBlock { Text = " → ", Foreground = B("Accent"), VerticalAlignment = VerticalAlignment.Center });
            pipe.Children.Add(node3);

            var tag = new TextBlock
            {
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Accent"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 0)
            };
            stack.Children.Add(pipe);
            stack.Children.Add(tag);
            card.Child = stack;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(middle, FrameworkElement.WidthProperty, after ? 0 : 84, animate, 280);
                AnimDouble(middle, UIElement.OpacityProperty, after ? 0 : 1, animate, 200);
                node3.BorderBrush = after ? B("Accent") : B("Line");
                node3.Background = after ? B("AccentSoft") : B("Surface2");
                tag.Text = isHags
                    ? (after ? "Видеокарта сама планирует кадры (HAGS)" : "Очередь видеокарты идёт через процессор")
                    : (after ? "Оптимизированный вывод SwapEffect" : "Дополнительное копирование через DWM");
                tag.Foreground = after ? B("Ok") : B("Sub");
            });
        }

        // gamemode и mmcss — распределение приоритета процессора/ресурсов
        var priorityCard = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 10, 12, 10)
        };
        var pStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var (gameRow, gameFill, gameVal) = AnimatedMetricBar(id == "gamemode" ? "Игра" : "Игры и видео (MMCSS)", "Accent");
        var (bgRow, bgFill, bgVal) = AnimatedMetricBar(id == "gamemode" ? "Фоновые задачи" : "Фоновые задачи", "Sub");
        pStack.Children.Add(gameRow);
        pStack.Children.Add(bgRow);
        priorityCard.Child = pStack;
        root.Children.Add(priorityCard);

        return (root, (after, animate) =>
        {
            AnimDouble(gameFill, FrameworkElement.WidthProperty, after ? 186 : 108, animate, 300);
            AnimDouble(bgFill, FrameworkElement.WidthProperty, after ? 48 : 118, animate, 300);
            gameVal.Text = after ? "Высокий" : "Обычный";
            gameVal.Foreground = after ? B("Ok") : B("Sub");
            bgVal.Text = after ? (id == "gamemode" ? "Меньше помех" : "Ниже") : "Обычный фон";
            bgVal.Foreground = after ? B("Sub") : B("Warn");
        });
    }

    private Border PipelineBox(string title, string sub, string brushKey) =>
        new()
        {
            Background = B("Surface2"),
            BorderBrush = TintBrush(brushKey, 0x77),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = sub, FontSize = 9.5, Foreground = B(brushKey), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) }
                }
            }
        };

    private (StackPanel Row, Border Fill, TextBlock ValueText) AnimatedMetricBar(string label, string brushKey)
    {
        var val = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center };
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(val, Dock.Right);
        top.Children.Add(val);
        top.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = B("Text") });

        var fill = new Border { Height = 8, Width = 90, CornerRadius = new CornerRadius(4), Background = B(brushKey), HorizontalAlignment = HorizontalAlignment.Left };
        var track = new Border { Height = 8, Background = B("Bg"), BorderBrush = B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = fill };

        var sp = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        sp.Children.Add(top);
        sp.Children.Add(track);
        return (sp, fill, val);
    }

    // ==================== 6. POWER AND DISK ====================

    private (FrameworkElement, Action<bool, bool>) BuildPowerAndDiskScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };

        if (id == "power_high" || id == "power_throttling")
        {
            bool isHigh = id == "power_high";
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 9, 12, 9)
            };
            var dp = new DockPanel();
            var rightNote = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), Width = 116 };
            var modePill = ScenePill(isHigh ? "Выше произв." : "Без ограничения", "Accent", fontSize: 10);
            var hintTb = new TextBlock { FontSize = 10, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            rightNote.Children.Add(modePill);
            rightNote.Children.Add(hintTb);
            DockPanel.SetDock(rightNote, Dock.Right);
            dp.Children.Add(rightNote);

            var barsHost = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Height = 82 };
            var bars = new List<Border>();
            string[] names = isHigh ? new[] { "C1", "C2", "C3", "C4" } : new[] { "Окно", "Фон 1", "Фон 2" };
            foreach (var n in names)
            {
                var col = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 6, 0) };
                var bar = new Border { Width = isHigh ? 22 : 30, Height = 36, CornerRadius = new CornerRadius(4, 4, 2, 2), Background = B("Accent"), VerticalAlignment = VerticalAlignment.Bottom };
                bars.Add(bar);
                var track = new Border { Width = isHigh ? 22 : 30, Height = 64, Background = B("Bg"), BorderBrush = B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = bar };
                col.Children.Add(track);
                col.Children.Add(new TextBlock { Text = n, FontFamily = MonoFont, FontSize = 9.5, Foreground = B("Sub"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) });
                barsHost.Children.Add(col);
            }
            dp.Children.Add(barsHost);
            card.Child = dp;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                if (isHigh)
                {
                    double[] beforeH = { 26, 38, 22, 32 };
                    for (int i = 0; i < bars.Count; i++)
                    {
                        AnimDouble(bars[i], FrameworkElement.HeightProperty, after ? 58 : beforeH[i], animate, 280);
                        bars[i].Background = after ? B("Accent") : B("Sub");
                    }
                    hintTb.Text = after ? "Схема «Высокая производительность» (выше расход и нагрев)" : "Сбалансированная схема питания";
                    if (modePill.Child is TextBlock tb) { tb.Text = after ? "Высокая" : "Баланс"; tb.Foreground = after ? B("Accent") : B("Sub"); }
                }
                else
                {
                    AnimDouble(bars[0], FrameworkElement.HeightProperty, 56, animate, 260);
                    AnimDouble(bars[1], FrameworkElement.HeightProperty, after ? 54 : 20, animate, 280);
                    AnimDouble(bars[2], FrameworkElement.HeightProperty, after ? 52 : 18, animate, 280);
                    bars[1].Background = after ? B("Ok") : B("Warn");
                    bars[2].Background = after ? B("Ok") : B("Warn");
                    hintTb.Text = after ? "Ограничение фона отключено" : "Фон ограничен энергосбережением";
                    if (modePill.Child is TextBlock tb) { tb.Text = after ? "Без ограничения" : "Ограничение"; tb.Foreground = after ? B("Ok") : B("Warn"); }
                }
            });
        }

        if (id == "usb_pcie_power")
        {
            var grid = new UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Center };
            var (usbCard, usbState) = DevicePowerCard("\uE88E", "USB-устройства");
            var (pcieCard, pcieState) = DevicePowerCard("\uE964", "PCI Express (GPU)");
            usbCard.Margin = new Thickness(0, 0, 8, 0);
            grid.Children.Add(usbCard);
            grid.Children.Add(pcieCard);
            root.Children.Add(grid);

            return (root, (after, animate) =>
            {
                foreach (var (c, s) in new[] { (usbCard, usbState), (pcieCard, pcieState) })
                {
                    c.BorderBrush = after ? TintBrush("Ok", 0x99) : TintBrush("Warn", 0x77);
                    AnimDouble(c, UIElement.OpacityProperty, after ? 1 : 0.72, animate, 240);
                    s.Text = after ? "● Энергосбережение выкл." : "☾ Режим сна";
                    s.Foreground = after ? B("Ok") : B("Warn");
                }
            });
        }

        if (id == "hibernate_off")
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
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var freeTag = new TextBlock { FontFamily = MonoFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Ok"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(freeTag, Dock.Right);
            top.Children.Add(freeTag);
            top.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    SceneGlyph("\uEDA2", 13, B("Accent")),
                    new TextBlock { Text = " Системный диск", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center }
                }
            });
            stack.Children.Add(top);

            var barStack = new StackPanel { Orientation = Orientation.Horizontal, Height = 16 };
            var sysSeg = new Border { Width = 116, Background = B("Sub"), Opacity = 0.55, CornerRadius = new CornerRadius(4, 0, 0, 4), Margin = new Thickness(0, 0, 2, 0) };
            var hiberSeg = new Border { Width = 68, Background = B("Warn"), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 2, 0), ClipToBounds = true, Child = new TextBlock { Text = "hiberfil", FontSize = 8.5, FontWeight = FontWeights.SemiBold, Foreground = B("OnAccent"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            var freeSeg = new Border { Width = 90, Background = TintBrush("Ok", 0x55), BorderBrush = TintBrush("Ok", 0x99), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(0, 4, 4, 0) };
            barStack.Children.Add(sysSeg);
            barStack.Children.Add(hiberSeg);
            barStack.Children.Add(freeSeg);

            stack.Children.Add(new Border { Background = B("Bg"), BorderBrush = B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(2), Child = barStack });
            var legend = new TextBlock { FontSize = 10, Foreground = B("Sub"), Margin = new Thickness(0, 8, 0, 0) };
            stack.Children.Add(legend);

            card.Child = stack;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(hiberSeg, FrameworkElement.WidthProperty, after ? 0 : 68, animate, 300);
                AnimDouble(hiberSeg, UIElement.OpacityProperty, after ? 0 : 1, animate, 220);
                AnimDouble(freeSeg, FrameworkElement.WidthProperty, after ? 158 : 90, animate, 300);
                freeTag.Text = after ? "Место может освободиться" : "Файл гибернации";
                freeTag.Foreground = after ? B("Ok") : B("Warn");
                legend.Text = after ? "Файл гибернации удалён · сон продолжает работать" : "Файл hiberfil.sys занимает место на системном диске";
            });
        }

        // ntfs_lastaccess
        var ntfsCard = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 10, 12, 10)
        };
        var nStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var readRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 6) };
        readRow.Children.Add(ScenePill("ЧТЕНИЕ", "Ok", fontSize: 9.5));
        readRow.Children.Add(new TextBlock { Text = "  Открытие файла на SSD (Документ.pdf)", FontSize = 11, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });

        var writeRow = new Border
        {
            Background = TintBrush("Warn", 0x1E),
            BorderBrush = TintBrush("Warn", 0x70),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5, 8, 5),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    ScenePill("ЗАПИСЬ", "Warn", fontSize: 9.5),
                    new TextBlock { Text = "  Обновление даты LastAccess в NTFS", FontSize = 10.5, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        nStack.Children.Add(readRow);
        nStack.Children.Add(writeRow);
        ntfsCard.Child = nStack;
        root.Children.Add(ntfsCard);

        return (root, (after, animate) =>
        {
            AnimDouble(writeRow, UIElement.OpacityProperty, after ? 0.22 : 1, animate, 260);
        });
    }

    private (Border Card, TextBlock StateText) DevicePowerCard(string glyph, string title)
    {
        var state = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
        var card = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 10, 10, 10),
            Child = new StackPanel
            {
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            SceneGlyph(glyph, 14, B("Accent")),
                            new TextBlock { Text = " " + title, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) }
                        }
                    },
                    state
                }
            }
        };
        return (card, state);
    }

    // ==================== 7. SERVICES ====================

    private (FrameworkElement, Action<bool, bool>) BuildServicesScene(string id)
    {
        (string Name, string Desc, string Before, string After, string AfterTone)[] rows = id switch
        {
            "sysmain" => new[]
            {
                ("SysMain", "Предзагрузка программ", "Авто", "Вручную", "Ok")
            },
            "search_index" => new[]
            {
                ("WSearch", "Индексация поиска Windows", "Авто", "Отключена", "Accent")
            },
            "remote_reg" => new[]
            {
                ("RemoteRegistry", "Удалённый доступ к реестру", "Вручную", "Отключена", "Ok")
            },
            "print_off" => new[]
            {
                ("Spooler", "Диспетчер очереди печати", "Авто", "Отключена", "Warn")
            },
            _ => new[]
            {
                ("MapsBroker", "Диспетчер карт", "Авто", "Вручную", "Ok"),
                ("WerSvc", "Отчёты об ошибках", "Авто", "Вручную", "Ok"),
                ("RetailDemo", "Демонстрация магазина", "Авто", "Отключена", "Accent")
            }
        };

        var list = new StackPanel { Margin = new Thickness(8, 6, 8, 6), VerticalAlignment = VerticalAlignment.Center };
        var updaters = new List<Action<bool>>();

        foreach (var item in rows)
        {
            var dp = new DockPanel();
            var pillText = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold };
            var pill = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                VerticalAlignment = VerticalAlignment.Center,
                Child = pillText
            };
            DockPanel.SetDock(pill, Dock.Right);
            dp.Children.Add(pill);

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = item.Name, FontFamily = MonoFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Text") });
            left.Children.Add(new TextBlock { Text = item.Desc, FontSize = 9.5, Foreground = B("Sub") });
            dp.Children.Add(left);

            var rowBorder = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 2, 0, 3),
                Child = dp
            };
            list.Children.Add(rowBorder);

            updaters.Add(after =>
            {
                string tone = after ? item.AfterTone : "Warn";
                pillText.Text = after ? item.After : item.Before;
                pillText.Foreground = B(tone);
                pill.Background = TintBrush(tone, 0x24);
                pill.BorderBrush = TintBrush(tone, 0x77);
            });
        }

        var win = MiniWindow("Службы Windows", "\uE713", list);
        win.Margin = new Thickness(12, 10, 12, 8);

        return (win, (after, _) =>
        {
            foreach (var u in updaters) u(after);
        });
    }

    // ==================== 8. PRIVACY AND NETWORK ====================

    private (FrameworkElement, Action<bool, bool>) BuildPrivacyAndNetworkScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };
        var card = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 10, 12, 10)
        };

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string rightTitle = id switch
        {
            "delivery_opt" => "Другие ПК",
            "activity" => "Облако MS",
            _ => "Телеметрия MS"
        };
        string rightGlyph = id == "delivery_opt" ? "\uE7F4" : "\uE753";

        var leftNode = NetworkNode("\uE7F4", "Твой ПК", "Accent");
        var rightNode = NetworkNode(rightGlyph, rightTitle, "Sub");
        Grid.SetColumn(leftNode, 0);
        Grid.SetColumn(rightNode, 2);

        var flowGrid = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        var linkLine = new Border { Height = 2, Background = B("Warn"), VerticalAlignment = VerticalAlignment.Center };
        var packets = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 3; i++)
            packets.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = B("Warn"), Margin = new Thickness(5, 0, 5, 0) });
        var shieldBadge = ScenePill(id == "delivery_opt" ? "P2P выкл" : "Остановлено", "Ok", fontSize: 9.5, solidBorder: true);
        shieldBadge.HorizontalAlignment = HorizontalAlignment.Center;
        shieldBadge.VerticalAlignment = VerticalAlignment.Center;

        flowGrid.Children.Add(linkLine);
        flowGrid.Children.Add(packets);
        flowGrid.Children.Add(shieldBadge);
        Grid.SetColumn(flowGrid, 1);

        row.Children.Add(leftNode);
        row.Children.Add(flowGrid);
        row.Children.Add(rightNode);
        stack.Children.Add(row);

        var subNote = new TextBlock
        {
            FontSize = 10,
            Foreground = B("Sub"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0)
        };
        stack.Children.Add(subNote);
        card.Child = stack;
        root.Children.Add(card);

        return (root, (after, animate) =>
        {
            AnimDouble(packets, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
            AnimDouble(linkLine, UIElement.OpacityProperty, after ? 0.25 : 0.9, animate, 240);
            AnimDouble(rightNode, UIElement.OpacityProperty, after ? 0.45 : 1, animate, 240);
            AnimDouble(shieldBadge, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            subNote.Text = id switch
            {
                "delivery_opt" => after ? "Загрузка только с серверов Microsoft" : "Твой канал тратится на раздачу другим ПК",
                "activity" => after ? "Публикация журнала действий ограничена" : "Синхронизация открытых программ включена",
                _ => after ? "Минимум для редакции; службы и задачи отключены" : "Фоновая отправка диагностических пакетов"
            };
            subNote.Foreground = after ? B("Ok") : B("Warn");
        });
    }

    private Border NetworkNode(string glyph, string label, string brushKey) =>
        new()
        {
            Background = B("Surface2"),
            BorderBrush = TintBrush(brushKey, 0x77),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Width = 86,
            Padding = new Thickness(6, 7, 6, 7),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    SceneGlyph(glyph, 16, B(brushKey)),
                    new TextBlock { Text = label, FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap }
                }
            }
        };

    // ==================== 9. UPDATES ====================

    private (FrameworkElement, Action<bool, bool>) BuildUpdatesScene(string id)
    {
        var body = new StackPanel { Margin = new Thickness(10, 8, 10, 8), VerticalAlignment = VerticalAlignment.Center };

        // Строка обновлений безопасности — приходит как обычно
        var secRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        secRow.Children.Add(SetDockRight(ScenePill("Как обычно", "Ok", fontSize: 9.5)));
        secRow.Children.Add(new TextBlock { Text = "Обновления безопасности", FontSize = 11, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(secRow);

        var targetTitle = new TextBlock
        {
            Text = id switch
            {
                "no_auto_reboot" => "Перезагрузка после установки",
                "no_driver_wu" => "Драйверы через Центр обновления",
                _ => "Крупные обновления функций"
            },
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            VerticalAlignment = VerticalAlignment.Center
        };
        var statusText = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold };
        var statusPill = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = statusText
        };
        var targetDp = new DockPanel();
        DockPanel.SetDock(statusPill, Dock.Right);
        targetDp.Children.Add(statusPill);
        targetDp.Children.Add(targetTitle);

        var targetBox = new Border
        {
            Background = B("Surface2"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 7, 9, 7),
            Child = targetDp
        };
        body.Children.Add(targetBox);

        var win = MiniWindow("Центр обновления Windows", "\uE777", body);
        win.Margin = new Thickness(12, 10, 12, 8);

        return (win, (after, _) =>
        {
            string label = id switch
            {
                "no_auto_reboot" => after ? "Не при работе" : "Автоперезагрузка",
                "no_driver_wu" => after ? "Исключены" : "Автозамена",
                _ => after ? "До 365 дней" : "Без отсрочки"
            };
            string tone = after ? "Accent" : "Warn";
            statusText.Text = label;
            statusText.Foreground = B(tone);
            statusPill.Background = TintBrush(tone, 0x24);
            statusPill.BorderBrush = TintBrush(tone, 0x80);
            targetBox.BorderBrush = TintBrush(tone, 0x66);
        });
    }

    // ==================== 10. SECURITY ====================

    private (FrameworkElement, Action<bool, bool>) BuildSecurityScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };

        if (id == "uac_quiet" || id == "smartscreen_off")
        {
            bool isUac = id == "uac_quiet";
            var guardDialog = MiniWindow(
                isUac ? "Контроль учётных записей" : "Фильтр SmartScreen",
                "\uE83D",
                new StackPanel
                {
                    Margin = new Thickness(10, 7, 10, 7),
                    Children =
                    {
                        new TextBlock
                        {
                            Text = isUac ? "Разрешить этому приложению вносить изменения?" : "Windows защитила компьютер от неизвестного файла",
                            FontSize = 10.5,
                            Foreground = B("Text"),
                            TextWrapping = TextWrapping.Wrap
                        },
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Margin = new Thickness(0, 7, 0, 0),
                            Children =
                            {
                                ScenePill(isUac ? "Да" : "Не запускать", "Accent", fontSize: 9.5),
                                new Border { Width = 6 },
                                ScenePill(isUac ? "Нет" : "Подробнее", "Sub", fontSize: 9.5)
                            }
                        }
                    }
                });

            var riskBanner = new Border
            {
                Background = TintBrush("Bad", 0x1E),
                BorderBrush = TintBrush("Bad", 0x99),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 10, 12, 10),
                Opacity = 0,
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        SceneGlyph("\uE7BA", 18, B("Bad")),
                        new TextBlock
                        {
                            Text = isUac ? "Запрос прав (UAC) отключён" : "Предупреждения SmartScreen выключены",
                            FontSize = 11.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = B("Bad"),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 5, 0, 0)
                        },
                        new TextBlock
                        {
                            Text = isUac ? "Любая программа получает права без вопроса" : "Незнакомые файлы запускаются без проверки",
                            FontSize = 10,
                            Foreground = B("Sub"),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 2, 0, 0)
                        }
                    }
                }
            };

            root.Children.Add(guardDialog);
            root.Children.Add(riskBanner);

            return (root, (after, animate) =>
            {
                AnimDouble(guardDialog, UIElement.OpacityProperty, after ? 0 : 1, animate, 260);
                AnimDouble(riskBanner, UIElement.OpacityProperty, after ? 1 : 0, animate, 260);
            });
        }

        // defender_off, defender_remove и vbs_off
        bool isDefenderRemove = id == "defender_remove";
        bool isDefenderOff = id == "defender_off";
        var shieldIcon = SceneGlyph("\uE83D", 26, B("Ok"));
        var titleTb = new TextBlock
        {
            Text = isDefenderOff || isDefenderRemove ? "Защитник Windows" : "Изоляция ядра (VBS)",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text")
        };
        var stateTb = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 0, 0) };

        var knobT = new TranslateTransform(16, 0);
        var knob = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = B("Text"), HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = knobT };
        var toggleTrack = new Border
        {
            Width = 34,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = knob
        };
        var removePillText = new TextBlock
        {
            Text = "Установлен",
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Ok")
        };
        var removePill = new Border
        {
            Background = TintBrush("Ok", 0x22),
            BorderBrush = TintBrush("Ok", 0x77),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 3, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = removePillText
        };

        var secDp = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        UIElement rightControl = isDefenderRemove ? removePill : toggleTrack;
        DockPanel.SetDock(rightControl, Dock.Right);
        secDp.Children.Add(rightControl);
        var leftStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftStack.Children.Add(shieldIcon);
        var txtStack = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        txtStack.Children.Add(titleTb);
        txtStack.Children.Add(stateTb);
        leftStack.Children.Add(txtStack);
        secDp.Children.Add(leftStack);

        var secCard = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(14, 12, 14, 12),
            Child = secDp
        };
        root.Children.Add(secCard);

        return (root, (after, animate) =>
        {
            string tone = after ? "Bad" : "Ok";
            shieldIcon.Text = isDefenderRemove && after ? "\uE74D" : "\uE83D";
            shieldIcon.Foreground = B(tone);
            secCard.BorderBrush = TintBrush(tone, 0x88);
            if (isDefenderRemove)
            {
                removePillText.Text = after ? "Удалён" : "Установлен";
                removePillText.Foreground = B(tone);
                removePill.Background = TintBrush(tone, 0x22);
                removePill.BorderBrush = TintBrush(tone, 0x88);
                stateTb.Text = after
                    ? "Удалён навсегда · брандмауэр Windows работает"
                    : "Установлен · службы и защита активны";
            }
            else
            {
                toggleTrack.Background = after ? TintBrush("Bad", 0x44) : B("Ok");
                AnimDouble(knobT, TranslateTransform.XProperty, after ? 0 : 16, animate, 240);
                stateTb.Text = isDefenderOff
                    ? (after ? "Глубоко отключён · можно вернуть откатом" : "Активна защита в реальном времени")
                    : (after ? "Отключена · ниже защита; часть античитов может не работать" : "Целостность памяти включена");
            }
            stateTb.Foreground = B(tone);
        });
    }

    private static T SetDockRight<T>(T element) where T : UIElement
    {
        DockPanel.SetDock(element, Dock.Right);
        return element;
    }
}
