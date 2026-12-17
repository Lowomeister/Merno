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
    private DispatcherTimer? _toolsRamTimer;
    private bool _toolsRamGuard;
    private MemorySnapshot _toolsRamLast = MemorySnapshot.Empty;

    private void InitToolsPage()
    {
        // Адаптивная 2-колоночная панель утилит: в узком окне складывается в одну колонку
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
            if (await Busy("Перезапускаю Проводник…", ShellMenu.RestartExplorer, adminRequired: false))
                SetStatus("Проводник перезапущен");
        }, "Проводник");

        BtnToolsDns.Click += (_, _) => Fire(async () =>
        {
            int code = -1;
            if (await Busy("Сбрасываю кэш DNS…", () => code = Sh.Run(Sh.Sys32("ipconfig.exe"), "/flushdns", 30_000).Code, adminRequired: false))
                SetStatus(code == 0 ? "Кэш DNS очищен" : "Не получилось сбросить кэш DNS");
        }, "Кэш DNS");

        BtnToolsTaskMgr.Click += (_, _) => Sh.Open(Sh.Sys32("taskmgr.exe"));
        BtnToolsResMon.Click += (_, _) => Sh.Open(Sh.Sys32("resmon.exe"));

        _actionButtons.Add(BtnToolsExplorer);
        _actionButtons.Add(BtnToolsDns);
        _actionButtons.Add(BtnToolsCleanRam);

        InitToolsRam();

        _toolsShutdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _toolsShutdownTimer.Tick += (_, _) => UpdateToolsShutdownUi();
        Closed += (_, _) =>
        {
            _toolsShutdownTimer?.Stop();
            _toolsRamTimer?.Stop();
        };

        PageTools.IsVisibleChanged += (_, _) =>
        {
            if (PageTools.IsVisible)
            {
                SyncToolsShutdownFromHome();
                UpdateToolsShutdownUi();
                ApplyToolsWorkbenchLayout(ToolsWorkbench.ActualWidth);
                RefreshToolsRamSnapshot();
                _toolsRamTimer?.Start();
            }
            else
            {
                if (_shutdownMinutes <= 0) _toolsShutdownTimer?.Stop();
                _toolsRamTimer?.Stop();
            }
        };

        UpdateToolsShutdownUi();
    }

    private void ApplyToolsWorkbenchLayout(double width)
    {
        if (width <= 0 || ToolsWorkbenchCol2 == null || ToolsWorkbenchGap == null || ToolsShutdownPanel == null) return;
        bool stack = width < 700;
        if (stack)
        {
            if (ToolsWorkbenchCol2.Width.Value != 0)
            {
                ToolsWorkbenchCol2.MinWidth = 0;
                ToolsWorkbenchCol2.Width = new GridLength(0);
                ToolsWorkbenchGap.Width = new GridLength(0);
                if (ToolsWorkbenchSplitter != null) ToolsWorkbenchSplitter.Visibility = Visibility.Collapsed;
                Grid.SetRow(ToolsShutdownPanel, 1);
                Grid.SetColumn(ToolsShutdownPanel, 0);
                Grid.SetColumnSpan(ToolsShutdownPanel, 3);
                ToolsShutdownPanel.Margin = new Thickness(0, 14, 0, 0);
            }
        }
        else
        {
            if (ToolsWorkbenchCol2.Width.Value == 0)
            {
                ToolsWorkbenchCol2.MinWidth = 260;
                ToolsWorkbenchCol2.Width = new GridLength(1, GridUnitType.Star);
                ToolsWorkbenchGap.Width = new GridLength(12);
                if (ToolsWorkbenchSplitter != null) ToolsWorkbenchSplitter.Visibility = Visibility.Visible;
                Grid.SetRow(ToolsShutdownPanel, 0);
                Grid.SetColumn(ToolsShutdownPanel, 2);
                Grid.SetColumnSpan(ToolsShutdownPanel, 1);
                ToolsShutdownPanel.Margin = new Thickness(0);
            }
        }
        if (ToolsRamAreasGrid != null)
            ToolsRamAreasGrid.Columns = stack ? 1 : 2;
        if (ToolsQuickPanel != null)
            ToolsQuickPanel.Columns = width < 700 ? 2 : 4;
        if (ToolList != null)
            ToolList.Columns = width < 700 ? 2 : 3;
    }

    private void InitToolsRam()
    {
        if (BtnToolsCleanRam == null) return;

        if (BtnToolsRamAreasToggle != null && ToolsRamAreasWrap != null)
        {
            BtnToolsRamAreasToggle.Click += (_, _) =>
            {
                bool open = ToolsRamAreasWrap.Visibility != Visibility.Visible;
                ToolsRamAreasWrap.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                BtnToolsRamAreasToggle.Content = open ? "Скрыть области ▴" : "Настроить области ▾";
            };
        }

        ApplyRamAreaCheckboxes(MemoryCleaner.SanitizeAreas(_settings.RamCleanMask));

        foreach (var cb in new[] { ChkRamWorkingSets, ChkRamSystemCache, ChkRamStandby, ChkRamStandbyLow, ChkRamCombine, ChkRamModified })
        {
            cb.Checked += (_, _) => OnRamAreasChanged();
            cb.Unchecked += (_, _) => OnRamAreasChanged();
        }

        ToolsRamBarHost.SizeChanged += (_, _) => UpdateToolsRamBarWidth();
        BtnToolsCleanRam.Click += (_, _) => Fire(CleanRamFromToolsAsync, "Очистка ОЗУ");

        _toolsRamTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _toolsRamTimer.Tick += (_, _) => RefreshToolsRamSnapshot();

        RefreshToolsRamSnapshot();
    }

    private void ApplyRamAreaCheckboxes(MemoryCleanAreas areas)
    {
        _toolsRamGuard = true;
        try
        {
            ChkRamWorkingSets.IsChecked = (areas & MemoryCleanAreas.WorkingSets) != 0;
            ChkRamSystemCache.IsChecked = (areas & MemoryCleanAreas.SystemFileCache) != 0;
            ChkRamStandby.IsChecked = (areas & MemoryCleanAreas.StandbyList) != 0;
            ChkRamStandbyLow.IsChecked = (areas & MemoryCleanAreas.StandbyListLowPriority) != 0;
            ChkRamCombine.IsChecked = (areas & MemoryCleanAreas.CombineMemoryLists) != 0;
            ChkRamModified.IsChecked = (areas & MemoryCleanAreas.ModifiedPageList) != 0;
        }
        finally { _toolsRamGuard = false; }
        UpdateRamCleanButtonState();
    }

    private MemoryCleanAreas ReadSelectedRamAreas()
    {
        var areas = MemoryCleanAreas.None;
        if (ChkRamWorkingSets.IsChecked == true) areas |= MemoryCleanAreas.WorkingSets;
        if (ChkRamSystemCache.IsChecked == true) areas |= MemoryCleanAreas.SystemFileCache;
        if (ChkRamStandby.IsChecked == true) areas |= MemoryCleanAreas.StandbyList;
        if (ChkRamStandbyLow.IsChecked == true) areas |= MemoryCleanAreas.StandbyListLowPriority;
        if (ChkRamCombine.IsChecked == true) areas |= MemoryCleanAreas.CombineMemoryLists;
        if (ChkRamModified.IsChecked == true) areas |= MemoryCleanAreas.ModifiedPageList;
        return areas;
    }

    private void OnRamAreasChanged()
    {
        if (_toolsRamGuard) return;
        var selected = ReadSelectedRamAreas();
        if (selected != MemoryCleanAreas.None)
        {
            _settings.RamCleanMask = (int)selected;
            _settings.Save();
        }
        UpdateRamCleanButtonState();
    }

    private void UpdateRamCleanButtonState()
    {
        if (BtnToolsCleanRam == null) return;
        bool hasAny = ReadSelectedRamAreas() != MemoryCleanAreas.None;
        BtnToolsCleanRam.IsEnabled = !_busy && hasAny;
        if (!hasAny && ToolsRamResult != null)
        {
            ToolsRamResult.Text = "Выберите хотя бы одну область памяти для очистки.";
            ToolsRamResult.Foreground = B("Warn");
        }
        else if (ToolsRamResult != null && ToolsRamResult.Foreground == B("Warn"))
        {
            ToolsRamResult.Text = "Сбрасывает неиспользуемые рабочие наборы процессов и системный кэш Windows. Требует права администратора.";
            ToolsRamResult.Foreground = B("Sub");
        }
    }

    private void RefreshToolsRamSnapshot()
    {
        if (ToolsRamUsage == null) return;
        var snap = MemoryCleaner.GetSnapshot();
        _toolsRamLast = snap;
        if (!snap.IsValid)
        {
            ToolsRamUsage.Text = "Оперативная память";
            ToolsRamDetail.Text = "Не удалось получить сведения о памяти";
            UpdateToolsRamBarWidth();
            return;
        }

        ToolsRamUsage.Text = $"Занято {Sh.Size(snap.UsedPhysicalBytes)} из {Sh.Size(snap.TotalPhysicalBytes)} ({snap.LoadPercent}%)";
        string cachePart = snap.SystemCacheBytes > 0 ? $" · системный кэш {Sh.Size(snap.SystemCacheBytes)}" : "";
        ToolsRamDetail.Text = $"Свободно {Sh.Size(snap.AvailablePhysicalBytes)}{cachePart}";

        ToolsRamBarFill.Background = snap.LoadPercent >= 90 ? B("Bad")
            : snap.LoadPercent >= 75 ? B("Warn")
            : B("Accent");
        UpdateToolsRamBarWidth();
    }

    private void UpdateToolsRamBarWidth()
    {
        if (ToolsRamBarHost == null || ToolsRamBarFill == null) return;
        double hostW = ToolsRamBarHost.ActualWidth;
        if (hostW <= 0 || !_toolsRamLast.IsValid)
        {
            ToolsRamBarFill.Width = 0;
            return;
        }
        double ratio = Math.Clamp(_toolsRamLast.LoadPercent / 100.0, 0.0, 1.0);
        ToolsRamBarFill.Width = Math.Round(hostW * ratio);
    }

    private async Task CleanRamFromToolsAsync()
    {
        var areas = ReadSelectedRamAreas();
        if (areas == MemoryCleanAreas.None)
        {
            UpdateRamCleanButtonState();
            return;
        }

        var before = MemoryCleaner.GetSnapshot();
        long freed;
        string? partialWarn = null;

        if (App.IsAdmin)
        {
            MemoryCleanResult? res = null;
            bool ran = await Busy("Очищаю оперативную память…", () => res = MemoryCleaner.Clean(areas), adminRequired: true);
            if (!ran || res == null) return;
            if (!res.Ok)
            {
                Warn(res.Error ?? "Не удалось очистить оперативную память.");
                RefreshToolsRamSnapshot();
                return;
            }
            freed = res.FreedBytes;
        }
        else
        {
            var jr = await RunElevatedJobAsync(
                new ElevatedJob { CleanMemoryMask = (int)areas },
                "Очищаю оперативную память с правами администратора…");
            if (jr == null) return;
            freed = jr.Freed;
            if (!string.IsNullOrWhiteSpace(jr.Message)) partialWarn = jr.Message;
        }

        RefreshToolsRamSnapshot();
        var after = _toolsRamLast;
        string summary = MemoryCleaner.FormatResultMessage(freed);
        SetStatus(partialWarn ?? summary);
        if (ToolsRamResult != null)
        {
            ToolsRamResult.Text = string.IsNullOrEmpty(partialWarn) ? summary : $"{summary} — {partialWarn}";
            ToolsRamResult.Foreground = !string.IsNullOrEmpty(partialWarn) ? B("Warn") : freed > 0 ? B("Ok") : B("Sub");
        }
        UpdateRamCleanButtonState();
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
                ToolsShutdownHint.Text = $"Запланировано на {_toolsShutdownDeadline.Value:HH:mm}. Можно отменить в любой момент.";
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
        else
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

    private const string ShutdownCustomDefaultHint = "Своё время: например 45 (мин), 1:30 или 2 ч (до 24 ч)";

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
        error = "Введите время от 1 минуты до 24 часов (например: 45, 1:30 или 2 ч).";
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
                error = "Максимальное время — 24 часа (1440 мин).";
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
            error = "Укажите время не меньше 1 минуты.";
            return false;
        }
        if (minutes > 1440)
        {
            error = "Максимальное время — 24 часа (1440 мин).";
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
