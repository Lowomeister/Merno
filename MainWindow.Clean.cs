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
        ["tmp"] = ("Временные файлы", null, null, "Временные файлы программ и Windows. Свежие и занятые файлы не трогаются."),
        ["wu_cache"] = ("Кэш обновлений Windows", null, null, "Скачанные пакеты обновлений и кэш Оптимизации доставки."),
        ["recycle"] = ("Корзина", "Навсегда", "Warn", "Файлы, которые вы уже удалили. Восстановить после очистки нельзя."),
        ["browser_cache"] = ("Кэш браузеров", null, null, "Только кэш Chrome, Edge, Brave, Opera и Vivaldi (включая Beta, Dev, Canary и Nightly). Пароли, вкладки и входы не трогаются."),
        ["app_cache"] = ("Кэш Discord и Steam", null, null, "Кэш картинок и страниц. Вход в аккаунты, игры и настройки сохраняются."),
        ["leftovers"] = ("Остатки удалённых программ", "Осторожно", "Warn", "Могут содержать настройки и сохранения. Удалённые папки нельзя вернуть через откат."),
        ["dumps_logs"] = ("Дампы сбоев и старые логи", ">7 дней", "Sub", "Отчёты о сбоях и старые журналы Windows старше 7 дней."),
    };

    private static readonly HashSet<string> CachePresetExtraIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "browser_cache",
        "app_cache",
    };

    private static readonly FontFamily MonoFont = new("Consolas, Segoe UI");

    private readonly ConcurrentDictionary<string, DateTime> _cleanMeasuredAt = new();
    private readonly Dictionary<string, Panel> _cleanSizeBox = new();
    private sealed record DriveBreakdownState(long SystemBytes, long AppsBytes, long CleanableBytes);

    private enum DiskAnalyzeLimitMode
    {
        Top10 = 10,
        Top30 = 30,
        All = int.MaxValue
    }

    private const long DiskAnalyzeNoiseThresholdBytes = 10L * 1024 * 1024;
    private const int DiskAnalyzeChunkSize = 50;
    private const int DiskDrillChunkSize = 25;

    private readonly Dictionary<string, RadioButton> _diskDriveTabs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<DiskFolderInfo>> _diskAnalyzeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _diskRootDirectFilesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DiskFolderContents> _diskDrillCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DriveBreakdownState> _driveBreakdownCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _driveBreakdownMeasuring = new(StringComparer.OrdinalIgnoreCase);
    private List<DriveInfo> _fixedDrives = new();
    private bool _cleanMeasuring, _cleanDone, _cleaning, _diskAnalyzing, _suppressCleanCheck, _suppressDriveTab;
    private bool? _diskWorkbenchStacked, _diskStorageTopStacked, _cleanHeaderStacked, _diskAnalyzeHeaderStacked;
    private int _cleanMeasureGen, _diskAnalyzeRenderGen, _cleanDiskGen;
    private int _diskAnalyzeAllRenderCap = DiskAnalyzeChunkSize;
    private int _diskDrillRenderCap = DiskDrillChunkSize;
    private bool _diskAnalyzeIncludeTiny;
    private DiskAnalyzeLimitMode _diskAnalyzeLimit = DiskAnalyzeLimitMode.Top10;
    private long _cleanFoundTotalBytes;
    private long _cleanSelectedTotalBytes;
    private bool _cleanAnyMeasured;
    private long _windowsFolderBytes;
    private bool _windowsMeasureStarted;
    private string _selectedAnalyzeDrive = "";
    private string? _diskCurrentFolderPath;
    private CancellationTokenSource? _diskAnalyzeCts;
    private CancellationTokenSource? _diskDrillCts;
    private CancellationTokenSource? _diskDupCts;
    private CancellationTokenSource? _driveBreakdownCts;
    private CancellationTokenSource? _windowsMeasureCts;
    private System.Windows.Threading.DispatcherTimer? _cleanRecheckTimer;
    // Animation state for PageClean (stacked bar, clean button counter, post-clean card highlight).
    private bool _cleanAnimHooked;
    private bool _barInitialized;
    private bool _barAnimActive;
    private double _barCurWin, _barCurApps, _barCurData, _barCurClean, _barCurFree = 1.0;
    private double _barStartWin, _barStartApps, _barStartData, _barStartClean, _barStartFree = 1.0;
    private double _barTargetWin, _barTargetApps, _barTargetData, _barTargetClean, _barTargetFree = 1.0;
    private long _barAnimStartTicks;
    private double _barAnimDurationMs = 220.0;
    private long _postCleanBarBoostFreeBytes;
    private bool _cleanBtnBytesInitialized;
    private bool _cleanBtnAnimActive;
    private long _cleanBtnDisplayBytes;
    private long _cleanBtnStartBytes;
    private long _cleanBtnTargetBytes;
    private long _cleanBtnAnimStartTicks;
    private const double CleanBtnAnimDurationMs = 220.0;
    private const double DiskBarAnimDurationMs = 220.0;
    private const double DiskBarPostCleanDurationMs = 380.0;
    private int _cardPulseGen;
    private StackPanel? _diskAnalyzeLimitBox;
    private Button? _btnDiskLimit10, _btnDiskLimit30, _btnDiskLimitAll;
    private Border? _diskBreadcrumbBar;
    private Button? _btnDiskBack, _btnDiskOpenCurrent;
    private WrapPanel? _diskBreadcrumbPanel;
    private TextBlock? _diskAnalyzeFooterHint;
    private Button? _btnFindDuplicates;
    private Border? _diskDuplicatesBar;
    private Button? _btnDupBack, _btnDupCancel, _btnDupPickFolder;
    private TextBlock? _diskDupSummary;
    private bool _diskDuplicatesMode;
    private int _diskDupScanGen;
    private string? _diskDupRootPath;
    private DuplicateScanResult? _diskDupResult;

    private void InitClean()
    {
        PageClean.SideHidden = true;
        _selectedAnalyzeDrive = NormalizeDriveRoot(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");

        BtnScan.Click += (_, _) => Fire(ScanAsync, "Очистка");
        BtnClean.Click += (_, _) => Fire(CleanAsync, "Очистка");
        CleanLogLink.Click += (_, _) => ShowPageByName("PageLog");
        BtnDiskAnalyze.Click += (_, _) => Fire(() => AnalyzeDiskAsync(_selectedAnalyzeDrive), "Анализ диска");
        BtnDiskAnalyzeEmpty.Click += (_, _) => Fire(() => AnalyzeDiskAsync(_selectedAnalyzeDrive), "Анализ диска");
        BtnPresetSafe.Click += (_, _) => ApplyCleanPreset(c => c.Default);
        BtnPresetCaches.Click += (_, _) => ApplyCleanPreset(c => c.Default || CachePresetExtraIds.Contains(c.Id));
        BtnPresetNone.Click += (_, _) => ApplyCleanPreset(_ => false);
        BtnDiskOptimize.Click += (_, _) =>
        {
            if (_busy || _externalJobActive)
            {
                EnqueueOrRun("Оптимизация дисков", () => RunToolAsync("disks", "Оптимизирую диски…", async () =>
                {
                    (bool Ok, string Message) res = (false, "");
                    bool ran = await Busy("Оптимизирую диски…", () => res = Tools.OptimizeDisks());
                    if (!ran) return;
                    if (!res.Ok) { Warn(res.Message); SetStatus(res.Message); }
                    else SetStatus(res.Message);
                }), "clean:disks");
                return;
            }
            if (!MernoDialog(
                "Windows выберет подходящий способ для каждого встроенного диска: на SSD выполнит TRIM, на HDD упорядочит файлы.\n\n" +
                "Флешки и внешние диски не трогаются. Файлы не удаляются.\nЗаймёт от пары минут (SSD) до часа (большой HDD).",
                "Оптимизировать диски", "Запустить", "Отмена", safe: false)) return;
            Fire(() => RunToolAsync("disks", "Оптимизирую диски…", async () =>
            {
                (bool Ok, string Message) res = (false, "");
                bool ran = await Busy("Оптимизирую диски…", () => res = Tools.OptimizeDisks());
                if (!ran) return;
                if (!res.Ok) { Warn(res.Message); SetStatus(res.Message); }
                else SetStatus(res.Message);
            }), "Оптимизация дисков");
        };
        BtnDiskWinSxS.Click += (_, _) =>
        {
            if (_busy || _externalJobActive)
            {
                EnqueueOrRun("Очистка WinSxS (DISM)", () => RunToolAsync("winsxs", "Глубокая очистка WinSxS (DISM)… 5–30 минут", () => Busy("Глубокая очистка WinSxS (DISM)…", () => Cleaner.CleanWinSxS())), "clean:winsxs");
                return;
            }
            if (BlockedByWinInstall("Очистите WinSxS")) return;
            if (!MernoDialog(
                "Глубокая очистка хранилища компонентов Windows (DISM /StartComponentCleanup) удалит старые копии файлов после обновлений Windows.\n\n" +
                "Операция обычно занимает от 5 до 30 минут. Компьютером можно пользоваться, но не выключайте его до завершения.",
                "Глубокая очистка WinSxS (DISM)", "Очистить WinSxS", "Отмена", safe: true)) return;
            Fire(() => RunToolAsync("winsxs", "Глубокая очистка WinSxS (DISM)… 5–30 минут", () => Busy("Глубокая очистка WinSxS (DISM)…", () => Cleaner.CleanWinSxS())), "Очистка WinSxS");
        };
        _actionButtons.Add(BtnDiskOptimize);
        _actionButtons.Add(BtnDiskWinSxS);

        BuildDiskAnalyzeHeader();

        DiskWorkbenchGrid.SizeChanged += (_, e) => { if (e.WidthChanged) ApplyDiskWorkbenchLayout(e.NewSize.Width); };
        PageClean.ModeChanged += _ => ApplyDiskWorkbenchLayout(DiskWorkbenchGrid.ActualWidth);
        DiskStorageTopGrid.SizeChanged += (_, e) => ApplyDiskStorageTopLayout(e.NewSize.Width);
        CleanPaneHeaderGrid.SizeChanged += (_, e) => ApplyCleanPaneHeaderLayout(e.NewSize.Width);
        PageClean.IsVisibleChanged += (_, _) =>
        {
            if (!PageClean.IsVisible)
                CancelCleanBackgroundScans();
        };

        Fire(UpdateCleanDiskAsync, "Диск");
        UpdateDiskAnalyzeHeader();
    }

    private void CancelCleanBackgroundScans()
    {
        StopCleanAnimations();
        try { _diskAnalyzeCts?.Cancel(); } catch (ObjectDisposedException) { }
        CancelDiskDrillScan();
        CancelDuplicateScan();
        try { _driveBreakdownCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _windowsMeasureCts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private bool ShouldAnimateCleanUi() =>
        _settings.SmoothAnimations &&
        PageClean.IsVisible &&
        string.IsNullOrEmpty(ShotDir);

    private static double EaseOutCubic(double t)
    {
        double inv = 1.0 - Math.Clamp(t, 0.0, 1.0);
        return 1.0 - inv * inv * inv;
    }

    private void EnsureCleanAnimHook()
    {
        if (_cleanAnimHooked) return;
        _cleanAnimHooked = true;
        CompositionTarget.Rendering += OnCleanAnimRendering;
    }

    private void DetachCleanAnimHookIfIdle()
    {
        if (!_cleanAnimHooked || _barAnimActive || _cleanBtnAnimActive) return;
        _cleanAnimHooked = false;
        CompositionTarget.Rendering -= OnCleanAnimRendering;
    }

    private void StopCleanBtnAnimation()
    {
        _cleanBtnAnimActive = false;
        DetachCleanAnimHookIfIdle();
    }

    private void StopCleanAnimations()
    {
        _barAnimActive = false;
        _cleanBtnAnimActive = false;
        _postCleanBarBoostFreeBytes = 0;
        if (_cleanAnimHooked)
        {
            _cleanAnimHooked = false;
            CompositionTarget.Rendering -= OnCleanAnimRendering;
        }
        _cardPulseGen++;
        DiskStorageCard.BorderBrush = B("Line");
    }

    private void OnCleanAnimRendering(object? sender, EventArgs e)
    {
        if (!ShouldAnimateCleanUi())
        {
            if (_barAnimActive)
            {
                _barAnimActive = false;
                _barCurWin = _barTargetWin;
                _barCurApps = _barTargetApps;
                _barCurData = _barTargetData;
                _barCurClean = _barTargetClean;
                _barCurFree = _barTargetFree;
                ApplyBarShares(_barCurWin, _barCurApps, _barCurData, _barCurClean, _barCurFree, keepVisibleForTransition: false);
            }
            if (_cleanBtnAnimActive)
            {
                _cleanBtnAnimActive = false;
                _cleanBtnDisplayBytes = _cleanBtnTargetBytes;
                if (!_cleaning)
                    BtnClean.Content = _cleanBtnTargetBytes > 0 ? $"Очистить {Sh.Size(_cleanBtnTargetBytes)}" : "Очистить";
            }
            DetachCleanAnimHookIfIdle();
            return;
        }

        long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        double ticksToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        if (_barAnimActive)
        {
            double t = (nowTicks - _barAnimStartTicks) * ticksToMs / Math.Max(1.0, _barAnimDurationMs);
            if (t >= 1.0)
            {
                _barAnimActive = false;
                _barCurWin = _barTargetWin;
                _barCurApps = _barTargetApps;
                _barCurData = _barTargetData;
                _barCurClean = _barTargetClean;
                _barCurFree = _barTargetFree;
                ApplyBarShares(_barCurWin, _barCurApps, _barCurData, _barCurClean, _barCurFree, keepVisibleForTransition: false);
            }
            else
            {
                double k = EaseOutCubic(t);
                _barCurWin = _barStartWin + (_barTargetWin - _barStartWin) * k;
                _barCurApps = _barStartApps + (_barTargetApps - _barStartApps) * k;
                _barCurData = _barStartData + (_barTargetData - _barStartData) * k;
                _barCurClean = _barStartClean + (_barTargetClean - _barStartClean) * k;
                _barCurFree = _barStartFree + (_barTargetFree - _barStartFree) * k;
                ApplyBarShares(_barCurWin, _barCurApps, _barCurData, _barCurClean, _barCurFree, keepVisibleForTransition: true);
            }
        }

        if (_cleanBtnAnimActive)
        {
            if (_cleaning)
            {
                _cleanBtnAnimActive = false;
            }
            else
            {
                double t = (nowTicks - _cleanBtnAnimStartTicks) * ticksToMs / CleanBtnAnimDurationMs;
                if (t >= 1.0)
                {
                    _cleanBtnAnimActive = false;
                    _cleanBtnDisplayBytes = _cleanBtnTargetBytes;
                    BtnClean.Content = _cleanBtnTargetBytes > 0 ? $"Очистить {Sh.Size(_cleanBtnTargetBytes)}" : "Очистить";
                }
                else
                {
                    double k = EaseOutCubic(t);
                    long v = (long)Math.Round(_cleanBtnStartBytes + (_cleanBtnTargetBytes - _cleanBtnStartBytes) * k);
                    _cleanBtnDisplayBytes = Math.Max(0, v);
                    BtnClean.Content = _cleanBtnDisplayBytes > 0 ? $"Очистить {Sh.Size(_cleanBtnDisplayBytes)}" : "Очистить";
                }
            }
        }

        DetachCleanAnimHookIfIdle();
    }

    private void ApplyBarShares(double winShare, double appsShare, double dataShare, double cleanShare, double freeShare, bool keepVisibleForTransition)
    {
        DiskSegWinCol.Width = new GridLength(Math.Max(0, winShare), GridUnitType.Star);
        DiskSegAppsCol.Width = new GridLength(Math.Max(0, appsShare), GridUnitType.Star);
        DiskSegDataCol.Width = new GridLength(Math.Max(0, dataShare), GridUnitType.Star);
        DiskSegCleanCol.Width = new GridLength(Math.Max(0, cleanShare), GridUnitType.Star);
        DiskSegFreeCol.Width = new GridLength(Math.Max(0.0001, freeShare), GridUnitType.Star);

        const double visThreshold = 0.0005;
        bool firstSeg = true;
        foreach (var (seg, visible) in new[]
        {
            (DiskSegWin, winShare > visThreshold || (keepVisibleForTransition && _barTargetWin > 0)),
            (DiskSegApps, appsShare > visThreshold || (keepVisibleForTransition && _barTargetApps > 0)),
            (DiskSegData, dataShare > visThreshold || (keepVisibleForTransition && _barTargetData > 0)),
            (DiskSegClean, cleanShare > visThreshold || (keepVisibleForTransition && _barTargetClean > 0))
        })
        {
            seg.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible)
            {
                seg.CornerRadius = firstSeg ? new CornerRadius(4, 0, 0, 4) : new CornerRadius(0);
                firstSeg = false;
            }
        }
    }

    private void UpdateCleanButtonContent(long targetBytes, bool animate)
    {
        targetBytes = Math.Max(0, targetBytes);
        if (!animate || !ShouldAnimateCleanUi() || !_cleanBtnBytesInitialized || _cleanBtnDisplayBytes == targetBytes)
        {
            _cleanBtnAnimActive = false;
            _cleanBtnBytesInitialized = true;
            _cleanBtnDisplayBytes = targetBytes;
            _cleanBtnTargetBytes = targetBytes;
            BtnClean.Content = targetBytes > 0 ? $"Очистить {Sh.Size(targetBytes)}" : "Очистить";
            DetachCleanAnimHookIfIdle();
            return;
        }

        _cleanBtnStartBytes = _cleanBtnDisplayBytes;
        _cleanBtnTargetBytes = targetBytes;
        _cleanBtnAnimStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        _cleanBtnAnimActive = true;
        EnsureCleanAnimHook();
    }

    private void PulseDiskStorageCardAccent()
    {
        if (!ShouldAnimateCleanUi()) return;
        if (B("Line") is not SolidColorBrush lineBrush || B("Accent") is not SolidColorBrush accentBrush) return;

        int gen = ++_cardPulseGen;
        Color baseColor = lineBrush.Color;
        Color accentColor = accentBrush.Color;
        var brush = new SolidColorBrush(baseColor);
        DiskStorageCard.BorderBrush = brush;

        var anim = new ColorAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(720) };
        anim.KeyFrames.Add(new EasingColorKeyFrame(baseColor, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new EasingColorKeyFrame(accentColor, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(130)), new CubicEase { EasingMode = EasingMode.EaseOut }));
        anim.KeyFrames.Add(new EasingColorKeyFrame(baseColor, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(720)), new CubicEase { EasingMode = EasingMode.EaseInOut }));
        anim.Completed += (_, _) =>
        {
            if (gen == _cardPulseGen)
                DiskStorageCard.BorderBrush = B("Line");
        };
        brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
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
                DiskSplitter.Visibility = Visibility.Collapsed;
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
                DiskSplitter.Visibility = Visibility.Visible;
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

    private void BuildDiskAnalyzeHeader()
    {
        BtnDiskAnalyze.ToolTip = "Просканировать выбранный диск и найти самые крупные папки";

        if (BtnDiskAnalyze.Parent is not DockPanel oldHeaderDock || oldHeaderDock.Parent is not Border headerBorder)
            return;

        _btnDiskLimit10 = MakeDiskLimitButton("Топ 10", DiskAnalyzeLimitMode.Top10, "Показать 10 самых крупных папок");
        _btnDiskLimit30 = MakeDiskLimitButton("Топ 30", DiskAnalyzeLimitMode.Top30, "Показать 30 самых крупных папок");
        _btnDiskLimitAll = MakeDiskLimitButton("Все", DiskAnalyzeLimitMode.All, "Показать все найденные папки");
        _btnFindDuplicates = new Button
        {
            Style = (Style)FindResource("Ghost"),
            Content = "Дубликаты",
            FontSize = 11.5,
            Padding = new Thickness(8, 3, 8, 3),
            MinHeight = 26,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Найти одинаковые файлы в выбранной папке (без автоматического удаления)"
        };
        _btnFindDuplicates.Click += (_, _) => PickAndScanDuplicates();

        _diskAnalyzeLimitBox = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(10, 0, 0, 0)
        };
        _btnDiskLimit10.Margin = new Thickness(0, 0, 4, 0);
        _btnDiskLimit30.Margin = new Thickness(0, 0, 4, 0);
        _diskAnalyzeLimitBox.Children.Add(_btnDiskLimit10);
        _diskAnalyzeLimitBox.Children.Add(_btnDiskLimit30);
        _diskAnalyzeLimitBox.Children.Add(_btnDiskLimitAll);
        _diskAnalyzeLimitBox.Children.Add(_btnFindDuplicates);

        oldHeaderDock.Children.Clear();

        var headerGrid = new Grid();
        headerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        headerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetRow(DiskAnalyzeTitle, 0);
        Grid.SetColumn(DiskAnalyzeTitle, 0);
        Grid.SetRow(_diskAnalyzeLimitBox, 0);
        Grid.SetColumn(_diskAnalyzeLimitBox, 1);
        Grid.SetRow(BtnDiskAnalyze, 0);
        Grid.SetColumn(BtnDiskAnalyze, 2);

        headerGrid.Children.Add(DiskAnalyzeTitle);
        headerGrid.Children.Add(_diskAnalyzeLimitBox);
        headerGrid.Children.Add(BtnDiskAnalyze);
        headerBorder.Child = headerGrid;

        headerGrid.SizeChanged += (_, e) => ApplyDiskAnalyzeHeaderLayout(e.NewSize.Width);
        UpdateDiskLimitButtons();
        DiskAnalyzeFooterRight.Text = GetDiskLimitShortLabel();

        if (DiskAnalyzeFooterRight.Parent is DockPanel footerDock)
        {
            _diskAnalyzeFooterHint = footerDock.Children.OfType<TextBlock>()
                .FirstOrDefault(tb => !ReferenceEquals(tb, DiskAnalyzeFooterRight));
            if (_diskAnalyzeFooterHint != null)
                _diskAnalyzeFooterHint.Text = "Нажмите на папку для просмотра внутри · Иконка справа — Проводник";
        }

        BuildDiskBreadcrumbBar();
    }

    private void BuildDiskBreadcrumbBar()
    {
        if (DiskAnalyzeScroll.Parent is not Grid contentGrid || _diskBreadcrumbBar != null)
            return;

        if (contentGrid.RowDefinitions.Count == 0)
        {
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            foreach (UIElement child in contentGrid.Children)
                Grid.SetRow(child, 1);
        }

        var backIcon = new TextBlock
        {
            Text = "\uE72B",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 5, 0)
        };
        var backLabel = new TextBlock
        {
            Text = "Назад",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        var backContent = new StackPanel { Orientation = Orientation.Horizontal };
        backContent.Children.Add(backIcon);
        backContent.Children.Add(backLabel);

        _btnDiskBack = new Button
        {
            Style = (Style)FindResource("GhostCompact"),
            Content = backContent,
            MinHeight = 24,
            Padding = new Thickness(7, 2, 8, 2),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = "Вернуться на уровень выше"
        };
        _btnDiskBack.Click += (_, _) => NavigateDiskBack();

        _diskBreadcrumbPanel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        _btnDiskOpenCurrent = new Button
        {
            Style = (Style)FindResource("GhostCompact"),
            Content = new TextBlock
            {
                Text = "\uE8A7",
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            },
            Width = 26,
            Height = 24,
            MinHeight = 24,
            Padding = new Thickness(0),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = "Открыть текущую папку в Проводнике"
        };
        _btnDiskOpenCurrent.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_diskCurrentFolderPath))
                Sh.Open(_diskCurrentFolderPath);
        };

        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(_btnDiskBack, 0);
        Grid.SetColumn(_diskBreadcrumbPanel, 1);
        Grid.SetColumn(_btnDiskOpenCurrent, 2);

        barGrid.Children.Add(_btnDiskBack);
        barGrid.Children.Add(_diskBreadcrumbPanel);
        barGrid.Children.Add(_btnDiskOpenCurrent);

        _diskBreadcrumbBar = new Border
        {
            Background = B("Side"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 7, 12, 7),
            Visibility = Visibility.Collapsed,
            SnapsToDevicePixels = true,
            Child = barGrid
        };
        Grid.SetRow(_diskBreadcrumbBar, 0);
        contentGrid.Children.Add(_diskBreadcrumbBar);

        BuildDiskDuplicatesBar(contentGrid);
    }

    private void BuildDiskDuplicatesBar(Grid contentGrid)
    {
        if (_diskDuplicatesBar != null) return;

        var backContent = new StackPanel { Orientation = Orientation.Horizontal };
        backContent.Children.Add(new TextBlock
        {
            Text = "\uE72B",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 5, 0)
        });
        backContent.Children.Add(new TextBlock
        {
            Text = "К папкам",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        _btnDupBack = new Button
        {
            Style = (Style)FindResource("GhostCompact"),
            Content = backContent,
            MinHeight = 24,
            Padding = new Thickness(7, 2, 8, 2),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Вернуться к списку папок"
        };
        _btnDupBack.Click += (_, _) => ExitDuplicatesMode();

        _diskDupSummary = new TextBlock
        {
            FontSize = 12,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _btnDupCancel = new Button
        {
            Style = (Style)FindResource("GhostCompact"),
            Content = "Отмена",
            FontSize = 12,
            MinHeight = 24,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        _btnDupCancel.Click += (_, _) => CancelDuplicateScan();

        _btnDupPickFolder = new Button
        {
            Style = (Style)FindResource("GhostCompact"),
            Content = "Выбрать папку",
            FontSize = 12,
            MinHeight = 24,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Выбрать другую папку для поиска дубликатов"
        };
        _btnDupPickFolder.Click += (_, _) => PickAndScanDuplicates();

        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(_btnDupBack, 0);
        Grid.SetColumn(_diskDupSummary, 1);
        Grid.SetColumn(_btnDupCancel, 2);
        Grid.SetColumn(_btnDupPickFolder, 3);

        barGrid.Children.Add(_btnDupBack);
        barGrid.Children.Add(_diskDupSummary);
        barGrid.Children.Add(_btnDupCancel);
        barGrid.Children.Add(_btnDupPickFolder);

        _diskDuplicatesBar = new Border
        {
            Background = B("Side"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 7, 12, 7),
            Visibility = Visibility.Collapsed,
            SnapsToDevicePixels = true,
            Child = barGrid
        };
        Grid.SetRow(_diskDuplicatesBar, 0);
        contentGrid.Children.Add(_diskDuplicatesBar);
    }

    private void CancelDuplicateScan()
    {
        CancellationTokenSource? cts = _diskDupCts;
        _diskDupCts = null;
        if (cts == null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void PickAndScanDuplicates()
    {
        string initialDir = !string.IsNullOrEmpty(_diskDupRootPath) && Directory.Exists(_diskDupRootPath)
            ? _diskDupRootPath
            : !string.IsNullOrEmpty(_diskCurrentFolderPath) && Directory.Exists(_diskCurrentFolderPath)
                ? _diskCurrentFolderPath
                : _selectedAnalyzeDrive;

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Выберите папку для поиска дубликатов",
            InitialDirectory = Directory.Exists(initialDir) ? initialDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return;

        Fire(() => ScanDuplicatesAsync(dialog.FolderName), "Поиск дубликатов");
    }

    private void ExitDuplicatesMode()
    {
        CancelDuplicateScan();
        _diskDuplicatesMode = false;
        _diskDupScanGen++;
        if (_diskDuplicatesBar != null)
            _diskDuplicatesBar.Visibility = Visibility.Collapsed;
        if (_btnDupCancel != null)
            _btnDupCancel.Visibility = Visibility.Collapsed;
        if (_diskAnalyzeFooterHint != null)
            _diskAnalyzeFooterHint.Text = "Нажмите на папку для просмотра внутри · Иконка справа: Проводник";

        if (!string.IsNullOrEmpty(_diskCurrentFolderPath) && _diskDrillCache.TryGetValue(_diskCurrentFolderPath, out var cachedDrill))
        {
            RenderDiskDrillContents(_diskCurrentFolderPath, cachedDrill);
        }
        else if (_diskAnalyzeCache.TryGetValue(_selectedAnalyzeDrive, out var cachedRoot))
        {
            RenderDiskAnalyzeResults(_selectedAnalyzeDrive, cachedRoot);
        }
        else
        {
            SetDiskRootModeChrome(isRoot: true);
            string letter = string.IsNullOrEmpty(_selectedAnalyzeDrive) ? "C:" : _selectedAnalyzeDrive.TrimEnd('\\');
            DiskAnalyzeStatus.Text = $"Нажмите «Просканировать», чтобы увидеть самые крупные папки на диске {letter}.";
            BtnDiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeProgress.Visibility = Visibility.Collapsed;
            DiskAnalyzeList.Children.Clear();
            DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
            DiskAnalyzeFooterRight.Text = GetDiskLimitShortLabel();
        }
    }

    private async Task ScanDuplicatesAsync(string folderPath)
    {
        _diskAnalyzeCts?.Cancel();
        CancelDiskDrillScan();
        CancelDuplicateScan();

        int scanGen = ++_diskDupScanGen;
        _diskDuplicatesMode = true;
        _diskDupRootPath = folderPath;
        _diskDupResult = null;

        SetDiskRootModeChrome(isRoot: false);
        if (_diskBreadcrumbBar != null)
            _diskBreadcrumbBar.Visibility = Visibility.Collapsed;
        if (_diskAnalyzeLimitBox != null)
            _diskAnalyzeLimitBox.Visibility = Visibility.Collapsed;
        if (_diskDuplicatesBar != null)
            _diskDuplicatesBar.Visibility = Visibility.Visible;
        if (_btnDupCancel != null)
            _btnDupCancel.Visibility = Visibility.Visible;
        if (_btnDupPickFolder != null)
            _btnDupPickFolder.IsEnabled = false;
        if (_diskDupSummary != null)
            _diskDupSummary.Text = $"Папка: {GetFolderDisplayName(folderPath)} · сканирование…";
        if (_diskAnalyzeFooterHint != null)
            _diskAnalyzeFooterHint.Text = "Автоудаления нет: каждый файл удаляется только вручную в Корзину";

        DiskAnalyzeList.Children.Clear();
        DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
        BtnDiskAnalyzeEmpty.Visibility = Visibility.Collapsed;
        DiskAnalyzeStatus.Text = $"Ищу дубликаты в папке «{GetFolderDisplayName(folderPath)}»…";
        DiskAnalyzeEmpty.Visibility = Visibility.Visible;
        DiskAnalyzeProgress.Visibility = Visibility.Visible;
        DiskAnalyzeFooterRight.Text = "Сканирую…";

        var cts = new CancellationTokenSource();
        _diskDupCts = cts;
        var progress = new Progress<string>(msg =>
        {
            if (_diskDupScanGen == scanGen && _diskDuplicatesMode)
                DiskAnalyzeStatus.Text = msg;
        });

        try
        {
            DuplicateScanResult result = await Task.Run(
                () => DiskAnalyzer.FindDuplicates(folderPath, cts.Token, progress),
                cts.Token);

            if (cts.IsCancellationRequested || _diskDupScanGen != scanGen || !_diskDuplicatesMode)
                return;

            _diskDupResult = result;
            RenderDuplicateResults(result);
        }
        catch (OperationCanceledException)
        {
            if (_diskDupScanGen == scanGen && _diskDuplicatesMode)
            {
                DiskAnalyzeStatus.Text = "Поиск дубликатов отменён.";
                DiskAnalyzeEmpty.Visibility = Visibility.Visible;
                DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
                DiskAnalyzeFooterRight.Text = "Отменено";
                if (_diskDupSummary != null)
                    _diskDupSummary.Text = $"Папка: {GetFolderDisplayName(folderPath)} · отменено";
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Поиск дубликатов: " + ex.Message);
            if (_diskDupScanGen == scanGen && _diskDuplicatesMode)
            {
                DiskAnalyzeStatus.Text = "Не удалось просканировать папку на дубликаты.";
                DiskAnalyzeEmpty.Visibility = Visibility.Visible;
                DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
                DiskAnalyzeFooterRight.Text = "Ошибка";
            }
        }
        finally
        {
            if (ReferenceEquals(_diskDupCts, cts))
                _diskDupCts = null;
            cts.Dispose();
            if (_diskDupScanGen == scanGen)
            {
                DiskAnalyzeProgress.Visibility = Visibility.Collapsed;
                if (_btnDupCancel != null)
                    _btnDupCancel.Visibility = Visibility.Collapsed;
                if (_btnDupPickFolder != null)
                    _btnDupPickFolder.IsEnabled = true;
            }
        }
    }

    private void RenderDuplicateResults(DuplicateScanResult result)
    {
        DiskAnalyzeList.Children.Clear();
        DiskAnalyzeScroll.ScrollToTop();
        DiskAnalyzeProgress.Visibility = Visibility.Collapsed;

        string folderName = GetFolderDisplayName(result.RootPath);
        string skippedNote = result.SkippedFilesCount > 0
            ? $" · пропущено: {result.SkippedFilesCount}"
            : "";

        if (result.Groups.Count == 0)
        {
            DiskAnalyzeStatus.Text = $"В папке «{folderName}» дубликаты не найдены (проверено файлов: {result.ScannedFilesCount}{skippedNote}).";
            DiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
            DiskAnalyzeFooterRight.Text = "Дубликатов нет";
            if (_diskDupSummary != null)
                _diskDupSummary.Text = $"Папка: {folderName} · дубликатов не найдено";
            return;
        }

        DiskAnalyzeEmpty.Visibility = Visibility.Collapsed;
        DiskAnalyzeScroll.Visibility = Visibility.Visible;

        long totalReclaimable = result.TotalReclaimableBytes;
        if (_diskDupSummary != null)
        {
            _diskDupSummary.Text = $"Групп: {result.Groups.Count} · можно освободить {Sh.Size(totalReclaimable)}{skippedNote}";
            _diskDupSummary.ToolTip = result.RootPath;
        }
        DiskAnalyzeFooterRight.Text = $"{result.Groups.Count} {Plural(result.Groups.Count, "группа", "группы", "групп")} · {Sh.Size(totalReclaimable)}";

        for (int i = 0; i < result.Groups.Count; i++)
        {
            DuplicateFileGroup group = result.Groups[i];
            DiskAnalyzeList.Children.Add(CreateDuplicateGroupCard(result.RootPath, group, i, isLastGroup: i == result.Groups.Count - 1));
        }
    }

    private UIElement CreateDuplicateGroupCard(string rootPath, DuplicateFileGroup group, int index, bool isLastGroup)
    {
        var cardStack = new StackPanel();
        string shortHash = group.Sha256Hex.Length >= 8 ? group.Sha256Hex[..8] : group.Sha256Hex;

        var header = new Border
        {
            Background = B("Side"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, index == 0 ? 0 : 1, 0, 1),
            Padding = new Thickness(14, 7, 14, 7),
            SnapsToDevicePixels = true
        };
        var headerDock = new DockPanel();
        var rightTb = new TextBlock
        {
            Text = $"Можно освободить: {Sh.Size(group.ReclaimableBytes)}",
            FontFamily = MonoFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Warn"),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(rightTb, Dock.Right);

        var leftTb = new TextBlock
        {
            Text = $"{group.FilePaths.Count} {Plural(group.FilePaths.Count, "копия", "копии", "копий")} · {Sh.Size(group.FileSize)} · SHA-256: {shortHash}",
            FontFamily = MonoFont,
            FontSize = 11.5,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"Полный SHA-256: {group.Sha256Hex}"
        };
        headerDock.Children.Add(rightTb);
        headerDock.Children.Add(leftTb);
        header.Child = headerDock;
        cardStack.Children.Add(header);

        for (int i = 0; i < group.FilePaths.Count; i++)
        {
            string filePath = group.FilePaths[i];
            bool isLastRow = i == group.FilePaths.Count - 1 && isLastGroup;
            cardStack.Children.Add(CreateDuplicateFileRow(rootPath, group, filePath, isLastRow));
        }

        return cardStack;
    }

    private Border CreateDuplicateFileRow(string rootPath, DuplicateFileGroup group, string filePath, bool isLast)
    {
        var row = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 0, 0, isLast ? 0 : 1),
            Padding = new Thickness(14, 8, 12, 8),
            ToolTip = filePath,
            SnapsToDevicePixels = true
        };
        row.MouseEnter += (_, _) => row.Background = B("CardHover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        textStack.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(filePath),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        textStack.Children.Add(new TextBlock
        {
            Text = FormatRelativePath(Path.GetDirectoryName(filePath) ?? filePath, rootPath.TrimEnd('\\') + "\\", filePath),
            FontSize = 11,
            Foreground = B("Sub"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var btnOpen = new Button
        {
            Style = (Style)FindResource("GhostCompact"),
            Content = new TextBlock
            {
                Text = "\uE8A7",
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            },
            Width = 28,
            Height = 26,
            MinHeight = 26,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Открыть в Проводнике"
        };
        btnOpen.Click += (_, _) => ProcessManager.OpenFileLocation(filePath);

        var btnDelete = new Button
        {
            Style = (Style)FindResource("GhostCompact"),
            Content = "В корзину",
            FontSize = 11.5,
            MinHeight = 26,
            Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Переместить этот файл в Корзину после подтверждения"
        };
        btnDelete.Click += (_, _) => DeleteDuplicateFileWithConfirmation(group, filePath);

        Grid.SetColumn(textStack, 0);
        Grid.SetColumn(btnOpen, 1);
        Grid.SetColumn(btnDelete, 2);
        g.Children.Add(textStack);
        g.Children.Add(btnOpen);
        g.Children.Add(btnDelete);
        row.Child = g;
        return row;
    }

    private void DeleteDuplicateFileWithConfirmation(DuplicateFileGroup group, string filePath)
    {
        if (!MernoDialog(
            $"Переместить этот файл в Корзину?\n\n{filePath}\nРазмер: {Sh.Size(group.FileSize)}\n\nДругие копии в группе останутся на месте.",
            "Удаление дубликата", "В корзину", "Отмена", safe: true))
        {
            return;
        }

        if (!DiskAnalyzer.MoveFileToRecycleBin(filePath))
        {
            Warn($"Не удалось переместить файл в Корзину: {filePath}");
            SetStatus("Не удалось переместить файл в Корзину");
            return;
        }

        Log.Ok($"Дубликат перемещён в Корзину: {filePath}");
        SetStatus($"Перемещено в Корзину: {Path.GetFileName(filePath)}");

        if (_diskDupResult != null)
        {
            var updatedGroups = new List<DuplicateFileGroup>(_diskDupResult.Groups.Count);
            foreach (var g in _diskDupResult.Groups)
            {
                if (!string.Equals(g.Sha256Hex, group.Sha256Hex, StringComparison.Ordinal) || g.FileSize != group.FileSize)
                {
                    updatedGroups.Add(g);
                    continue;
                }

                var remaining = g.FilePaths
                    .Where(p => !string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (remaining.Count > 1)
                    updatedGroups.Add(g with { FilePaths = remaining });
            }

            _diskDupResult = _diskDupResult with { Groups = updatedGroups };
            RenderDuplicateResults(_diskDupResult);
        }
    }

    private Button MakeDiskLimitButton(string text, DiskAnalyzeLimitMode mode, string tooltip)
    {
        var btn = new Button
        {
            Content = text,
            FontSize = 11.5,
            Padding = new Thickness(7, 3, 7, 3),
            MinHeight = 26,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = tooltip
        };
        btn.Click += (_, _) => SetDiskAnalyzeLimit(mode);
        return btn;
    }

    private void ApplyDiskAnalyzeHeaderLayout(double width)
    {
        if (width <= 0 || _diskAnalyzeLimitBox == null) return;
        bool stacked = width < 455;
        if (_diskAnalyzeHeaderStacked == stacked) return;
        _diskAnalyzeHeaderStacked = stacked;

        if (stacked)
        {
            Grid.SetRow(_diskAnalyzeLimitBox, 1);
            Grid.SetColumn(_diskAnalyzeLimitBox, 0);
            Grid.SetColumnSpan(_diskAnalyzeLimitBox, 3);
            _diskAnalyzeLimitBox.HorizontalAlignment = HorizontalAlignment.Left;
            _diskAnalyzeLimitBox.Margin = new Thickness(0, 8, 0, 0);
        }
        else
        {
            Grid.SetRow(_diskAnalyzeLimitBox, 0);
            Grid.SetColumn(_diskAnalyzeLimitBox, 1);
            Grid.SetColumnSpan(_diskAnalyzeLimitBox, 1);
            _diskAnalyzeLimitBox.HorizontalAlignment = HorizontalAlignment.Right;
            _diskAnalyzeLimitBox.Margin = new Thickness(10, 0, 0, 0);
        }
    }

    private void SetDiskAnalyzeLimit(DiskAnalyzeLimitMode mode)
    {
        if (_diskAnalyzeLimit == mode) return;
        _diskAnalyzeLimit = mode;
        _diskAnalyzeAllRenderCap = DiskAnalyzeChunkSize;
        _diskAnalyzeIncludeTiny = false;
        UpdateDiskLimitButtons();

        if (!IsAtDriveRoot()) return;

        if (_diskAnalyzeCache.TryGetValue(_selectedAnalyzeDrive, out var cached))
            RenderDiskAnalyzeResults(_selectedAnalyzeDrive, cached);
        else
            DiskAnalyzeFooterRight.Text = GetDiskLimitShortLabel();
    }

    private void UpdateDiskLimitButtons()
    {
        if (_btnDiskLimit10 == null || _btnDiskLimit30 == null || _btnDiskLimitAll == null) return;
        _btnDiskLimit10.Style = (Style)FindResource(_diskAnalyzeLimit == DiskAnalyzeLimitMode.Top10 ? "Outline" : "Ghost");
        _btnDiskLimit30.Style = (Style)FindResource(_diskAnalyzeLimit == DiskAnalyzeLimitMode.Top30 ? "Outline" : "Ghost");
        _btnDiskLimitAll.Style = (Style)FindResource(_diskAnalyzeLimit == DiskAnalyzeLimitMode.All ? "Outline" : "Ghost");
    }

    private string GetDiskLimitShortLabel() => _diskAnalyzeLimit switch
    {
        DiskAnalyzeLimitMode.Top10 => "Топ 10",
        DiskAnalyzeLimitMode.Top30 => "Топ 30",
        _ => "Все"
    };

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
        try { _driveBreakdownCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _windowsMeasureCts?.Cancel(); } catch (ObjectDisposedException) { }
        CancelDiskDrillScan();
        CancelDuplicateScan();
        _diskDuplicatesMode = false;
        _diskDupScanGen++;
        if (_diskDuplicatesBar != null)
            _diskDuplicatesBar.Visibility = Visibility.Collapsed;
        _diskCurrentFolderPath = null;
        _diskDrillRenderCap = DiskDrillChunkSize;
        ClearDiskSubfolderStateForDrive(root);
        SetDiskRootModeChrome(isRoot: true);
        var cts = new CancellationTokenSource();
        _diskAnalyzeCts = cts;
        _diskAnalyzing = true;
        _diskAnalyzeRenderGen++;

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
            var (items, rootDirectBytes) = await Task.Run(() =>
            {
                List<DiskFolderInfo> folders = DiskAnalyzer.ScanFolders(root, cts.Token);
                long directBytes = DiskAnalyzer.MeasureDirectFiles(root, cts.Token);
                return (folders, directBytes);
            }, cts.Token);
            if (cts.IsCancellationRequested || _diskAnalyzeCts != cts) return;
            Log.Skip($"Анализ диска {root}: найдено {items.Count} папок за {sw.ElapsedMilliseconds} мс");
            _diskAnalyzeCache[root] = items;
            _diskRootDirectFilesCache[root] = rootDirectBytes;
            _diskAnalyzeAllRenderCap = DiskAnalyzeChunkSize;
            _diskAnalyzeIncludeTiny = false;
            RenderDiskAnalyzeResults(root, items);
        }
        catch (OperationCanceledException)
        {
            // Отменили переключением на другой диск или уходом со страницы — возвращаем кэш или подсказку.
            if (_diskAnalyzeCts == cts)
            {
                if (_diskAnalyzeCache.TryGetValue(_selectedAnalyzeDrive, out var cached))
                {
                    RenderDiskAnalyzeResults(_selectedAnalyzeDrive, cached);
                }
                else
                {
                    string curLetter = string.IsNullOrEmpty(_selectedAnalyzeDrive) ? letter : _selectedAnalyzeDrive.TrimEnd('\\');
                    DiskAnalyzeStatus.Text = $"Нажмите «Просканировать», чтобы увидеть самые крупные папки на диске {curLetter}.";
                    BtnDiskAnalyzeEmpty.Visibility = Visibility.Visible;
                    DiskAnalyzeEmpty.Visibility = Visibility.Visible;
                    DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
                }
            }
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

        CancelDiskDrillScan();
        CancelDuplicateScan();
        _diskDuplicatesMode = false;
        _diskDupScanGen++;
        if (_diskDuplicatesBar != null)
            _diskDuplicatesBar.Visibility = Visibility.Collapsed;
        _diskCurrentFolderPath = null;
        _diskAnalyzeAllRenderCap = DiskAnalyzeChunkSize;
        _diskDrillRenderCap = DiskDrillChunkSize;
        _diskAnalyzeIncludeTiny = false;
        SetDiskRootModeChrome(isRoot: true);

        if (_diskAnalyzeCache.TryGetValue(root, out var cached))
        {
            BtnDiskAnalyze.Content = "Пересканировать ↻";
            RenderDiskAnalyzeResults(root, cached);
        }
        else
        {
            _diskAnalyzeRenderGen++;
            string letter = root.TrimEnd('\\');
            BtnDiskAnalyze.Content = "Просканировать";
            DiskAnalyzeStatus.Text = $"Нажмите «Просканировать», чтобы увидеть самые крупные папки на диске {letter}.";
            BtnDiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeList.Children.Clear();
            DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
            DiskAnalyzeFooterRight.Text = GetDiskLimitShortLabel();
        }
    }

    private void UpdateDiskAnalyzeHeader()
    {
        string letter = string.IsNullOrEmpty(_selectedAnalyzeDrive) ? "C:" : _selectedAnalyzeDrive.TrimEnd('\\');
        DiskAnalyzeTitle.Text = $"ТЯЖЁЛЫЕ ПАПКИ НА {letter}";
    }

    private void CancelDiskDrillScan()
    {
        CancellationTokenSource? cts = _diskDrillCts;
        _diskDrillCts = null;
        if (cts == null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void ClearDiskSubfolderStateForDrive(string driveRoot)
    {
        foreach (string path in _diskDrillCache.Keys.Where(p => p.StartsWith(driveRoot, StringComparison.OrdinalIgnoreCase)).ToList())
            _diskDrillCache.Remove(path);
        _diskRootDirectFilesCache.Remove(driveRoot);
    }

    private bool IsAtDriveRoot() =>
        string.IsNullOrEmpty(_diskCurrentFolderPath) ||
        string.Equals(NormalizeFolderPath(_diskCurrentFolderPath), NormalizeDriveRoot(_selectedAnalyzeDrive), StringComparison.OrdinalIgnoreCase);

    private void SetDiskRootModeChrome(bool isRoot)
    {
        if (_diskBreadcrumbBar != null)
            _diskBreadcrumbBar.Visibility = isRoot ? Visibility.Collapsed : Visibility.Visible;
        if (_diskAnalyzeLimitBox != null)
            _diskAnalyzeLimitBox.Visibility = isRoot ? Visibility.Visible : Visibility.Collapsed;
    }

    private List<DiskFolderInfo> GetFilteredDiskFolders(List<DiskFolderInfo> allItems, out int hiddenTinyCount)
    {
        hiddenTinyCount = 0;
        if (_diskAnalyzeLimit == DiskAnalyzeLimitMode.Top10)
            return allItems.Take(10).ToList();
        if (_diskAnalyzeLimit == DiskAnalyzeLimitMode.Top30)
            return allItems.Take(30).ToList();

        if (_diskAnalyzeIncludeTiny || allItems.Count <= 30)
            return allItems;

        var filtered = new List<DiskFolderInfo>(allItems.Count);
        for (int i = 0; i < allItems.Count; i++)
        {
            var item = allItems[i];
            if (i < 30 || item.Bytes >= DiskAnalyzeNoiseThresholdBytes)
                filtered.Add(item);
            else
                hiddenTinyCount++;
        }
        return filtered;
    }

    private void RenderDiskAnalyzeResults(string root, List<DiskFolderInfo> allItems)
    {
        int renderGen = ++_diskAnalyzeRenderGen;
        CancelDiskDrillScan();
        _diskCurrentFolderPath = null;
        SetDiskRootModeChrome(isRoot: true);

        string letter = root.TrimEnd('\\');
        long rootDirectBytes = _diskRootDirectFilesCache.TryGetValue(root, out long directBytes) ? directBytes : 0;
        DiskAnalyzeList.Children.Clear();
        DiskAnalyzeScroll.ScrollToTop();

        if (allItems.Count == 0 && rootDirectBytes <= 0)
        {
            DiskAnalyzeStatus.Text = $"На диске {letter} крупных папок не найдено.";
            BtnDiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
            DiskAnalyzeFooterRight.Text = GetDiskLimitShortLabel();
            return;
        }

        if (allItems.Count == 0)
        {
            DiskAnalyzeEmpty.Visibility = Visibility.Collapsed;
            DiskAnalyzeScroll.Visibility = Visibility.Visible;
            BtnDiskAnalyze.Content = "Пересканировать ↻";
            DiskAnalyzeList.Children.Add(CreateDiskDirectFilesRow(root, rootDirectBytes, rootDirectBytes, isLast: true));
            DiskAnalyzeStatus.Text = $"Файлы в корне диска {letter} ({Sh.Size(rootDirectBytes)})";
            DiskAnalyzeFooterRight.Text = $"Только файлы · {Sh.Size(rootDirectBytes)}";
            return;
        }

        List<DiskFolderInfo> filtered = GetFilteredDiskFolders(allItems, out int hiddenTinyCount);
        int cap = _diskAnalyzeLimit == DiskAnalyzeLimitMode.All ? _diskAnalyzeAllRenderCap : filtered.Count;
        int renderCount = Math.Min(cap, filtered.Count);
        long maxBytes = Math.Max(1, Math.Max(allItems[0].Bytes, rootDirectBytes));
        long shownSum = filtered.Take(renderCount).Sum(x => x.Bytes);

        DiskAnalyzeEmpty.Visibility = Visibility.Collapsed;
        DiskAnalyzeScroll.Visibility = Visibility.Visible;
        BtnDiskAnalyze.Content = "Пересканировать ↻";

        if (_diskAnalyzeLimit == DiskAnalyzeLimitMode.All)
        {
            DiskAnalyzeStatus.Text = $"Все папки на диске {letter}: {filtered.Count} ({Sh.Size(filtered.Sum(x => x.Bytes))})";
            DiskAnalyzeFooterRight.Text = renderCount < filtered.Count
                ? $"Показано {renderCount} из {filtered.Count} · {Sh.Size(shownSum)}"
                : hiddenTinyCount > 0
                    ? $"Показано {renderCount} (≥ 10 МБ) · {Sh.Size(shownSum)}"
                    : $"Все {renderCount} · {Sh.Size(shownSum)}";
        }
        else
        {
            DiskAnalyzeStatus.Text = $"Топ-{renderCount} папок на диске {letter} ({Sh.Size(shownSum)})";
            DiskAnalyzeFooterRight.Text = $"Топ {renderCount} · {Sh.Size(shownSum)}";
        }

        bool hasMoreFooter = renderCount < filtered.Count || hiddenTinyCount > 0;
        if (rootDirectBytes > 0)
            DiskAnalyzeList.Children.Add(CreateDiskDirectFilesRow(root, rootDirectBytes, maxBytes, isLast: renderCount == 0 && !hasMoreFooter));

        for (int i = 0; i < renderCount; i++)
        {
            bool isLastRow = i == renderCount - 1 && !hasMoreFooter;
            DiskFolderInfo folder = filtered[i];
            string relPath = FormatRelativePath(folder.Path, root, folder.Label);
            string displayPath = string.IsNullOrEmpty(relPath) ? folder.Label : relPath;
            DiskAnalyzeList.Children.Add(CreateDiskFolderRow(folder, displayPath, i, maxBytes, isLastRow));
        }

        if (hasMoreFooter)
            DiskAnalyzeList.Children.Add(CreateDiskAnalyzeMoreFooter(root, allItems, filtered, renderCount, hiddenTinyCount, maxBytes, renderGen));
    }

    private Border CreateDiskAnalyzeMoreFooter(
        string root,
        List<DiskFolderInfo> allItems,
        List<DiskFolderInfo> filtered,
        int renderedCount,
        int hiddenTinyCount,
        long maxBytes,
        int renderGen)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var wrap = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(16, 10, 16, 10),
            Child = panel
        };

        int remaining = filtered.Count - renderedCount;
        if (remaining > 0)
        {
            int nextBatch = Math.Min(DiskAnalyzeChunkSize, remaining);
            var btnMore = new Button
            {
                Content = $"Показать ещё {nextBatch} (осталось {remaining})",
                Style = (Style)FindResource("Ghost"),
                FontSize = 12,
                MinHeight = 28,
                Padding = new Thickness(12, 4, 12, 4)
            };
            btnMore.Click += (_, _) =>
            {
                if (_diskAnalyzeRenderGen != renderGen) return;
                AppendDiskAnalyzeChunk(wrap, root, allItems, filtered, renderedCount, hiddenTinyCount, maxBytes, renderGen);
            };
            panel.Children.Add(btnMore);
        }

        if (hiddenTinyCount > 0)
        {
            var btnTiny = new Button
            {
                Content = $"Показать мелкие (< 10 МБ: {hiddenTinyCount})",
                Style = (Style)FindResource("Link"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = remaining > 0 ? new Thickness(12, 0, 0, 0) : new Thickness(0)
            };
            btnTiny.Click += (_, _) =>
            {
                _diskAnalyzeIncludeTiny = true;
                RenderDiskAnalyzeResults(root, allItems);
            };
            panel.Children.Add(btnTiny);
        }

        return wrap;
    }

    private void AppendDiskAnalyzeChunk(
        Border oldFooter,
        string root,
        List<DiskFolderInfo> allItems,
        List<DiskFolderInfo> filtered,
        int oldCount,
        int hiddenTinyCount,
        long maxBytes,
        int renderGen)
    {
        DiskAnalyzeList.Children.Remove(oldFooter);

        if (DiskAnalyzeList.Children.Count > 0 && DiskAnalyzeList.Children[^1] is Border lastBlock)
            lastBlock.BorderThickness = new Thickness(0, 0, 0, 1);

        _diskAnalyzeAllRenderCap = Math.Min(filtered.Count, oldCount + DiskAnalyzeChunkSize);
        int newCount = Math.Min(_diskAnalyzeAllRenderCap, filtered.Count);
        bool hasMoreFooter = newCount < filtered.Count || hiddenTinyCount > 0;

        for (int i = oldCount; i < newCount; i++)
        {
            bool isLastRow = i == newCount - 1 && !hasMoreFooter;
            DiskFolderInfo folder = filtered[i];
            string relPath = FormatRelativePath(folder.Path, root, folder.Label);
            string displayPath = string.IsNullOrEmpty(relPath) ? folder.Label : relPath;
            DiskAnalyzeList.Children.Add(CreateDiskFolderRow(folder, displayPath, i, maxBytes, isLastRow));
        }

        if (hasMoreFooter)
            DiskAnalyzeList.Children.Add(CreateDiskAnalyzeMoreFooter(root, allItems, filtered, newCount, hiddenTinyCount, maxBytes, renderGen));

        long shownSum = filtered.Take(newCount).Sum(x => x.Bytes);
        DiskAnalyzeFooterRight.Text = newCount < filtered.Count
            ? $"Показано {newCount} из {filtered.Count} · {Sh.Size(shownSum)}"
            : hiddenTinyCount > 0
                ? $"Показано {newCount} (≥ 10 МБ) · {Sh.Size(shownSum)}"
                : $"Все {newCount} · {Sh.Size(shownSum)}";
    }

    private void NavigateDiskBack()
    {
        if (IsAtDriveRoot() || string.IsNullOrEmpty(_diskCurrentFolderPath))
            return;

        string parentPath = GetParentFolderPath(_diskCurrentFolderPath, _selectedAnalyzeDrive);
        NavigateToDiskFolder(parentPath);
    }

    private void NavigateToDiskFolder(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return;

        string driveRoot = NormalizeDriveRoot(_selectedAnalyzeDrive);
        string normalizedTarget = NormalizeFolderPath(targetPath);

        CancelDiskDrillScan();
        _diskAnalyzeRenderGen++;

        if (string.Equals(normalizedTarget, driveRoot, StringComparison.OrdinalIgnoreCase))
        {
            _diskCurrentFolderPath = null;
            _diskDrillRenderCap = DiskDrillChunkSize;
            SetDiskRootModeChrome(isRoot: true);

            if (_diskAnalyzeCache.TryGetValue(driveRoot, out var cachedRoot))
                RenderDiskAnalyzeResults(driveRoot, cachedRoot);
            else
                Fire(() => AnalyzeDiskAsync(driveRoot), "Анализ диска");
            return;
        }

        _diskCurrentFolderPath = normalizedTarget;
        _diskDrillRenderCap = DiskDrillChunkSize;
        UpdateDiskBreadcrumbBar(normalizedTarget);

        if (_diskDrillCache.TryGetValue(normalizedTarget, out DiskFolderContents? cachedContents))
        {
            DiskAnalyzeProgress.Visibility = Visibility.Collapsed;
            RenderDiskDrillContents(normalizedTarget, cachedContents);
            return;
        }

        Fire(() => LoadDiskDrillContentsAsync(normalizedTarget), "Подпапки диска");
    }

    private async Task LoadDiskDrillContentsAsync(string folderPath)
    {
        int renderGen = ++_diskAnalyzeRenderGen;
        CancelDiskDrillScan();

        using var cts = new CancellationTokenSource();
        _diskDrillCts = cts;
        CancellationToken token = cts.Token;

        DiskAnalyzeList.Children.Clear();
        DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
        BtnDiskAnalyzeEmpty.Visibility = Visibility.Collapsed;
        DiskAnalyzeStatus.Text = $"Сканирую папку «{GetFolderDisplayName(folderPath)}»…";
        DiskAnalyzeEmpty.Visibility = Visibility.Visible;
        DiskAnalyzeProgress.Visibility = Visibility.Visible;
        DiskAnalyzeFooterRight.Text = "Сканирую…";

        try
        {
            DiskFolderContents contents = await Task.Run(() => DiskAnalyzer.ScanFolderContents(folderPath, token), token);
            if (token.IsCancellationRequested || _diskAnalyzeRenderGen != renderGen)
                return;

            _diskDrillCache[folderPath] = contents;
            RenderDiskDrillContents(folderPath, contents);
        }
        catch (OperationCanceledException)
        {
            // Cancelled by navigation, drive switch, or rescan.
        }
        catch (Exception ex)
        {
            Log.Warn("Подпапки диска: " + ex.Message);
            if (_diskAnalyzeRenderGen == renderGen)
            {
                DiskAnalyzeStatus.Text = $"Не удалось прочитать папку «{GetFolderDisplayName(folderPath)}».";
                BtnDiskAnalyzeEmpty.Visibility = Visibility.Collapsed;
                DiskAnalyzeEmpty.Visibility = Visibility.Visible;
                DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
                DiskAnalyzeFooterRight.Text = "Ошибка";
            }
        }
        finally
        {
            if (ReferenceEquals(_diskDrillCts, cts))
                _diskDrillCts = null;
            if (_diskAnalyzeRenderGen == renderGen)
                DiskAnalyzeProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderDiskDrillContents(string folderPath, DiskFolderContents contents)
    {
        int renderGen = ++_diskAnalyzeRenderGen;
        UpdateDiskBreadcrumbBar(folderPath);
        DiskAnalyzeList.Children.Clear();
        DiskAnalyzeScroll.ScrollToTop();
        DiskAnalyzeProgress.Visibility = Visibility.Collapsed;
        BtnDiskAnalyze.Content = _diskAnalyzeCache.ContainsKey(_selectedAnalyzeDrive) ? "Пересканировать ↻" : "Просканировать";

        if (contents.DirectFilesBytes <= 0 && contents.Subfolders.Count == 0)
        {
            DiskAnalyzeStatus.Text = $"В папке «{GetFolderDisplayName(folderPath)}» файлов и подпапок не найдено.";
            BtnDiskAnalyzeEmpty.Visibility = Visibility.Collapsed;
            DiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
            DiskAnalyzeFooterRight.Text = "Пусто";
            return;
        }

        DiskAnalyzeEmpty.Visibility = Visibility.Collapsed;
        DiskAnalyzeScroll.Visibility = Visibility.Visible;

        int totalSubs = contents.Subfolders.Count;
        int renderCount = Math.Min(_diskDrillRenderCap, totalSubs);
        long maxBytes = Math.Max(1, Math.Max(contents.DirectFilesBytes, totalSubs > 0 ? contents.Subfolders[0].Bytes : 0));
        bool hasMoreFooter = renderCount < totalSubs;

        if (contents.DirectFilesBytes > 0)
            DiskAnalyzeList.Children.Add(CreateDiskDirectFilesRow(contents.FolderPath, contents.DirectFilesBytes, maxBytes, isLast: renderCount == 0 && !hasMoreFooter));

        for (int i = 0; i < renderCount; i++)
        {
            bool isLastRow = i == renderCount - 1 && !hasMoreFooter;
            DiskFolderInfo sub = contents.Subfolders[i];
            DiskAnalyzeList.Children.Add(CreateDiskFolderRow(sub, sub.Label, i, maxBytes, isLastRow));
        }

        if (hasMoreFooter)
            DiskAnalyzeList.Children.Add(CreateDiskDrillMoreFooter(contents, renderCount, maxBytes, renderGen));

        UpdateDiskDrillFooterText(contents, renderCount);
    }

    private Border CreateDiskDrillMoreFooter(DiskFolderContents contents, int renderedCount, long maxBytes, int renderGen)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var wrap = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(16, 10, 16, 10),
            Child = panel
        };

        int remaining = contents.Subfolders.Count - renderedCount;
        if (remaining > 0)
        {
            int nextBatch = Math.Min(DiskDrillChunkSize, remaining);
            var btnMore = new Button
            {
                Content = remaining <= DiskDrillChunkSize
                    ? $"Показать ещё ({remaining})"
                    : $"Показать ещё {nextBatch} (осталось {remaining})",
                Style = (Style)FindResource("Ghost"),
                FontSize = 12,
                MinHeight = 28,
                Padding = new Thickness(12, 4, 12, 4)
            };
            btnMore.Click += (_, _) =>
            {
                if (_diskAnalyzeRenderGen != renderGen) return;
                int targetCount = Math.Min(contents.Subfolders.Count, renderedCount + DiskDrillChunkSize);
                AppendDiskDrillChunk(wrap, contents, renderedCount, targetCount, maxBytes, renderGen);
            };
            panel.Children.Add(btnMore);

            if (remaining > DiskDrillChunkSize)
            {
                var btnAll = new Button
                {
                    Content = $"Показать все ({contents.Subfolders.Count})",
                    Style = (Style)FindResource("Link"),
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 0, 0)
                };
                btnAll.Click += (_, _) =>
                {
                    if (_diskAnalyzeRenderGen != renderGen) return;
                    AppendDiskDrillChunk(wrap, contents, renderedCount, contents.Subfolders.Count, maxBytes, renderGen);
                };
                panel.Children.Add(btnAll);
            }
        }

        return wrap;
    }

    private void AppendDiskDrillChunk(
        Border oldFooter,
        DiskFolderContents contents,
        int oldCount,
        int newCount,
        long maxBytes,
        int renderGen)
    {
        DiskAnalyzeList.Children.Remove(oldFooter);

        if (DiskAnalyzeList.Children.Count > 0 && DiskAnalyzeList.Children[^1] is Border lastBlock)
            lastBlock.BorderThickness = new Thickness(0, 0, 0, 1);

        _diskDrillRenderCap = newCount;
        bool hasMoreFooter = newCount < contents.Subfolders.Count;

        for (int i = oldCount; i < newCount; i++)
        {
            bool isLastRow = i == newCount - 1 && !hasMoreFooter;
            DiskFolderInfo sub = contents.Subfolders[i];
            DiskAnalyzeList.Children.Add(CreateDiskFolderRow(sub, sub.Label, i, maxBytes, isLastRow));
        }

        if (hasMoreFooter)
            DiskAnalyzeList.Children.Add(CreateDiskDrillMoreFooter(contents, newCount, maxBytes, renderGen));

        UpdateDiskDrillFooterText(contents, newCount);
    }

    private void UpdateDiskDrillFooterText(DiskFolderContents contents, int renderedSubfolders)
    {
        int totalSubs = contents.Subfolders.Count;
        long totalBytes = contents.DirectFilesBytes + contents.Subfolders.Sum(x => x.Bytes);

        if (totalSubs == 0)
            DiskAnalyzeFooterRight.Text = $"Только файлы · {Sh.Size(contents.DirectFilesBytes)}";
        else if (renderedSubfolders < totalSubs)
            DiskAnalyzeFooterRight.Text = $"Показано {renderedSubfolders} из {totalSubs} папок · {Sh.Size(totalBytes)}";
        else
            DiskAnalyzeFooterRight.Text = $"{totalSubs} папок · {Sh.Size(totalBytes)}";
    }

    private void UpdateDiskBreadcrumbBar(string folderPath)
    {
        SetDiskRootModeChrome(isRoot: false);
        if (_diskBreadcrumbPanel == null || _btnDiskBack == null || _btnDiskOpenCurrent == null)
            return;

        _diskBreadcrumbPanel.Children.Clear();
        List<(string Label, string Path)> segments = BuildBreadcrumbSegments(_selectedAnalyzeDrive, folderPath);

        for (int i = 0; i < segments.Count; i++)
        {
            if (i > 0)
            {
                _diskBreadcrumbPanel.Children.Add(new TextBlock
                {
                    Text = "\uE76C",
                    FontFamily = (FontFamily)FindResource("Icons"),
                    FontSize = 9,
                    Foreground = B("Sub"),
                    Opacity = 0.65,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 1, 2, 0)
                });
            }

            (string label, string segPath) = segments[i];
            bool isCurrent = i == segments.Count - 1;
            if (isCurrent)
            {
                _diskBreadcrumbPanel.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = B("Text"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(5, 2, 5, 2),
                    ToolTip = segPath
                });
            }
            else
            {
                var segBtn = new Button
                {
                    Style = (Style)FindResource("GhostCompact"),
                    Content = label,
                    FontSize = 12,
                    MinHeight = 24,
                    Padding = new Thickness(5, 2, 5, 2),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = $"Перейти в {segPath}"
                };
                segBtn.Click += (_, _) => NavigateToDiskFolder(segPath);
                _diskBreadcrumbPanel.Children.Add(segBtn);
            }
        }

        string? parentPath = segments.Count >= 2 ? segments[^2].Path : null;
        _btnDiskBack.ToolTip = parentPath != null
            ? $"Вернуться на уровень выше ({parentPath})"
            : "Вернуться к списку диска";
        _btnDiskOpenCurrent.ToolTip = $"Открыть текущую папку в Проводнике\n{folderPath}";
    }

    private Border CreateDiskFolderRow(DiskFolderInfo folder, string displayPath, int index, long maxBytes, bool isLast)
    {
        string targetPath = folder.Path;
        double ratio = Math.Clamp(folder.Bytes / (double)maxBytes, 0.015, 1.0);
        Button openBtn = CreateExplorerIconButton(targetPath);

        var row = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 0, 0, isLast ? 0 : 1),
            Padding = new Thickness(16, 10, 14, 10),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = $"Нажмите на папку, чтобы открыть подпапки.\nКнопка справа открывает папку в Проводнике.\n{targetPath}",
            SnapsToDevicePixels = true
        };
        row.MouseEnter += (_, _) => row.Background = B("CardHover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject dep && IsInside(dep, openBtn))
                return;
            NavigateToDiskFolder(targetPath);
        };

        var folderIcon = new TextBlock
        {
            Text = "\uE8B7",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 14,
            Foreground = index == 0 ? B("Accent") : B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };

        var nameTb = new TextBlock
        {
            Text = displayPath,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        var sizeTb = new TextBlock
        {
            Text = Sh.Size(folder.Bytes),
            FontFamily = MonoFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = index == 0 ? B("Accent") : B("Text"),
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        Grid barGrid = CreateDiskProgressBar(ratio, B("Accent"), index < 3 ? 1.0 : 0.72, height: 6, radius: 3);
        row.Child = ComposeDiskRowGrid(folderIcon, nameTb, sizeTb, barGrid, openBtn);
        return row;
    }

    private Border CreateDiskDirectFilesRow(string folderPath, long bytes, long maxBytes, bool isLast)
    {
        double ratio = Math.Clamp(bytes / (double)maxBytes, 0.015, 1.0);
        Button openBtn = CreateExplorerIconButton(folderPath);

        Brush restBrush = B("Side");
        var row = new Border
        {
            Background = restBrush,
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 0, 0, isLast ? 0 : 1),
            Padding = new Thickness(16, 10, 14, 10),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = $"Файлы прямо внутри этой папки (без учёта подпапок).\nНажмите, чтобы открыть папку в Проводнике:\n{folderPath}",
            SnapsToDevicePixels = true
        };
        row.MouseEnter += (_, _) => row.Background = B("CardHover");
        row.MouseLeave += (_, _) => row.Background = restBrush;
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject dep && IsInside(dep, openBtn))
                return;
            Sh.Open(folderPath);
        };

        var fileIcon = new TextBlock
        {
            Text = "\uE8A5",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 14,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };

        var nameTb = new TextBlock
        {
            Text = "Файлы в этой папке",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        var sizeTb = new TextBlock
        {
            Text = Sh.Size(bytes),
            FontFamily = MonoFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Sub"),
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        Grid barGrid = CreateDiskProgressBar(ratio, B("Sub"), 0.65, height: 5, radius: 2.5);
        row.Child = ComposeDiskRowGrid(fileIcon, nameTb, sizeTb, barGrid, openBtn);
        return row;
    }

    private static Grid ComposeDiskRowGrid(TextBlock icon, TextBlock nameTb, TextBlock sizeTb, Grid barGrid, Button openBtn)
    {
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(nameTb, 0);
        Grid.SetColumn(sizeTb, 1);
        top.Children.Add(nameTb);
        top.Children.Add(sizeTb);

        var body = new StackPanel();
        body.Children.Add(top);
        body.Children.Add(barGrid);

        var rowGrid = new Grid();
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(icon, 0);
        Grid.SetColumn(body, 1);
        Grid.SetColumn(openBtn, 2);

        rowGrid.Children.Add(icon);
        rowGrid.Children.Add(body);
        rowGrid.Children.Add(openBtn);
        return rowGrid;
    }

    private Grid CreateDiskProgressBar(double ratio, Brush fillBrush, double opacity, double height, double radius)
    {
        var barGrid = new Grid { Height = height, Margin = new Thickness(0, 6, 0, 0) };
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0, 1.0 - ratio), GridUnitType.Star) });

        var track = new Border { Background = B("Bg"), CornerRadius = new CornerRadius(radius) };
        Grid.SetColumnSpan(track, 2);

        var fill = new Border
        {
            Background = fillBrush,
            Opacity = opacity,
            CornerRadius = new CornerRadius(radius)
        };

        barGrid.Children.Add(track);
        barGrid.Children.Add(fill);
        return barGrid;
    }

    private Button CreateExplorerIconButton(string targetPath)
    {
        var btn = new Button
        {
            Style = (Style)FindResource("GhostCompact"),
            Content = new TextBlock
            {
                Text = "\uE8A7",
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            },
            Width = 28,
            Height = 28,
            MinHeight = 28,
            Padding = new Thickness(0),
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"Открыть папку в Проводнике\n{targetPath}"
        };
        btn.Click += (_, e) =>
        {
            e.Handled = true;
            Sh.Open(targetPath);
        };
        return btn;
    }

    private static List<(string Label, string Path)> BuildBreadcrumbSegments(string driveRoot, string folderPath)
    {
        var segments = new List<(string Label, string Path)>();
        string normRoot = NormalizeDriveRoot(driveRoot);
        string normFolder = NormalizeFolderPath(folderPath);

        string baseRoot = normFolder.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase)
            ? normRoot
            : NormalizeDriveRoot(Path.GetPathRoot(normFolder) ?? normRoot);

        if (!string.IsNullOrEmpty(baseRoot))
            segments.Add((baseRoot, baseRoot));

        if (normFolder.Length <= baseRoot.Length)
            return segments;

        string relative = normFolder.StartsWith(baseRoot, StringComparison.OrdinalIgnoreCase)
            ? normFolder[baseRoot.Length..]
            : normFolder;

        string current = baseRoot;
        foreach (string part in relative.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            segments.Add((part, current));
        }

        return segments;
    }

    private static string GetParentFolderPath(string folderPath, string driveRoot)
    {
        string normRoot = NormalizeDriveRoot(driveRoot);
        string normFolder = NormalizeFolderPath(folderPath);
        if (string.IsNullOrEmpty(normFolder) || string.Equals(normFolder, normRoot, StringComparison.OrdinalIgnoreCase))
            return normRoot;

        string? parent = Directory.GetParent(normFolder)?.FullName;
        if (string.IsNullOrEmpty(parent))
            return normRoot;

        string normParent = NormalizeFolderPath(parent);
        return normParent.Length <= normRoot.Length ? normRoot : normParent;
    }

    private static string GetFolderDisplayName(string folderPath)
    {
        string norm = NormalizeFolderPath(folderPath);
        string name = Path.GetFileName(norm);
        return string.IsNullOrEmpty(name) ? norm : name;
    }

    private static string NormalizeFolderPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string trimmed = NormalizeDriveRoot(path);
        try
        {
            string full = Path.GetFullPath(trimmed);
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) &&
                string.Equals(
                    full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
            {
                return NormalizeDriveRoot(root);
            }

            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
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

    /// <summary>Страницу открыли: обновить диски, досчитать размеры очистки и после этого измерить папку Windows.</summary>
    private void OnCleanShown()
    {
        if (!_cleanMeasuring && !_cleaning && !_busy)
        {
            if (_cleanChecks.Count == 0)
            {
                BuildCleanList(keepChecks: false);
            }
            else
            {
                foreach (var c in _clean) SetCleanSize(c);
                HighlightBiggestClean();
                UpdateCleanSummary(allowAnimation: false);
            }
        }
        Fire(UpdateCleanDiskAsync, "Диск");
        EnsureDriveBreakdownMeasured(_selectedAnalyzeDrive);
        Fire(MeasureCleanAndThenWindowsAsync, "Очистка: размер");
    }

    private async Task MeasureCleanAndThenWindowsAsync()
    {
        await MeasureCleanAsync(false);
        if (PageClean.IsVisible && !_windowsMeasureStarted && _windowsFolderBytes <= 0 && !_cleaning && !_diskAnalyzing)
            await MeasureWindowsFolderAsync();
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
        UpdateStorageBar(animate: false);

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
        if (_windowsMeasureStarted || _windowsFolderBytes > 0) return;
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(winDir)) return;

        try { _windowsMeasureCts?.Cancel(); } catch (ObjectDisposedException) { }
        using var cts = new CancellationTokenSource();
        _windowsMeasureCts = cts;
        _windowsMeasureStarted = true;

        try
        {
            long bytes = await Task.Run(() => DiskAnalyzer.MeasureFolder(winDir, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(_windowsMeasureCts, cts)) return;
            if (bytes > 0)
            {
                _windowsFolderBytes = bytes;
                UpdateStorageBar();
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled when leaving PageClean or starting Disk Analyze — allow retry next time.
            if (_windowsFolderBytes <= 0)
                _windowsMeasureStarted = false;
        }
        catch
        {
            if (_windowsFolderBytes <= 0)
                _windowsMeasureStarted = false;
        }
        finally
        {
            if (ReferenceEquals(_windowsMeasureCts, cts))
                _windowsMeasureCts = null;
        }
    }

    private void BuildCleanList(bool keepChecks = false)
    {
        var was = keepChecks ? _cleanChecks.ToDictionary(kv => kv.Key, kv => kv.Value.IsChecked == true) : new Dictionary<string, bool>();
        foreach (var box in _cleanSizeBox.Values) StopSpinners(box);
        CleanList.Children.Clear(); _cleanChecks.Clear(); _cleanSizes.Clear(); _cleanSizeBox.Clear();
        ClearCleanPreviewUi();

        CleanPaneTitle.Text = $"ОЧИСТКА · {_clean.Count} {Plural(_clean.Count, "КАТЕГОРИЯ", "КАТЕГОРИИ", "КАТЕГОРИЙ").ToUpperInvariant()}";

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
                CleanList.Children.Add(BuildCleanPreviewHost(c, showBottomBorder: !isLastInGroup));
            }
        }
        HighlightBiggestClean();
        UpdateCleanSummary(allowAnimation: false);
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
        var previewBtn = MakeCleanPreviewToggle(c);
        Grid.SetColumn(previewBtn, 3);
        box.Children.Add(size);

        g.Children.Add(cb);
        g.Children.Add(titleWrap);
        g.Children.Add(box);
        g.Children.Add(previewBtn);
        row.Child = g;
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement fe && (IsInside(fe, cb) || IsInside(fe, previewBtn))) return;
            ToggleCleanPreview(c);
        };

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
    private void UpdateCleanSummary(bool allowAnimation = true, double barDurationMs = DiskBarAnimDurationMs)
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
        _cleanSelectedTotalBytes = anySel && sum > 0 ? sum : 0;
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
        if (_cleaning)
            StopCleanBtnAnimation();
        else
            UpdateCleanButtonContent(_cleanSelectedTotalBytes, allowAnimation);
        SetOwn(BtnClean, sel > 0);

        UpdateStorageBar(animate: allowAnimation, durationMs: barDurationMs);
    }

    /// <summary>Асинхронно обновить список локальных дисков (вне UI-потока), вкладки в верхней карточке и шкалу.</summary>
    private async Task UpdateCleanDiskAsync()
    {
        int gen = ++_cleanDiskGen;
        try
        {
            string sysRoot = NormalizeDriveRoot(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
            var drives = await Task.Run(() => DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0)
                .ToList());
            if (gen != _cleanDiskGen) return;

            _fixedDrives = drives;
            _postCleanBarBoostFreeBytes = 0;
            RebuildDiskDriveTabs(_fixedDrives, sysRoot);
            UpdateDiskAnalyzeHeader();
            UpdateStorageBar(animate: true);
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

    private void UpdateStorageBar(bool animate = true, double durationMs = DiskBarAnimDurationMs)
    {
        if (_fixedDrives.Count == 0) return;
        string sysRoot = NormalizeDriveRoot(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
        string current = NormalizeDriveRoot(_selectedAnalyzeDrive);
        var drive = _fixedDrives.FirstOrDefault(d => string.Equals(NormalizeDriveRoot(d.Name), current, StringComparison.OrdinalIgnoreCase))
            ?? _fixedDrives[0];

        long total = Math.Max(1, drive.TotalSize);
        long freeRaw = Math.Clamp(drive.AvailableFreeSpace, 0, total);
        long free = _postCleanBarBoostFreeBytes > 0
            ? Math.Clamp(freeRaw + _postCleanBarBoostFreeBytes, 0, total)
            : freeRaw;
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
            cleanable = Math.Min(used, _cleanSelectedTotalBytes);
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

        double targetWin = Math.Max(0, winShare);
        double targetApps = Math.Max(0, appsShare);
        double targetData = Math.Max(0, dataShare);
        double targetClean = Math.Max(0, cleanShare);
        double targetFree = Math.Max(0.0001, freeShare);

        bool changed =
            Math.Abs(_barCurWin - targetWin) > 0.0002 ||
            Math.Abs(_barCurApps - targetApps) > 0.0002 ||
            Math.Abs(_barCurData - targetData) > 0.0002 ||
            Math.Abs(_barCurClean - targetClean) > 0.0002 ||
            Math.Abs(_barCurFree - targetFree) > 0.0002;

        if (!_barInitialized || !animate || !ShouldAnimateCleanUi() || !changed)
        {
            _barInitialized = true;
            _barAnimActive = false;
            _barCurWin = _barTargetWin = targetWin;
            _barCurApps = _barTargetApps = targetApps;
            _barCurData = _barTargetData = targetData;
            _barCurClean = _barTargetClean = targetClean;
            _barCurFree = _barTargetFree = targetFree;
            ApplyBarShares(targetWin, targetApps, targetData, targetClean, targetFree, keepVisibleForTransition: false);
            DetachCleanAnimHookIfIdle();
        }
        else
        {
            _barStartWin = _barCurWin;
            _barStartApps = _barCurApps;
            _barStartData = _barCurData;
            _barStartClean = _barCurClean;
            _barStartFree = _barCurFree;
            _barTargetWin = targetWin;
            _barTargetApps = targetApps;
            _barTargetData = targetData;
            _barTargetClean = targetClean;
            _barTargetFree = targetFree;
            _barAnimDurationMs = Math.Max(60.0, durationMs);
            _barAnimStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            _barAnimActive = true;
            ApplyBarShares(_barCurWin, _barCurApps, _barCurData, _barCurClean, _barCurFree, keepVisibleForTransition: true);
            EnsureCleanAnimHook();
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
                ? Sh.Size(cleanable)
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
        if (force)
        {
            foreach (var c in todo) c.Size = -2;
            InvalidateCleanPreviewCache(todo.Select(c => c.Id));
        }
        foreach (var c in todo) if (c.Size == -2) SetCleanSize(c);
        UpdateCleanSummary(allowAnimation: false);
        try
        {
            using var sem = new SemaphoreSlim(Math.Min(4, Math.Max(1, Environment.ProcessorCount)));
            await Task.WhenAll(todo.Select(async cc =>
            {
                await sem.WaitAsync();
                try
                {
                    if (gen != _cleanMeasureGen) return;
                    long size = await Task.Run(() => { try { return Cleaner.Measure(cc); } catch (Exception ex) { Log.Skip($"{cc.Name}: {ex.Message}"); return -1L; } });
                    if (gen != _cleanMeasureGen) return;
                    cc.Size = size; _cleanMeasuredAt[cc.Id] = DateTime.Now;
                    SetCleanSize(cc);
                    HighlightBiggestClean();
                    UpdateCleanSummary(allowAnimation: false);
                }
                finally
                {
                    sem.Release();
                }
            }));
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
        if (App.IsAdmin && sel.Any(c => !c.NeedsAdmin) && BlockIfForeignProfile("Очистка профиля")) return;
        bool needsAdmin = sel.Any(c => c.NeedsAdmin);
        if (!App.IsAdmin && needsAdmin)
        {
            var userTargets = sel.Where(c => !c.NeedsAdmin).ToList();
            var adminTargets = sel.Where(c => c.NeedsAdmin).ToList();
            long userFreed = 0;
            var userErrors = new List<string>();
            if (userTargets.Count > 0)
            {
                await Busy("Чищу файлы профиля…", () =>
                {
                    foreach (var uc in userTargets)
                    {
                        try
                        {
                            var outcome = Cleaner.CleanDetailed(uc);
                            userFreed += outcome.Freed;
                            if (outcome.Failed) userErrors.Add($"{uc.Name}: {outcome.Message ?? "ошибка очистки"}");
                        }
                        catch (Exception ex) { userErrors.Add($"{uc.Name}: {ex.Message}"); }
                    }
                }, adminRequired: false);
            }
            var r = await RunElevatedJobAsync(
                new ElevatedJob { Clean = adminTargets.Select(c => c.Id).ToList() },
                "Чищу системные файлы с правами администратора…",
                returnOnPartialFailure: true);
            if (r == null)
            {
                if (userTargets.Count > 0) await FinishCleanAsync(userTargets, userFreed, rebuildList: true, $"Очистка профиля завершена. Освобождено: {Sh.Size(userFreed)}");
                return;
            }
            long totalFreed = userFreed + r.Freed;
            var allWarnings = new List<string>(userErrors);
            if (!r.Ok || !string.IsNullOrEmpty(r.Message))
                allWarnings.Add(string.IsNullOrEmpty(r.Message) ? "Не все системные пункты удалось очистить." : r.Message);
            string? warning = allWarnings.Count > 0 ? string.Join("; ", allWarnings.Take(6)) : null;
            string elevatedStatus = warning == null
                ? $"Очистка завершена. Освобождено: {Sh.Size(totalFreed)}"
                : $"Очистка завершена с ошибками. Освобождено: {Sh.Size(totalFreed)}";
            await FinishCleanAsync(sel, totalFreed, rebuildList: true, elevatedStatus, warning);
            return;
        }
        _cleanMeasureGen++; _cleanMeasuring = false;
        try { _windowsMeasureCts?.Cancel(); } catch (ObjectDisposedException) { }
        foreach (var c in _clean) if (c.Size == -2) SetCleanSize(c);
        long freed = 0;
        int failedCount = 0, skippedCount = 0;
        var summary = new List<(string Name, long Freed)>();
        _cleaning = true;
        UpdateCleanSummary(allowAnimation: false);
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
                    Cleaner.CleanOutcome outcome;
                    try { outcome = Cleaner.CleanDetailed(c, Progress); }
                    catch (Exception ex)
                    {
                        Log.Warn($"{c.Name}: {ex.Message}");
                        outcome = new Cleaner.CleanOutcome(0, false, true, ex.Message);
                    }
                    freed += outcome.Freed;
                    summary.Add((c.Name, outcome.Freed));
                    if (outcome.Failed)
                    {
                        failedCount++;
                        QueueSet(i, QState.Fail, outcome.Message ?? "Ошибка очистки");
                    }
                    else if (outcome.Skipped)
                    {
                        skippedCount++;
                        QueueSet(i, QState.Fail, outcome.Message ?? "Пропущено");
                    }
                    else
                    {
                        QueueSet(i, QState.Done, Sh.Size(outcome.Freed));
                    }
                    long ff = outcome.Freed;
                    Dispatcher.BeginInvoke(() => CleanRowDone(c, ff));
                }
                Log.Head($"Всего освобождено: {Sh.Size(freed)}");
                foreach (var (n, f) in summary) Log.Write($"  {n}: {Sh.Size(f)}");
            }, adminRequired: needsAdmin);
        }
        finally { _cleaning = false; await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background); QueueFinish(); }
        if (!started) { foreach (var c in _clean) SetCleanSize(c); HighlightBiggestClean(); UpdateCleanSummary(allowAnimation: false); return; }
        var top = summary.Where(x => x.Freed > 0).OrderByDescending(x => x.Freed).Select(x => $"{x.Name}: {Sh.Size(x.Freed)}").ToList();
        string prefix = failedCount > 0
            ? $"Очистка завершена с ошибками ({failedCount})."
            : skippedCount > 0 ? $"Очистка завершена (пропущено: {skippedCount})." : "Готово.";
        string status = top.Count == 0 ? $"{prefix} Освобождено {Sh.Size(freed)}." : $"{prefix} Освобождено {Sh.Size(freed)}: " + string.Join("; ", top);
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
    private Task FinishCleanAsync(IReadOnlyCollection<CleanTarget> sel, long freed, bool rebuildList, string statusText, string? warning = null)
    {
        ResetCleanedTargets(sel, _cleanMeasuredAt);
        InvalidateCleanPreviewCache(sel.Select(c => c.Id));
        bool onlyRecycle = sel.Count > 0 && sel.All(c => c.Recycle);
        bool cleanedRecycle = sel.Any(c => c.Recycle);
        if (cleanedRecycle)
        {
            _adviceRecycle = 0;
            UpdateHomeQuickStats();
        }
        if (rebuildList) BuildCleanList(keepChecks: true);
        ShowCleanTotal("Освобождено", Sh.Size(freed), hide: true);
        if (cleanedRecycle)
        {
            foreach (var key in _driveBreakdownCache.Keys.ToList())
                _driveBreakdownCache[key] = _driveBreakdownCache[key] with { CleanableBytes = 0 };
        }
        // Не сбрасываем кэш несистемных дисков (D:, E:) при очистке временных файлов системного диска C:.
        string sysRoot = NormalizeDriveRoot(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
        if (!onlyRecycle)
            _driveBreakdownCache.Remove(sysRoot);
        if (freed > 0)
            _postCleanBarBoostFreeBytes = freed;
        UpdateCleanSummary(allowAnimation: true, barDurationMs: DiskBarPostCleanDurationMs);
        if (freed > 0)
            PulseDiskStorageCardAccent();
        Fire(UpdateCleanDiskAsync, "Диск");
        if (!onlyRecycle && string.Equals(NormalizeDriveRoot(_selectedAnalyzeDrive), sysRoot, StringComparison.OrdinalIgnoreCase))
            EnsureDriveBreakdownMeasured(_selectedAnalyzeDrive);
        if (!string.IsNullOrEmpty(warning)) Warn(warning);
        SetStatus(statusText);
        Fire(() => RefreshCleanupAdviceAsync(sel), "Очистка: советы");
        if (_cleanRecheckTimer == null)
        {
            _cleanRecheckTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(16) };
            _cleanRecheckTimer.Tick += (_, _) =>
            {
                _cleanRecheckTimer.Stop();
                if (PageClean.IsVisible && !_busy) Fire(() => MeasureCleanAsync(false), "Очистка: размер");
            };
        }
        _cleanRecheckTimer.Stop();
        _cleanRecheckTimer.Start();
        return Task.CompletedTask;
    }
}
