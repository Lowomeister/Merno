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
    private const string ToolsRamNoAreasHint = "Выберите хотя бы одну область памяти.";
    private DispatcherTimer? _toolsShutdownTimer;
    private DispatcherTimer? _toolsRamTimer;
    private DispatcherTimer? _toolsRamResultTimer;
    private DispatcherTimer? _ramAutoCleanTimer;
    private bool _toolsRamGuard;
    private bool _ramAutoGuard;
    private bool _ramAutoRunning;
    private DateTime _ramAutoIntervalBaseUtc = DateTime.UtcNow;
    private DateTime _ramAutoLastCleanUtc = DateTime.MinValue;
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
                SetStatus("Проводник перезапущен. Открытые окна папок закрылись.");
        }, "Проводник");

        BtnToolsDns.Click += (_, _) => Fire(async () =>
        {
            int code = -1;
            if (await Busy("Очищаю кэш адресов сайтов…", () => code = Sh.Run(Sh.Sys32("ipconfig.exe"), "/flushdns", 30_000).Code, adminRequired: false))
                SetStatus(code == 0 ? "Кэш DNS очищен. Это не сбрасывает адаптеры и VPN." : "Не удалось очистить кэш DNS. Попробуйте ещё раз.");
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
        _actionButtons.Add(BtnToolsCleanRam);

        InitToolsRam();

        _toolsShutdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _toolsShutdownTimer.Tick += (_, _) => UpdateToolsShutdownUi();
        Closed += (_, _) =>
        {
            _toolsShutdownTimer?.Stop();
            _toolsRamTimer?.Stop();
            _toolsRamResultTimer?.Stop();
            _ramAutoCleanTimer?.Stop();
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

    private void InitToolsRam()
    {
        if (BtnToolsCleanRam == null) return;

        if (BtnToolsRamAreasToggle != null && ToolsRamAreasWrap != null)
        {
            BtnToolsRamAreasToggle.Click += (_, _) =>
            {
                bool open = ToolsRamAreasWrap.Visibility != Visibility.Visible;
                ToolsRamAreasWrap.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                BtnToolsRamAreasToggle.Content = open ? "Скрыть настройки для опытных ▴" : "Дополнительно для опытных ▾";
            };
        }

        ApplyRamAreaCheckboxes(MemoryCleaner.SanitizeAreas(_settings.RamCleanMask));

        foreach (var cb in new[] { ChkRamWorkingSets, ChkRamSystemCache, ChkRamStandby, ChkRamStandbyLow, ChkRamRegistryCache, ChkRamCombine, ChkRamModified })
        {
            cb.Checked += (_, _) => OnRamAreasChanged();
            cb.Unchecked += (_, _) => OnRamAreasChanged();
        }

        ToolsRamBarHost.SizeChanged += (_, _) => UpdateToolsRamBarWidth();
        BtnToolsCleanRam.Click += (_, _) => Fire(CleanRamFromToolsAsync, "Очистка памяти");

        _toolsRamTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _toolsRamTimer.Tick += (_, _) => RefreshToolsRamSnapshot();

        InitToolsRamAutoClean();

        RefreshToolsRamSnapshot();
    }

    private void InitToolsRamAutoClean()
    {
        if (ChkRamAutoClean == null || BtnRamAutoInterval == null || BtnRamAutoThreshold == null) return;

        _settings.RamAutoCleanIntervalMinutes = MemoryCleaner.SanitizeAutoCleanInterval(
            _settings.RamAutoCleanIntervalMinutes, allowDevInterval: _settings.Advanced);
        _settings.RamAutoCleanThresholdPercent = MemoryCleaner.SanitizeAutoCleanThreshold(_settings.RamAutoCleanThresholdPercent);

        _ramAutoGuard = true;
        try
        {
            ChkRamAutoClean.IsChecked = _settings.RamAutoCleanEnabled;
        }
        finally { _ramAutoGuard = false; }

        ChkRamAutoClean.Checked += (_, _) => OnRamAutoCleanToggled();
        ChkRamAutoClean.Unchecked += (_, _) => OnRamAutoCleanToggled();
        BtnRamAutoInterval.Click += (_, _) => ShowRamAutoIntervalMenu();
        BtnRamAutoThreshold.Click += (_, _) => ShowRamAutoThresholdMenu();

        _ramAutoLastCleanUtc = _settings.RamLastCleanUtc;
        _ramAutoIntervalBaseUtc = DateTime.UtcNow;
        _ramAutoCleanTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _ramAutoCleanTimer.Tick += (_, _) => _ = OnRamAutoCleanTickAsync();

        UpdateRamAutoCleanUi();
        SyncRamAutoCleanTimer();
    }

    private void OnRamAutoCleanToggled()
    {
        if (_ramAutoGuard || ChkRamAutoClean == null) return;
        _settings.RamAutoCleanEnabled = ChkRamAutoClean.IsChecked == true;
        if (_settings.RamAutoCleanEnabled)
            _ramAutoIntervalBaseUtc = DateTime.UtcNow;
        _settings.Save();
        UpdateRamAutoCleanUi();
        SyncRamAutoCleanTimer();
    }

    private void ShowRamAutoIntervalMenu()
    {
        if (BtnRamAutoInterval == null) return;
        var menu = new ContextMenu { PlacementTarget = BtnRamAutoInterval, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var options = _settings.Advanced ? MemoryCleaner.AutoCleanDevIntervalOptions : MemoryCleaner.AutoCleanIntervalOptions;
        foreach (int minutes in options)
        {
            int value = minutes;
            string label = FormatRamIntervalMenuOption(value);
            if (_settings.RamAutoCleanIntervalMinutes == value) label = "✓ " + label;
            var item = new MenuItem { Header = label };
            item.Click += (_, _) =>
            {
                _settings.RamAutoCleanIntervalMinutes = value;
                _ramAutoIntervalBaseUtc = DateTime.UtcNow;
                _settings.Save();
                UpdateRamAutoCleanUi();
                SyncRamAutoCleanTimer();
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ShowRamAutoThresholdMenu()
    {
        if (BtnRamAutoThreshold == null) return;
        var menu = new ContextMenu { PlacementTarget = BtnRamAutoThreshold, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (int percent in MemoryCleaner.AutoCleanThresholdOptions)
        {
            int value = percent;
            string label = FormatRamThresholdMenuOption(value);
            if (_settings.RamAutoCleanThresholdPercent == value) label = "✓ " + label;
            var item = new MenuItem { Header = label };
            item.Click += (_, _) =>
            {
                _settings.RamAutoCleanThresholdPercent = value;
                _settings.Save();
                UpdateRamAutoCleanUi();
                SyncRamAutoCleanTimer();
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private static string FormatRamIntervalButton(int minutes) =>
        minutes <= 0 ? "Интервал: выкл ▾"
        : minutes == MemoryCleaner.AutoCleanDevIntervalMinutes ? "Каждую 1 мин ▾"
        : $"Каждые {minutes} мин ▾";

    private static string FormatRamIntervalMenuOption(int minutes) =>
        minutes <= 0 ? "Выкл (без таймера)"
        : minutes == MemoryCleaner.AutoCleanDevIntervalMinutes ? "Каждую 1 мин (тест)"
        : $"Каждые {minutes} мин";

    private static string FormatRamThresholdButton(int percent) =>
        percent <= 0 ? "Порог: выкл ▾" : $"Порог ≥ {percent}\u00A0% ▾";

    private static string FormatRamThresholdMenuOption(int percent) =>
        percent <= 0 ? "Выкл (без порога)" : $"При загрузке ≥ {percent}\u00A0%";

    private void UpdateRamAutoCleanUi()
    {
        if (BtnRamAutoInterval == null || BtnRamAutoThreshold == null || ToolsRamAutoStatus == null) return;

        bool enabled = _settings.RamAutoCleanEnabled;
        int interval = MemoryCleaner.SanitizeAutoCleanInterval(_settings.RamAutoCleanIntervalMinutes, allowDevInterval: _settings.Advanced);
        int threshold = MemoryCleaner.SanitizeAutoCleanThreshold(_settings.RamAutoCleanThresholdPercent);

        BtnRamAutoInterval.Content = FormatRamIntervalButton(interval);
        BtnRamAutoThreshold.Content = FormatRamThresholdButton(threshold);
        BtnRamAutoInterval.IsEnabled = enabled;
        BtnRamAutoThreshold.IsEnabled = enabled;

        bool hasHistory = _settings.RamLastCleanUtc != default;
        string statusLine = MemoryCleaner.FormatLastCleanStatus(
            _settings.RamLastCleanUtc,
            _settings.RamLastCleanFreedBytes,
            _settings.RamLastCleanAuto,
            DateTime.Now,
            enabled,
            App.IsAdmin,
            interval,
            _ramAutoIntervalBaseUtc,
            thresholdPercent: threshold);

        if (!enabled)
        {
            if (hasHistory)
            {
                ToolsRamAutoStatus.Text = statusLine;
                ToolsRamAutoStatus.Foreground = B("Sub");
                ToolsRamAutoStatus.Visibility = Visibility.Visible;
            }
            else
            {
                ToolsRamAutoStatus.Visibility = Visibility.Collapsed;
            }
            return;
        }

        if (!App.IsAdmin)
        {
            string warn = "Чтобы фоновая автоочистка работала, запустите программу от имени администратора. В фоне права администратора не запрашиваются.";
            ToolsRamAutoStatus.Text = hasHistory ? $"{warn}\n{statusLine}" : warn;
            ToolsRamAutoStatus.Foreground = B("Warn");
            ToolsRamAutoStatus.Visibility = Visibility.Visible;
            return;
        }

        if (interval <= 0 && threshold <= 0)
        {
            string warn = "Выберите интервал или порог загрузки памяти, чтобы автоочистка срабатывала.";
            ToolsRamAutoStatus.Text = hasHistory ? $"{warn}\n{statusLine}" : warn;
            ToolsRamAutoStatus.Foreground = B("Warn");
            ToolsRamAutoStatus.Visibility = Visibility.Visible;
            return;
        }

        ToolsRamAutoStatus.Text = statusLine;
        ToolsRamAutoStatus.Foreground = B("Sub");
        ToolsRamAutoStatus.Visibility = Visibility.Visible;
    }

    private void OnAdvancedModeChangedForRamAutoClean()
    {
        if (!_settings.Advanced && _settings.RamAutoCleanIntervalMinutes == MemoryCleaner.AutoCleanDevIntervalMinutes)
        {
            _settings.RamAutoCleanIntervalMinutes = MemoryCleaner.DefaultAutoCleanIntervalMinutes;
            _ramAutoIntervalBaseUtc = DateTime.UtcNow;
        }
        UpdateRamAutoCleanUi();
        SyncRamAutoCleanTimer();
    }

    private void SyncRamAutoCleanTimer()
    {
        if (_ramAutoCleanTimer == null) return;
        int interval = MemoryCleaner.SanitizeAutoCleanInterval(_settings.RamAutoCleanIntervalMinutes, allowDevInterval: _settings.Advanced);
        int threshold = MemoryCleaner.SanitizeAutoCleanThreshold(_settings.RamAutoCleanThresholdPercent);
        bool shouldRun = _settings.RamAutoCleanEnabled
            && App.IsAdmin
            && (interval > 0 || threshold > 0);

        _ramAutoCleanTimer.Interval = interval == MemoryCleaner.AutoCleanDevIntervalMinutes
            ? TimeSpan.FromSeconds(5)
            : TimeSpan.FromSeconds(15);

        if (shouldRun)
        {
            if (!_ramAutoCleanTimer.IsEnabled) _ramAutoCleanTimer.Start();
        }
        else
        {
            if (_ramAutoCleanTimer.IsEnabled) _ramAutoCleanTimer.Stop();
        }
    }

    private void MarkRamCleanedNow(long freedBytes, bool isAuto)
    {
        var nowUtc = DateTime.UtcNow;
        _ramAutoIntervalBaseUtc = nowUtc;
        _ramAutoLastCleanUtc = nowUtc;
        _settings.RamLastCleanUtc = nowUtc;
        _settings.RamLastCleanFreedBytes = Math.Max(0, freedBytes);
        _settings.RamLastCleanAuto = isAuto;
        _settings.Save();
        UpdateRamAutoCleanUi();
    }

    private async Task OnRamAutoCleanTickAsync()
    {
        if (_ramAutoRunning || _busy || _externalJobActive || !_settings.RamAutoCleanEnabled || !App.IsAdmin) return;

        var selectedAreas = ReadSelectedRamAreas();
        var areas = MemoryCleaner.GetAutoCleanAreas(selectedAreas);
        if (areas == MemoryCleanAreas.None) return;

        var snap = MemoryCleaner.GetSnapshot();
        var trigger = MemoryCleaner.EvaluateAutoCleanTrigger(
            _settings.RamAutoCleanEnabled,
            _settings.RamAutoCleanIntervalMinutes,
            _settings.RamAutoCleanThresholdPercent,
            snap,
            DateTime.UtcNow,
            _ramAutoIntervalBaseUtc,
            _ramAutoLastCleanUtc,
            allowDevInterval: _settings.Advanced);

        if (trigger == RamAutoCleanTrigger.None) return;

        _ramAutoRunning = true;
        try
        {
            var res = await Task.Run(() => MemoryCleaner.Clean(areas));
            if (res.Ok)
            {
                MarkRamCleanedNow(res.FreedBytes, isAuto: true);
                ShowToolsRamResult(
                    FormatCompactRamCleanResult(res.FreedBytes, res.Before, res.After),
                    res.FreedBytes > 0 ? B("Ok") : B("Sub"));
                RefreshToolsRamSnapshot();
            }
            else
            {
                _ramAutoIntervalBaseUtc = DateTime.UtcNow;
                _ramAutoLastCleanUtc = DateTime.UtcNow;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Автоочистка ОЗУ: {ex.Message}");
        }
        finally
        {
            _ramAutoRunning = false;
        }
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
            ChkRamRegistryCache.IsChecked = (areas & MemoryCleanAreas.RegistryCache) != 0;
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
        if (ChkRamRegistryCache.IsChecked == true) areas |= MemoryCleanAreas.RegistryCache;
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
            _toolsRamResultTimer?.Stop();
            ToolsRamResult.Text = ToolsRamNoAreasHint;
            ToolsRamResult.Foreground = B("Warn");
            ToolsRamResult.Visibility = Visibility.Visible;
        }
        else if (ToolsRamResult != null && ToolsRamResult.Text == ToolsRamNoAreasHint)
        {
            ToolsRamResult.Text = "";
            ToolsRamResult.Visibility = Visibility.Collapsed;
        }
    }

    private static string FormatCompactRamCleanResult(long freedBytes, MemorySnapshot before, MemorySnapshot after)
    {
        string delta = before.IsValid && after.IsValid
            ? $" Загрузка памяти: {before.LoadPercent}\u00A0% → {after.LoadPercent}\u00A0%."
            : "";
        return freedBytes > 0
            ? $"Освобождено {Sh.Size(freedBytes)}.{delta}"
            : $"Свободной памяти не прибавилось.{delta}";
    }

    private void ShowToolsRamResult(string text, System.Windows.Media.Brush foreground)
    {
        if (ToolsRamResult == null) return;
        ToolsRamResult.Text = text;
        ToolsRamResult.Foreground = foreground;
        ToolsRamResult.Visibility = Visibility.Visible;
        _toolsRamResultTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _toolsRamResultTimer.Stop();
        _toolsRamResultTimer.Tick -= OnToolsRamResultTimerTick;
        _toolsRamResultTimer.Tick += OnToolsRamResultTimerTick;
        _toolsRamResultTimer.Start();
    }

    private void OnToolsRamResultTimerTick(object? sender, EventArgs e)
    {
        _toolsRamResultTimer?.Stop();
        if (ToolsRamResult == null || ReadSelectedRamAreas() == MemoryCleanAreas.None) return;
        ToolsRamResult.Text = "";
        ToolsRamResult.Visibility = Visibility.Collapsed;
    }

    private void RefreshToolsRamSnapshot()
    {
        if (ToolsRamUsage == null) return;
        var snap = MemoryCleaner.GetSnapshot();
        _toolsRamLast = snap;
        if (!snap.IsValid)
        {
            ToolsRamUsage.Text = "Оперативная память (ОЗУ)";
            ToolsRamDetail.Text = "Нет данных о памяти";
            UpdateToolsRamBarWidth();
            UpdateRamAutoCleanUi();
            return;
        }

        ToolsRamUsage.Text = $"ОЗУ: {snap.LoadPercent}\u00A0% · {Sh.Size(snap.UsedPhysicalBytes)} / {Sh.Size(snap.TotalPhysicalBytes)}";
        string cachePart = snap.SystemCacheBytes > 0 ? $" · кэш {Sh.Size(snap.SystemCacheBytes)}" : "";
        ToolsRamDetail.Text = $"Свободно {Sh.Size(snap.AvailablePhysicalBytes)}{cachePart}";

        ToolsRamBarFill.Background = snap.LoadPercent >= 90 ? B("Bad")
            : snap.LoadPercent >= 75 ? B("Warn")
            : B("Accent");
        UpdateToolsRamBarWidth();
        UpdateRamAutoCleanUi();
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
            bool ran = await Busy("Освобождаю память, занятую кэшем…", () => res = MemoryCleaner.Clean(areas), adminRequired: true);
            if (!ran || res == null) return;
            if (!res.Ok)
            {
                Warn(res.Error ?? "Не удалось освободить память. Подробности записаны в журнал.");
                RefreshToolsRamSnapshot();
                return;
            }
            freed = res.FreedBytes;
        }
        else
        {
            var jr = await RunElevatedJobAsync(
                new ElevatedJob { CleanMemoryMask = (int)areas },
                "Освобождаю память, занятую кэшем…");
            if (jr == null) return;
            freed = jr.Freed;
            if (!string.IsNullOrWhiteSpace(jr.Message)) partialWarn = jr.Message;
        }

        MarkRamCleanedNow(freed, isAuto: false);
        RefreshToolsRamSnapshot();
        var after = _toolsRamLast;
        string summary = MemoryCleaner.FormatResultMessage(freed);
        string compact = FormatCompactRamCleanResult(freed, before, after);
        SetStatus(partialWarn ?? summary);
        ShowToolsRamResult(
            string.IsNullOrEmpty(partialWarn) ? compact : $"{compact} {partialWarn}",
            !string.IsNullOrEmpty(partialWarn) ? B("Warn") : freed > 0 ? B("Ok") : B("Sub"));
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
                ToolsShutdownHint.Text = $"Выключение запланировано на {_toolsShutdownDeadline.Value:HH:mm}. Сохраните работу заранее; таймер можно отменить.";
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
            ToolsShutdownHint.Text = "Компьютер выключится автоматически без запроса прав администратора. Сохраните работу заранее; таймер можно отменить.";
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
