// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Merno.Core;

namespace Merno;

/// <summary>
/// «Мой компьютер → Монитор» (карточка MonCard): текущая и максимальная частота каждого монитора и кнопка «Включить N Гц».
/// Смена — как в самом Windows: если через 15 секунд не нажать «Оставить», вернётся прежняя частота
/// (на случай, если экран погас и ничего не видно).
/// </summary>
/// 

public partial class MainWindow
{
    private const int MonRevertSec = 15;
    private int _monGen;
    private string? _monLayoutSig;

    private void InitMonitor()
    {
        void Sync()
        {
            // «Драйверы» и «Обновления Windows» — одна страница PageDrivers, что показать — выбирает пункт меню
            bool drv = DrvTabDrv.IsChecked == true;
            bool win = DrvTabWin.IsChecked == true;
            if (PageDrivers.Visibility == Visibility.Visible && !_navigatingHistory)
            {
                bool wasWin = WinHead.Visibility == Visibility.Visible;
                if (wasWin != win)
                {
                    _history.Leave(wasWin ? "Windows" : "PageDrivers");
                    UpdateNavButtons();
                }
            }
            PageDrivers.SideHidden = drv;
            DrvHead.Visibility = drv ? Visibility.Visible : Visibility.Collapsed;
            bool oemView = drv && DrvViewOem?.IsChecked == true && DrvViewTabs?.Visibility == Visibility.Visible;
            DrvScroll.Visibility = drv && !oemView ? Visibility.Visible : Visibility.Collapsed;
            DrvOemScroll.Visibility = oemView ? Visibility.Visible : Visibility.Collapsed;
            WinHead.Visibility = win ? Visibility.Visible : Visibility.Collapsed;
            WinScroll.Visibility = win ? Visibility.Visible : Visibility.Collapsed;
            // боковая панель каркаса: только для «Обновлений Windows»
            WinCheckCard.Visibility = WinSide.Visibility = win ? Visibility.Visible : Visibility.Collapsed;
            UpdateGroupBar(_drvGrp);
            if (win && PageDrivers.Visibility == Visibility.Visible && !_winBuilt && !_winSearching) Fire(BuildWinTabAsync, "Windows");
        }
        DrvTabDrv.Checked += (_, _) => Sync();
        DrvTabWin.Checked += (_, _) => Sync();
    }

    private void BuildMonitors() => Fire(BuildMonitorsAsync, "Мониторы");

    private async Task BuildMonitorsAsync()
    {
        int gen = ++_monGen;
        if (MonList.Children.Count == 0)
        {
            _monLayoutSig = null;
            MonList.Children.Add(new TextBlock { Text = "Проверяю частоту экрана…", Style = (Style)FindResource("SubText") });
        }
        var list = await Task.Run(() => Display.Monitors());
        if (gen != _monGen) return;

        string sig = string.Join("|", list.Select(m => $"{m.Device}:{m.Name}:{m.Width}x{m.Height}@{m.Now}/{m.Max}:{m.Primary}:{string.Join(",", m.Rates)}"));
        if (sig == _monLayoutSig && MonList.Children.Count > 0)
            return;
        _monLayoutSig = sig;
        RenderMonitors(list);
    }

    private void RenderMonitors(List<MonitorInfo> list)
    {
        MonList.Children.Clear();
        if (list.Count == 0)
        {
            var emptyRow = DrvRow("Не удалось узнать частоту монитора", "Открой настройки экрана Windows.", OpenDisplaySettingsButton());
            emptyRow.Padding = new Thickness(0, 10, 0, 10);
            emptyRow.BorderThickness = new Thickness(0);
            MonList.Children.Add(emptyRow);
            return;
        }
        for (int i = 0; i < list.Count; i++)
        {
            var m = list[i];
            string hzHint = i == 0 ? " (обновлений экрана в секунду)" : "";
            string sub = $"Разрешение {m.Width}×{m.Height}. Сейчас {m.Now}\u00A0Гц{hzHint}" + (m.Rates.Count > 1 ? $", доступно: {string.Join(", ", m.Rates)}\u00A0Гц." : ".");
            FrameworkElement right;
            Brush? title = null;
            if (m.CanFaster)
            {
                title = B("Warn");
                var b = new Button { Content = $"Включить {m.Max}\u00A0Гц", Style = (Style)FindResource("Primary") };
                var mon = m;
                b.Click += (_, _) => Fire(() => RaiseRateAsync(mon, mon.Max), "Частота монитора");
                right = b;
                sub += $" Монитор умеет {m.Max}\u00A0Гц. На такой частоте изображение может выглядеть плавнее.";
            }
            else right = new TextBlock { Text = "Максимальная частота", Foreground = B("Ok"), VerticalAlignment = VerticalAlignment.Center };
            string rowTitle = $"{m.Name}{(m.Primary && list.Count > 1 ? " (основной)" : "")}: {m.Now}\u00A0Гц";
            var row = title != null ? DrvRow(rowTitle, sub, right, title) : DrvRow(rowTitle, sub, right);
            row.Padding = new Thickness(0, 10, 0, 10);
            if (i == list.Count - 1) row.BorderThickness = new Thickness(0);
            MonList.Children.Add(row);
        }
        MonList.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("SubText"), Margin = new Thickness(0, 8, 0, 0), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left, TextWrapping = TextWrapping.Wrap,
            Text = Typo.Nbsp("Нет нужной частоты? Для высокой частоты обычно нужен DisplayPort или достаточно новый HDMI; точные требования зависят от разрешения и модели монитора. Проверь кабель, переходник и настройки самого монитора.")
        });
        var more = OpenDisplaySettingsButton();
        more.HorizontalAlignment = HorizontalAlignment.Left; more.Margin = new Thickness(0, 12, 0, 0);
        MonList.Children.Add(more);
    }

    private Button OpenDisplaySettingsButton()
    {
        var b = new Button { Content = "Настройки экрана Windows" };
        b.Click += (_, _) => Sh.Open("ms-settings:display-advanced");
        return b;
    }

    private async Task RaiseRateAsync(MonitorInfo m, int hz)
    {
        if (_busy) { EnqueueOrRun($"Частота монитора {hz} Гц", () => RaiseRateAsync(m, hz), $"monitor:{m.Device}:{hz}"); return; }
        if (!Ask($"Включить {hz}\u00A0Гц на мониторе «{m.Name}»?\n\nЭкран может на секунду мигнуть. Если изображение пропадёт, ничего не нажимайте: " +
                 $"через {MonRevertSec} секунд Merno автоматически вернёт {m.Now}\u00A0Гц.", "Частота монитора", MessageBoxImage.Warning, $"Включить {hz}\u00A0Гц")) return;
        int old = m.Now;
        string dev = m.Device ?? "";
        string? err = null;
        await Task.Run(() => err = Display.SetRate(dev, hz, persist: false));
        if (err != null) { Warn(err); BuildMonitors(); return; }
        if (ConfirmKeep(hz, old))
        {
            string? persistErr = null;
            await Task.Run(() => persistErr = Display.SetRate(dev, hz, persist: true));
            if (persistErr != null)
            {
                Warn($"Частота {hz}\u00A0Гц включена, но не удалось сохранить её в реестре: {persistErr}");
                SetStatus($"Монитор на {hz}\u00A0Гц (не сохранено)");
            }
            else SetStatus($"Монитор работает на {hz}\u00A0Гц");
        }
        else
        {
            string? revertErr = null;
            await Task.Run(() => revertErr = Display.SetRate(dev, old, persist: false));
            if (revertErr != null)
            {
                Warn($"Не удалось автоматически вернуть {old}\u00A0Гц: {revertErr}\n\nОткрой «Параметры экрана» Windows, чтобы восстановить частоту вручную.");
                SetStatus($"Не удалось вернуть {old}\u00A0Гц");
            }
            else SetStatus($"Возвращено {old}\u00A0Гц");
        }
        BuildMonitors();
    }

    /// <summary>Окно «Оставить N Гц?» с обратным отсчётом. Не ответили — прежняя частота.</summary>
    private bool ConfirmKeep(int hz, int old)
    {
        int left = MonRevertSec;
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = B("Sub"), Margin = new Thickness(0, 6, 0, 0) };
        void Upd() => text.Text = $"Если не нажать «Оставить», через {left} сек. вернётся {old}\u00A0Гц.";
        Upd();
        var keep = new Button { Content = "Оставить", Style = (Style)FindResource("Primary"), IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
        var back = new Button { Content = $"Вернуть {old}\u00A0Гц", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var sp = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        sp.Children.Add(new TextBlock { Text = $"Экран работает нормально на {hz}\u00A0Гц?", Style = (Style)FindResource("H2"), FontSize = 18, TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(text);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        btns.Children.Add(back); btns.Children.Add(keep);
        sp.Children.Add(btns);
        var win = new Window
        {
            Title = "Частота монитора (Merno)", Owner = this, Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = B("Bg"), Foreground = B("Text"), FontFamily = FontFamily, FontSize = 14,
            ShowInTaskbar = false, Content = sp, Topmost = true
        };
        win.SourceInitialized += (_, _) => DarkTitleBar(win);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => { if (--left <= 0) { timer.Stop(); win.DialogResult = false; } else Upd(); };
        keep.Click += (_, _) => win.DialogResult = true;
        win.Closed += (_, _) => timer.Stop();
        timer.Start();
        return win.ShowDialog() == true;
    }
}
