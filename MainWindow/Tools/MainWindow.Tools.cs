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
        ToolsWorkbench.SizeChanged += (_, e) => ApplyToolsWorkbenchLayout(e.NewSize.Width);

        // Переходы правого инспектора
        BtnToolsLog.Click += (_, _) => ShowPageByName("PageLog");

        // Пресеты таймера выключения ПК (без диалогов и без запроса прав администратора)
        BtnToolsShutdown15.Click += (_, _) => ApplyToolsShutdown(15);
        BtnToolsShutdown30.Click += (_, _) => ApplyToolsShutdown(30);
        BtnToolsShutdown60.Click += (_, _) => ApplyToolsShutdown(60);
        BtnToolsShutdown120.Click += (_, _) => ApplyToolsShutdown(120);
        BtnToolsShutdownCancel.Click += (_, _) => ApplyToolsShutdown(0);
        BtnToolsShutdownCustom.Click += (_, _) => SubmitToolsCustomShutdown();
        ToolsShutdownCustomBox.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                e.Handled = true;
                SubmitToolsCustomShutdown();
            }
        };
        ToolsShutdownCustomBox.TextChanged += (_, _) => ResetToolsShutdownCustomHint();

        // Быстрые системные действия (1 клик, без UAC)
        BtnToolsExplorer.Click += (_, _) => Fire(async () =>
        {
            if (await Busy("Перезапускаю Проводник…", ShellMenu.RestartExplorer))
                SetStatus("Проводник перезапущен. Открытые окна папок закрылись.");
        }, "Проводник");

        BtnToolsDns.Click += (_, _) => Fire(async () =>
        {
            int code = -1;
            if (await Busy("Очищаю кэш адресов сайтов…", () => code = Sh.Run(Sh.Sys32("ipconfig.exe"), "/flushdns", 30_000).Code))
                SetStatus(code == 0 ? "Кэш DNS очищен. Это не сбрасывает адаптеры и VPN." : "Не удалось очистить кэш DNS. Попробуй ещё раз.");
        }, "Кэш DNS");

        BtnToolsTaskMgr.Click += (_, _) => Sh.Open(Sh.Sys32("taskmgr.exe"));
        BtnToolsResMon.Click += (_, _) => Sh.Open(Sh.Sys32("resmon.exe"));

        // Native Windows icons for all Maintenance tiles
        SetWinIcon(ToolsExplorerIcon, "explorer.exe,0");
        SetWinIcon(ToolsDnsIcon, "imageres.dll,-25");
        SetWinIcon(ToolsTaskMgrIcon, "taskmgr.exe");
        SetWinIcon(ToolsResMonIcon, "perfmon.exe");

        _actionButtons.Add(BtnToolsExplorer);
        _actionButtons.Add(BtnToolsDns);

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
                if (_shutdownMinutes <= 0) _toolsShutdownTimer?.Stop();
            }
        };

        UpdateToolsShutdownUi();
    }

    private void ApplyToolsWorkbenchLayout(double width)
    {
        if (width <= 0) return;
        if (ToolList != null)
            ToolList.Columns = ToolColumns(width);
    }

    private const double ToolTileMinWidth = 350;
    private const double ToolTileGap = 10;

    internal static int ToolColumns(double width)
    {
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0) return 1;
        return Math.Max(1, Math.Min(3, (int)((width + ToolTileGap) / (ToolTileMinWidth + ToolTileGap))));
    }

    private Grid BuildCompactTileContent(string glyph, string title, string desc, bool showArrow = false, string? iconSpec = null)
    {
        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (showArrow)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        bool hasWinIcon = !string.IsNullOrWhiteSpace(iconSpec);
        var iconBox = new Border
        {
            Style = (hasWinIcon ? NativeIconTileStyle() : null) ?? (Style)FindResource("IconTile"),
            Margin = new Thickness(0, 0, 10, 0),
            Child = new TextBlock { Text = glyph, Style = (Style)FindResource("IconGlyph") }
        };
        if (hasWinIcon)
            SetWinIcon(iconBox, iconSpec!);
        Grid.SetColumn(iconBox, 0);
        g.Children.Add(iconBox);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            TextWrapping = TextWrapping.Wrap
        });
        textStack.Children.Add(new TextBlock
        {
            Text = desc,
            FontSize = 12,
            Foreground = B("Sub"),
            Margin = new Thickness(0, 1, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetColumn(textStack, 1);
        g.Children.Add(textStack);

        if (showArrow)
        {
            var arrow = new TextBlock
            {
                Text = "\uE72A",
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Icons"),
                FontSize = 11,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            Grid.SetColumn(arrow, 2);
            g.Children.Add(arrow);
        }

        return g;
    }

    private void ApplyToolsShutdown(int minutes)
    {
        SetShutdownTimer(minutes);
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
        if (_toolsShutdownDeadline == null)
        {
            _toolsLastShutdownMinutes = _shutdownMinutes;
            _toolsShutdownDeadline = DateTime.Now.AddMinutes(_shutdownMinutes);
        }
    }

    // Таймер также запускается с главной до первого открытия страницы инструментов.
    private DispatcherTimer EnsureShutdownTimer()
    {
        if (_toolsShutdownTimer != null) return _toolsShutdownTimer;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        timer.Tick += (_, _) => UpdateToolsShutdownUi();
        Closed += (_, _) => timer.Stop();
        return _toolsShutdownTimer = timer;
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
                string span = FormatShutdownRemaining(left);
                ToolsShutdownStatus.Text = $"Выключение через {span}";
                ToolsShutdownStatus.Foreground = B("Accent");
                ToolsShutdownDot.Fill = B("Accent");
                ToolsShutdownHint.Text = $"Выключение запланировано на {_toolsShutdownDeadline.Value:HH:mm}. Сохрани работу заранее; таймер можно отменить.";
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
            ToolsShutdownHint.Text = "Компьютер выключится автоматически без запроса прав администратора. Сохрани работу заранее; таймер можно отменить.";
            _toolsShutdownTimer?.Stop();
        }
        else
        {
            EnsureShutdownTimer().Start();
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

    private const string ShutdownCustomDefaultHint = "Своё время: например, 45 (мин), 1:30 или 2 ч (до 24 ч)";

    private void ResetToolsShutdownCustomHint()
    {
        if (ToolsShutdownCustomHint == null) return;
        ToolsShutdownCustomHint.Text = ShutdownCustomDefaultHint;
        ToolsShutdownCustomHint.Foreground = B("Sub");
    }

    private void SubmitToolsCustomShutdown()
    {
        if (ToolsShutdownCustomBox == null) return;
        if (!TryParseShutdownDuration(ToolsShutdownCustomBox.Text, out int minutes, out string error))
        {
            if (ToolsShutdownCustomHint != null)
            {
                ToolsShutdownCustomHint.Text = error;
                ToolsShutdownCustomHint.Foreground = B("Bad");
            }
            return;
        }
        ResetToolsShutdownCustomHint();
        ToolsShutdownCustomBox.Clear();
        ApplyToolsShutdown(minutes);
    }

    internal static bool TryParseShutdownDuration(string? raw, out int minutes, out string error)
    {
        minutes = 0;
        error = "Введи время от 1 минуты до 24 часов (например: 45, 1:30 или 2 ч).";
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim().ToLowerInvariant();

        // Формат Ч:ММ (например 1:30, 0:45)
        var hmColon = System.Text.RegularExpressions.Regex.Match(s, @"^(\d{1,2})\s*:\s*(\d{1,2})$");
        if (hmColon.Success)
        {
            if (!int.TryParse(hmColon.Groups[1].Value, out int h) ||
                !int.TryParse(hmColon.Groups[2].Value, out int m) ||
                m < 0 || m >= 60)
            {
                error = "Минуты в формате Ч:ММ должны быть от 00 до 59.";
                return false;
            }
            minutes = h * 60 + m;
            return ValidateShutdownMinutes(minutes, out error);
        }

        // Формат "1 ч 30 мин" / "1ч 30м"
        var hmWords = System.Text.RegularExpressions.Regex.Match(s, @"^(\d{1,2})\s*(?:ч|час|часа|часов|h)\s+(\d{1,3})\s*(?:м|мин|минут|минуты|m)?$");
        if (hmWords.Success)
        {
            if (!int.TryParse(hmWords.Groups[1].Value, out int h) ||
                !int.TryParse(hmWords.Groups[2].Value, out int m))
                return false;
            minutes = h * 60 + m;
            return ValidateShutdownMinutes(minutes, out error);
        }

        // Часы (целые или дробные: "2 ч", "1.5ч", "1,5 h")
        var hoursOnly = System.Text.RegularExpressions.Regex.Match(s, @"^(\d+(?:[.,]\d+)?)\s*(?:ч|час|часа|часов|h)$");
        if (hoursOnly.Success)
        {
            string norm = hoursOnly.Groups[1].Value.Replace(',', '.');
            if (!double.TryParse(norm, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double h))
                return false;
            minutes = (int)Math.Round(h * 60.0, MidpointRounding.AwayFromZero);
            return ValidateShutdownMinutes(minutes, out error);
        }

        // Минуты ("45", "45 мин", "90м")
        var minsOnly = System.Text.RegularExpressions.Regex.Match(s, @"^(\d+)\s*(?:м|мин|минут|минута|минуты|m)?$");
        if (minsOnly.Success)
        {
            if (!int.TryParse(minsOnly.Groups[1].Value, out minutes))
            {
                error = "Максимальное время: 24 часа (1440 мин).";
                return false;
            }
            return ValidateShutdownMinutes(minutes, out error);
        }

        return false;
    }

    private static bool ValidateShutdownMinutes(int minutes, out string error)
    {
        if (minutes < 1)
        {
            error = "Укажи время не меньше 1 минуты.";
            return false;
        }
        if (minutes > 1440)
        {
            error = "Максимальное время: 24 часа (1440 мин).";
            return false;
        }
        error = "";
        return true;
    }

    internal static string FormatShutdownRemaining(TimeSpan left)
    {
        if (left <= TimeSpan.Zero) return "0 мин";
        if (left.TotalMinutes < 1) return "< 1 мин";
        return FormatShutdownRemaining((int)Math.Ceiling(left.TotalMinutes));
    }

    internal static string FormatShutdownRemaining(int totalMinutes)
    {
        if (totalMinutes < 60) return $"{totalMinutes} мин";
        int h = totalMinutes / 60;
        int m = totalMinutes % 60;
        return m == 0 ? $"{h} ч" : $"{h} ч {m} мин";
    }
}
