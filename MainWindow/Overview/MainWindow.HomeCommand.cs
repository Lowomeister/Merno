// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using Merno.Core;

namespace Merno;

// Новая «Главная»: строка железа и аптайма, «Обновления программ», «Быстрые действия» и полноразмерный правый инспектор.
public partial class MainWindow
{
    private int _shutdownMinutes;
    private bool _homeUpdChecking;
    private int _homeUpdCheckGen;
    private bool? _homeWingetAvailable;
    private bool _homeUpdCheckedOnce;
    private bool _homeInspectorLoaded;
    private TempsResult? _homeTemps;
    private Dictionary<string, string>? _homeDriveDiskModels;
    private (bool? Active, string Text) _homeActivation;
    private (bool Found, string Name, DateTime When) _homeRestorePoint;
    private readonly HashSet<string> _homeUncheckedUpdates = new(StringComparer.OrdinalIgnoreCase);

    private void InitHomeCommand()
    {
        QaRecycle.Click += (_, _) =>
        {
            var bin = _clean.FirstOrDefault(c => c.Recycle);
            if (bin != null) Fire(() => CleanSelectedAsync(bin), "Корзина");
        };
        QaExplorer.Click += (_, _) => Fire(async () =>
        {
            if (await Busy("Перезапускаю Проводник…", ShellMenu.RestartExplorer))
                SetStatus("Проводник перезапущен. Открытые окна папок закрылись.");
        }, "Проводник");
        QaDns.Click += (_, _) => Fire(async () =>
        {
            int code = -1;
            if (await Busy("Очищаю кэш DNS…", () => code = Sh.Run(Sh.Sys32("ipconfig.exe"), "/flushdns", 30_000).Code))
                SetStatus(code == 0 ? "Кэш DNS очищен" : "Не получилось очистить кэш DNS");
        }, "Кэш DNS");
        QaDisk.Click += (_, _) =>
        {
            ShowPage(PageClean);
            Fire(AnalyzeDiskAsync, "Анализ диска");
        };
        QaShutdown.Click += (_, _) => OpenShutdownTimerMenu();
        QaTools.Click += (_, _) => ShowPage(PageTools);

        BtnHomeCheckUpdates.Click += (_, _) => Fire(() => RefreshHomeUpdatesAsync(force: true), "Обновления программ");
        BtnHomeOpenApps.Click += (_, _) => ShowPageByName("PageAppUpdates");
        BtnHomeUpdateAll.Click += (_, _) => Fire(UpdateAllFromHomeAsync, "Обновление программ");
        _actionButtons.Add(BtnHomeUpdateAll);
        SetOwn(BtnHomeUpdateAll, false);

        QaGrid.SizeChanged += (_, e) =>
        {
            int cols = e.NewSize.Width < 560 ? 2 : 3;
            if (QaGrid.Columns != cols) QaGrid.Columns = cols;
        };
        HomeRootGrid.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged && !_homeSplitterDragging)
                ApplyHomeResponsiveLayout(e.NewSize.Width);
        };
        PendingBox.IsVisibleChanged += (_, _) =>
        {
            if (!_homeChecked && !_settings.CheckDismissed && CheckResults.Visibility != Visibility.Visible)
                HomeTipsEmpty.Text = PendingBox.Visibility == Visibility.Visible
                    ? "Нажми «Проверить», чтобы оценить объём временных файлов, автозагрузку и настройки Windows."
                    : "Среди доступных проверок проблем не обнаружено. Нажми «Проверить», чтобы оценить объём временных файлов, автозагрузку и настройки Windows.";
            UpdateHomeTipsVisibility();
        };
        CheckResults.IsVisibleChanged += (_, _) => UpdateHomeTipsVisibility();
        PageHome.IsVisibleChanged += (_, _) =>
        {
            if (!PageHome.IsVisible) return;
            UpdateHomeHardwareLine();
            RenderHomeUpdates();
            RefreshHomeStatusFromCache();
        };

        HomeSplitter.DragStarted += (_, _) => _homeSplitterDragging = true;
        HomeSplitter.DragDelta += (_, _) =>
        {
            if (HomeRightCol.Width.IsAbsolute) _homeUserRightW = HomeRightCol.Width.Value;
        };
        HomeSplitter.DragCompleted += (_, _) =>
        {
            _homeSplitterDragging = false;
            if (HomeRightCol.Width.IsAbsolute) _homeUserRightW = HomeRightCol.Width.Value;
        };
        HomeSplitter.MouseDoubleClick += (_, _) =>
        {
            _homeUserRightW = null;
            ApplyHomeResponsiveLayout(HomeRootGrid.ActualWidth > 0 ? HomeRootGrid.ActualWidth : PageHome.ActualWidth);
        };

        RenderHomeUpdates();
        UpdateHomeTipsVisibility();
        Loaded += (_, _) =>
        {
            if (_isClosed) return;
            _ = RefreshHomeInspectorAsync();
            _ = RefreshHomeUpdatesAsync(force: false);
        };
    }

    private double? _homeUserRightW;
    private bool _homeSplitterDragging;

    private void ApplyHomeResponsiveLayout(double width)
    {
        if (width <= 0 || _homeSplitterDragging) return;
        double maxRight = Math.Max(260, Math.Min(540, width - 420 - 8));
        HomeRightCol.MaxWidth = maxRight;
        double desired = _homeUserRightW ?? (width < 960 ? 300 : width >= 1440 ? 368 : 336);
        double rightW = Math.Clamp(desired, 260, maxRight);
        if (Math.Abs(HomeRightCol.Width.Value - rightW) > 1)
            HomeRightCol.Width = new GridLength(rightW);

        var canvasMargin = width < 960
            ? new Thickness(20, 14, 20, 24)
            : new Thickness(32, 14, 32, 28);
        if (HomeLeftCanvas.Margin != canvasMargin)
            HomeLeftCanvas.Margin = canvasMargin;

        var inspectorPadding = width < 960
            ? new Thickness(20, 18, 20, 22)
            : width >= 1440 ? new Thickness(24, 22, 24, 28) : new Thickness(24, 20, 24, 24);
        if (HomeRightInspector.Padding != inspectorPadding)
            HomeRightInspector.Padding = inspectorPadding;
    }

    private static string FormatHomeUptime(DateTime lastBoot)
    {
        if (lastBoot == default) return "";
        var span = DateTime.Now - lastBoot;
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalDays >= 1) return $"работает\u00A0{(int)span.TotalDays}\u00A0дн.\u00A0{span.Hours}\u00A0ч";
        if (span.TotalHours >= 1) return $"работает\u00A0{(int)span.TotalHours}\u00A0ч\u00A0{span.Minutes}\u00A0мин";
        return $"работает\u00A0{span.Minutes}\u00A0мин";
    }

    private void UpdateHomeHardwareLine()
    {
        if (Step1Text == null) return;
        var s = _ctx.S;
        if (s == null)
        {
            Step1Text.Text = "Нажми «Проверить», чтобы оценить состояние компьютера.";
            return;
        }

        var parts = new List<string>(5);
        string cpu = Regex.Replace(s.Cpu ?? "", @"\s+\d+-Core Processor|\(R\)|\(TM\)|CPU @.*$", "").Trim();
        if (!string.IsNullOrWhiteSpace(cpu)) parts.Add(cpu);
        if (s.RamGB > 0) parts.Add($"{s.RamGB} ГБ ОЗУ");
        parts.Add(string.IsNullOrWhiteSpace(s.Gpu) ? "встроенная графика" : s.Gpu.Trim());
        if (!string.IsNullOrWhiteSpace(s.SysDisk) && s.SysDisk != SysInfo.UnknownDisk) parts.Add(s.SysDisk);
        string uptime = FormatHomeUptime(s.LastBoot);
        if (!string.IsNullOrEmpty(uptime)) parts.Add(uptime);

        Step1Text.Text = parts.Count > 0 ? string.Join(" · ", parts) : s.OneLine();
    }

    private readonly HashSet<string> _homeHiddenUpdates = new(StringComparer.OrdinalIgnoreCase);

    private async Task RefreshHomeUpdatesAsync(bool force)
    {
        if (HomeUpdatesList == null) return;
        if (_updRunning) return;
        if (_homeUpdChecking && !force) return;
        if (force) _homeHiddenUpdates.Clear();
        if (!force && _updLast != null && !_updateCoordinator.IsListCheckInFlight &&
            (_updateCoordinator.ListVersion == 0 || _updateCoordinator.TryGetCachedList() != null))
        {
            RenderHomeUpdates();
            return;
        }

        EnsureUpdatesCoordinatorHooked();
        int checkGen = ++_homeUpdCheckGen;
        _homeUpdChecking = true;
        RenderHomeUpdates();
        try
        {
            Task<List<InstalledApp>>? iconsTask = Uninstall.TryGetCachedList() == null
                ? Task.Run(() => Uninstall.List())
                : null;

            var listResult = await _updateCoordinator.GetUpdatesAsync(forceRefresh: force);
            if (iconsTask != null)
            {
                try { await iconsTask; } catch { }
            }

            if (_isClosed || _updRunning || checkGen != _homeUpdCheckGen || !_updateCoordinator.IsListResultCurrent(listResult))
                return;

            _homeWingetAvailable = listResult.WingetAvailable;
            _homeUpdCheckedOnce = true;
            if (listResult.WingetAvailable)
            {
                _wingetOk = true;
                _updLast = listResult.Updates;
                _updListIsPartial = listResult.IsPartial;
                _updUiDirty = true;
                var (updatable, _) = GetHomeUpdatableApps();
                _appUpdatesCount = updatable.Count;
                OnAppUpdatesCountChanged(_appUpdatesCount);
            }
            else
            {
                _wingetOk = false;
                _updLast = null;
                _updListIsPartial = false;
                _updUiDirty = true;
                _appUpdatesCount = 0;
                OnAppUpdatesCountChanged(0);
            }
        }
        catch (Exception ex)
        {
            Log.Skip("Обновления на Главной: " + ex.Message);
            if (checkGen == _homeUpdCheckGen)
                _homeUpdCheckedOnce = true;
        }
        finally
        {
            if (checkGen == _homeUpdCheckGen)
                _homeUpdChecking = false;
            if (!_isClosed)
            {
                RenderHomeUpdates();
                if (PageAppUpdates.IsVisible && !_updRunning && force && checkGen == _homeUpdCheckGen)
                    _ = BuildUpdatesCardAsync(forceRefresh: false);
            }
        }
    }

    private (List<Apps.WingetUpdate> Updatable, int StuckCount) GetHomeUpdatableApps()
    {
        if (_updLast == null) return (new List<Apps.WingetUpdate>(), 0);
        var visible = _updLast.Where(u => !_homeHiddenUpdates.Contains(u.Id));
        var filtered = Apps.FilterUpdates(visible, _settings.UpdStuck, _settings.UpdIgnored, _settings.UpdSkippedVersions);
        return (filtered.Available, filtered.Stuck.Count);
    }

    private void RenderHomeUpdates()
    {
        if (HomeUpdatesList == null || HomeUpdatesFooter == null || BtnHomeCheckUpdates == null) return;

        bool busyCheck = _homeUpdChecking || _updateCoordinator.IsListCheckInFlight;
        BtnHomeCheckUpdates.IsEnabled = !busyCheck && !_updRunning;
        HomeUpdatesList.Children.Clear();
        HomeUpdatesCount.Visibility = Visibility.Collapsed;
        HomeUpdatesFooter.Visibility = Visibility.Collapsed;
        HomeUpdatesSummary.Visibility = Visibility.Collapsed;
        SetOwn(BtnHomeUpdateAll, false);

        void AddCompactState(string glyph, Brush glyphBrush, string title, string? sub, Brush? titleBrush = null)
        {
            var dp = new DockPanel();
            var openBtn = new Button
            {
                Content = "Открыть Программы →",
                Style = (Style)FindResource("Link"),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0)
            };
            openBtn.Click += (_, _) => ShowPageByName("PageAppUpdates");
            DockPanel.SetDock(openBtn, Dock.Right);
            dp.Children.Add(openBtn);

            var ic = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 14,
                Foreground = glyphBrush,
                Width = 24,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 8, 0)
            };
            DockPanel.SetDock(ic, Dock.Left);
            dp.Children.Add(ic);

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = titleBrush ?? B("Text"),
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrEmpty(sub))
                sp.Children.Add(new TextBlock
                {
                    Text = sub,
                    Style = (Style)FindResource("SubText"),
                    FontSize = 12,
                    Margin = new Thickness(0, 2, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
            dp.Children.Add(sp);
            HomeUpdatesList.Children.Add(dp);
        }

        if (_updRunning)
        {
            AddCompactState("\uE896", B("Accent"), "Обновляю программы…", "Ход обновления показан в нижней строке состояния и в разделе «Программы».");
            return;
        }
        if (busyCheck)
        {
            AddCompactState("\uE895", B("Sub"), "Проверяю обновления программ…", "Запрашиваю список установленных пакетов через установщик программ.");
            return;
        }
        if (_homeWingetAvailable == false)
        {
            AddCompactState("\uE7BA", B("Warn"), "Установщик программ не настроен", "Открой раздел «Программы», чтобы включить автоматическую установку и обновления.");
            return;
        }
        if (_updLast == null)
        {
            if (_homeUpdCheckedOnce)
                AddCompactState("\uE7BA", B("Warn"), "Не удалось проверить обновления", "Установщик программ не ответил. Нажми «Проверить обновления», чтобы попробовать ещё раз.");
            else
                AddCompactState("\uE895", B("Sub"), "Обновления ещё не проверены", "Нажми «Проверить обновления», чтобы узнать, для каких программ вышли новые версии.");
            return;
        }

        var (updatable, stuckCount) = GetHomeUpdatableApps();
        if (_updListIsPartial)
            AddCompactState("\uE7BA", B("Warn"), "Проверены не все источники обновлений", "Показаны результаты доступных источников.");
        if (updatable.Count == 0)
        {
            if (_updListIsPartial) return;
            string sub = stuckCount > 0
                ? $"Через установщик обновлений нет. Ещё {stuckCount} {Plural(stuckCount, "программу", "программы", "программ")} нужно обновить вручную."
                : "Доступных через установщик обновлений не найдено.";
            AddCompactState("\uE73E", B("Ok"), "Обновлений через установщик не найдено", sub);
            return;
        }

        HomeUpdatesCount.Text = $"· {updatable.Count} {Plural(updatable.Count, "обновление", "обновления", "обновлений")}";
        HomeUpdatesCount.Visibility = Visibility.Visible;

        const int maxShown = 5;
        var visible = updatable.Take(maxShown).ToList();
        List<InstalledApp>? installed = _unLoaded ? _unApps : Uninstall.TryGetCachedList();
        var catalogById = Apps.Load()
            .Where(a => !string.IsNullOrEmpty(a.winget))
            .GroupBy(a => a.winget!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < visible.Count; i++)
        {
            if (i > 0)
                HomeUpdatesList.Children.Add(new Border { Height = 1, Background = B("Line"), Margin = new Thickness(0, 4, 0, 4) });

            var u = visible[i];
            var updItem = u;
            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new CheckBox
            {
                Style = (Style)FindResource("Check"),
                IsChecked = !_homeUncheckedUpdates.Contains(u.Id),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                ToolTip = "Выбрать для пакетного обновления"
            };
            cb.Checked += (_, _) =>
            {
                _homeUncheckedUpdates.Remove(updItem.Id);
                UpdateHomeUpdatesFooterButton(updatable, busyCheck);
            };
            cb.Unchecked += (_, _) =>
            {
                _homeUncheckedUpdates.Add(updItem.Id);
                UpdateHomeUpdatesFooterButton(updatable, busyCheck);
            };
            Grid.SetColumn(cb, 0);
            rowGrid.Children.Add(cb);

            var ico = UpdateRowIcon(u, installed, catalogById);
            Grid.SetColumn(ico, 1);
            rowGrid.Children.Add(ico);

            var leftSp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var nameTb = new TextBlock
            {
                Text = u.Name,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            leftSp.Children.Add(nameTb);
            var noteTb = new TextBlock
            {
                FontSize = 12,
                Foreground = B("Accent"),
                Opacity = 0.9,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            leftSp.Children.Add(noteTb);
            Grid.SetColumn(leftSp, 2);
            rowGrid.Children.Add(leftSp);
            if (_updateCoordinator.TryGetCachedDescription(u.Id, u.To, out var cachedNote) && !string.IsNullOrWhiteSpace(cachedNote))
            {
                noteTb.Text = cachedNote;
                noteTb.ToolTip = cachedNote;
                noteTb.Visibility = Visibility.Visible;
            }

            var right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0)
            };
            var verTb = new TextBlock
            {
                FontFamily = MonoFont,
                FontSize = 12,
                MaxWidth = 210,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            verTb.Inlines.Add(new Run($"{u.From} → ") { Foreground = B("Sub") });
            verTb.Inlines.Add(new Run(u.To) { Foreground = B("Accent"), FontWeight = FontWeights.SemiBold });
            right.Children.Add(verTb);

            var oneBtn = new Button
            {
                Content = "Обновить",
                Style = (Style)FindResource("Outline"),
                FontSize = 12,
                MinHeight = 24,
                Padding = new Thickness(10, 2, 10, 2),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = !_updRunning && !busyCheck,
                ToolTip = $"Обновить только {updItem.Name}"
            };
            oneBtn.Click += (_, e) =>
            {
                e.Handled = true;
                Fire(async () =>
                {
                    await RunUpgradesAsync(new List<Apps.WingetUpdate> { updItem });
                    RenderHomeUpdates();
                }, "Обновление");
            };
            right.Children.Add(oneBtn);

            var hideBtn = new Button
            {
                Content = "✕",
                Style = (Style)FindResource("Ghost"),
                FontSize = 11,
                MinHeight = 24,
                MinWidth = 24,
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = $"Пропустить эту версию ({updItem.To})"
            };
            hideBtn.Click += (_, e) =>
            {
                e.Handled = true;
                var skipped = _settings.UpdSkippedVersions ??= new();
                Apps.SkipUpdateVersion(skipped, updItem.Id, updItem.To);
                _updSel.Remove(updItem.Id);
                _settings.Save();
                _updUiDirty = true;
                var (leftUpdatable, _) = GetHomeUpdatableApps();
                _appUpdatesCount = leftUpdatable.Count;
                OnAppUpdatesCountChanged(_appUpdatesCount);
                RenderHomeUpdates();
                SetStatus($"«{updItem.Name}» ({updItem.To}) пропущено до следующей версии");
            };
            right.Children.Add(hideBtn);
            Grid.SetColumn(right, 3);
            rowGrid.Children.Add(right);

            var rowBorder = new Border
            {
                Child = rowGrid,
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(-8, 0, -8, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"{u.Name}: {u.From} → {u.To}\nНажми, чтобы выбрать или снять выбор"
            };
            rowBorder.MouseEnter += (_, _) => rowBorder.Background = B("CardHover");
            rowBorder.MouseLeave += (_, _) => rowBorder.Background = Brushes.Transparent;
            rowBorder.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject d && (IsInside(d, cb) || IsInside(d, oneBtn) || IsInside(d, hideBtn)))
                    return;
                cb.IsChecked = cb.IsChecked != true;
            };
            HomeUpdatesList.Children.Add(rowBorder);
        }

        HomeUpdatesFooter.Visibility = Visibility.Visible;
        UpdateHomeUpdatesFooterButton(updatable, busyCheck);
        if (updatable.Count > maxShown)
        {
            HomeUpdatesSummary.Text = $"Показаны первые {maxShown} из {updatable.Count}";
            HomeUpdatesSummary.Visibility = Visibility.Visible;
        }
    }

    private void UpdateHomeUpdatesFooterButton(List<Apps.WingetUpdate> updatable, bool busyCheck)
    {
        int selectedCount = updatable.Count(u => !_homeUncheckedUpdates.Contains(u.Id));
        BtnHomeUpdateAll.Content = selectedCount == 0
            ? "Обновить выбранные (0)"
            : selectedCount == updatable.Count
                ? (selectedCount == 1 ? "Обновить (1)" : $"Обновить все ({selectedCount})")
                : $"Обновить выбранные ({selectedCount})";
        SetOwn(BtnHomeUpdateAll, !_updRunning && !busyCheck && selectedCount > 0);
    }

    private async Task UpdateAllFromHomeAsync()
    {
        var (updatable, _) = GetHomeUpdatableApps();
        var selected = updatable.Where(u => !_homeUncheckedUpdates.Contains(u.Id)).ToList();
        if (selected.Count == 0) return;
        await RunUpgradesAsync(selected);
        RenderHomeUpdates();
    }

    private void OpenShutdownTimerMenu()
    {
        var menu = new ContextMenu();
        void AddOpt(string label, int minutes)
        {
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) => SetShutdownTimer(minutes);
            menu.Items.Add(mi);
        }
        AddOpt("Через 30 минут", 30);
        AddOpt("Через 1 час", 60);
        AddOpt("Через 2 часа", 120);
        var customItem = new MenuItem { Header = "Своё время…" };
        customItem.Click += (_, _) => PromptCustomShutdownTimer();
        menu.Items.Add(customItem);
        if (_shutdownMinutes > 0)
        {
            menu.Items.Add(new Separator());
            AddOpt("Отменить таймер", 0);
        }
        menu.PlacementTarget = QaShutdown;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void PromptCustomShutdownTimer()
    {
        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        root.Children.Add(new TextBlock
        {
            Text = "Таймер выключения ПК",
            Style = (Style)FindResource("H2"),
            FontSize = 18,
            Margin = new Thickness(0, 0, 0, 8)
        });
        root.Children.Add(new TextBlock
        {
            Text = "Укажи время в минутах или часах (например: 45, 1:30 или 2 ч, до 24 часов).",
            Foreground = B("Sub"),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var box = new TextBox
        {
            Height = 36,
            Padding = new Thickness(10, 6, 10, 6),
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 14
        };
        root.Children.Add(box);

        var errTb = new TextBlock
        {
            Foreground = B("Bad"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            Visibility = Visibility.Collapsed
        };
        root.Children.Add(errTb);

        var btns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        var cancelBtn = new Button { Content = "Отмена", Style = (Style)FindResource("Outline"), MinWidth = 92, IsCancel = true };
        var okBtn = new Button { Content = "Задать", Style = (Style)FindResource("Primary"), MinWidth = 92, Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
        btns.Children.Add(cancelBtn);
        btns.Children.Add(okBtn);
        root.Children.Add(btns);

        var win = new Window
        {
            Title = "Таймер выключения",
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = B("Bg"),
            Foreground = B("Text"),
            FontFamily = FontFamily,
            FontSize = 14,
            Content = root
        };
        if (IsLoaded && IsVisible) win.Owner = this; else win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        win.SourceInitialized += (_, _) => DarkTitleBar(win);

        int parsedMinutes = 0;
        okBtn.Click += (_, _) =>
        {
            if (!TryParseShutdownDuration(box.Text, out parsedMinutes, out string err))
            {
                errTb.Text = err;
                errTb.Visibility = Visibility.Visible;
                box.Focus();
                box.SelectAll();
                return;
            }
            win.DialogResult = true;
        };
        box.TextChanged += (_, _) =>
        {
            if (errTb.Visibility == Visibility.Visible) errTb.Visibility = Visibility.Collapsed;
        };
        win.Loaded += (_, _) => box.Focus();

        try
        {
            if (win.ShowDialog() == true && parsedMinutes > 0)
                SetShutdownTimer(parsedMinutes);
        }
        catch (Exception ex) { Log.Warn("Диалог таймера: " + ex.Message); }
    }

    private async void SetShutdownTimer(int minutes)
    {
        try
        {
            if (minutes <= 0)
            {
                var (code, _) = await Task.Run(() => Sh.Run(Sh.Sys32("shutdown.exe"), "/a", 10_000, quiet: true));
                _shutdownMinutes = 0;
                _toolsLastShutdownMinutes = 0;
                _toolsShutdownDeadline = null;
                QaShutdownSub.Text = "Выкл";
                QaShutdownSub.Foreground = B("Sub");
                if (ToolsShutdownStatus != null) UpdateToolsShutdownUi();
                SetStatus(code == 0 ? "Таймер выключения отменён" : "Активного таймера выключения нет");
                return;
            }
            int seconds = minutes * 60;
            var (rc, _) = await Task.Run(() =>
            {
                Sh.Run(Sh.Sys32("shutdown.exe"), "/a", 10_000, quiet: true);
                return Sh.Run(Sh.Sys32("shutdown.exe"), $"/s /t {seconds}", 10_000);
            });
            if (rc == 0)
            {
                _shutdownMinutes = minutes;
                _toolsLastShutdownMinutes = minutes;
                _toolsShutdownDeadline = DateTime.Now.AddMinutes(minutes);
                string span = FormatShutdownRemaining(minutes);
                QaShutdownSub.Text = $"Через {span}";
                QaShutdownSub.Foreground = B("Accent");
                if (ToolsShutdownStatus != null) UpdateToolsShutdownUi();
                SetStatus($"Компьютер выключится через {span}");
                Log.Ok("Таймер выключения: " + QaShutdownSub.Text);
            }
            else
            {
                SetStatus("Не удалось поставить таймер выключения");
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Таймер выключения: " + ex.Message);
        }
    }

    private void UpdateHomeQuickStats()
    {
        if (QaRecycleSub != null)
            QaRecycleSub.Text = _adviceRecycle > 0 ? $"{Sh.Size(_adviceRecycle)} · очистить" : "Очистить";
    }

    private int? _driversHealthSev;

    private async Task RefreshHomeInspectorAsync()
    {
        if (HomeDisksList == null || HomeStatusList == null) return;
        try
        {
            string sysRoot = System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            List<DriveInfo> drives = new();
            TempsResult? temps = null;
            Dictionary<string, string>? driveModels = null;
            (bool? Active, string Text) act = (null, "");
            (bool Found, string Name, DateTime When) rp = default;
            long binSize = 0;

            await Task.Run(() =>
            {
                Parallel.Invoke(
                    () =>
                    {
                        try
                        {
                            drives = DriveInfo.GetDrives()
                                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0)
                                .ToList();
                        }
                        catch { }
                    },
                    () => { try { temps = Temps.Read(gpu: true, disks: true); } catch { } },
                    () => { try { driveModels = QueryDriveDiskModels(); } catch { } },
                    () => { try { act = WinUpdate.Activation(); } catch { } },
                    () => { try { rp = Backup.LastRestorePoint(); } catch { } },
                    () =>
                    {
                        var bin = _clean.FirstOrDefault(c => c.Recycle);
                        if (bin != null) try { binSize = Cleaner.Measure(bin); } catch { }
                    },
                    () => { try { if (_driversHealthSev == null) _driversHealthSev = Drivers.Problems().Count > 0 ? 2 : 0; } catch { } });
            });

            if (_isClosed) return;

            _homeTemps = temps;
            _homeDriveDiskModels = driveModels;
            _homeActivation = act;
            _homeRestorePoint = rp;
            _homeInspectorLoaded = true;

            if (_adviceRecycle <= 0 && binSize > 0) _adviceRecycle = binSize;
            UpdateHomeQuickStats();

            RenderHomeDisks(drives, sysRoot, temps);
            RenderHomeStatus(temps, act, rp);
        }
        catch (Exception ex) { Log.Skip("Инспектор Главной: " + ex.Message); }
    }

    private void RefreshHomeStatusFromCache()
    {
        if (!_homeInspectorLoaded || HomeStatusList == null) return;
        RenderHomeStatus(_homeTemps, _homeActivation, _homeRestorePoint);
    }

    private void RenderHomeDisks(List<DriveInfo> drives, string sysRoot, TempsResult? temps)
    {
        HomeDisksList.Children.Clear();
        var diskReadings = temps?.Items.Where(i => !i.Gpu).ToList() ?? new List<TempReading>();
        var shown = drives.Take(4).ToList();
        for (int idx = 0; idx < shown.Count; idx++)
        {
            var d = shown[idx];
            bool isSys = string.Equals(d.Name, sysRoot, StringComparison.OrdinalIgnoreCase);
            string letter = d.Name.TrimEnd('\\');
            string label = isSys
                ? $"Диск {letter} (Система)"
                : string.IsNullOrWhiteSpace(d.VolumeLabel) ? $"Диск {letter}" : $"Диск {letter} ({d.VolumeLabel})";
            string freeText = $"{Sh.Size(d.AvailableFreeSpace)} свободно";
            double usedRatio = Math.Clamp(1.0 - (d.AvailableFreeSpace / (double)d.TotalSize), 0.02, 1.0);

            var box = new StackPanel
            {
                Margin = new Thickness(0, 0, 0, idx == shown.Count - 1 ? 0 : 14),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"{label}: {freeText} из {Sh.Size(d.TotalSize)}\nНажми, чтобы открыть анализ тяжёлых папок"
            };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var freeTb = new TextBlock
            {
                Text = freeText,
                FontSize = 12,
                FontFamily = new FontFamily("Consolas, Segoe UI"),
                Foreground = B("Text"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
                ToolTip = freeText
            };
            DockPanel.SetDock(freeTb, Dock.Right);
            var titleTb = new TextBlock
            {
                Text = label,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap,
                ToolTip = label
            };
            head.Children.Add(freeTb);
            head.Children.Add(titleTb);
            box.Children.Add(head);

            var barGrid = new Grid { Height = 6, Margin = new Thickness(0, 0, 0, 6) };
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(usedRatio, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 1.0 - usedRatio), GridUnitType.Star) });
            var track = new Border { Background = B("Line"), CornerRadius = new CornerRadius(3) };
            Grid.SetColumnSpan(track, 2);
            var fill = new Border { Background = usedRatio > 0.9 ? B("Warn") : B("Accent"), CornerRadius = new CornerRadius(3) };
            barGrid.Children.Add(track);
            barGrid.Children.Add(fill);
            box.Children.Add(barGrid);

            var reading = MatchDiskReading(d.Name, _homeDriveDiskModels, diskReadings);
            if (reading != null)
            {
                string modelName = reading.Name ?? "Диск";
                box.Children.Add(new TextBlock
                {
                    Text = modelName,
                    FontSize = 12,
                    FontFamily = MonoFont,
                    Foreground = B("Sub"),
                    TextWrapping = TextWrapping.Wrap,
                    ToolTip = modelName
                });

                var statsParts = new List<string>();
                if (reading.C.HasValue) statsParts.Add($"{reading.C} °C");
                if (!string.IsNullOrWhiteSpace(reading.Extra)) statsParts.Add(reading.Extra);
                if (statsParts.Count > 0)
                {
                    string statsText = string.Join(" · ", statsParts);
                    box.Children.Add(new TextBlock
                    {
                        Text = statsText,
                        FontSize = 11.5,
                        FontFamily = MonoFont,
                        Foreground = B("Sub"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 2, 0, 0),
                        ToolTip = statsText
                    });
                }
            }
            else
            {
                string totalText = $"Всего {Sh.Size(d.TotalSize)}";
                box.Children.Add(new TextBlock
                {
                    Text = totalText,
                    FontSize = 12,
                    FontFamily = MonoFont,
                    Foreground = B("Sub"),
                    TextWrapping = TextWrapping.Wrap,
                    ToolTip = totalText
                });
            }

            string driveRoot = d.Name;
            box.MouseLeftButtonUp += (_, _) => { ShowPage(PageClean); Fire(() => AnalyzeDiskAsync(driveRoot), "Анализ диска"); };
            HomeDisksList.Children.Add(box);
        }

        if (temps?.NeedsAdmin == true)
        {
            HomeDisksList.Children.Add(new TextBlock
            {
                Text = "Температура и износ дисков доступны при запуске от администратора",
                FontSize = 11.5,
                Foreground = B("Sub"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }
    }

    private static Dictionary<string, string> QueryDriveDiskModels() => SysInfo.QueryDriveDiskModels();

    internal static TempReading? MatchDiskReading(string driveRoot, IReadOnlyDictionary<string, string>? driveModels, IReadOnlyList<TempReading> diskReadings)
    {
        if (string.IsNullOrWhiteSpace(driveRoot) || driveModels == null || diskReadings.Count == 0) return null;
        string normalized = driveRoot.EndsWith("\\", StringComparison.Ordinal) ? driveRoot : driveRoot + "\\";
        if (!driveModels.TryGetValue(normalized, out string? model) &&
            !driveModels.TryGetValue(normalized.TrimEnd('\\'), out model))
            return null;
        if (string.IsNullOrWhiteSpace(model)) return null;
        return diskReadings.FirstOrDefault(r => string.Equals(r.Name, model, StringComparison.OrdinalIgnoreCase));
    }

    private void RenderHomeStatus(TempsResult? temps, (bool? Active, string Text) act, (bool Found, string Name, DateTime When) rp)
    {
        HomeStatusList.Children.Clear();
        void AddRow(string key, string value, Brush? dotBrush = null, Action? onClick = null)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 9) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (onClick != null)
            {
                grid.Cursor = System.Windows.Input.Cursors.Hand;
                grid.MouseLeftButtonUp += (_, _) => onClick();
            }

            var keyTb = new TextBlock
            {
                Text = key,
                FontSize = 12,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            Grid.SetColumn(keyTb, 0);
            grid.Children.Add(keyTb);

            var right = new DockPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (dotBrush != null)
            {
                var dot = new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Fill = dotBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 1, 7, 0)
                };
                DockPanel.SetDock(dot, Dock.Left);
                right.Children.Add(dot);
            }
            right.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 12,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap,
                ToolTip = value
            });
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            HomeStatusList.Children.Add(grid);
        }

        var gpu = temps?.Items.FirstOrDefault(i => i.Gpu);
        if (gpu != null)
            AddRow("Видеокарта", gpu.C.HasValue ? $"{gpu.Name ?? "GPU"} · {gpu.C} °C" : (gpu.Name ?? "GPU"), onClick: () => ShowPage(PageSystem));
        else if (!string.IsNullOrWhiteSpace(_ctx.S?.Gpu))
            AddRow("Видеокарта", _ctx.S.Gpu, onClick: () => ShowPage(PageSystem));

        string drvText;
        Brush drvBrush;
        int? drvSev = _health.TryGetValue("drivers", out var dh) ? dh.Sev : _driversHealthSev;
        if (!drvSev.HasValue)
        {
            drvText = "Не проверено";
            drvBrush = B("Sub");
        }
        else if (drvSev.Value >= 2)
        {
            drvText = "Есть проблемы";
            drvBrush = B("Bad");
        }
        else if (drvSev.Value == 1)
        {
            drvText = "Есть совет";
            drvBrush = B("Warn");
        }
        else
        {
            drvText = "В порядке";
            drvBrush = B("Ok");
        }
        AddRow("Драйверы", drvText, drvBrush, () => ShowPageByName("PageDrivers"));

        string winVal = act.Active == true ? "Активирована" : act.Active == false ? "Не активирована" : "Неизвестно";
        AddRow("Windows", winVal, act.Active == true ? B("Ok") : act.Active == false ? B("Warn") : B("Sub"), () => ShowPageByName("WinUpdate"));

        int startupCount = _startup.Count(x => x.Enabled);
        if (startupCount > 0)
            AddRow("Автозагрузка", $"{startupCount} {Plural(startupCount, "программа", "программы", "программ")} ›", onClick: () => ShowPageByName("PageStartup"));

        string rpVal = rp.Found
            ? (rp.When.Date == DateTime.Today ? $"Сегодня, {rp.When:HH:mm}" : rp.When.Date == DateTime.Today.AddDays(-1) ? $"Вчера, {rp.When:HH:mm}" : rp.When.ToString("dd.MM, HH:mm"))
            : "Нет";
        AddRow("Точка восстановления", rpVal, onClick: () => ShowPageByName("PageRollback"));
    }
}
