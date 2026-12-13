// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Merno.Core;

namespace Merno;

// Раздел «Инструменты»: встроенный таймер выключения ПК (синхронизирован с Главной),
// быстрые системные действия без UAC и переходы в правом инспекторе.
public partial class MainWindow
{
    private DateTime? _toolsShutdownDeadline;
    private int _toolsLastShutdownMinutes;
    private DispatcherTimer? _toolsShutdownTimer;

    private void InitToolsPage()
    {
        // Адаптивная 2-колоночная панель утилит: в узком окне складывается в одну колонку
        ToolsWorkbench.SizeChanged += (_, e) => ApplyToolsWorkbenchLayout(e.NewSize.Width);

        // Переходы правого инспектора
        BtnToolsLog.Click += (_, _) => NavLog.IsChecked = true;

        // Пресеты таймера выключения ПК (без диалогов и без запроса прав администратора)
        BtnToolsShutdown15.Click += (_, _) => ApplyToolsShutdown(15);
        BtnToolsShutdown30.Click += (_, _) => ApplyToolsShutdown(30);
        BtnToolsShutdown60.Click += (_, _) => ApplyToolsShutdown(60);
        BtnToolsShutdown120.Click += (_, _) => ApplyToolsShutdown(120);
        BtnToolsShutdownCancel.Click += (_, _) => ApplyToolsShutdown(0);

        // Быстрые системные действия (1 клик, без UAC)
        BtnToolsExplorer.Click += (_, _) => Fire(async () =>
        {
            if (await Busy("Перезапускаю Проводник…", ShellMenu.RestartExplorer, adminRequired: false))
                SetStatus("Проводник перезапущен");
        }, "Проводник");

        BtnToolsDns.Click += (_, _) => Fire(async () =>
        {
            int code = -1;
            if (await Busy("Сбрасываю кэш DNS…", () => code = Sh.Run(Sh.Sys32("ipconfig.exe"), "/flushdns", 30_000).Code, adminRequired: false))
                SetStatus(code == 0 ? "Кэш DNS очищен" : "Не получилось сбросить кэш DNS");
        }, "Кэш DNS");

        BtnToolsTaskMgr.Click += (_, _) => Sh.Open("taskmgr.exe");
        BtnToolsResMon.Click += (_, _) => Sh.Open("resmon.exe");

        _actionButtons.Add(BtnToolsExplorer);
        _actionButtons.Add(BtnToolsDns);

        _toolsShutdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _toolsShutdownTimer.Tick += (_, _) => UpdateToolsShutdownUi();
        Closed += (_, _) => _toolsShutdownTimer?.Stop();

        PageTools.IsVisibleChanged += (_, _) =>
        {
            if (PageTools.IsVisible)
            {
                SyncToolsShutdownFromHome();
                UpdateToolsShutdownUi();
                ApplyToolsWorkbenchLayout(ToolsWorkbench.ActualWidth);
            }
            else
            {
                _toolsShutdownTimer?.Stop();
            }
        };

        UpdateToolsShutdownUi();
    }

    private void ApplyToolsWorkbenchLayout(double width)
    {
        if (width <= 0 || ToolsWorkbenchCol2 == null || ToolsWorkbenchGap == null || ToolsQuickPanel == null) return;
        bool stack = width < 640;
        if (stack)
        {
            if (ToolsWorkbenchCol2.Width.Value != 0)
            {
                ToolsWorkbenchCol2.Width = new GridLength(0);
                ToolsWorkbenchGap.Width = new GridLength(0);
                Grid.SetRow(ToolsQuickPanel, 1);
                Grid.SetColumn(ToolsQuickPanel, 0);
                Grid.SetColumnSpan(ToolsQuickPanel, 3);
                ToolsQuickPanel.Margin = new Thickness(0, 16, 0, 0);
            }
        }
        else
        {
            if (ToolsWorkbenchCol2.Width.Value == 0)
            {
                ToolsWorkbenchCol2.Width = new GridLength(1, GridUnitType.Star);
                ToolsWorkbenchGap.Width = new GridLength(16);
                Grid.SetRow(ToolsQuickPanel, 0);
                Grid.SetColumn(ToolsQuickPanel, 2);
                Grid.SetColumnSpan(ToolsQuickPanel, 1);
                ToolsQuickPanel.Margin = new Thickness(0);
            }
        }
    }

    private void ApplyToolsShutdown(int minutes)
    {
        SetShutdownTimer(minutes);
        if (_shutdownMinutes > 0)
        {
            _toolsLastShutdownMinutes = _shutdownMinutes;
            _toolsShutdownDeadline = DateTime.Now.AddMinutes(_shutdownMinutes);
        }
        else
        {
            _toolsLastShutdownMinutes = 0;
            _toolsShutdownDeadline = null;
        }
        UpdateToolsShutdownUi();
    }

    private void SyncToolsShutdownFromHome()
    {
        if (_shutdownMinutes <= 0)
        {
            _toolsLastShutdownMinutes = 0;
            _toolsShutdownDeadline = null;
            return;
        }
        if (_shutdownMinutes != _toolsLastShutdownMinutes || _toolsShutdownDeadline == null)
        {
            _toolsLastShutdownMinutes = _shutdownMinutes;
            _toolsShutdownDeadline = DateTime.Now.AddMinutes(_shutdownMinutes);
        }
    }

    private void UpdateToolsShutdownUi()
    {
        if (ToolsShutdownStatus == null) return;

        bool active = _shutdownMinutes > 0;
        if (active && _toolsShutdownDeadline.HasValue)
        {
            var left = _toolsShutdownDeadline.Value - DateTime.Now;
            if (left <= TimeSpan.Zero)
            {
                _shutdownMinutes = 0;
                _toolsLastShutdownMinutes = 0;
                _toolsShutdownDeadline = null;
                active = false;
                if (QaShutdownSub != null)
                {
                    QaShutdownSub.Text = "Выкл";
                    QaShutdownSub.Foreground = B("Sub");
                }
            }
            else
            {
                int totalMin = Math.Max(1, (int)Math.Ceiling(left.TotalMinutes));
                string span = FormatShutdownRemaining(totalMin);
                ToolsShutdownStatus.Text = $"Выключение через {span}";
                ToolsShutdownStatus.Foreground = B("Accent");
                ToolsShutdownDot.Fill = B("Accent");
                ToolsShutdownHint.Text = $"Запланировано на {_toolsShutdownDeadline.Value:HH:mm}. Таймер синхронизирован с Главной.";
                if (QaShutdownSub != null)
                {
                    QaShutdownSub.Text = $"Через {span}";
                    QaShutdownSub.Foreground = B("Accent");
                }
            }
        }

        if (!active)
        {
            ToolsShutdownStatus.Text = "Таймер не запущен";
            ToolsShutdownStatus.Foreground = B("Text");
            ToolsShutdownDot.Fill = B("Sub");
            ToolsShutdownHint.Text = "Выключит компьютер автоматически без запроса прав администратора. Можно отменить в любой момент.";
            _toolsShutdownTimer?.Stop();
        }
        else if (PageTools.IsVisible)
        {
            _toolsShutdownTimer?.Start();
        }

        BtnToolsShutdownCancel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        // Подсвечиваем активный пресет
        var outline = (Style)FindResource("Outline");
        var normal = (Style)FindResource(typeof(Button));
        foreach (var (btn, min) in new[] {
            (BtnToolsShutdown15, 15), (BtnToolsShutdown30, 30), (BtnToolsShutdown60, 60), (BtnToolsShutdown120, 120) })
        {
            btn.Style = active && _shutdownMinutes == min ? outline : normal;
        }
    }

    private static string FormatShutdownRemaining(int totalMinutes)
    {
        if (totalMinutes < 60) return $"{totalMinutes} мин";
        int h = totalMinutes / 60;
        int m = totalMinutes % 60;
        return m == 0 ? $"{h} ч" : $"{h} ч {m} мин";
    }
}
