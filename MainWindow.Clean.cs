// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Merno.Core;

namespace Merno;

// «Очистка»: верхняя сводка с быстрыми наборами, пункты с галочками в двух группах,
// встроенный анализатор тяжёлых папок и плоский правый инспектор (сводка + все диски + безопасность).
public partial class MainWindow
{
    /// <summary>Подписи в интерфейсе: короткое имя, метка и пояснение. Имя из Core остаётся для журнала.</summary>
    private static readonly Dictionary<string, (string Name, string? Chip, string? ChipBrush, string? Hint)> CleanUi = new()
    {
        ["tmp_user"] = ("Временные файлы программ", null, null, "Мусор, который программы забыли за собой убрать."),
        ["tmp_win"] = ("Временные файлы Windows", null, null, "Windows создаёт их на время и забывает удалить."),
        ["wu"] = ("Скачанные обновления Windows", null, null, null),
        ["do"] = ("Запасные файлы обновлений", null, null, "Копии обновлений для других компьютеров в сети."),
        ["dumps"] = ("Отчёты о сбоях программ", null, null, "Только старше 7 дней. Могут понадобиться для поиска причин сбоев."),
        ["thumbs"] = ("Миниатюры картинок", null, null, "Создадутся заново сами."),
        ["leftovers"] = ("Остатки удалённых программ", null, null, "Могут содержать настройки и сохранения. Удалённые папки нельзя вернуть через откат."),
        ["logs"] = ("Старые журналы Windows", null, null, "Только старше 7 дней. Могут понадобиться для диагностики Windows."),
        ["shader"] = ("Временные файлы видеокарты", null, null, null),
        ["browser_cache"] = ("Кэш браузеров", null, null, "Только кэш Chrome, Edge, Brave, Opera и Яндекс.Браузера. Пароли, вкладки и входы не трогаются."),
        ["app_cache"] = ("Кэш Discord и Steam", null, null, "Кэш картинок и страниц. Вход в аккаунты, игры и настройки сохраняются."),
        ["recycle"] = ("Корзина", "Навсегда", "Warn", "Файлы, которые вы уже удалили."),
        ["winsxs"] = ("Остатки старых обновлений Windows", "До получаса", "Sub", null),
    };

    private static readonly HashSet<string> CachePresetExtraIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "browser_cache",
        "app_cache",
        "shader",
    };

    private readonly ConcurrentDictionary<string, DateTime> _cleanMeasuredAt = new();
    private readonly Dictionary<string, Panel> _cleanSizeBox = new();
    private readonly Dictionary<string, RadioButton> _diskDrivePills = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<DiskFolderInfo>> _diskAnalyzeCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _cleanMeasuring, _cleanDone, _cleaning, _diskAnalyzing, _suppressCleanCheck, _suppressDrivePill;
    private bool? _cleanHeroStacked, _cleanHeroCompact, _diskHeaderStacked;
    private int _cleanMeasureGen;
    private string _selectedAnalyzeDrive = "";
    private CancellationTokenSource? _diskAnalyzeCts;

    private void InitClean()
    {
        _selectedAnalyzeDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        BtnScan.Click += (_, _) => Fire(ScanAsync, "Очистка");
        BtnClean.Click += (_, _) => Fire(CleanAsync, "Очистка");
        CleanLogLink.Click += (_, _) => NavLog.IsChecked = true;
        BtnDiskAnalyze.Click += (_, _) => Fire(() => AnalyzeDiskAsync(_selectedAnalyzeDrive), "Анализ диска");
        BtnPresetSafe.Click += (_, _) => ApplyCleanPreset(c => c.Default);
        BtnPresetCaches.Click += (_, _) => ApplyCleanPreset(c => c.Default || CachePresetExtraIds.Contains(c.Id));
        BtnPresetNone.Click += (_, _) => ApplyCleanPreset(_ => false);
        CleanHeroBar.SizeChanged += (_, e) => ApplyCleanHeroLayout(e.NewSize.Width);
        DiskAnalyzeHeader.SizeChanged += (_, e) => ApplyDiskAnalyzeHeaderLayout(e.NewSize.Width);
        UpdateCleanDisk();
    }

    private void ApplyCleanHeroLayout(double width)
    {
        if (width <= 0) return;
        bool stacked = width < 720;
        bool compact = width < 520;
        if (_cleanHeroStacked != stacked)
        {
            _cleanHeroStacked = stacked;
            if (stacked)
            {
                Grid.SetRow(CleanHeroPresets, 1);
                Grid.SetColumn(CleanHeroPresets, 0);
                Grid.SetColumnSpan(CleanHeroPresets, 2);
                CleanHeroPresets.HorizontalAlignment = HorizontalAlignment.Left;
                CleanHeroPresets.Margin = new Thickness(0, 12, 0, 0);
            }
            else
            {
                Grid.SetRow(CleanHeroPresets, 0);
                Grid.SetColumn(CleanHeroPresets, 1);
                Grid.SetColumnSpan(CleanHeroPresets, 1);
                CleanHeroPresets.HorizontalAlignment = HorizontalAlignment.Right;
                CleanHeroPresets.Margin = new Thickness(16, 0, 0, 0);
            }
        }
        if (_cleanHeroCompact != compact)
        {
            _cleanHeroCompact = compact;
            var colLen = compact ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            CleanMetricCol1.Width = colLen;
            CleanMetricCol2.Width = colLen;
            CleanMetricCol3.Width = colLen;
            var divMargin = compact ? new Thickness(10, 2, 10, 2) : new Thickness(20, 2, 20, 2);
            CleanHeroDiv1.Margin = divMargin;
            CleanHeroDiv2.Margin = divMargin;
            double valSize = compact ? 17.5 : 20;
            CleanHeroSelected.FontSize = valSize;
            CleanHeroFound.FontSize = valSize;
            CleanHeroDisk.FontSize = valSize;
            CleanHeroBar.Padding = compact ? new Thickness(14, 12, 14, 12) : new Thickness(18, 14, 18, 14);
        }
    }

    private void ApplyDiskAnalyzeHeaderLayout(double width)
    {
        if (width <= 0) return;
        bool stacked = width < 480;
        if (_diskHeaderStacked == stacked) return;
        _diskHeaderStacked = stacked;
        if (stacked)
        {
            Grid.SetRow(DiskAnalyzeControls, 1);
            Grid.SetColumn(DiskAnalyzeControls, 0);
            Grid.SetColumnSpan(DiskAnalyzeControls, 2);
            DiskAnalyzeControls.HorizontalAlignment = HorizontalAlignment.Left;
            DiskAnalyzeControls.Margin = new Thickness(0, 8, 0, 0);
        }
        else
        {
            Grid.SetRow(DiskAnalyzeControls, 0);
            Grid.SetColumn(DiskAnalyzeControls, 1);
            Grid.SetColumnSpan(DiskAnalyzeControls, 1);
            DiskAnalyzeControls.HorizontalAlignment = HorizontalAlignment.Right;
            DiskAnalyzeControls.Margin = new Thickness(0);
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
            root = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        _selectedAnalyzeDrive = root;
        SelectDrivePill(root);

        if (PageClean.IsVisible)
            _ = Dispatcher.BeginInvoke(() => DiskAnalyzeSection.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);

        _diskAnalyzeCts?.Cancel();
        var cts = new CancellationTokenSource();
        _diskAnalyzeCts = cts;
        _diskAnalyzing = true;

        string letter = root.TrimEnd('\\');
        BtnDiskAnalyze.IsEnabled = false;
        BtnDiskAnalyze.Content = "Сканирую…";
        DiskAnalyzeStatus.Text = $"Сканирую диск {letter} — ищу самые крупные папки…";
        DiskAnalyzeStatus.Visibility = Visibility.Visible;
        DiskAnalyzeProgress.Visibility = Visibility.Visible;
        DiskAnalyzeList.Children.Clear();
        DiskAnalyzeList.Visibility = Visibility.Collapsed;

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
            DiskAnalyzeList.Visibility = Visibility.Collapsed;
        }
        finally
        {
            if (_diskAnalyzeCts == cts)
            {
                _diskAnalyzing = false;
                BtnDiskAnalyze.IsEnabled = true;
                BtnDiskAnalyze.Content = "Просканировать";
                DiskAnalyzeProgress.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void SelectDrivePill(string root)
    {
        _suppressDrivePill = true;
        try
        {
            foreach (var (k, rb) in _diskDrivePills)
                rb.IsChecked = string.Equals(k, root, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            _suppressDrivePill = false;
        }
    }

    private void OnDrivePillSelected(string root)
    {
        if (_suppressDrivePill) return;
        _selectedAnalyzeDrive = root;
        if (_diskAnalyzing)
        {
            _diskAnalyzeCts?.Cancel();
            _diskAnalyzing = false;
            BtnDiskAnalyze.IsEnabled = true;
            BtnDiskAnalyze.Content = "Просканировать";
            DiskAnalyzeProgress.Visibility = Visibility.Collapsed;
        }
        if (_diskAnalyzeCache.TryGetValue(root, out var cached))
        {
            RenderDiskAnalyzeResults(root, cached);
        }
        else
        {
            string letter = root.TrimEnd('\\');
            DiskAnalyzeStatus.Text = $"Нажмите «Просканировать», чтобы увидеть самые крупные папки на диске {letter} (нажмите на папку, чтобы открыть в Проводнике).";
            DiskAnalyzeStatus.Visibility = Visibility.Visible;
            DiskAnalyzeList.Children.Clear();
            DiskAnalyzeList.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderDiskAnalyzeResults(string root, List<DiskFolderInfo> items)
    {
        string letter = root.TrimEnd('\\');
        DiskAnalyzeList.Children.Clear();
        DiskAnalyzeStatus.Visibility = Visibility.Visible;

        if (items.Count == 0)
        {
            DiskAnalyzeStatus.Text = $"На диске {letter} крупных папок не найдено.";
            DiskAnalyzeList.Visibility = Visibility.Collapsed;
            return;
        }

        long maxBytes = Math.Max(1, items[0].Bytes);
        long shownSum = items.Sum(x => x.Bytes);
        DiskAnalyzeStatus.Text = $"Топ-{items.Count} папок на диске {letter} ({Sh.Size(shownSum)}) · нажмите на папку, чтобы открыть в Проводнике";
        DiskAnalyzeList.Visibility = Visibility.Visible;

        for (int i = 0; i < items.Count; i++)
        {
            var f = items[i];
            string targetPath = f.Path;
            string relPath = FormatRelativePath(targetPath, root, f.Label);
            double ratio = Math.Clamp(f.Bytes / (double)maxBytes, 0.015, 1.0);

            var row = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 8, 8, 8),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = targetPath
            };
            row.MouseEnter += (_, _) => row.Background = B("CardHover");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (_, _) => Sh.Open(targetPath);

            var body = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new TextBlock
            {
                Text = "\uE8B7",
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 13.5,
                Foreground = i == 0 ? B("Accent") : B("Sub"),
                Width = 22,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(icon, 0);

            var nameTb = new TextBlock
            {
                Text = f.Label,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameTb, 1);

            var sizeTb = new TextBlock
            {
                Text = Sh.Size(f.Bytes),
                FontFamily = (FontFamily)FindResource("Display"),
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = i == 0 ? B("Accent") : B("Text"),
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sizeTb, 2);

            top.Children.Add(icon);
            top.Children.Add(nameTb);
            top.Children.Add(sizeTb);
            body.Children.Add(top);

            if (!string.IsNullOrEmpty(relPath))
            {
                body.Children.Add(new TextBlock
                {
                    Text = relPath,
                    FontSize = 11.5,
                    Foreground = B("Sub"),
                    Margin = new Thickness(22, 1, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            var barGrid = new Grid { Height = 4, Margin = new Thickness(22, 6, 0, 0) };
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0, 1.0 - ratio), GridUnitType.Star) });
            var track = new Border { Background = B("Surface2"), CornerRadius = new CornerRadius(2) };
            Grid.SetColumnSpan(track, 2);
            var fill = new Border
            {
                Background = B("Accent"),
                Opacity = i < 3 ? 1.0 : 0.72,
                CornerRadius = new CornerRadius(2)
            };
            barGrid.Children.Add(track);
            barGrid.Children.Add(fill);
            body.Children.Add(barGrid);

            row.Child = body;
            DiskAnalyzeList.Children.Add(row);

            if (i < items.Count - 1)
            {
                DiskAnalyzeList.Children.Add(new Border
                {
                    Height = 1,
                    Background = B("Line"),
                    Margin = new Thickness(8, 2, 8, 2)
                });
            }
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
        return string.Equals(rel, label, StringComparison.OrdinalIgnoreCase) ? fullPath : rel;
    }

    private static string FormatDiskHero(long free, long total)
    {
        const long Gb = 1L << 30;
        string f = free < 10 * Gb
            ? (Math.Floor(free / (double)Gb * 10) / 10).ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))
            : (free >> 30).ToString();
        return $"{f} / {total >> 30} ГБ";
    }

    /// <summary>Страницу открыли: пересортировать (пока ничего не считается) и досчитать устаревшие размеры.</summary>
    private void OnCleanShown()
    {
        if (!_cleanMeasuring && !_cleaning && !_busy && _cleanChecks.Count > 0) BuildCleanList(keepChecks: true);
        UpdateCleanDisk();
        Fire(() => MeasureCleanAsync(false), "Очистка: размер");
    }

    private void BuildCleanList(bool keepChecks = false)
    {
        var was = keepChecks ? _cleanChecks.ToDictionary(kv => kv.Key, kv => kv.Value.IsChecked == true) : new Dictionary<string, bool>();
        foreach (var box in _cleanSizeBox.Values) StopSpinners(box);
        CleanList.Children.Clear(); _cleanChecks.Clear(); _cleanSizes.Clear(); _cleanSizeBox.Clear();
        // порядок постоянный: строки не прыгают, когда досчитался размер
        var ordered = _clean;
        bool first = true;
        // рискованное и «по ситуации» (корзина, файлы видеокарты) — отдельной группой, без лишних слов
        foreach (var (def, title) in new[] { (true, "Можно смело удалить"), (false, "По желанию") })
        {
            var items = ordered.Where(c => c.Default == def).ToList();
            if (items.Count == 0) continue;
            var (head, cnt) = ListHeader(title, first); first = false;
            cnt.Text = $"{items.Count}";
            CleanList.Children.Add(head);
            foreach (var c in items) CleanList.Children.Add(CleanRow(c, was.TryGetValue(c.Id, out var on) ? on : c.Default));
        }
        HighlightBiggestClean();
        UpdateCleanSummary();
    }

    private static string CleanName(CleanTarget c) => CleanUi.TryGetValue(c.Id, out var ui) && ui.Name != null ? ui.Name : c.Name;

    /// <summary>Строка: галочка · название и метка · пояснение в одну строку · размер справа.</summary>
    private Border CleanRow(CleanTarget c, bool isChecked)
    {
        CleanUi.TryGetValue(c.Id, out var ui);
        string hint = ui.Hint ?? c.Hint ?? "";
        var row = new Border { Style = (Style)FindResource("Row"), Cursor = System.Windows.Input.Cursors.Hand };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var cb = new CheckBox { Style = (Style)FindResource("Check"), IsChecked = isChecked, VerticalAlignment = VerticalAlignment.Center };
        cb.Checked += (_, _) => { if (!_suppressCleanCheck) UpdateCleanSummary(); };
        cb.Unchecked += (_, _) => { if (!_suppressCleanCheck) UpdateCleanSummary(); };
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0) };
        Grid.SetColumn(sp, 1);
        var title = new TextBlock { Text = CleanName(c), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextTrimming = TextTrimming.CharacterEllipsis };
        // метка («Навсегда», «До 10 минут») не сжимается: раньше неё ужимается название
        sp.Children.Add(ui.Chip != null && ui.ChipBrush != null ? new TitleLine(title, TagChip(ui.Chip, ui.ChipBrush)) : new TitleLine(title));
        if (hint.Length > 0)
            sp.Children.Add(new ExpandText(Typo.Nbsp(hint) ?? "") { Margin = new Thickness(0, 3, 0, 0) });
        var box = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(box, 2);
        var size = new TextBlock { FontFamily = (FontFamily)FindResource("Display"), FontSize = 14, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center,
                                   TextAlignment = TextAlignment.Right, MinWidth = 88 };
        box.Children.Add(size);
        g.Children.Add(cb); g.Children.Add(sp); g.Children.Add(box);
        row.Child = g;
        row.MouseLeftButtonUp += (_, e) => { if (!(e.OriginalSource is FrameworkElement fe && IsInside(fe, cb))) cb.IsChecked = cb.IsChecked != true; };
        _cleanChecks[c.Id] = cb; _cleanSizes[c.Id] = size; _cleanSizeBox[c.Id] = box;
        SetCleanSize(c);
        return row;
    }

    /// <summary>Размер в строке: «…» (считаем), «—» (заранее не узнать), «Пусто» или число.</summary>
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
        // записи в списке программ места почти не занимают — показываем, сколько их
        else if (c.Size == 0 && c.Count > 0) { tb.Text = $"{c.Count} {Plural(c.Count, "запись", "записи", "записей")}"; tb.ToolTip = "Программы, которых уже нет, но Windows их показывает"; }
        else if (c.Size == 0) tb.Text = "Пусто";
        else tb.Text = Sh.Size(c.Size);
    }

    /// <summary>Маленький крутящийся значок 16 px.</summary>
    private TextBlock Spinner()
    {
        var rt = new RotateTransform();
        var t = new TextBlock { Text = "\uE895", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, Foreground = B("Sub"), Width = 16, Height = 16,
                                TextAlignment = TextAlignment.Center, LineHeight = 16, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = rt };
        rt.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
        return t;
    }
    private static void StopSpinners(Panel box)
    {
        foreach (var x in box.Children.OfType<FrameworkElement>())
            if (x.RenderTransform is RotateTransform rt) rt.BeginAnimation(RotateTransform.AngleProperty, null);
    }

    /// <summary>Три самых больших пункта (от 100 МБ) — размер акцентным цветом и жирным.</summary>
    private void HighlightBiggestClean()
    {
        var big = _clean.Where(c => c.Size >= 100L << 20).OrderByDescending(c => c.Size).Take(3).Select(c => c.Id).ToHashSet();
        foreach (var (id, tb) in _cleanSizes)
        {
            if (tb.Text.StartsWith("✓")) continue;   // уже почищено — зелёная отметка остаётся
            bool on = big.Contains(id);
            tb.Foreground = B(on ? "Accent" : "Sub");
            tb.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    /// <summary>Живая сводка: верхняя панель метрик + правый инспектор + подсветка активного пресета.</summary>
    private void UpdateCleanSummary()
    {
        int sel = 0;
        long sum = 0, foundSum = 0;
        bool anySel = false, anyFound = false, selPending = false, anyPending = false;
        bool matchesSafe = _cleanChecks.Count > 0, matchesCaches = _cleanChecks.Count > 0;

        foreach (var c in _clean)
        {
            if (c.Size >= 0) { anyFound = true; foundSum += c.Size; }
            else if (c.Size == -2) anyPending = true;

            bool isChecked = _cleanChecks.TryGetValue(c.Id, out var cb) && cb.IsChecked == true;
            if (isChecked != c.Default) matchesSafe = false;
            if (isChecked != (c.Default || CachePresetExtraIds.Contains(c.Id))) matchesCaches = false;

            if (!isChecked) continue;
            sel++;
            if (c.Size >= 0) { anySel = true; sum += c.Size; }
            else if (c.Size == -2) selPending = true;
        }

        string selText = sel == 0
            ? "0 КБ"
            : anySel && (sum > 0 || !(_cleanMeasuring && selPending))
                ? Sh.Size(sum)
                : (_cleanMeasuring || selPending ? "Считаю…" : "неизвестно");

        string foundText = anyFound && (foundSum > 0 || !(_cleanMeasuring && anyPending))
            ? Sh.Size(foundSum)
            : (_cleanMeasuring || anyPending ? "Считаю…" : "0 КБ");

        CleanHeroSelected.Text = selText;
        CleanHeroSelected.Foreground = anySel && sum > 0 ? B("Accent") : B("Text");
        CleanHeroFound.Text = foundText;

        BtnPresetSafe.Style = (Style)FindResource(matchesSafe ? "Outline" : "Ghost");
        BtnPresetCaches.Style = (Style)FindResource(matchesCaches ? "Outline" : "Ghost");
        BtnPresetSafe.IsEnabled = !_cleaning;
        BtnPresetCaches.IsEnabled = !_cleaning;
        BtnPresetNone.IsEnabled = !_cleaning && sel > 0;

        if (!_cleanDone)
        {
            CleanTotalLabel.Text = "Можно освободить";
            CleanTotal.Foreground = B("Text");
            CleanTotal.Text = selText;
            CleanDoneBox.Visibility = Visibility.Collapsed;
            CleanLogLink.Visibility = Visibility.Collapsed;
        }
        CleanCount.Text = sel == 0 ? "Отметьте, что удалить" : $"Отмечено {sel} из {_cleanChecks.Count}";
        if (!_cleaning) BtnClean.Content = anySel && sum > 0 ? $"Очистить ({Sh.Size(sum)})" : "Очистить отмеченное";
        SetOwn(BtnClean, sel > 0);
    }

    /// <summary>Свободное место на всех локальных дисках: правый инспектор, метрика в шапке и выбор диска в анализаторе.</summary>
    private void UpdateCleanDisk()
    {
        try
        {
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var drives = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0)
                .ToList();

            var sysDrive = drives.FirstOrDefault(d => string.Equals(d.Name, sysRoot, StringComparison.OrdinalIgnoreCase))
                ?? drives.FirstOrDefault();

            if (sysDrive != null)
            {
                long total = sysDrive.TotalSize, free = sysDrive.AvailableFreeSpace;
                bool low = total > 0 && free < total / 10;
                string sysLetter = sysDrive.Name.TrimEnd('\\');
                CleanHeroDiskLabel.Text = $"ДИСК {sysLetter} СВОБОДНО";
                CleanHeroDisk.Text = FormatDiskHero(free, total);
                CleanHeroDisk.Foreground = low ? B("Warn") : B("Text");
            }

            // Плоский список всех локальных накопителей в правом инспекторе (в стиле PageHome)
            CleanDrivesList.Children.Clear();
            var shown = drives.Take(6).ToList();
            for (int idx = 0; idx < shown.Count; idx++)
            {
                var d = shown[idx];
                string root = NormalizeDriveRoot(d.Name);
                bool isSys = string.Equals(d.Name, sysRoot, StringComparison.OrdinalIgnoreCase);
                string letter = d.Name.TrimEnd('\\');
                string label = isSys
                    ? $"Диск {letter} (Система)"
                    : string.IsNullOrWhiteSpace(d.VolumeLabel) ? $"Диск {letter}" : $"Диск {letter} ({d.VolumeLabel})";
                long total = d.TotalSize, free = d.AvailableFreeSpace, used = Math.Max(0, total - free);
                bool low = total > 0 && free < total / 10;
                double usedRatio = Math.Clamp(used / (double)total, 0.02, 1.0);

                var box = new StackPanel
                {
                    Margin = new Thickness(0, 0, 0, idx == shown.Count - 1 ? 0 : 14),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = $"Просканировать тяжёлые папки на диске {letter}"
                };

                var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var freeTb = new TextBlock
                {
                    Text = $"{Sh.Size(free)} свободно",
                    FontSize = 12,
                    FontFamily = new FontFamily("Consolas, Segoe UI"),
                    Foreground = low ? B("Warn") : B("Text"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0)
                };
                DockPanel.SetDock(freeTb, Dock.Right);
                var titleTb = new TextBlock
                {
                    Text = label,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = B("Text"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                head.Children.Add(freeTb);
                head.Children.Add(titleTb);
                box.Children.Add(head);

                var barGrid = new Grid { Height = 4, Margin = new Thickness(0, 0, 0, 5) };
                barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(usedRatio, GridUnitType.Star) });
                barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 1.0 - usedRatio), GridUnitType.Star) });
                var track = new Border { Background = B("Line"), CornerRadius = new CornerRadius(2) };
                Grid.SetColumnSpan(track, 2);
                var fill = new Border { Background = low ? B("Warn") : B("Accent"), CornerRadius = new CornerRadius(2) };
                barGrid.Children.Add(track);
                barGrid.Children.Add(fill);
                box.Children.Add(barGrid);

                box.Children.Add(new TextBlock
                {
                    Text = low ? $"Всего {Sh.Size(total)} · места мало" : $"Занято {Sh.Size(used)} из {Sh.Size(total)}",
                    FontSize = 11.5,
                    FontFamily = new FontFamily("Consolas, Segoe UI"),
                    Foreground = low ? B("Warn") : B("Sub"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                box.MouseLeftButtonUp += (_, _) => Fire(() => AnalyzeDiskAsync(root), "Анализ диска");
                CleanDrivesList.Children.Add(box);
            }

            // Пилюли выбора диска в анализаторе тяжёлых папок
            RebuildDiskDrivePills(drives, sysRoot);
        }
        catch (Exception ex) { Log.Skip("Диск: " + ex.Message); }
    }

    private void RebuildDiskDrivePills(List<DriveInfo> drives, string sysRoot)
    {
        if (drives.Count == 0)
        {
            DiskDrivePillsBox.Visibility = Visibility.Collapsed;
            return;
        }

        string current = NormalizeDriveRoot(_selectedAnalyzeDrive);
        if (!drives.Any(d => string.Equals(NormalizeDriveRoot(d.Name), current, StringComparison.OrdinalIgnoreCase)))
        {
            var fallback = drives.FirstOrDefault(d => string.Equals(d.Name, sysRoot, StringComparison.OrdinalIgnoreCase)) ?? drives[0];
            current = NormalizeDriveRoot(fallback.Name);
            _selectedAnalyzeDrive = current;
        }

        // Перестраиваем только если изменился состав дисков
        var newRoots = drives.Select(d => NormalizeDriveRoot(d.Name)).ToList();
        if (newRoots.Count == _diskDrivePills.Count && newRoots.All(_diskDrivePills.ContainsKey))
        {
            SelectDrivePill(current);
            return;
        }

        DiskDrivePills.Children.Clear();
        _diskDrivePills.Clear();
        DiskDrivePillsBox.Visibility = Visibility.Visible;

        _suppressDrivePill = true;
        try
        {
            foreach (var d in drives)
            {
                string root = NormalizeDriveRoot(d.Name);
                string letter = d.Name.TrimEnd('\\');
                var rb = new RadioButton
                {
                    Style = (Style)FindResource("Seg"),
                    GroupName = "diskAnalyzeDrive",
                    Content = letter,
                    FontSize = 12.5,
                    Padding = new Thickness(10, 4, 10, 4),
                    IsChecked = string.Equals(root, current, StringComparison.OrdinalIgnoreCase),
                    ToolTip = $"Диск {letter}: {Sh.FreeOf(d.AvailableFreeSpace, d.TotalSize)}"
                };
                rb.Checked += (_, _) => OnDrivePillSelected(root);
                _diskDrivePills[root] = rb;
                DiskDrivePills.Children.Add(rb);
            }
        }
        finally
        {
            _suppressDrivePill = false;
        }
    }

    /// <summary>
    /// Подсчёт размера в фоне, без «занятости» программы: строки заполняются по одной, порядок не меняется.
    /// force — пересчитать всё («Посчитать заново»), иначе только то, что не считали или считали больше 2 минут назад.
    /// Начало очистки отменяет подсчёт.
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

    /// <summary>«Посчитать заново» — после того как что-то удалили.</summary>
    private Task ScanAsync() => _busy ? Task.CompletedTask : MeasureCleanAsync(true);

    /// <summary>Итог в сводке («Освобождено …»). hide — через 15 секунд плавно вернуться к живой сводке.</summary>
    private void ShowCleanTotal(string label, string value, bool hide)
    {
        _cleanTotalTimer?.Stop();
        CleanTotal.BeginAnimation(OpacityProperty, null);
        CleanTotal.Opacity = 1;
        _cleanDone = hide;
        CleanTotalLabel.Text = label;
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

    /// <summary>Строка чистится: вместо размера — полоска и «Чищу…». Высота строки не меняется.</summary>
    private void CleanRowBusy(CleanTarget c)
    {
        if (!_cleanSizeBox.TryGetValue(c.Id, out var box) || !_cleanSizes.TryGetValue(c.Id, out var tb)) return;
        StopSpinners(box);
        foreach (var x in box.Children.OfType<UIElement>().Where(x => x != tb).ToList()) box.Children.Remove(x);
        tb.Visibility = Visibility.Collapsed;
        var sp = new StackPanel { Width = 120, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new ProgressBar { Height = 4, IsIndeterminate = true, Foreground = B("Accent"), Background = B("Surface2"), BorderThickness = new Thickness(0) });
        sp.Children.Add(new TextBlock { Text = "Чищу…", FontSize = 12, Foreground = B("Sub"), Margin = new Thickness(0, 4, 0, 0) });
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
            SetStatus($"Очистка завершена. Освобождено: {Sh.Size(r.Freed)}");
            BuildCleanList();
            return;
        }
        // подсчёт размера больше не нужен — строки сейчас изменятся
        _cleanMeasureGen++; _cleanMeasuring = false;
        foreach (var c in _clean) if (c.Size == -2) SetCleanSize(c);
        long freed = 0;
        var summary = new List<(string Name, long Freed)>();
        _cleaning = true;
        UpdateCleanSummary();
        bool started;
        QueueStart("Очистка", sel.Select(c => c.Name));   // полоска внизу — как у всех массовых действий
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
                    Dispatcher.BeginInvoke(() => { CleanRowBusy(c); BtnClean.Content = $"Чищу… {k + 1} из {sel.Count}"; });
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
        // почищенное посчитаем заново при следующем открытии страницы
        foreach (var c in sel) { c.Size = -2; _cleanMeasuredAt.TryRemove(c.Id, out _); }
        ShowCleanTotal("Освобождено", Sh.Size(freed), hide: true);
        UpdateCleanSummary();
        UpdateCleanDisk();
        // почищенное пересчитываем через 16 с (когда уйдёт надпись «Освобождено»), иначе в сводке висело «Считаю…»
        await RefreshCleanupAdviceAsync();
        var again = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(16) };
        again.Tick += (_, _) => { again.Stop(); if (PageClean.IsVisible && !_busy) Fire(() => MeasureCleanAsync(false), "Очистка: размер"); };
        again.Start();
        var top = summary.Where(x => x.Freed > 0).OrderByDescending(x => x.Freed).Select(x => $"{x.Name}: {Sh.Size(x.Freed)}").ToList();
        SetStatus(top.Count == 0 ? $"Готово. Освобождено {Sh.Size(freed)}." : $"Готово. Освобождено {Sh.Size(freed)}: " + string.Join("; ", top));
    }
}
