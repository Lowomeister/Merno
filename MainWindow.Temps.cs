// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// Температура: блок страницы «Драйверы».
public partial class MainWindow : Window
{
    // ---------- температура ----------

    // Датчики обновляются сами, пока карточка видна на экране: видеокарта — каждые 2 секунды
    // (nvidia-smi отвечает быстро), диски — раз в 30 секунд (их опрос заметно тяжелее).
    private const int TempGpuEveryMs = 2000, TempDiskEvery = 15;   // 15 × 2 с = 30 с

    private void AddTempsBlock(StackPanel column)
    {
        var rows = new StackPanel();
        var hint = new TextBlock
        {
            Text = "Обновляется автоматически, пока открыт этот раздел.",
            Style = (Style)FindResource("SubText"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        var hintWrap = new Border
        {
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 9, 14, 10),
            SnapsToDevicePixels = true,
            Child = hint
        };

        var root = new StackPanel();
        root.Children.Add(rows);
        root.Children.Add(hintWrap);

        var card = new Border
        {
            Style = (Style)FindResource("GroupedSurface"),
            Child = root
        };
        column.Children.Add(card);

        rows.Children.Add(new TextBlock
        {
            Text = "Читаю датчики…",
            Style = (Style)FindResource("SubText"),
            Margin = new Thickness(14, 12, 14, 12)
        });

        var gpu = new List<TempReading>();
        var disks = new List<TempReading>();
        bool diskNeedsAdmin = false;
        var values = new Dictionary<string, (TextBlock Value, TextBlock Sub)>();
        string? layout = null;
        bool reading = false, first = true;
        int tick = 0;

        // уровень («норма/тепло/горячо») виден по цвету градусов — в подписи только загрузка и память
        static string Sub(TempReading t) => t.C.HasValue ? (t.Extra ?? "") : (t.Why ?? "");

        // Своя строка датчика: название и подпись слева (без переноса — строка не прыгает по высоте),
        // градусы справа с автошириной (MinWidth=80), чтобы «нет данных» и градусы никогда не обрезались.
        (Border Row, TextBlock Value, TextBlock Sub) SensorRow(TempReading t, bool last)
        {
            var row = new Border
            {
                Style = (Style)FindResource("RowStatic"),
                BorderThickness = last ? new Thickness(0) : new Thickness(0, 0, 0, 1),
                Padding = new Thickness(14, 10, 14, 10)
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 80 });
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock
            {
                Text = t.Name,
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                Foreground = B("Text"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var sub = new TextBlock
            {
                Text = Sub(t),
                Style = (Style)FindResource("SubText"),
                FontSize = 12,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            };
            sub.Visibility = sub.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            left.Children.Add(sub);
            var value = new TextBlock
            {
                Text = Temps.Text(t.C),
                FontSize = t.C.HasValue ? 14 : 12,
                FontWeight = t.C.HasValue ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Right,
                TextAlignment = TextAlignment.Right,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(12, 0, 0, 0),
                Foreground = TempPaint(t.C),
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = (FontFamily)FindResource("Display")
            };
            Grid.SetColumn(value, 1);
            g.Children.Add(left); g.Children.Add(value);
            row.Child = g;
            return (row, value, sub);
        }

        void Show()
        {
            var all = gpu.Concat(disks).ToList();
            string now = string.Join("|", all.Select(t => t.Name));
            if (now == layout)
            {   // те же датчики — меняем только числа, без перерисовки строк
                // по порядковому номеру: у двух одинаковых дисков имена совпадают
                for (int i = 0; i < all.Count; i++)
                    if (values.TryGetValue(i.ToString(), out var v) && all[i] is var t)
                    {
                        v.Value.Text = Temps.Text(t.C); v.Value.Foreground = TempPaint(t.C);
                        v.Value.FontSize = t.C.HasValue ? 14 : 12;
                        v.Value.FontWeight = t.C.HasValue ? FontWeights.SemiBold : FontWeights.Normal;
                        v.Sub.Text = Sub(t); v.Sub.Visibility = v.Sub.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                    }
                return;
            }
            layout = now;
            rows.Children.Clear(); values.Clear();
            for (int i = 0; i < all.Count; i++)
            {
                var (row, value, sub) = SensorRow(all[i], i == all.Count - 1);
                values[i.ToString()] = (value, sub);
                rows.Children.Add(row);
            }
            if (all.Count == 0 || all.All(t => !t.C.HasValue))
                hint.Text = diskNeedsAdmin
                    ? "Температура и износ дисков доступны при запуске от имени администратора. Подробные датчики также покажет программа HWiNFO."
                    : "Windows не предоставляет эти датчики Merno на этом компьютере — это не поломка. Подробные датчики покажет программа HWiNFO.";
            else
                hint.Text = diskNeedsAdmin
                    ? "Обновляется автоматически. Температура и износ дисков доступны при запуске от имени администратора."
                    : "Обновляется автоматически. Windows не предоставляет температуру процессора и материнской платы Merno — её покажет программа HWiNFO.";
        }

        async void Tick()
        {
            if (reading || WindowState == WindowState.Minimized || !card.IsVisible) return;
            reading = true;
            bool readDisks = first || tick % TempDiskEvery == 0;
            tick++;
            try
            {
                var r = await Task.Run(() => Temps.Read(gpu: true, disks: readDisks));
                gpu = r.Items.Where(i => i.Gpu).ToList();
                if (readDisks)
                {
                    disks = r.Items.Where(i => !i.Gpu).ToList();
                    diskNeedsAdmin = r.NeedsAdmin;
                }
                Show();
            }
            catch (Exception ex) { Log.Skip("Температура: " + ex.Message); }
            finally { reading = false; first = false; }
        }

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TempGpuEveryMs) };
        timer.Tick += (_, _) => Tick();
        void UpdateTimer()
        {
            bool want = card.IsVisible && IsVisible && WindowState != WindowState.Minimized;
            if (want)
            {
                if (!timer.IsEnabled) { timer.Start(); Tick(); }
            }
            else if (timer.IsEnabled)
            {
                timer.Stop();
            }
        }
        // Таймер работает, только пока карточка реально на экране: ушли со страницы, свернули окно или закрыли — опрос стоит
        card.IsVisibleChanged += (_, _) => UpdateTimer();
        StateChanged += (_, _) => UpdateTimer();
        IsVisibleChanged += (_, _) => UpdateTimer();
        card.Unloaded += (_, _) => timer.Stop();
        Closed += (_, _) => timer.Stop();
        if (card.IsVisible && WindowState != WindowState.Minimized) { timer.Start(); }
        _ = card.Dispatcher.BeginInvoke(new Action(Tick), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>TextBlock с нужным текстом внутри строки.</summary>
    private static TextBlock? FindText(DependencyObject root, string text)
    {
        if (root is TextBlock tb && tb.Text == text) return tb;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var f = FindText(VisualTreeHelper.GetChild(root, i), text);
            if (f != null) return f;
        }
        if (root is FrameworkElement fe)
            foreach (var c in LogicalTreeHelper.GetChildren(fe).OfType<DependencyObject>())
            {
                var f = FindText(c, text);
                if (f != null) return f;
            }
        return null;
    }

    Brush TempPaint(int? c) => c == null ? B("Sub") : c < 70 ? B("Ok") : c < 85 ? B("Warn") : B("Bad");
}
