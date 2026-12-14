// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Merno.Core;

namespace Merno;

// «Диск»: полноширинный рабочий стол без правого инспектора —
// верхняя многосегментная шкала занятости с выбором диска + 50/50 Split Workbench
// (слева умная очистка в 1 колонку, справа анализатор тяжёлых папок).
public partial class MainWindow
{
    /// <summary>Подписи в интерфейсе: короткое имя, метка и пояснение (показывается в ToolTip). Имя из Core остаётся для журнала.</summary>
    private static readonly Dictionary<string, (string Name, string? Chip, string? ChipBrush, string? Hint)> CleanUi = new()
    {
        ["tmp_user"] = ("Временные файлы программ", null, null, "Мусор, который программы забыли за собой убрать."),
        ["tmp_win"] = ("Временные файлы Windows", null, null, "Windows создаёт их на время и забывает удалить."),
        ["wu"] = ("Скачанные обновления Windows", null, null, "Установочные пакеты обновлений Windows из SoftwareDistribution."),
        ["do"] = ("Запасные файлы обновлений", null, null, "Копии обновлений для других компьютеров в сети."),
        ["dumps"] = ("Отчёты о сбоях программ", null, null, "Только старше 7 дней. Могут понадобиться для поиска причин сбоев."),
        ["thumbs"] = ("Миниатюры картинок", null, null, "Создадутся заново сами."),
        ["leftovers"] = ("Остатки удалённых программ", null, null, "Могут содержать настройки и сохранения. Удалённые папки нельзя вернуть через откат."),
        ["logs"] = ("Старые журналы Windows", null, null, "Только старше 7 дней. Могут понадобиться для диагностики Windows."),
        ["shader"] = ("Временные файлы видеокарты", null, null, "Кэш шейдеров DirectX и видеодрайвера — пересоберётся автоматически."),
        ["browser_cache"] = ("Кэш браузеров", null, null, "Только кэш Chrome, Edge, Brave и Opera. Пароли, вкладки и входы не трогаются."),
        ["app_cache"] = ("Кэш Discord и Steam", null, null, "Кэш картинок и страниц. Вход в аккаунты, игры и настройки сохраняются."),
        ["recycle"] = ("Корзина", "Навсегда", "Warn", "Файлы, которые вы уже удалили."),
        ["winsxs"] = ("Остатки старых обновлений Windows", "До получаса", "Sub", "Очистка устаревших компонентов WinSxS средствами Windows (DISM)."),
    };

    private static readonly HashSet<string> CachePresetExtraIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "browser_cache",
        "app_cache",
        "shader",
    };

    private static readonly FontFamily MonoFont = new("Consolas, Segoe UI");

    private readonly ConcurrentDictionary<string, DateTime> _cleanMeasuredAt = new();
    private readonly Dictionary<string, Panel> _cleanSizeBox = new();
    private sealed record DriveBreakdownState(long SystemBytes, long AppsBytes, long CleanableBytes);

    private readonly Dictionary<string, RadioButton> _diskDriveTabs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<DiskFolderInfo>> _diskAnalyzeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DriveBreakdownState> _driveBreakdownCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _driveBreakdownMeasuring = new(StringComparer.OrdinalIgnoreCase);
    private List<DriveInfo> _fixedDrives = new();
    private bool _cleanMeasuring, _cleanDone, _cleaning, _diskAnalyzing, _suppressCleanCheck, _suppressDriveTab;
    private bool? _diskWorkbenchStacked, _diskStorageTopStacked, _cleanHeaderStacked;
    private int _cleanMeasureGen;
    private long _cleanFoundTotalBytes;
    private bool _cleanAnyMeasured;
    private long _windowsFolderBytes;
    private bool _windowsMeasureStarted;
    private string _selectedAnalyzeDrive = "";
    private CancellationTokenSource? _diskAnalyzeCts;
    private CancellationTokenSource? _driveBreakdownCts;

    private void InitClean()
    {
        PageClean.SideHidden = true;
        _selectedAnalyzeDrive = NormalizeDriveRoot(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");

        BtnScan.Click += (_, _) => Fire(ScanAsync, "Очистка");
        BtnClean.Click += (_, _) => Fire(CleanAsync, "Очистка");
        CleanLogLink.Click += (_, _) => NavLog.IsChecked = true;
        BtnDiskAnalyze.Click += (_, _) => Fire(() => AnalyzeDiskAsync(_selectedAnalyzeDrive), "Анализ диска");
        BtnDiskAnalyzeEmpty.Click += (_, _) => Fire(() => AnalyzeDiskAsync(_selectedAnalyzeDrive), "Анализ диска");
        BtnPresetSafe.Click += (_, _) => ApplyCleanPreset(c => c.Default);
        BtnPresetCaches.Click += (_, _) => ApplyCleanPreset(c => c.Default || CachePresetExtraIds.Contains(c.Id));
        BtnPresetNone.Click += (_, _) => ApplyCleanPreset(_ => false);

        DiskWorkbenchGrid.SizeChanged += (_, e) => ApplyDiskWorkbenchLayout(e.NewSize.Width);
        PageClean.ModeChanged += _ => ApplyDiskWorkbenchLayout(DiskWorkbenchGrid.ActualWidth);
        DiskStorageTopGrid.SizeChanged += (_, e) => ApplyDiskStorageTopLayout(e.NewSize.Width);
        CleanPaneHeaderGrid.SizeChanged += (_, e) => ApplyCleanPaneHeaderLayout(e.NewSize.Width);

        UpdateCleanDisk();
        UpdateDiskAnalyzeHeader();
    }

    private void ApplyDiskWorkbenchLayout(double width)
    {
        if (width <= 0) return;
        bool stacked = width < 820;
        if (_diskWorkbenchStacked != stacked)
        {
            _diskWorkbenchStacked = stacked;
            if (stacked)
            {
                DiskSplitColLeft.Width = new GridLength(1, GridUnitType.Star);
                DiskSplitColGap.Width = new GridLength(0);
                DiskSplitColRight.Width = new GridLength(0);
                DiskSplitRowTop.Height = GridLength.Auto;
                DiskSplitRowGap.Height = new GridLength(16);
                DiskSplitRowBottom.Height = GridLength.Auto;
                Grid.SetRow(DiskAnalyzeCard, 2);
                Grid.SetColumn(DiskAnalyzeCard, 0);
                CleanListScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                DiskAnalyzeScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            }
            else
            {
                DiskSplitColLeft.Width = new GridLength(1, GridUnitType.Star);
                DiskSplitColGap.Width = new GridLength(20);
                DiskSplitColRight.Width = new GridLength(1, GridUnitType.Star);
                DiskSplitRowTop.Height = new GridLength(1, GridUnitType.Star);
                DiskSplitRowGap.Height = new GridLength(0);
                DiskSplitRowBottom.Height = new GridLength(0);
                Grid.SetRow(DiskAnalyzeCard, 0);
                Grid.SetColumn(DiskAnalyzeCard, 2);
                CleanListScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                DiskAnalyzeScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
        }

        // В режиме стека прокручиваем всю рабочую зону (если сам PageShell не включил полную прокрутку в узком окне).
        DiskWorkbenchScroll.VerticalScrollBarVisibility = stacked && PageClean.Mode != ShellMode.Narrow
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;
    }

    private void ApplyDiskStorageTopLayout(double width)
    {
        if (width <= 0) return;
        bool stacked = width < 680;
        if (_diskStorageTopStacked == stacked) return;
        _diskStorageTopStacked = stacked;
        if (stacked)
        {
            Grid.SetRow(DiskFreeSummary, 1);
            Grid.SetColumn(DiskFreeSummary, 0);
            Grid.SetColumnSpan(DiskFreeSummary, 2);
            DiskFreeSummary.HorizontalAlignment = HorizontalAlignment.Left;
            DiskFreeSummary.Margin = new Thickness(2, 10, 0, 0);
        }
        else
        {
            Grid.SetRow(DiskFreeSummary, 0);
            Grid.SetColumn(DiskFreeSummary, 1);
            Grid.SetColumnSpan(DiskFreeSummary, 1);
            DiskFreeSummary.HorizontalAlignment = HorizontalAlignment.Right;
            DiskFreeSummary.Margin = new Thickness(16, 0, 0, 0);
        }
    }

    private void ApplyCleanPaneHeaderLayout(double width)
    {
        if (width <= 0) return;
        bool stacked = width < 440;
        if (_cleanHeaderStacked == stacked) return;
        _cleanHeaderStacked = stacked;
        if (stacked)
        {
            Grid.SetRow(CleanPanePresets, 1);
            Grid.SetColumn(CleanPanePresets, 0);
            Grid.SetColumnSpan(CleanPanePresets, 2);
            CleanPanePresets.HorizontalAlignment = HorizontalAlignment.Left;
            CleanPanePresets.Margin = new Thickness(0, 8, 0, 0);
        }
        else
        {
            Grid.SetRow(CleanPanePresets, 0);
            Grid.SetColumn(CleanPanePresets, 1);
            Grid.SetColumnSpan(CleanPanePresets, 1);
            CleanPanePresets.HorizontalAlignment = HorizontalAlignment.Right;
            CleanPanePresets.Margin = new Thickness(10, 0, 0, 0);
        }
    }

    private void ApplyCleanPreset(Func<CleanTarget, bool> predicate)
    {
        if (_cleaning) return;
        _suppressCleanCheck = true;
        try
        {
            foreach (var c in _clean)
            {
                if (_cleanChecks.TryGetValue(c.Id, out var cb))
                    cb.IsChecked = predicate(c);
            }
        }
        finally
        {
            _suppressCleanCheck = false;
        }
        UpdateCleanSummary();
    }

    private Task AnalyzeDiskAsync() => AnalyzeDiskAsync(_selectedAnalyzeDrive);

    private async Task AnalyzeDiskAsync(string? driveRoot)
    {
        string root = NormalizeDriveRoot(driveRoot);
        if (string.IsNullOrEmpty(root))
            root = NormalizeDriveRoot(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
        _selectedAnalyzeDrive = root;
        SelectDriveTab(root);
        UpdateDiskAnalyzeHeader();
        UpdateStorageBar();

        _diskAnalyzeCts?.Cancel();
        var cts = new CancellationTokenSource();
        _diskAnalyzeCts = cts;
        _diskAnalyzing = true;

        string letter = root.TrimEnd('\\');
        BtnDiskAnalyze.IsEnabled = false;
        BtnDiskAnalyze.Content = "Сканирую…";
        BtnDiskAnalyzeEmpty.Visibility = Visibility.Collapsed;
        DiskAnalyzeStatus.Text = $"Сканирую диск {letter} — ищу самые крупные папки…";
        DiskAnalyzeEmpty.Visibility = Visibility.Visible;
        DiskAnalyzeProgress.Visibility = Visibility.Visible;
        DiskAnalyzeList.Children.Clear();
        DiskAnalyzeScroll.Visibility = Visibility.Collapsed;

        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var items = await Task.Run(() => DiskAnalyzer.ScanTopFolders(root, 10, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || _diskAnalyzeCts != cts) return;
            Log.Skip($"Анализ диска {root}: найдено {items.Count} папок за {sw.ElapsedMilliseconds} мс");
            _diskAnalyzeCache[root] = items;
            RenderDiskAnalyzeResults(root, items);
        }
        catch (OperationCanceledException)
        {
            // Отменили переключением на другой диск — тихо выходим.
        }
        catch (Exception ex)
        {
            if (_diskAnalyzeCts != cts) return;
            Log.Warn("Анализ диска: " + ex.Message);
            DiskAnalyzeStatus.Text = $"Не удалось просканировать диск {letter}.";
            BtnDiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
        }
        finally
        {
            if (_diskAnalyzeCts == cts)
            {
                _diskAnalyzing = false;
                BtnDiskAnalyze.IsEnabled = true;
                BtnDiskAnalyze.Content = _diskAnalyzeCache.ContainsKey(_selectedAnalyzeDrive) ? "Пересканировать ↻" : "Просканировать";
                DiskAnalyzeProgress.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void SelectDriveTab(string root)
    {
        _suppressDriveTab = true;
        try
        {
            foreach (var (k, rb) in _diskDriveTabs)
                rb.IsChecked = string.Equals(k, root, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            _suppressDriveTab = false;
        }
    }

    private void OnDriveTabSelected(string root)
    {
        if (_suppressDriveTab) return;
        _selectedAnalyzeDrive = root;
        UpdateDiskAnalyzeHeader();
        EnsureDriveBreakdownMeasured(root);
        UpdateStorageBar();

        if (_diskAnalyzing)
        {
            _diskAnalyzeCts?.Cancel();
            _diskAnalyzing = false;
            BtnDiskAnalyze.IsEnabled = true;
            DiskAnalyzeProgress.Visibility = Visibility.Collapsed;
        }

        if (_diskAnalyzeCache.TryGetValue(root, out var cached))
        {
            BtnDiskAnalyze.Content = "Пересканировать ↻";
            RenderDiskAnalyzeResults(root, cached);
        }
        else
        {
            string letter = root.TrimEnd('\\');
            BtnDiskAnalyze.Content = "Просканировать";
            DiskAnalyzeStatus.Text = $"Нажмите «Просканировать», чтобы увидеть самые крупные папки на диске {letter}.";
            BtnDiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeList.Children.Clear();
            DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
            DiskAnalyzeFooterRight.Text = "Топ 10";
        }
    }

    private void UpdateDiskAnalyzeHeader()
    {
        string letter = string.IsNullOrEmpty(_selectedAnalyzeDrive) ? "C:" : _selectedAnalyzeDrive.TrimEnd('\\');
        DiskAnalyzeTitle.Text = $"ТЯЖЁЛЫЕ ПАПКИ НА {letter}";
    }

    private void RenderDiskAnalyzeResults(string root, List<DiskFolderInfo> items)
    {
        string letter = root.TrimEnd('\\');
        DiskAnalyzeList.Children.Clear();

        if (items.Count == 0)
        {
            DiskAnalyzeStatus.Text = $"На диске {letter} крупных папок не найдено.";
            BtnDiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
            DiskAnalyzeFooterRight.Text = "Топ 10";
            return;
        }

        long maxBytes = Math.Max(1, items[0].Bytes);
        long shownSum = items.Sum(x => x.Bytes);
        DiskAnalyzeStatus.Text = $"Топ-{items.Count} папок на диске {letter} ({Sh.Size(shownSum)})";
        DiskAnalyzeEmpty.Visibility = Visibility.Collapsed;
        DiskAnalyzeScroll.Visibility = Visibility.Visible;
        DiskAnalyzeFooterRight.Text = $"Топ {items.Count} · {Sh.Size(shownSum)}";
        BtnDiskAnalyze.Content = "Пересканировать ↻";

        for (int i = 0; i < items.Count; i++)
        {
            var f = items[i];
            string targetPath = f.Path;
            string relPath = FormatRelativePath(targetPath, root, f.Label);
            string displayPath = string.IsNullOrEmpty(relPath) ? f.Label : relPath;
            double ratio = Math.Clamp(f.Bytes / (double)maxBytes, 0.015, 1.0);

            var row = new Border
            {
                Background = Brushes.Transparent,
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(0, 0, 0, i == items.Count - 1 ? 0 : 1),
                Padding = new Thickness(16, 11, 16, 11),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = targetPath,
                SnapsToDevicePixels = true
            };
            row.MouseEnter += (_, _) => row.Background = B("CardHover");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (_, _) => Sh.Open(targetPath);

            var body = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameTb = new TextBlock
            {
                Text = displayPath,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameTb, 0);

            var sizeTb = new TextBlock
            {
                Text = Sh.Size(f.Bytes),
                FontFamily = MonoFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = i == 0 ? B("Accent") : B("Text"),
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sizeTb, 1);

            top.Children.Add(nameTb);
            top.Children.Add(sizeTb);
            body.Children.Add(top);

            var barGrid = new Grid { Height = 6, Margin = new Thickness(0, 7, 0, 0) };
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0, 1.0 - ratio), GridUnitType.Star) });
            var track = new Border { Background = B("Bg"), CornerRadius = new CornerRadius(3) };
            Grid.SetColumnSpan(track, 2);
            var fill = new Border
            {
                Background = B("Accent"),
                Opacity = i < 3 ? 1.0 : 0.72,
                CornerRadius = new CornerRadius(3)
            };
            barGrid.Children.Add(track);
            barGrid.Children.Add(fill);
            body.Children.Add(barGrid);

            row.Child = body;
            DiskAnalyzeList.Children.Add(row);
        }
    }

    private static string NormalizeDriveRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return "";
        string trimmed = root.Trim();
        if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
            return trimmed + @"\";
        return trimmed;
    }

    private static string FormatRelativePath(string fullPath, string driveRoot, string label)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return "";
        string rel = fullPath.StartsWith(driveRoot, StringComparison.OrdinalIgnoreCase)
            ? fullPath[driveRoot.Length..]
            : fullPath;
        return string.IsNullOrWhiteSpace(rel) ? label : rel;
    }

    private static string FormatDriveCapacity(long bytes)
    {
        const double Tb = 1024.0 * 1024 * 1024 * 1024;
        const double Gb = 1024.0 * 1024 * 1024;
        if (bytes >= Tb)
            return $"{(bytes / Tb).ToString("0.#", CultureInfo.GetCultureInfo("ru-RU"))} ТБ";
        return $"{Math.Round(bytes / Gb):0} ГБ";
    }

    /// <summary>Страницу открыли: обновить диски, досчитать размеры очистки и один раз измерить папку Windows.</summary>
    private void OnCleanShown()
    {
        if (!_cleanMeasuring && !_cleaning && !_busy && _cleanChecks.Count > 0) BuildCleanList(keepChecks: true);
        UpdateCleanDisk();
        EnsureDriveBreakdownMeasured(_selectedAnalyzeDrive);
        Fire(() => MeasureCleanAsync(false), "Очистка: размер");
        if (!_windowsMeasureStarted)
        {
            _windowsMeasureStarted = true;
            Fire(MeasureWindowsFolderAsync, "Очистка: Windows");
        }
    }

    private void EnsureDriveBreakdownMeasured(string driveRoot)
    {
        string root = NormalizeDriveRoot(driveRoot);
        if (string.IsNullOrEmpty(root)) return;

        string sysRoot = NormalizeDriveRoot(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
        if (string.Equals(root, sysRoot, StringComparison.OrdinalIgnoreCase)) return;
        if (_driveBreakdownCache.ContainsKey(root) || _driveBreakdownMeasuring.Contains(root)) return;

        Fire(() => MeasureDriveBreakdownAsync(root), $"Диск {root.TrimEnd('\\')}: состав");
    }

    private async Task MeasureDriveBreakdownAsync(string root)
    {
        _driveBreakdownCts?.Cancel();
        var cts = new CancellationTokenSource();
        _driveBreakdownCts = cts;
        _driveBreakdownMeasuring.Add(root);
        UpdateStorageBar();

        try
        {
            var result = await Task.Run(() =>
            {
                var breakdown = DiskAnalyzer.AnalyzeDriveBreakdown(root, cts.Token);
                long recycle = Cleaner.MeasureRecycleBin(root);
                return new DriveBreakdownState(breakdown.SystemBytes, breakdown.AppsBytes, recycle);
            }, cts.Token);

            if (cts.IsCancellationRequested || _driveBreakdownCts != cts) return;
            _driveBreakdownCache[root] = result;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Skip($"Состав диска {root}: {ex.Message}");
        }
        finally
        {
            _driveBreakdownMeasuring.Remove(root);
            UpdateStorageBar();
        }
    }

    private async Task MeasureWindowsFolderAsync()
    {
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(winDir)) return;
        long bytes = await Task.Run(() =>
        {
            try { return DiskAnalyzer.MeasureFolder(winDir, CancellationToken.None); }
            catch { return 0L; }
        });
        if (bytes > 0)
        {
            _windowsFolderBytes = bytes;
            UpdateStorageBar();
        }
    }

    private void BuildCleanList(bool keepChecks = false)
    {
        var was = keepChecks ? _cleanChecks.ToDictionary(kv => kv.Key, kv => kv.Value.IsChecked == true) : new Dictionary<string, bool>();
        foreach (var box in _cleanSizeBox.Values) StopSpinners(box);
        CleanList.Children.Clear(); _cleanChecks.Clear(); _cleanSizes.Clear(); _cleanSizeBox.Clear();

        CleanPaneTitle.Text = $"УМНАЯ ОЧИСТКА · {_clean.Count} {Plural(_clean.Count, "КАТЕГОРИЯ", "КАТЕГОРИИ", "КАТЕГОРИЙ").ToUpperInvariant()}";

        var groups = new[] { (true, "МОЖНО СМЕЛО УДАЛИТЬ"), (false, "ПО ЖЕЛАНИЮ") };
        bool firstGroup = true;
        for (int gIdx = 0; gIdx < groups.Length; gIdx++)
        {
            var (def, title) = groups[gIdx];
            var items = _clean.Where(c => c.Default == def).ToList();
            if (items.Count == 0) continue;

            var groupHeader = new Border
            {
                Background = B("Side"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(0, firstGroup ? 0 : 1, 0, 1),
                Padding = new Thickness(14, 6, 14, 6),
                SnapsToDevicePixels = true
            };
            var headDock = new DockPanel();
            var cntTb = new TextBlock
            {
                Text = items.Count.ToString(),
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(cntTb, Dock.Right);
            var titleTb = new TextBlock
            {
                Text = title,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center
            };
            headDock.Children.Add(cntTb);
            headDock.Children.Add(titleTb);
            groupHeader.Child = headDock;
            CleanList.Children.Add(groupHeader);
            firstGroup = false;

            for (int i = 0; i < items.Count; i++)
            {
                var c = items[i];
                bool isLastInGroup = i == items.Count - 1;
                CleanList.Children.Add(CleanRow(c, was.TryGetValue(c.Id, out var on) ? on : c.Default, showBottomBorder: !isLastInGroup));
            }
        }
        HighlightBiggestClean();
        UpdateCleanSummary();
    }

    private static string CleanName(CleanTarget c) => CleanUi.TryGetValue(c.Id, out var ui) && ui.Name != null ? ui.Name : c.Name;

    /// <summary>Компактная строка в 1 колонку: галочка · название и метка · моноширинный размер справа. Полное описание — в ToolTip.</summary>
    private Border CleanRow(CleanTarget c, bool isChecked, bool showBottomBorder)
    {
        CleanUi.TryGetValue(c.Id, out var ui);
        string hint = ui.Hint ?? c.Hint ?? "";

        var row = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 0, 0, showBottomBorder ? 1 : 0),
            Padding = new Thickness(14, 9, 14, 9),
            Cursor = System.Windows.Input.Cursors.Hand,
            SnapsToDevicePixels = true
        };
        if (hint.Length > 0) row.ToolTip = Typo.Nbsp(hint) ?? hint;
        row.MouseEnter += (_, _) => row.Background = B("CardHover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var cb = new CheckBox { Style = (Style)FindResource("Check"), IsChecked = isChecked, VerticalAlignment = VerticalAlignment.Center };
        cb.Checked += (_, _) => { if (!_suppressCleanCheck) UpdateCleanSummary(); };
        cb.Unchecked += (_, _) => { if (!_suppressCleanCheck) UpdateCleanSummary(); };

        var title = new TextBlock
        {
            Text = CleanName(c),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var titleWrap = ui.Chip != null && ui.ChipBrush != null
            ? new TitleLine(title, TagChip(ui.Chip, ui.ChipBrush))
            : new TitleLine(title);
        titleWrap.VerticalAlignment = VerticalAlignment.Center;
        titleWrap.Margin = new Thickness(2, 0, 10, 0);
        Grid.SetColumn(titleWrap, 1);

        var box = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(box, 2);
        var size = new TextBlock
        {
            FontFamily = MonoFont,
            FontSize = 13,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Right,
            MinWidth = 82
        };
        box.Children.Add(size);

        g.Children.Add(cb);
        g.Children.Add(titleWrap);
        g.Children.Add(box);
        row.Child = g;
        row.MouseLeftButtonUp += (_, e) => { if (!(e.OriginalSource is FrameworkElement fe && IsInside(fe, cb))) cb.IsChecked = cb.IsChecked != true; };

        _cleanChecks[c.Id] = cb; _cleanSizes[c.Id] = size; _cleanSizeBox[c.Id] = box;
        SetCleanSize(c);
        return row;
    }

    /// <summary>Размер в строке: «…» (считаем), «неизвестно», «Пусто» или число.</summary>
    private void SetCleanSize(CleanTarget c)
    {
        if (!_cleanSizeBox.TryGetValue(c.Id, out var box) || !_cleanSizes.TryGetValue(c.Id, out var tb)) return;
        StopSpinners(box);
        foreach (var x in box.Children.OfType<UIElement>().Where(x => x != tb).ToList()) box.Children.Remove(x);
        tb.Visibility = Visibility.Visible; tb.ToolTip = null;
        if (c.Size == -2)
        {
            tb.Text = "…";
            if (_cleanMeasuring) box.Children.Insert(0, Spinner());
        }
        else if (c.Size == -1) { tb.Text = "неизвестно"; tb.ToolTip = "Размер заранее не узнать"; }
        else if (c.Size == 0 && c.Count > 0) { tb.Text = $"{c.Count} {Plural(c.Count, "запись", "записи", "записей")}"; tb.ToolTip = "Программы, которых уже нет, но Windows их показывает"; }
        else if (c.Size == 0) tb.Text = "Пусто";
        else tb.Text = Sh.Size(c.Size);
    }

    /// <summary>Маленький крутящийся значок 16 px.</summary>
    private TextBlock Spinner()
    {
        var rt = new RotateTransform();
        var t = new TextBlock
        {
            Text = "\uE895", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, Foreground = B("Sub"), Width = 16, Height = 16,
            TextAlignment = TextAlignment.Center, LineHeight = 16, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = rt
        };
        rt.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
        return t;
    }
    private static void StopSpinners(Panel box)
    {
        foreach (var x in box.Children.OfType<FrameworkElement>())
            if (x.RenderTransform is RotateTransform rt) rt.BeginAnimation(RotateTransform.AngleProperty, null);
    }

    /// <summary>Крупные категории (от 100 МБ) выделяем Warn + SemiBold, остальные — спокойный Sub.</summary>
    private void HighlightBiggestClean()
    {
        var sizes = _clean.ToDictionary(c => c.Id, c => c.Size);
        foreach (var (id, tb) in _cleanSizes)
        {
            if (tb.Text.StartsWith("✓")) continue;
            bool big = sizes.TryGetValue(id, out var sz) && sz >= 100L << 20;
            tb.Foreground = B(big ? "Warn" : "Sub");
            tb.FontWeight = big ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    /// <summary>Живая сводка: футер левой панели, подсветка активного пресета и сегмент «Можно очистить» в верхней шкале.</summary>
    private void UpdateCleanSummary()
    {
        int sel = 0;
        long sum = 0, foundSum = 0;
        bool anySel = false, anyFound = false, selPending = false;
        bool matchesSafe = _cleanChecks.Count > 0, matchesCaches = _cleanChecks.Count > 0;

        foreach (var c in _clean)
        {
            if (c.Size >= 0) { anyFound = true; foundSum += c.Size; }

            bool isChecked = _cleanChecks.TryGetValue(c.Id, out var cb) && cb.IsChecked == true;
            if (isChecked != c.Default) matchesSafe = false;
            if (isChecked != (c.Default || CachePresetExtraIds.Contains(c.Id))) matchesCaches = false;

            if (!isChecked) continue;
            sel++;
            if (c.Size >= 0) { anySel = true; sum += c.Size; }
            else if (c.Size == -2) selPending = true;
        }

        _cleanFoundTotalBytes = foundSum;
        _cleanAnyMeasured = anyFound;

        string selText = sel == 0
            ? "0 КБ"
            : anySel && (sum > 0 || !(_cleanMeasuring && selPending))
                ? Sh.Size(sum)
                : (_cleanMeasuring || selPending ? "Считаю…" : "неизвестно");

        BtnPresetSafe.Style = (Style)FindResource(matchesSafe ? "Outline" : "Ghost");
        BtnPresetCaches.Style = (Style)FindResource(matchesCaches ? "Outline" : "Ghost");
        BtnPresetSafe.IsEnabled = !_cleaning;
        BtnPresetCaches.IsEnabled = !_cleaning;
        BtnPresetNone.IsEnabled = !_cleaning && sel > 0;

        if (!_cleanDone)
        {
            CleanTotal.Foreground = anySel && sum > 0 ? B("Text") : B("Sub");
            CleanTotal.Text = selText;
            CleanDoneBox.Visibility = Visibility.Collapsed;
            CleanLogLink.Visibility = Visibility.Collapsed;
        }
        CleanCount.Text = sel == 0 ? "НИЧЕГО НЕ ВЫБРАНО" : $"ВЫБРАНО {sel} ИЗ {_cleanChecks.Count}";
        if (!_cleaning) BtnClean.Content = anySel && sum > 0 ? $"Очистить {Sh.Size(sum)}" : "Очистить";
        SetOwn(BtnClean, sel > 0);

        UpdateStorageBar();
    }

    /// <summary>Обновить список локальных дисков, вкладки в верхней карточке и многосегментную шкалу.</summary>
    private void UpdateCleanDisk()
    {
        try
        {
            string sysRoot = NormalizeDriveRoot(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
            _fixedDrives = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0)
                .ToList();

            RebuildDiskDriveTabs(_fixedDrives, sysRoot);
            UpdateDiskAnalyzeHeader();
            UpdateStorageBar();
        }
        catch (Exception ex) { Log.Skip("Диск: " + ex.Message); }
    }

    private void RebuildDiskDriveTabs(List<DriveInfo> drives, string sysRoot)
    {
        if (drives.Count == 0)
        {
            DiskDriveTabsBox.Visibility = Visibility.Collapsed;
            return;
        }

        string current = NormalizeDriveRoot(_selectedAnalyzeDrive);
        if (!drives.Any(d => string.Equals(NormalizeDriveRoot(d.Name), current, StringComparison.OrdinalIgnoreCase)))
        {
            var fallback = drives.FirstOrDefault(d => string.Equals(NormalizeDriveRoot(d.Name), sysRoot, StringComparison.OrdinalIgnoreCase)) ?? drives[0];
            current = NormalizeDriveRoot(fallback.Name);
            _selectedAnalyzeDrive = current;
        }

        var newRoots = drives.Select(d => NormalizeDriveRoot(d.Name)).ToList();
        if (newRoots.Count == _diskDriveTabs.Count && newRoots.All(_diskDriveTabs.ContainsKey))
        {
            SelectDriveTab(current);
            return;
        }

        DiskDriveTabs.Children.Clear();
        _diskDriveTabs.Clear();
        DiskDriveTabsBox.Visibility = Visibility.Visible;

        _suppressDriveTab = true;
        try
        {
            foreach (var d in drives)
            {
                string root = NormalizeDriveRoot(d.Name);
                string letter = d.Name.TrimEnd('\\');
                bool isSys = string.Equals(root, sysRoot, StringComparison.OrdinalIgnoreCase);
                string cap = FormatDriveCapacity(d.TotalSize);
                string label = isSys ? $"Диск {letter} (Система · {cap})" : $"Диск {letter} ({cap})";

                var rb = new RadioButton
                {
                    Style = (Style)FindResource("Seg"),
                    GroupName = "diskWorkbenchDrive",
                    Content = label,
                    FontSize = 12,
                    Padding = new Thickness(12, 5, 12, 5),
                    IsChecked = string.Equals(root, current, StringComparison.OrdinalIgnoreCase),
                    ToolTip = $"Диск {letter}: свободно {Sh.Size(d.AvailableFreeSpace)} из {Sh.Size(d.TotalSize)}"
                };
                rb.Checked += (_, _) => OnDriveTabSelected(root);
                _diskDriveTabs[root] = rb;
                DiskDriveTabs.Children.Add(rb);
            }
        }
        finally
        {
            _suppressDriveTab = false;
        }
    }

    private void UpdateStorageBar()
    {
        if (_fixedDrives.Count == 0) return;
        string sysRoot = NormalizeDriveRoot(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
        string current = NormalizeDriveRoot(_selectedAnalyzeDrive);
        var drive = _fixedDrives.FirstOrDefault(d => string.Equals(NormalizeDriveRoot(d.Name), current, StringComparison.OrdinalIgnoreCase))
            ?? _fixedDrives[0];

        long total = Math.Max(1, drive.TotalSize);
        long free = Math.Clamp(drive.AvailableFreeSpace, 0, total);
        long used = Math.Max(0, total - free);
        bool isSys = string.Equals(NormalizeDriveRoot(drive.Name), sysRoot, StringComparison.OrdinalIgnoreCase);
        bool low = free < total / 10;

        DiskFreeValue.Text = Sh.Size(free);
        DiskFreeValue.Foreground = low ? B("Warn") : B("Text");
        DiskTotalValue.Text = $"из {Sh.Size(total)}";

        long cleanable;
        long winBytes;
        long appsBytes = 0;
        long dataBytes;
        DriveBreakdownState? nonSysState = null;

        if (isSys)
        {
            cleanable = Math.Min(used, _cleanFoundTotalBytes);
            winBytes = _windowsFolderBytes > 0
                ? Math.Min(_windowsFolderBytes, Math.Max(0, used - cleanable))
                : 0;
            dataBytes = Math.Max(0, used - winBytes - cleanable);
        }
        else if (_driveBreakdownCache.TryGetValue(current, out nonSysState))
        {
            cleanable = Math.Min(used, nonSysState.CleanableBytes);
            winBytes = Math.Min(nonSysState.SystemBytes, Math.Max(0, used - cleanable));
            appsBytes = Math.Min(nonSysState.AppsBytes, Math.Max(0, used - cleanable - winBytes));
            dataBytes = Math.Max(0, used - cleanable - winBytes - appsBytes);
        }
        else
        {
            cleanable = 0;
            winBytes = 0;
            dataBytes = used;
        }

        double winShare = winBytes / (double)total;
        double appsShare = appsBytes / (double)total;
        double dataShare = dataBytes / (double)total;
        double cleanShare = cleanable / (double)total;
        double freeShare = free / (double)total;

        // Если «Можно очистить» > 0, делаем сегмент визуально различимым (минимум 0.9% ширины шкалы) при сохранении точных цифр в легенде.
        if (cleanable > 0 && cleanShare < 0.009)
        {
            double boost = 0.009 - cleanShare;
            cleanShare = 0.009;
            if (dataShare > boost + 0.01) dataShare -= boost;
            else if (appsShare > boost + 0.01) appsShare -= boost;
            else if (freeShare > boost + 0.01) freeShare -= boost;
        }

        DiskSegWinCol.Width = new GridLength(Math.Max(0, winShare), GridUnitType.Star);
        DiskSegAppsCol.Width = new GridLength(Math.Max(0, appsShare), GridUnitType.Star);
        DiskSegDataCol.Width = new GridLength(Math.Max(0, dataShare), GridUnitType.Star);
        DiskSegCleanCol.Width = new GridLength(Math.Max(0, cleanShare), GridUnitType.Star);
        DiskSegFreeCol.Width = new GridLength(Math.Max(0.0001, freeShare), GridUnitType.Star);

        // Аккуратные скругления крайних видимых сегментов
        bool firstSeg = true;
        foreach (var (seg, visible) in new[]
        {
            (DiskSegWin, winShare > 0),
            (DiskSegApps, appsShare > 0),
            (DiskSegData, dataShare > 0),
            (DiskSegClean, cleanShare > 0)
        })
        {
            seg.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible)
            {
                seg.CornerRadius = firstSeg ? new CornerRadius(4, 0, 0, 4) : new CornerRadius(0);
                firstSeg = false;
            }
        }

        DiskBarLegend.Children.Clear();
        if (isSys)
        {
            if (winBytes > 0)
            {
                DiskBarLegend.Children.Add(LegendItem(B("Sub"), 0.45, false, $"Система / Windows · {Sh.Size(winBytes)}"));
                DiskBarLegend.Children.Add(LegendItem(B("Accent"), 0.72, false, $"Программы и данные · {Sh.Size(dataBytes)}"));
            }
            else
            {
                DiskBarLegend.Children.Add(LegendItem(B("Accent"), 0.72, false, $"Занято · {Sh.Size(dataBytes)}"));
            }

            string cleanText = _cleanAnyMeasured && (_cleanFoundTotalBytes > 0 || !_cleanMeasuring)
                ? Sh.Size(_cleanFoundTotalBytes)
                : (_cleanMeasuring ? "считаю…" : "0 КБ");
            DiskBarLegend.Children.Add(LegendItem(B("Warn"), 1.0, false, $"Можно очистить · {cleanText}"));
        }
        else if (nonSysState != null)
        {
            if (winBytes > 0)
                DiskBarLegend.Children.Add(LegendItem(B("Sub"), 0.45, false, $"Система · {Sh.Size(winBytes)}"));
            if (appsBytes > 0)
                DiskBarLegend.Children.Add(LegendItem(B("Ok"), 0.72, false, $"Программы и игры · {Sh.Size(appsBytes)}"));
            if (dataBytes > 0 || (winBytes == 0 && appsBytes == 0 && cleanable == 0))
                DiskBarLegend.Children.Add(LegendItem(B("Accent"), 0.72, false, $"Файлы и данные · {Sh.Size(dataBytes)}"));
            if (cleanable > 0)
                DiskBarLegend.Children.Add(LegendItem(B("Warn"), 1.0, false, $"Можно очистить · {Sh.Size(cleanable)}"));
        }
        else
        {
            string busySuffix = _driveBreakdownMeasuring.Contains(current) ? " (анализ…)" : "";
            DiskBarLegend.Children.Add(LegendItem(B("Accent"), 0.72, false, $"Занято · {Sh.Size(used)}{busySuffix}"));
        }

        DiskBarLegend.Children.Add(LegendItem(B("Bg"), 1.0, true, $"Свободно · {Sh.Size(free)}"));
    }

    private UIElement LegendItem(Brush swatchBrush, double swatchOpacity, bool bordered, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 2), VerticalAlignment = VerticalAlignment.Center };
        var sq = new Border
        {
            Width = 9,
            Height = 9,
            CornerRadius = new CornerRadius(2),
            Background = swatchBrush,
            Opacity = swatchOpacity,
            BorderBrush = bordered ? B("Line") : null,
            BorderThickness = bordered ? new Thickness(1) : new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            SnapsToDevicePixels = true
        };
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center
        };
        sp.Children.Add(sq);
        sp.Children.Add(tb);
        return sp;
    }

    /// <summary>
    /// Подсчёт размера в фоне, без «занятости» программы: строки заполняются по одной, порядок не меняется.
    /// force — пересчитать всё («Пересчитать»), иначе только то, что не считали или считали больше 2 минут назад.
    /// </summary>
    private async Task MeasureCleanAsync(bool force)
    {
        if (_cleaning || (_cleanMeasuring && !force)) return;
        var todo = _clean.Where(c => force || c.Size == -2 || !_cleanMeasuredAt.TryGetValue(c.Id, out var at) || DateTime.Now - at > TimeSpan.FromMinutes(2)).ToList();
        if (todo.Count == 0) { UpdateCleanSummary(); return; }
        int gen = ++_cleanMeasureGen;
        _cleanMeasuring = true;
        if (force) foreach (var c in todo) c.Size = -2;
        foreach (var c in todo) if (c.Size == -2) SetCleanSize(c);
        UpdateCleanSummary();
        try
        {
            foreach (var c in todo)
            {
                var cc = c;
                long size = await Task.Run(() => { try { return Cleaner.Measure(cc); } catch (Exception ex) { Log.Skip($"{cc.Name}: {ex.Message}"); return -1L; } });
                if (gen != _cleanMeasureGen) return;
                c.Size = size; _cleanMeasuredAt[c.Id] = DateTime.Now;
                SetCleanSize(c);
                HighlightBiggestClean();
                UpdateCleanSummary();
            }
        }
        finally
        {
            if (gen == _cleanMeasureGen)
            {
                _cleanMeasuring = false;
                foreach (var c in _clean) if (c.Size == -2) SetCleanSize(c);
                HighlightBiggestClean();
                UpdateCleanSummary();
            }
        }
    }

    /// <summary>«Пересчитать» — после того как что-то удалили.</summary>
    private Task ScanAsync() => _busy ? Task.CompletedTask : MeasureCleanAsync(true);

    /// <summary>Итог в сводке («Освобождено …»). hide — через 15 секунд плавно вернуться к живой сводке.</summary>
    private void ShowCleanTotal(string label, string value, bool hide)
    {
        _cleanTotalTimer?.Stop();
        CleanTotal.BeginAnimation(OpacityProperty, null);
        CleanTotal.Opacity = 1;
        _cleanDone = hide;
        CleanCount.Text = label.ToUpperInvariant();
        CleanTotal.Text = value;
        CleanTotal.Foreground = hide ? B("Ok") : B("Text");
        CleanDoneText.Text = hide ? $"Очистка завершена: освобождено {value}." : "";
        CleanDoneBox.Visibility = hide ? Visibility.Visible : Visibility.Collapsed;
        CleanLogLink.Visibility = hide ? Visibility.Visible : Visibility.Collapsed;
        if (!hide) return;
        _cleanTotalTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _cleanTotalTimer.Tick -= CleanTotalTick; _cleanTotalTimer.Tick += CleanTotalTick;
        _cleanTotalTimer.Start();
    }
    private void CleanTotalTick(object? sender, EventArgs e)
    {
        _cleanTotalTimer?.Stop();
        var shown = CleanTotal.Text;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(600));
        fade.Completed += (_, _) =>
        {
            if (CleanTotal.Text != shown || !_cleanDone) return;
            CleanTotal.BeginAnimation(OpacityProperty, null); CleanTotal.Opacity = 1;
            _cleanDone = false;
            UpdateCleanSummary();
        };
        CleanTotal.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Строка чистится: вместо размера — полоска и «Чищу…».</summary>
    private void CleanRowBusy(CleanTarget c)
    {
        if (!_cleanSizeBox.TryGetValue(c.Id, out var box) || !_cleanSizes.TryGetValue(c.Id, out var tb)) return;
        StopSpinners(box);
        foreach (var x in box.Children.OfType<UIElement>().Where(x => x != tb).ToList()) box.Children.Remove(x);
        tb.Visibility = Visibility.Collapsed;
        var sp = new StackPanel { Width = 104, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new ProgressBar { Height = 3, IsIndeterminate = true, Foreground = B("Accent"), Background = B("Surface2"), BorderThickness = new Thickness(0) });
        sp.Children.Add(new TextBlock { Text = "Чищу…", FontSize = 11, Foreground = B("Sub"), Margin = new Thickness(0, 3, 0, 0) });
        box.Children.Add(sp);
    }

    private void CleanRowDone(CleanTarget c, long freed)
    {
        if (!_cleanSizeBox.TryGetValue(c.Id, out var box) || !_cleanSizes.TryGetValue(c.Id, out var tb)) return;
        foreach (var x in box.Children.OfType<UIElement>().Where(x => x != tb).ToList()) box.Children.Remove(x);
        tb.Visibility = Visibility.Visible; tb.ToolTip = null;
        tb.Text = "✓ " + Sh.Size(freed);
        tb.Foreground = B("Ok"); tb.FontWeight = FontWeights.Normal;
    }

    private Task CleanAsync() => CleanSelectedAsync(null);
    private async Task CleanSelectedAsync(CleanTarget? only)
    {
        if (_busy) return;
        var sel = AdvicePolicy.CleanupSelection(_clean, only, c => _cleanChecks.TryGetValue(c.Id, out var cb) && cb.IsChecked == true).ToList();
        if (sel.Count == 0) { SetStatus("Ничего не выбрано"); return; }
        if (sel.Any(c => c.Recycle) && !Ask("Удалённое из корзины не вернуть. Очистить?", "Корзина", MessageBoxImage.Warning, "Очистить")) return;
        if (sel.Any(c => c.Leftovers) && !Ask("Папки остатков могут содержать настройки и сохранения, в том числе от переносных программ. Удалённые папки нельзя вернуть через откат. Продолжить?",
            "Остатки программ", MessageBoxImage.Warning, "Удалить остатки")) return;
        bool needsAdmin = sel.Any(c => c.NeedsAdmin);
        if (!App.IsAdmin && needsAdmin)
        {
            var r = await RunElevatedJobAsync(new ElevatedJob { Clean = sel.Select(c => c.Id).ToList() }, "Чищу с правами администратора…");
            if (r == null) return;
            string? warning = !r.Ok || !string.IsNullOrEmpty(r.Message)
                ? (string.IsNullOrEmpty(r.Message) ? "Не все пункты удалось очистить." : r.Message)
                : null;
            string elevatedStatus = warning == null
                ? $"Очистка завершена. Освобождено: {Sh.Size(r.Freed)}"
                : $"Очистка завершена с ошибками. Освобождено: {Sh.Size(r.Freed)}";
            await FinishCleanAsync(sel, r.Freed, rebuildList: true, elevatedStatus, warning);
            return;
        }
        _cleanMeasureGen++; _cleanMeasuring = false;
        foreach (var c in _clean) if (c.Size == -2) SetCleanSize(c);
        long freed = 0;
        var summary = new List<(string Name, long Freed)>();
        _cleaning = true;
        UpdateCleanSummary();
        bool started;
        QueueStart("Очистка", sel.Select(c => c.Name));
        try
        {
            started = await Busy("Чищу…", () =>
            {
                Log.Head("Очистка");
                for (int i = 0; i < sel.Count; i++)
                {
                    if (_qStop) break;
                    var c = sel[i];
                    int k = i;
                    QueueSet(i, QState.Now);
                    Dispatcher.BeginInvoke(() => { CleanRowBusy(c); BtnClean.Content = $"Чищу… {k + 1}/{sel.Count}"; });
                    string step = $" ({i + 1} из {sel.Count})";
                    void Progress(string msg) => Dispatcher.BeginInvoke(() => SetStatus(msg.EndsWith("…") ? msg[..^1] + step + "…" : msg + step));
                    Progress(c.Recycle ? "Чищу корзину…" : c.Dism ? "Чищу старые файлы Windows (до 10 минут)…" : "Чищу: " + c.Name + "…");
                    long f = 0;
                    try { f = Cleaner.Clean(c, Progress); } catch (Exception ex) { Log.Warn($"{c.Name}: {ex.Message}"); }
                    freed += f; summary.Add((c.Name, f));
                    QueueSet(i, QState.Done, Sh.Size(f));
                    long ff = f;
                    Dispatcher.BeginInvoke(() => CleanRowDone(c, ff));
                }
                Log.Head($"Всего освобождено: {Sh.Size(freed)}");
                foreach (var (n, f) in summary) Log.Write($"  {n}: {Sh.Size(f)}");
            }, adminRequired: needsAdmin);
        }
        finally { _cleaning = false; await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background); QueueFinish(); }
        if (!started) { foreach (var c in _clean) SetCleanSize(c); HighlightBiggestClean(); UpdateCleanSummary(); return; }
        var top = summary.Where(x => x.Freed > 0).OrderByDescending(x => x.Freed).Select(x => $"{x.Name}: {Sh.Size(x.Freed)}").ToList();
        string status = top.Count == 0 ? $"Готово. Освобождено {Sh.Size(freed)}." : $"Готово. Освобождено {Sh.Size(freed)}: " + string.Join("; ", top);
        await FinishCleanAsync(sel, freed, rebuildList: false, status);
    }

    internal static int ResetCleanedTargets(IEnumerable<CleanTarget>? targets, ConcurrentDictionary<string, DateTime>? measuredAt)
    {
        if (targets == null) return 0;
        int count = 0;
        foreach (var c in targets)
        {
            if (c == null) continue;
            c.Size = -2;
            measuredAt?.TryRemove(c.Id, out _);
            count++;
        }
        return count;
    }

    /// <summary>Unified post-cleanup handler for admin and non-admin paths: resets sizes, measurement cache, disk bar, and advice.</summary>
    private async Task FinishCleanAsync(IReadOnlyCollection<CleanTarget> sel, long freed, bool rebuildList, string statusText, string? warning = null)
    {
        ResetCleanedTargets(sel, _cleanMeasuredAt);
        if (rebuildList) BuildCleanList(keepChecks: true);
        ShowCleanTotal("Освобождено", Sh.Size(freed), hide: true);
        _driveBreakdownCache.Clear();
        UpdateCleanSummary();
        UpdateCleanDisk();
        EnsureDriveBreakdownMeasured(_selectedAnalyzeDrive);
        await RefreshCleanupAdviceAsync();
        var again = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(16) };
        again.Tick += (_, _) => { again.Stop(); if (PageClean.IsVisible && !_busy) Fire(() => MeasureCleanAsync(false), "Очистка: размер"); };
        again.Start();
        if (!string.IsNullOrEmpty(warning)) Warn(warning);
        SetStatus(statusText);
    }
}
