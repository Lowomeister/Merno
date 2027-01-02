// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Collections.Concurrent;
using System.Diagnostics;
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
        ["wu_cache"] = ("Кэш обновлений Windows", null, null, "Ранее скачанные файлы обновлений. При необходимости Windows загрузит их снова."),
        ["recycle"] = ("Корзина", "Навсегда", "Warn", "Файлы, которые ты уже удалил. Восстановить после очистки нельзя."),
        ["browser_cache"] = ("Кэш браузеров", null, null, "Только кэш Chrome, Edge, Brave, Opera и Vivaldi (включая Beta, Dev, Canary и Nightly). Пароли, вкладки и входы не трогаются."),
        ["app_cache"] = ("Кэш Discord и Steam", null, null, "Кэш картинок и страниц. Вход в аккаунты, игры и настройки сохраняются."),
        ["leftovers"] = ("Остатки удалённых программ", "Осторожно", "Warn", "Могут содержать настройки и сохранения. Удалённые папки нельзя вернуть через откат."),
        ["dumps_logs"] = ("Отчёты о сбоях и старые журналы", ">7 дней", "Sub", "Отчёты о сбоях и старые системные журналы Windows старше 7 дней. Могут понадобиться для диагностики."),
    };

    private static readonly HashSet<string> CachePresetExtraIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "browser_cache",
        "app_cache",
    };

    private static readonly FontFamily MonoFont = new("Consolas, Segoe UI");

    private readonly ConcurrentDictionary<string, DateTime> _cleanMeasuredAt = new();
    private readonly Dictionary<string, Panel> _cleanSizeBox = new();
    private readonly HashSet<string> _cleanScanTruncated = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CleanItemOutcomeKind> _cleanRowOutcomes = new(StringComparer.OrdinalIgnoreCase);
    private sealed record DriveBreakdownState(long SystemBytes, long AppsBytes, long CleanableBytes);

    private readonly Dictionary<string, RadioButton> _diskDriveTabs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<DiskFolderInfo>> _diskAnalyzeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _diskRootDirectFilesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DiskFolderContents> _diskDrillCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DriveBreakdownState> _driveBreakdownCache = new(StringComparer.OrdinalIgnoreCase);
    private string? _driveBreakdownRoot;
    private List<CleanDriveSnapshot> _fixedDrives = new();
    private bool _cleanMeasuring, _cleanDone, _cleaning, _diskAnalyzing, _suppressCleanCheck, _suppressDriveTab;
    private bool? _diskWorkbenchStacked, _diskStorageTopStacked, _cleanHeaderStacked, _diskAnalyzeHeaderStacked;
    private int _cleanMeasureGen, _diskAnalyzeRenderGen, _cleanDiskGen;
    private int _diskAnalyzeAllRenderCap = DiskAnalyzerView.AnalyzeChunkSize;
    private int _diskDrillRenderCap = DiskAnalyzerView.DrillChunkSize;
    private bool _diskAnalyzeIncludeTiny;
    private DiskAnalyzeLimitMode _diskAnalyzeLimit = DiskAnalyzeLimitMode.Top10;
    private long _cleanFoundTotalBytes;
    private long _cleanSelectedTotalBytes;
    private bool _cleanAnyMeasured;
    private long _windowsFolderBytes;
    private string _selectedAnalyzeDrive = "";
    private string? _diskCurrentFolderPath;
    private CancellationTokenSource? _diskAnalyzeCts;
    private CancellationTokenSource? _diskDrillCts;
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
        BtnDiskOptimize.Click += (_, _) => RequestDiskOptimize();
        BtnDiskWinSxS.Click += (_, _) => RequestWinSxSCleanup();
        _actionButtons.Add(BtnDiskOptimize);
        _actionButtons.Add(BtnDiskWinSxS);

        BuildDiskAnalyzeHeader();

        DiskWorkbenchGrid.SizeChanged += (_, e) => { if (e.WidthChanged) ApplyDiskWorkbenchLayout(e.NewSize.Width); };
        PageClean.ModeChanged += _ => ApplyDiskWorkbenchLayout(DiskWorkbenchGrid.ActualWidth);
        DiskStorageTopGrid.SizeChanged += (_, e) => ApplyDiskStorageTopLayout(e.NewSize.Width);
        CleanPaneHeaderGrid.SizeChanged += (_, e) => ApplyCleanPaneHeaderLayout(e.NewSize.Width);
        Closed += (_, _) => _cleanScans.Dispose();
        PageClean.IsVisibleChanged += (_, _) =>
        {
            if (!PageClean.IsVisible)
                CancelCleanBackgroundScans();
        };
        Closed += (_, _) => CancelCleanBackgroundScans();

        UpdateDiskAnalyzeHeader();
    }

    private void RequestDiskOptimize()
    {
        var volumes = Tools.GetEligibleFixedNtfsVolumes();
        var snapshot = CleanOperationDispatch.CreateDiskOptimizeSnapshot(volumes);
        EnqueueOrRun(snapshot.Title, () => ExecuteDiskOptimizeAsync(snapshot), snapshot.DedupeKey);
    }

    private async Task ExecuteDiskOptimizeAsync(DiskOptimizeRequestSnapshot snapshot)
    {
        await CleanOperationDispatch.ExecuteDiskOptimizeGuardedAsync(
            snapshot: snapshot,
            getLiveFixedNtfsVolumes: Tools.GetEligibleFixedNtfsVolumes,
            isWindowsBusy: () => _winInstalling || Cleaner.UpdatesInstalling,
            isBlockedByRunningProcesses: () => HasRunningProcess("defrag"),
            confirm: (_, confirmMessage) => MernoDialog(
                confirmMessage,
                "Оптимизировать диски", "Оптимизировать диски", "Отмена", safe: false),
            execute: async finalTargets =>
            {
                (bool Ok, string Message) res = (false, "");
                bool ran = await Busy("Оптимизирую диски…", () => res = Tools.OptimizeDisks(finalTargets));
                if (!ran) return;
                if (!res.Ok) { Warn(res.Message); SetStatus(res.Message); }
                else SetStatus(res.Message, detectError: false);
            },
            onNotApplicable: () => SetStatus("Подходящие локальные диски для оптимизации не найдены.", detectError: false),
            onWindowsBusy: () =>
            {
                if (!BlockedByWinInstall("Оптимизируй диски"))
                    Info("Сейчас устанавливаются обновления Windows или драйверы. Повтори оптимизацию дисков после их завершения.", "Подожди");
            },
            onRunningProcesses: () =>
                Info("Оптимизация дисков уже выполняется в Windows. Дождись её завершения и попробуй снова.", "Оптимизация уже идёт"));
    }

    private void RequestWinSxSCleanup()
    {
        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var snapshot = CleanOperationDispatch.CreateWinSxSSnapshot(sysRoot);
        EnqueueOrRun(snapshot.Title, () => ExecuteWinSxSAsync(snapshot), snapshot.DedupeKey);
    }

    private async Task ExecuteWinSxSAsync(WinSxSRequestSnapshot snapshot)
    {
        await CleanOperationDispatch.ExecuteGuardedAsync(
            isApplicable: () => CleanOperationDispatch.IsWinSxSApplicable(
                snapshot.TargetDrive,
                Directory.Exists(Environment.SystemDirectory),
                IsWindowsRebootPending()),
            isWindowsBusy: () => _winInstalling || Cleaner.UpdatesInstalling,
            isBlockedByRunningProcesses: () => HasRunningProcess("dism"),
            confirm: () => MernoDialog(
                "Удалит старые копии системных компонентов, оставшиеся после обновлений Windows. Личные файлы не затрагиваются.\n\n" +
                "Операция обычно занимает 5-30 минут. Можно продолжать работу, но возможны замедления; не выключай компьютер до завершения.\n\n" +
                "Техническое описание: очистка хранилища компонентов WinSxS командой DISM /StartComponentCleanup.",
                "Глубокая очистка обновлений Windows", "Запустить очистку", "Отмена", safe: true),
            execute: async () =>
            {
                await Busy("Глубокая очистка обновлений Windows…", () => Cleaner.CleanWinSxS());
            },
            onNotApplicable: () =>
            {
                string msg = IsWindowsRebootPending()
                    ? "Сначала перезагрузи компьютер, чтобы завершить обновления Windows, а потом запусти глубокую очистку."
                    : "Не удалось проверить системную папку Windows для глубокой очистки обновлений.";
                Info(msg, "Глубокая очистка обновлений Windows");
            },
            onWindowsBusy: () =>
            {
                if (!BlockedByWinInstall("Очисти старые копии Windows"))
                    Info("Сейчас устанавливаются обновления Windows или драйверы. Повтори очистку после их завершения.", "Подожди");
            },
            onRunningProcesses: () =>
                Info("В Windows уже запущено обслуживание компонентов (DISM). Дождись его завершения и попробуй снова.", "Очистка уже идёт"));
    }

    private static bool IsWindowsRebootPending()
    {
        try
        {
            return Reg.KeyExists("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        }
        catch
        {
            return false;
        }
    }

    private static bool HasRunningProcess(params string[] processNames)
    {
        if (processNames == null || processNames.Length == 0) return false;
        foreach (var name in processNames)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            Process[]? procs = null;
            try
            {
                procs = Process.GetProcessesByName(name);
                if (procs.Length > 0) return true;
            }
            catch { }
            finally
            {
                if (procs != null)
                {
                    foreach (var p in procs)
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
            }
        }
        return false;
    }

    private void CancelCleanBackgroundScans()
    {
        StopCleanAnimations();
        _cleanDiskGen++;
        _cleanRecheckTimer?.Stop();
        CancelCleanMeasurements(diskOnly: true);
        foreach (var box in _cleanSizeBox.Values) StopSpinners(box);
        try { _diskAnalyzeCts?.Cancel(); } catch (ObjectDisposedException) { }
        CancelDiskDrillScan();
        _driveBreakdownCts?.Cancel();
        _windowsMeasureCts?.Cancel();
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
                _diskAnalyzeFooterHint.Text = "Нажми на папку, чтобы посмотреть её содержимое. Кнопка справа откроет её в Проводнике";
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
        _diskAnalyzeAllRenderCap = DiskAnalyzerView.AnalyzeChunkSize;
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

    private string GetDiskLimitShortLabel() => DiskAnalyzerView.GetLimitShortLabel(_diskAnalyzeLimit);

    private Task AnalyzeDiskAsync() => AnalyzeDiskAsync(_selectedAnalyzeDrive);

    /// <summary>
    /// Switches to the Clean page, selects <paramref name="driveLetter"/> in the Disk Analyzer,
    /// and starts scanning it if not already cached.
    /// </summary>
    internal void OpenDiskAnalyzerForDrive(char driveLetter)
    {
        string root = NormalizeDriveRoot($"{char.ToUpperInvariant(driveLetter)}:\\");
        if (string.IsNullOrEmpty(root))
            return;

        _selectedAnalyzeDrive = root;
        ShowPageByName("PageClean");
        SelectDriveTab(root);
        UpdateDiskAnalyzeHeader();
        EnsureDriveBreakdownMeasured(root);
        UpdateStorageBar();

        if (_diskAnalyzeCache.TryGetValue(root, out var cached))
        {
            _diskCurrentFolderPath = null;
            SetDiskRootModeChrome(isRoot: true);
            BtnDiskAnalyze.Content = "Пересканировать ↻";
            RenderDiskAnalyzeResults(root, cached);
        }
        else
        {
            Fire(() => AnalyzeDiskAsync(root), $"Анализ диска {root.TrimEnd('\\')}");
        }
    }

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
        _driveBreakdownCts?.Cancel();
        _windowsMeasureCts?.Cancel();
        CancelDiskDrillScan();
        _diskCurrentFolderPath = null;
        _diskDrillRenderCap = DiskAnalyzerView.DrillChunkSize;
        ClearDiskSubfolderStateForDrive(root);
        SetDiskRootModeChrome(isRoot: true);
        using var cts = new CancellationTokenSource();
        _diskAnalyzeCts = cts;
        _diskAnalyzing = true;
        _diskAnalyzeRenderGen++;

        string letter = root.TrimEnd('\\');
        BtnDiskAnalyze.IsEnabled = false;
        BtnDiskAnalyze.Content = "Сканирую…";
        BtnDiskAnalyzeEmpty.Visibility = Visibility.Collapsed;
        DiskAnalyzeStatus.Text = $"Сканирую диск {letter}: ищу самые крупные папки…";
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
            _diskAnalyzeAllRenderCap = DiskAnalyzerView.AnalyzeChunkSize;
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
                    DiskAnalyzeStatus.Text = $"Нажми «Просканировать», чтобы увидеть самые крупные папки на диске {curLetter}.";
                    BtnDiskAnalyzeEmpty.Visibility = Visibility.Visible;
                    DiskAnalyzeEmpty.Visibility = Visibility.Visible;
                    DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
                }
            }
        }
        catch (Exception ex)
        {
            if (_diskAnalyzeCts != cts) return;
            Log.Warn("Анализ диска: " + ex.GetType().Name);
            DiskAnalyzeStatus.Text = $"Не удалось просканировать диск {letter}.";
            BtnDiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
        }
        finally
        {
            if (_diskAnalyzeCts == cts)
            {
                _diskAnalyzeCts = null;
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
        _diskCurrentFolderPath = null;
        _diskAnalyzeAllRenderCap = DiskAnalyzerView.AnalyzeChunkSize;
        _diskDrillRenderCap = DiskAnalyzerView.DrillChunkSize;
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
            DiskAnalyzeStatus.Text = $"Нажми «Просканировать», чтобы увидеть самые крупные папки на диске {letter}.";
            BtnDiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeEmpty.Visibility = Visibility.Visible;
            DiskAnalyzeList.Children.Clear();
            DiskAnalyzeScroll.Visibility = Visibility.Collapsed;
            DiskAnalyzeFooterRight.Text = GetDiskLimitShortLabel();
        }
    }

    private void UpdateDiskAnalyzeHeader()
    {
        string letter = string.IsNullOrEmpty(_selectedAnalyzeDrive)
            ? (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\").TrimEnd('\\')
            : _selectedAnalyzeDrive.TrimEnd('\\');
        DiskAnalyzeTitle.Text = $"ТЯЖЁЛЫЕ ПАПКИ НА {letter}";
    }

    private void CancelDiskDrillScan()
    {
        CancellationTokenSource? cts = _diskDrillCts;
        _diskDrillCts = null;
        if (cts == null) return;
        cts.Cancel();
    }

    private void ClearDiskSubfolderStateForDrive(string driveRoot)
    {
        foreach (string path in _diskDrillCache.Keys.Where(p => p.StartsWith(driveRoot, StringComparison.OrdinalIgnoreCase)).ToList())
            _diskDrillCache.Remove(path);
        _diskRootDirectFilesCache.Remove(driveRoot);
    }

    private bool IsAtDriveRoot() =>
        DiskAnalyzerView.IsAtDriveRoot(_diskCurrentFolderPath, _selectedAnalyzeDrive);

    private void SetDiskRootModeChrome(bool isRoot)
    {
        if (_diskBreadcrumbBar != null)
            _diskBreadcrumbBar.Visibility = isRoot ? Visibility.Collapsed : Visibility.Visible;
        if (_diskAnalyzeLimitBox != null)
            _diskAnalyzeLimitBox.Visibility = isRoot ? Visibility.Visible : Visibility.Collapsed;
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

        var (filtered, hiddenTinyCount) = DiskAnalyzerView.FilterFolders(allItems, _diskAnalyzeLimit, _diskAnalyzeIncludeTiny);
        var slice = DiskAnalyzerView.SliceRootPage(filtered, _diskAnalyzeLimit, _diskAnalyzeAllRenderCap, hiddenTinyCount);
        int renderCount = slice.RenderCount;
        long maxBytes = Math.Max(1, Math.Max(allItems[0].Bytes, rootDirectBytes));
        long shownSum = slice.ShownBytes;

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

        bool hasMoreFooter = slice.HasMoreFooter;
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
        IReadOnlyList<DiskFolderInfo> filtered,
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
            int nextBatch = Math.Min(DiskAnalyzerView.AnalyzeChunkSize, remaining);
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
        IReadOnlyList<DiskFolderInfo> filtered,
        int oldCount,
        int hiddenTinyCount,
        long maxBytes,
        int renderGen)
    {
        DiskAnalyzeList.Children.Remove(oldFooter);

        if (DiskAnalyzeList.Children.Count > 0 && DiskAnalyzeList.Children[^1] is Border lastBlock)
            lastBlock.BorderThickness = new Thickness(0, 0, 0, 1);

        _diskAnalyzeAllRenderCap = DiskAnalyzerView.NextChunkCap(oldCount, filtered.Count, DiskAnalyzerView.AnalyzeChunkSize);
        var slice = DiskAnalyzerView.SliceRootPage(filtered, DiskAnalyzeLimitMode.All, _diskAnalyzeAllRenderCap, hiddenTinyCount);
        int newCount = slice.RenderCount;
        bool hasMoreFooter = slice.HasMoreFooter;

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

        long shownSum = slice.ShownBytes;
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
            _diskDrillRenderCap = DiskAnalyzerView.DrillChunkSize;
            SetDiskRootModeChrome(isRoot: true);

            if (_diskAnalyzeCache.TryGetValue(driveRoot, out var cachedRoot))
                RenderDiskAnalyzeResults(driveRoot, cachedRoot);
            else
                Fire(() => AnalyzeDiskAsync(driveRoot), "Анализ диска");
            return;
        }

        _diskCurrentFolderPath = normalizedTarget;
        _diskDrillRenderCap = DiskAnalyzerView.DrillChunkSize;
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
            Log.Warn("Подпапки диска: " + ex.GetType().Name);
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

        var slice = DiskAnalyzerView.SliceDrillPage(contents.Subfolders, _diskDrillRenderCap);
        int totalSubs = contents.Subfolders.Count;
        int renderCount = slice.RenderCount;
        long maxBytes = Math.Max(1, Math.Max(contents.DirectFilesBytes, totalSubs > 0 ? contents.Subfolders[0].Bytes : 0));
        bool hasMoreFooter = slice.HasMoreFooter;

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

        var slice = DiskAnalyzerView.SliceDrillPage(contents.Subfolders, renderedCount);
        int remaining = slice.Remaining;
        if (remaining > 0)
        {
            int nextBatch = slice.NextBatch;
            var btnMore = new Button
            {
                Content = remaining <= DiskAnalyzerView.DrillChunkSize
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
                int targetCount = DiskAnalyzerView.NextChunkCap(renderedCount, contents.Subfolders.Count, DiskAnalyzerView.DrillChunkSize);
                AppendDiskDrillChunk(wrap, contents, renderedCount, targetCount, maxBytes, renderGen);
            };
            panel.Children.Add(btnMore);

            if (remaining > DiskAnalyzerView.DrillChunkSize)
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
            ToolTip = $"Нажми на папку, чтобы посмотреть её содержимое.\nКнопка справа откроет папку в Проводнике.\n{targetPath}",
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
            TextWrapping = TextWrapping.Wrap,
            ToolTip = displayPath,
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
            ToolTip = $"Файлы прямо внутри этой папки (без учёта подпапок).\nНажми, чтобы открыть папку в Проводнике:\n{folderPath}",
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
            TextWrapping = TextWrapping.Wrap,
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

    private static List<(string Label, string Path)> BuildBreadcrumbSegments(string driveRoot, string folderPath) =>
        DiskAnalyzerView.BuildBreadcrumbSegments(driveRoot, folderPath);

    private static string GetParentFolderPath(string folderPath, string driveRoot) =>
        DiskAnalyzerView.GetParentFolderPath(folderPath, driveRoot);

    private static string GetFolderDisplayName(string folderPath) =>
        DiskAnalyzerView.GetFolderDisplayName(folderPath);

    private static string NormalizeFolderPath(string path) =>
        DiskAnalyzerView.NormalizeFolderPath(path);

    private static string NormalizeDriveRoot(string? root) =>
        DiskAnalyzerView.NormalizeDriveRoot(root);

    private static string FormatRelativePath(string fullPath, string driveRoot, string label) =>
        DiskAnalyzerView.FormatRelativePath(fullPath, driveRoot, label);

    private static string FormatDriveCapacity(long bytes) =>
        DiskAnalyzerView.FormatDriveCapacity(bytes);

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
                RefreshExpandedCleanPreviews();
            }
        }
        Fire(UpdateCleanDiskAsync, "Диск");
        EnsureDriveBreakdownMeasured(_selectedAnalyzeDrive);
        Fire(MeasureCleanAndThenWindowsAsync, "Очистка: размер");
        foreach (var c in _clean)
            if (_cleanExpandedIds.Contains(c.Id) && CachedCleanPreview(c.Id) == null
                && _cleanPreviewPanels.TryGetValue(c.Id, out var panel))
                RenderCleanPreviewState(c, panel);
    }

    private async Task MeasureCleanAndThenWindowsAsync()
    {
        await MeasureCleanAsync(false);
        if (PageClean.IsVisible && !_cleanMeasuring && _windowsFolderBytes <= 0 && !_cleaning && !_diskAnalyzing)
            await MeasureWindowsFolderAsync();
    }

    private void EnsureDriveBreakdownMeasured(string driveRoot)
    {
        string root = NormalizeDriveRoot(driveRoot);
        if (string.IsNullOrEmpty(root)) return;

        string sysRoot = NormalizeDriveRoot(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
        if (string.Equals(_driveBreakdownRoot, root, StringComparison.OrdinalIgnoreCase)
            && _driveBreakdownCts is { IsCancellationRequested: false }) return;
        _driveBreakdownCts?.Cancel();
        if (string.Equals(root, sysRoot, StringComparison.OrdinalIgnoreCase) || _driveBreakdownCache.ContainsKey(root)) return;

        Fire(() => MeasureDriveBreakdownAsync(root), $"Диск {root.TrimEnd('\\')}: состав");
    }

    private async Task MeasureDriveBreakdownAsync(string root)
    {
        using var cts = new CancellationTokenSource();
        _driveBreakdownCts = cts;
        _driveBreakdownRoot = root;
        try
        {
            UpdateStorageBar(animate: false);
            var result = await Task.Run(() =>
            {
                var breakdown = DiskAnalyzer.AnalyzeDriveBreakdown(root, cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                long recycle = Cleaner.MeasureRecycleBin(root);
                return new DriveBreakdownState(breakdown.SystemBytes, breakdown.AppsBytes, recycle);
            }, cts.Token);

            if (cts.IsCancellationRequested || _driveBreakdownCts != cts) return;
            _driveBreakdownCache[root] = result;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Выбран другой диск или страница закрыта.
        }
        catch (Exception ex)
        {
            Log.Skip($"Состав диска {root}: {ex.GetType().Name}");
        }
        finally
        {
            if (_driveBreakdownCts == cts)
            {
                _driveBreakdownCts = null;
                _driveBreakdownRoot = null;
                if (PageClean.IsVisible) UpdateStorageBar();
            }
        }
    }

    private async Task MeasureWindowsFolderAsync()
    {
        if (_windowsMeasureCts is { IsCancellationRequested: false } || _windowsFolderBytes > 0) return;
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(winDir)) return;

        using var cts = new CancellationTokenSource();
        _windowsMeasureCts = cts;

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
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Уход со страницы или запуск анализа диска.
        }
        catch (Exception ex)
        {
            Log.Skip($"Размер папки Windows недоступен ({ex.GetType().Name}).");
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
        _cleanRowOutcomes.Clear();
        ClearCleanPreviewUi();

        CleanPaneTitle.Text = $"ОЧИСТКА · {_clean.Count} {Plural(_clean.Count, "КАТЕГОРИЯ", "КАТЕГОРИИ", "КАТЕГОРИЙ").ToUpperInvariant()}";

        var groups = new[] { (true, "ОБЫЧНО БЕЗОПАСНО УДАЛИТЬ"), (false, "ПО ЖЕЛАНИЮ") };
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
            TextWrapping = TextWrapping.Wrap,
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

        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject orig && (IsInside(orig, previewBtn) || IsInside(orig, cb))) return;
            cb.IsChecked = cb.IsChecked != true;
        };

        g.Children.Add(cb);
        g.Children.Add(titleWrap);
        g.Children.Add(box);
        g.Children.Add(previewBtn);
        row.Child = g;

        _cleanChecks[c.Id] = cb; _cleanSizes[c.Id] = size; _cleanSizeBox[c.Id] = box;
        SetCleanSize(c);
        return row;
    }

    /// <summary>Размер в строке: «…» (считаем), «неизвестно», «Пусто» или число (с пометкой неполной оценки при лимите 20 000 файлов).</summary>
    private void SetCleanSize(CleanTarget c)
    {
        if (!_cleanSizeBox.TryGetValue(c.Id, out var box) || !_cleanSizes.TryGetValue(c.Id, out var tb)) return;
        StopSpinners(box);
        _cleanRowOutcomes.Remove(c.Id);
        foreach (var x in box.Children.OfType<UIElement>().Where(x => x != tb).ToList()) box.Children.Remove(x);
        tb.Visibility = Visibility.Visible;
        bool truncated = _cleanScanTruncated.Contains(c.Id);
        var (text, tip) = CleanPreview.FormatSizeLabel(c.Size, c.Count, truncated);
        tb.Text = text;
        tb.ToolTip = tip;
        if (c.Size == -2 && _cleanMeasuring)
            box.Children.Insert(0, Spinner());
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
        foreach (var c in _clean)
        {
            if (!_cleanSizes.TryGetValue(c.Id, out var tb) || _cleanRowOutcomes.ContainsKey(c.Id)) continue;
            bool big = c.Size >= 100L << 20;
            bool truncated = _cleanScanTruncated.Contains(c.Id);
            tb.Foreground = B(big || truncated ? "Warn" : "Sub");
            tb.FontWeight = big ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    /// <summary>Живая сводка: футер левой панели, подсветка активного пресета и сегмент «Можно очистить» в верхней шкале.</summary>
    private void UpdateCleanSummary(bool allowAnimation = true, double barDurationMs = DiskBarAnimDurationMs)
    {
        int sel = 0;
        long sum = 0, foundSum = 0;
        bool anySel = false, anyFound = false, selPending = false, anySelTruncated = false;
        bool matchesSafe = _cleanChecks.Count > 0, matchesCaches = _cleanChecks.Count > 0;

        foreach (var c in _clean)
        {
            if (c.Size >= 0) { anyFound = true; foundSum += c.Size; }

            bool isChecked = _cleanChecks.TryGetValue(c.Id, out var cb) && cb.IsChecked == true;
            if (isChecked != c.Default) matchesSafe = false;
            if (isChecked != (c.Default || CachePresetExtraIds.Contains(c.Id))) matchesCaches = false;

            if (!isChecked) continue;
            sel++;
            if (_cleanScanTruncated.Contains(c.Id)) anySelTruncated = true;
            if (c.Size >= 0) { anySel = true; sum += c.Size; }
            else if (c.Size == -2) selPending = true;
        }

        _cleanFoundTotalBytes = foundSum;
        _cleanSelectedTotalBytes = anySel && sum > 0 ? sum : 0;
        _cleanAnyMeasured = anyFound;

        string selText = sel == 0
            ? "0 КБ"
            : anySel && (sum > 0 || !(_cleanMeasuring && selPending))
                ? (anySelTruncated ? $"от {Sh.Size(sum)}" : Sh.Size(sum))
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
            CleanTotal.ToolTip = anySelTruncated ? CleanPreview.ScanLimitToolTip : null;
            CleanDoneBox.Visibility = Visibility.Collapsed;
            CleanLogLink.Visibility = Visibility.Collapsed;
        }
        CleanCount.Text = sel == 0
            ? "НИЧЕГО НЕ ВЫБРАНО"
            : anySelTruncated
                ? $"ВЫБРАНО {sel} ИЗ {_cleanChecks.Count} · НЕПОЛНАЯ ОЦЕНКА"
                : $"ВЫБРАНО {sel} ИЗ {_cleanChecks.Count}";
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
            var drives = await Task.Run(CleanDriveSnapshot.ReadFixed);
            if (gen != _cleanDiskGen) return;

            _fixedDrives = drives;
            RebuildDiskDriveTabs(_fixedDrives, sysRoot);
            UpdateDiskAnalyzeHeader();
            UpdateStorageBar(animate: true);
        }
        catch (Exception ex) { Log.Skip("Диск: " + ex.GetType().Name); }
    }

    private void RebuildDiskDriveTabs(List<CleanDriveSnapshot> drives, string sysRoot)
    {
        if (drives.Count == 0)
        {
            DiskDriveTabs.Children.Clear();
            _diskDriveTabs.Clear();
            DiskDriveTabsBox.Visibility = Visibility.Collapsed;
            DiskFreeValue.Text = "—";
            DiskTotalValue.Text = "";
            DiskBarLegend.Children.Clear();
            StopCleanAnimations();
            _barInitialized = false;
            ApplyBarShares(0, 0, 0, 0, 1, keepVisibleForTransition: false);
            return;
        }

        string current = NormalizeDriveRoot(_selectedAnalyzeDrive);
        if (!drives.Any(d => string.Equals(NormalizeDriveRoot(d.Name), current, StringComparison.OrdinalIgnoreCase)))
        {
            var fallback = drives.FirstOrDefault(d => string.Equals(NormalizeDriveRoot(d.Name), sysRoot, StringComparison.OrdinalIgnoreCase)) ?? drives[0];
            current = NormalizeDriveRoot(fallback.Name);
            _selectedAnalyzeDrive = current;
        }

        bool rebuild = drives.Count != _diskDriveTabs.Count || drives.Any(d => !_diskDriveTabs.ContainsKey(d.Name));
        if (rebuild)
        {
            DiskDriveTabs.Children.Clear();
            _diskDriveTabs.Clear();
            DiskDriveTabsBox.Visibility = Visibility.Visible;
        }

        _suppressDriveTab = true;
        try
        {
            foreach (var d in drives)
            {
                string root = d.Name;
                string letter = d.Name.TrimEnd('\\');
                bool isSys = string.Equals(root, sysRoot, StringComparison.OrdinalIgnoreCase);
                string cap = FormatDriveCapacity(d.TotalSize);
                string label = isSys ? $"Диск {letter} (Система · {cap})" : $"Диск {letter} ({cap})";

                if (!_diskDriveTabs.TryGetValue(root, out var rb))
                {
                    rb = new RadioButton
                    {
                        Style = (Style)FindResource("Seg"),
                        GroupName = "diskWorkbenchDrive",
                        FontSize = 12,
                        Padding = new Thickness(12, 5, 12, 5)
                    };
                    rb.Checked += (_, _) => OnDriveTabSelected(root);
                    _diskDriveTabs[root] = rb;
                    DiskDriveTabs.Children.Add(rb);
                }
                rb.Content = label;
                rb.IsChecked = string.Equals(root, current, StringComparison.OrdinalIgnoreCase);
                rb.ToolTip = $"Диск {letter}: свободно {Sh.Size(d.AvailableFreeSpace)} из {Sh.Size(d.TotalSize)}";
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
        var drive = _fixedDrives.FirstOrDefault(d => string.Equals(d.Name, current, StringComparison.OrdinalIgnoreCase))
            ?? _fixedDrives[0];

        bool isSys = string.Equals(drive.Name, sysRoot, StringComparison.OrdinalIgnoreCase);
        var nonSysState = isSys ? null : _driveBreakdownCache.GetValueOrDefault(drive.Name);
        var usage = isSys
            ? drive.Usage(_cleanSelectedTotalBytes, _windowsFolderBytes)
            : drive.Usage(nonSysState?.CleanableBytes ?? 0, nonSysState?.SystemBytes ?? 0, nonSysState?.AppsBytes ?? 0);
        var (total, free, winBytes, appsBytes, dataBytes, cleanable) = usage;
        bool low = free < total / 10;

        DiskFreeValue.Text = Sh.Size(free);
        DiskFreeValue.Foreground = low ? B("Warn") : B("Text");
        DiskTotalValue.Text = $"из {Sh.Size(total)}";

        var (targetWin, targetApps, targetData, targetClean, targetFree) = usage.Shares(minCleanShare: 0.009);
        targetFree = Math.Max(0.0001, targetFree);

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
            string busySuffix = string.Equals(_driveBreakdownRoot, current, StringComparison.OrdinalIgnoreCase) ? " (анализ…)" : "";
            DiskBarLegend.Children.Add(LegendItem(B("Accent"), 0.72, false, $"Занято · {Sh.Size(dataBytes)}{busySuffix}"));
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
    /// Подсчёт размера в фоне с общим лимитом параллельности, отменой и проверкой поколения:
    /// строки заполняются по одной, порядок не меняется, устаревшие ответы отбрасываются.
    /// </summary>
    private async Task MeasureCleanAsync(bool force)
    {
        if (_cleaning) return;
        if (!force && _cleanMeasuring) return;

        var todo = _clean.Where(c => force || c.Size == -2 || !_cleanMeasuredAt.TryGetValue(c.Id, out var at) || DateTime.Now - at > TimeSpan.FromMinutes(2)).ToList();
        if (todo.Count == 0) { UpdateCleanSummary(); return; }

        int gen = ++_cleanMeasureGen;
        _cleanMeasuring = true;
        if (force)
        {
            var todoIds = todo.Select(c => c.Id).ToArray();
            _cleanScans.Invalidate(todoIds);
            InvalidateCleanPreviewCache(todoIds, cancelScans: false);
        }
        foreach (var c in todo)
        {
            if (force)
            {
                c.Size = -2;
                _cleanMeasuredAt.TryRemove(c.Id, out _);
                _cleanScanTruncated.Remove(c.Id);
            }
            if (c.Size == -2) SetCleanSize(c);
            if (_cleanExpandedIds.Contains(c.Id) && _cleanPreviewPanels.TryGetValue(c.Id, out var panel))
                ShowCleanScanning(panel);
        }
        UpdateCleanSummary(allowAnimation: false);
        try
        {
            await Task.WhenAll(todo.Select(c => ScanCleanTargetAsync(c, measuring: true)));
        }
        finally
        {
            if (!_isClosed && gen == _cleanMeasureGen)
            {
                _cleanMeasuring = false;
                foreach (var c in _clean) if (c.Size == -2) SetCleanSize(c);
                HighlightBiggestClean();
                UpdateCleanSummary();
            }
        }
    }

    private void CancelCleanMeasurements(bool diskOnly = false)
    {
        _cleanMeasureGen++;
        _cleanMeasuring = false;
        if (diskOnly) _cleanScans.CancelScope(CleanScanScopes.Disk);
        else _cleanScans.CancelAll();
    }

    /// <summary>«Пересчитать» — после того как что-то удалили.</summary>
    private Task ScanAsync() => _busy ? Task.CompletedTask
        : Task.WhenAll(UpdateCleanDiskAsync(), MeasureCleanAsync(true));

    /// <summary>Итог в сводке («Освобождено …»). hide — через 15 секунд плавно вернуться к живой сводке.</summary>
    private void ShowCleanTotal(string label, string value, bool hide, string? bannerText = null, string? toneBrushKey = null)
    {
        _cleanTotalTimer?.Stop();
        CleanTotal.BeginAnimation(OpacityProperty, null);
        CleanTotal.Opacity = 1;
        _cleanDone = hide;
        string tone = string.IsNullOrWhiteSpace(toneBrushKey) ? (hide ? "Ok" : "Text") : toneBrushKey;
        CleanCount.Text = label.ToUpperInvariant();
        CleanTotal.Text = value;
        CleanTotal.ToolTip = null;
        CleanTotal.Foreground = B(tone);
        CleanDoneText.Foreground = B(tone);
        CleanDoneText.Text = hide ? (bannerText ?? $"Очистка завершена: освобождено {value}.") : "";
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

    private void CleanRowOutcome(CleanTarget c, CleanItemExecutionResult item)
    {
        if (!_cleanSizeBox.TryGetValue(c.Id, out var box) || !_cleanSizes.TryGetValue(c.Id, out var tb)) return;
        StopSpinners(box);
        foreach (var x in box.Children.OfType<UIElement>().Where(x => x != tb).ToList()) box.Children.Remove(x);
        var presentation = CleanBatchRunner.FormatRowPresentation(item);
        _cleanRowOutcomes[c.Id] = item.Kind;
        tb.Visibility = Visibility.Visible;
        tb.Text = presentation.Text;
        tb.Foreground = B(presentation.BrushKey);
        tb.FontWeight = FontWeights.Normal;
        tb.ToolTip = presentation.ToolTip;
    }

    private static QState MapCleanQueueState(CleanItemOutcomeKind kind) => kind switch
    {
        CleanItemOutcomeKind.Succeeded => QState.Done,
        CleanItemOutcomeKind.Failed => QState.Fail,
        CleanItemOutcomeKind.Skipped => QState.Skipped,
        _ => QState.Cancelled
    };

    private Task CleanAsync() => CleanSelectedAsync(null);
    private Task CleanSelectedAsync(CleanTarget? only)
    {
        var selected = AdvicePolicy.CleanupSelection(_clean, only, c => _cleanChecks.TryGetValue(c.Id, out var cb) && cb.IsChecked == true).ToList();
        var snapshot = CleanOperationDispatch.CreateCleanRunSnapshot(selected, only != null ? CleanName(only) : null);
        if (snapshot.TargetIds.Count == 0)
        {
            SetStatus("Отметь хотя бы один пункт для очистки", detectError: false);
            return Task.CompletedTask;
        }

        return SubmitOrExecuteAsync(snapshot.Title, () => ExecuteCleanRunAsync(snapshot), snapshot.DedupeKey);
    }

    private async Task ExecuteCleanRunAsync(CleanRunRequestSnapshot snapshot)
    {
        var sel = CleanOperationDispatch.ResolveTargetsFromSnapshot(_clean, snapshot);
        if (sel.Count == 0)
        {
            SetStatus("Выбранные категории очистки больше недоступны.", detectError: false);
            return;
        }

        if (sel.Any(c => !c.NeedsAdmin) && BlockIfForeignProfile("Очистка профиля")) return;
        if (sel.Any(c => c.Recycle) && !Ask("Удалённые из Корзины файлы вернуть нельзя. Очистить Корзину?", "Корзина", MessageBoxImage.Warning, "Очистить Корзину")) return;
        if (sel.Any(c => c.Leftovers) && !Ask("Папки остатков могут содержать настройки и сохранения, в том числе от переносных программ. Удалённые папки нельзя вернуть через откат. Продолжить?",
            "Остатки программ", MessageBoxImage.Warning, "Удалить остатки")) return;

        ++_adviceCleanGeneration;
        CancelCleanMeasurements();
        foreach (var c in _clean)
            if (_cleanExpandedIds.Contains(c.Id) && (sel.Contains(c) || CachedCleanPreview(c.Id) == null))
                ToggleCleanPreview(c);
        try { _windowsMeasureCts?.Cancel(); } catch (ObjectDisposedException) { }
        foreach (var c in _clean) if (c.Size == -2) SetCleanSize(c);

        _cleaning = true;
        UpdateCleanSummary(allowAnimation: false);
        bool started;
        CleanBatchSummary? batchSummary = null;
        QueueStart("Очистка", sel.Select(c => c.Name));
        var stop = QueueStopToken;
        try
        {
            started = await Busy("Чищу…", () =>
            {
                Log.Head("Очистка");
                batchSummary = CleanBatchRunner.Execute(
                    sel,
                    isStopRequested: () => stop.IsCancellationRequested || _qStop,
                    executeItem: (c, idx, total) =>
                    {
                        string step = $" ({idx + 1} из {total})";
                        void Progress(string msg) => Dispatcher.BeginInvoke(() => SetStatus(msg.EndsWith("…") ? msg[..^1] + step + "…" : msg + step));
                        Progress(c.Recycle ? "Чищу Корзину…" : c.Dism ? "Удаляю старые копии обновлений Windows (обычно 5-30 минут)…" : "Чищу: " + CleanName(c) + "…");
                        return Cleaner.CleanDetailed(c, Progress);
                    },
                    onItemStarting: (idx, c, total) =>
                    {
                        QueueSet(idx, QState.Now);
                        Dispatcher.BeginInvoke(() => { CleanRowBusy(c); BtnClean.Content = $"Чищу… {idx + 1}/{total}"; });
                    },
                    onItemFinished: (idx, c, item) =>
                    {
                        var qState = MapCleanQueueState(item.Kind);
                        string? note = item.Kind == CleanItemOutcomeKind.Succeeded
                            ? (item.FreedUnavailable && item.FreedBytes == 0 ? "измерить не удалось" : Sh.Size(item.FreedBytes))
                            : item.Message;
                        QueueSet(idx, qState, note);
                        Dispatcher.BeginInvoke(() => CleanRowOutcome(c, item));
                    },
                    onItemException: (c, ex) => Log.Warn($"Очистка ({c.Id}): {ex.GetType().Name}"));

                Log.Head(batchSummary.TotalFreedBytes == 0 && batchSummary.AnyFreedUnavailable
                    ? "Очистка завершена: измерить освобождённое место не удалось"
                    : $"Всего освобождено: {Sh.Size(batchSummary.TotalFreedBytes)}");
                foreach (var line in batchSummary.LogLines)
                    Log.Write(line);
            });
        }
        finally { _cleaning = false; await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background); QueueFinish(); }

        if (_isClosed) return;
        if (!started || batchSummary == null)
        {
            foreach (var c in _clean) SetCleanSize(c);
            HighlightBiggestClean();
            UpdateCleanSummary(allowAnimation: false);
            return;
        }

        await FinishCleanAsync(sel, batchSummary, rebuildList: false);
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

    /// <summary>Invalidates cached sizes, scan snapshots, and preview cache for categories affected by cleanup.</summary>
    private List<CleanTarget> InvalidateCleanCategoriesAfterChanges(IEnumerable<string>? ids, bool cleanedRecycle = false, bool refreshVisibleUi = false)
    {
        if (ids == null) return new List<CleanTarget>();
        var idSet = new HashSet<string>(ids.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.OrdinalIgnoreCase);
        if (idSet.Count == 0) return new List<CleanTarget>();

        ++_adviceCleanGeneration;
        _cleanScans.Invalidate(idSet);

        var affectedTargets = _clean.Where(c => idSet.Contains(c.Id)).ToList();
        ResetCleanedTargets(affectedTargets, _cleanMeasuredAt);
        foreach (var id in idSet)
        {
            _cleanMeasuredAt.TryRemove(id, out _);
            _cleanScanTruncated.Remove(id);
            _cleanPreviewCache.Remove(id);
            if (_cleanExpandedIds.Contains(id) && _cleanPreviewPanels.TryGetValue(id, out var panel))
                panel.Child = null;
        }

        if (cleanedRecycle)
        {
            _adviceRecycle = 0;
            foreach (var key in _driveBreakdownCache.Keys.ToList())
                _driveBreakdownCache[key] = _driveBreakdownCache[key] with { CleanableBytes = 0 };
            UpdateHomeQuickStats();
        }

        string sysRoot = NormalizeDriveRoot(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
        bool onlyRecycle = idSet.Count == 1 && idSet.Contains("recycle");
        if (!onlyRecycle)
            _driveBreakdownCache.Remove(sysRoot);

        if (refreshVisibleUi && !_isClosed && PageClean != null && PageClean.IsVisible && !_cleaning)
        {
            foreach (var t in affectedTargets)
                if (!_cleanRowOutcomes.ContainsKey(t.Id)) SetCleanSize(t);
            HighlightBiggestClean();
            UpdateCleanSummary(allowAnimation: false);
            RefreshExpandedCleanPreviews();
        }

        return affectedTargets;
    }

    /// <summary>Unified post-cleanup handler: resets only affected targets, invalidates caches, updates banner tone, disk bar, and advice.</summary>
    private Task FinishCleanAsync(IReadOnlyCollection<CleanTarget> sel, CleanBatchSummary summary, bool rebuildList, string? warning = null)
    {
        var affectedIds = CleanBatchRunner.GetAffectedTargetIds(summary);
        var succeededIds = summary.Items
            .Where(i => i.Kind == CleanItemOutcomeKind.Succeeded)
            .Select(i => i.TargetId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        bool cleanedRecycle = sel.Any(c => c.Recycle && succeededIds.Contains(c.Id));
        var executedTargets = InvalidateCleanCategoriesAfterChanges(affectedIds, cleanedRecycle: cleanedRecycle, refreshVisibleUi: false);

        long freed = summary.TotalFreedBytes;
        bool onlyRecycle = executedTargets.Count > 0 && executedTargets.All(c => c.Recycle);
        if (rebuildList) BuildCleanList(keepChecks: true);
        string totalValue = freed == 0 && summary.AnyFreedUnavailable ? "не удалось измерить" : Sh.Size(freed);
        ShowCleanTotal("Освобождено", totalValue, hide: true, bannerText: summary.BannerText, toneBrushKey: summary.BannerToneBrushKey);

        string sysRoot = NormalizeDriveRoot(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
        UpdateCleanSummary(allowAnimation: true, barDurationMs: DiskBarPostCleanDurationMs);
        if (freed > 0 && summary.IsFullSuccess)
            PulseDiskStorageCardAccent();
        Fire(UpdateCleanDiskAsync, "Диск");
        if (executedTargets.Count > 0 && !onlyRecycle && string.Equals(NormalizeDriveRoot(_selectedAnalyzeDrive), sysRoot, StringComparison.OrdinalIgnoreCase))
            EnsureDriveBreakdownMeasured(_selectedAnalyzeDrive);
        if (!string.IsNullOrEmpty(warning)) Warn(warning);
        if (summary.FailedCount > 0) SetError(summary.StatusText);
        else SetStatus(summary.StatusText, detectError: false);
        if (executedTargets.Count > 0)
            Fire(() => RefreshCleanupAdviceAsync(executedTargets), "Очистка: советы");
        if (executedTargets.Count > 0)
        {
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
        }
        return Task.CompletedTask;
    }
}

internal enum CleanDispatchOutcome
{
    Executed,
    NotApplicable,
    BlockedByWindowsBusy,
    BlockedByRunningProcesses,
    DeclinedByUser
}

internal sealed record DiskOptimizeRequestSnapshot(
    IReadOnlyList<string> Drives,
    string DedupeKey,
    string Title,
    IReadOnlyList<Tools.OptimizeVolumeTarget>? Volumes = null)
{
    internal IReadOnlyList<Tools.OptimizeVolumeTarget> EffectiveVolumes =>
        Volumes ?? Drives.Select(d => new Tools.OptimizeVolumeTarget(d)).ToArray();
}

internal sealed record WinSxSRequestSnapshot(
    string TargetDrive,
    string DedupeKey,
    string Title);

internal sealed record CleanRunRequestSnapshot(
    IReadOnlyList<string> TargetIds,
    string DedupeKey,
    string Title);

internal readonly record struct CleanDispatchSubmission(
    bool RanImmediately,
    bool Queued,
    bool Duplicate,
    int QueuePosition,
    string DedupeKey,
    CleanDispatchOutcome? ImmediateOutcome);

/// <summary>
/// Pure snapshot, dedupe-key, applicability, and unified confirmation/guard dispatch helpers
/// for disk optimization, WinSxS cleanup, and disk cleanup runs.
/// </summary>
internal static class CleanOperationDispatch
{
    internal static IReadOnlyList<string> NormalizeDrives(IEnumerable<string>? drives)
    {
        if (drives == null) return Array.Empty<string>();
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in drives)
        {
            string? letter = NormalizeDriveLetter(raw);
            if (letter != null) set.Add(letter);
        }
        if (set.Count == 0) return Array.Empty<string>();
        var sorted = set.ToArray();
        Array.Sort(sorted, StringComparer.OrdinalIgnoreCase);
        return sorted;
    }

    internal static string? NormalizeDriveLetter(string? drive)
    {
        if (string.IsNullOrWhiteSpace(drive)) return null;
        string trimmed = drive.Trim();
        if (trimmed.Length == 0 || !char.IsAsciiLetter(trimmed[0])) return null;
        if (trimmed.Length == 1) return char.ToUpperInvariant(trimmed[0]).ToString();
        if (trimmed[1] == ':') return char.ToUpperInvariant(trimmed[0]).ToString();
        return null;
    }

    internal static IReadOnlyList<string> NormalizeTargetIds(IEnumerable<string>? ids)
    {
        if (ids == null) return Array.Empty<string>();
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in ids)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            set.Add(raw.Trim().ToLowerInvariant());
        }
        if (set.Count == 0) return Array.Empty<string>();
        var sorted = set.ToArray();
        Array.Sort(sorted, StringComparer.OrdinalIgnoreCase);
        return sorted;
    }

    internal static string BuildOptimizeDisksKey(IEnumerable<string>? drives)
    {
        var normalized = NormalizeDrives(drives);
        return normalized.Count == 0
            ? "clean:optimize:none"
            : "clean:optimize:" + string.Join(",", normalized);
    }

    internal static string BuildOptimizeDisksKey(IEnumerable<Tools.OptimizeVolumeTarget>? volumes)
    {
        var normalized = NormalizeVolumeTargets(volumes);
        if (normalized.Count == 0) return "clean:optimize:none";
        if (normalized.All(v => !v.HasIdentity))
            return "clean:optimize:" + string.Join(",", normalized.Select(v => v.DriveLetter));

        var tokens = normalized.Select(v =>
        {
            string? idPart = v.VolumeGuidPath ??
                             (v.VolumeSerialNumber.HasValue ? $"serial:{v.VolumeSerialNumber.Value:X8}" : null) ??
                             v.DevicePath;
            return string.IsNullOrWhiteSpace(idPart)
                ? v.DriveLetter
                : $"{v.DriveLetter}={idPart.ToLowerInvariant()}";
        });
        return "clean:optimize:" + string.Join(",", tokens);
    }

    internal static IReadOnlyList<Tools.OptimizeVolumeTarget> NormalizeVolumeTargets(IEnumerable<Tools.OptimizeVolumeTarget>? volumes)
    {
        if (volumes == null) return Array.Empty<Tools.OptimizeVolumeTarget>();
        var map = new Dictionary<string, Tools.OptimizeVolumeTarget>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in volumes)
        {
            var norm = Tools.NormalizeVolumeTarget(raw);
            if (norm != null) map[norm.DriveLetter] = norm;
        }
        if (map.Count == 0) return Array.Empty<Tools.OptimizeVolumeTarget>();
        return map.Values.OrderBy(v => v.DriveLetter, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string BuildWinSxSKey(string? systemDrive = null)
    {
        string target = NormalizeDriveLetter(systemDrive) ?? "online";
        return "clean:winsxs:" + target;
    }

    internal static string BuildCleanRunKey(IEnumerable<string>? targetIds)
    {
        var normalized = NormalizeTargetIds(targetIds);
        return normalized.Count == 0
            ? "clean:run:none"
            : "clean:run:" + string.Join(",", normalized);
    }

    internal static DiskOptimizeRequestSnapshot CreateDiskOptimizeSnapshot(IEnumerable<string>? drives)
    {
        var normalized = NormalizeDrives(drives);
        string key = BuildOptimizeDisksKey(normalized);
        string title = normalized.Count > 0
            ? $"Оптимизация дисков ({string.Join(", ", normalized.Select(d => d + ":"))})"
            : "Оптимизация дисков";
        var volumes = normalized.Select(d => new Tools.OptimizeVolumeTarget(d)).ToArray();
        return new DiskOptimizeRequestSnapshot(normalized, key, title, volumes);
    }

    internal static DiskOptimizeRequestSnapshot CreateDiskOptimizeSnapshot(IEnumerable<Tools.OptimizeVolumeTarget>? volumes)
    {
        var normalized = NormalizeVolumeTargets(volumes);
        var letters = normalized.Select(v => v.DriveLetter).ToArray();
        string key = BuildOptimizeDisksKey(normalized);
        string title = letters.Length > 0
            ? $"Оптимизация дисков ({string.Join(", ", letters.Select(d => d + ":"))})"
            : "Оптимизация дисков";
        return new DiskOptimizeRequestSnapshot(letters, key, title, normalized);
    }

    internal static IReadOnlyList<Tools.OptimizeVolumeTarget> ResolveOptimizeVolumes(
        DiskOptimizeRequestSnapshot? snapshot,
        IEnumerable<Tools.OptimizeVolumeTarget>? liveFixedNtfsVolumes) =>
        snapshot == null
            ? Array.Empty<Tools.OptimizeVolumeTarget>()
            : Tools.IntersectOptimizeVolumes(snapshot.EffectiveVolumes, liveFixedNtfsVolumes);

    internal static string FormatOptimizeConfirmMessage(IReadOnlyList<Tools.OptimizeVolumeTarget> targets)
    {
        string labels = string.Join(", ", targets.Select(v => v.DriveLetter + ":"));
        string header = targets.Count == 1
            ? $"Будет оптимизирован диск: {labels}."
            : $"Будут оптимизированы диски: {labels}.";
        return header + "\n\n" +
            "Для твердотельного накопителя (SSD) Windows сообщит ему, какие ячейки больше не используются; для жёсткого диска (HDD) упорядочит файлы.\n\n" +
            "Личные файлы не удаляются. Флешки и внешние диски не затрагиваются.\n" +
            "Обычно занимает от пары минут до часа, зависит от типа и объёма диска.";
    }

    internal static async Task<CleanDispatchOutcome> ExecuteDiskOptimizeGuardedAsync(
        DiskOptimizeRequestSnapshot snapshot,
        Func<IReadOnlyList<Tools.OptimizeVolumeTarget>> getLiveFixedNtfsVolumes,
        Func<bool> isWindowsBusy,
        Func<bool> isBlockedByRunningProcesses,
        Func<IReadOnlyList<Tools.OptimizeVolumeTarget>, string, bool> confirm,
        Func<IReadOnlyList<Tools.OptimizeVolumeTarget>, Task> execute,
        Action? onNotApplicable = null,
        Action? onWindowsBusy = null,
        Action? onRunningProcesses = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(getLiveFixedNtfsVolumes);
        ArgumentNullException.ThrowIfNull(isWindowsBusy);
        ArgumentNullException.ThrowIfNull(isBlockedByRunningProcesses);
        ArgumentNullException.ThrowIfNull(confirm);
        ArgumentNullException.ThrowIfNull(execute);

        var initialTargets = ResolveOptimizeVolumes(snapshot, getLiveFixedNtfsVolumes());
        if (initialTargets.Count == 0)
        {
            onNotApplicable?.Invoke();
            return CleanDispatchOutcome.NotApplicable;
        }

        if (isWindowsBusy())
        {
            onWindowsBusy?.Invoke();
            return CleanDispatchOutcome.BlockedByWindowsBusy;
        }

        if (isBlockedByRunningProcesses())
        {
            onRunningProcesses?.Invoke();
            return CleanDispatchOutcome.BlockedByRunningProcesses;
        }

        string confirmMessage = FormatOptimizeConfirmMessage(initialTargets);
        if (!confirm(initialTargets, confirmMessage))
            return CleanDispatchOutcome.DeclinedByUser;

        // Re-check dynamic guards and re-intersect confirmed volumes after modal confirmation closes.
        if (isWindowsBusy())
        {
            onWindowsBusy?.Invoke();
            return CleanDispatchOutcome.BlockedByWindowsBusy;
        }

        if (isBlockedByRunningProcesses())
        {
            onRunningProcesses?.Invoke();
            return CleanDispatchOutcome.BlockedByRunningProcesses;
        }

        var finalTargets = Tools.IntersectOptimizeVolumes(initialTargets, getLiveFixedNtfsVolumes());
        if (finalTargets.Count == 0)
        {
            onNotApplicable?.Invoke();
            return CleanDispatchOutcome.NotApplicable;
        }

        await execute(finalTargets);
        return CleanDispatchOutcome.Executed;
    }

    internal static WinSxSRequestSnapshot CreateWinSxSSnapshot(string? systemDrive = null)
    {
        string target = NormalizeDriveLetter(systemDrive) ?? "online";
        string key = BuildWinSxSKey(target);
        return new WinSxSRequestSnapshot(target, key, "Глубокая очистка обновлений Windows");
    }

    internal static CleanRunRequestSnapshot CreateCleanRunSnapshot(IEnumerable<CleanTarget>? selectedTargets, string? singleTargetName = null)
    {
        var list = selectedTargets?.Where(t => t != null && !string.IsNullOrWhiteSpace(t.Id)).ToList()
            ?? new List<CleanTarget>();
        var normalizedIds = NormalizeTargetIds(list.Select(t => t.Id));
        string key = BuildCleanRunKey(normalizedIds);
        string title = !string.IsNullOrWhiteSpace(singleTargetName)
            ? $"Очистка: {singleTargetName.Trim()}"
            : normalizedIds.Count == 1
                ? $"Очистка: {list[0].Name}"
                : normalizedIds.Count > 1
                    ? $"Очистка диска ({normalizedIds.Count})"
                    : "Очистка диска";
        return new CleanRunRequestSnapshot(normalizedIds, key, title);
    }

    internal static bool AreOptimizeDrivesApplicable(IReadOnlyList<string>? snapshotDrives, IEnumerable<string>? liveFixedNtfsDrives)
    {
        if (snapshotDrives == null || snapshotDrives.Count == 0) return false;
        var live = new HashSet<string>(NormalizeDrives(liveFixedNtfsDrives), StringComparer.OrdinalIgnoreCase);
        if (live.Count == 0) return false;
        return snapshotDrives.Any(d =>
        {
            string? letter = NormalizeDriveLetter(d);
            return letter != null && live.Contains(letter);
        });
    }

    internal static bool IsWinSxSApplicable(string? targetDrive, bool systemDirectoryExists, bool rebootRequired)
    {
        if (!systemDirectoryExists || rebootRequired) return false;
        if (string.Equals(targetDrive, "online", StringComparison.OrdinalIgnoreCase)) return true;
        return NormalizeDriveLetter(targetDrive) != null;
    }

    internal static List<CleanTarget> ResolveTargetsFromSnapshot(IEnumerable<CleanTarget>? catalog, CleanRunRequestSnapshot? snapshot)
    {
        if (catalog == null || snapshot == null || snapshot.TargetIds.Count == 0)
            return new List<CleanTarget>();
        var wanted = new HashSet<string>(snapshot.TargetIds, StringComparer.OrdinalIgnoreCase);
        return catalog.Where(c => c != null && wanted.Contains(c.Id)).ToList();
    }

    /// <summary>
    /// Unified guard pipeline used by both immediate and queued execution:
    /// re-checks applicability, Windows busy state, running processes, and shows confirmation before running executor.
    /// </summary>
    internal static async Task<CleanDispatchOutcome> ExecuteGuardedAsync(
        Func<bool> isApplicable,
        Func<bool> isWindowsBusy,
        Func<bool> isBlockedByRunningProcesses,
        Func<bool> confirm,
        Func<Task> execute,
        Action? onNotApplicable = null,
        Action? onWindowsBusy = null,
        Action? onRunningProcesses = null)
    {
        ArgumentNullException.ThrowIfNull(isApplicable);
        ArgumentNullException.ThrowIfNull(isWindowsBusy);
        ArgumentNullException.ThrowIfNull(isBlockedByRunningProcesses);
        ArgumentNullException.ThrowIfNull(confirm);
        ArgumentNullException.ThrowIfNull(execute);

        if (!isApplicable())
        {
            onNotApplicable?.Invoke();
            return CleanDispatchOutcome.NotApplicable;
        }

        if (isWindowsBusy())
        {
            onWindowsBusy?.Invoke();
            return CleanDispatchOutcome.BlockedByWindowsBusy;
        }

        if (isBlockedByRunningProcesses())
        {
            onRunningProcesses?.Invoke();
            return CleanDispatchOutcome.BlockedByRunningProcesses;
        }

        if (!confirm())
            return CleanDispatchOutcome.DeclinedByUser;

        // Re-check dynamic busy/process guards after modal dialog closes.
        if (isWindowsBusy())
        {
            onWindowsBusy?.Invoke();
            return CleanDispatchOutcome.BlockedByWindowsBusy;
        }

        if (isBlockedByRunningProcesses())
        {
            onRunningProcesses?.Invoke();
            return CleanDispatchOutcome.BlockedByRunningProcesses;
        }

        await execute();
        return CleanDispatchOutcome.Executed;
    }

    /// <summary>Routes immediate vs queued execution through a single unified handler with snapshot dedupe key.</summary>
    internal static async Task<CleanDispatchSubmission> SubmitOrEnqueueAsync(
        TaskQueue queue,
        bool isBusy,
        string title,
        string dedupeKey,
        Func<Task<CleanDispatchOutcome>> unifiedHandler)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(unifiedHandler);

        if (!isBusy && queue.Count == 0)
        {
            var outcome = await unifiedHandler();
            return new CleanDispatchSubmission(
                RanImmediately: true,
                Queued: false,
                Duplicate: false,
                QueuePosition: 0,
                DedupeKey: dedupeKey,
                ImmediateOutcome: outcome);
        }

        var res = queue.Enqueue(title, async () => { _ = await unifiedHandler(); }, dedupeKey);
        return new CleanDispatchSubmission(
            RanImmediately: false,
            Queued: res.Added,
            Duplicate: res.Duplicate,
            QueuePosition: res.Position,
            DedupeKey: dedupeKey,
            ImmediateOutcome: null);
    }
}

internal enum CleanItemOutcomeKind
{
    Succeeded,
    Skipped,
    Failed,
    Unstarted
}

internal sealed record CleanItemExecutionResult(
    string TargetId,
    string TargetName,
    CleanItemOutcomeKind Kind,
    long FreedBytes,
    string? Message,
    bool FreedUnavailable = false);

internal sealed record CleanRowPresentation(
    string Text,
    string BrushKey,
    bool HasGreenCheckmark,
    string? ToolTip);

internal sealed record CleanBatchSummary(
    IReadOnlyList<CleanItemExecutionResult> Items,
    long TotalFreedBytes,
    int SucceededCount,
    int SkippedCount,
    int FailedCount,
    int UnstartedCount,
    bool Stopped,
    bool IsFullSuccess,
    string BannerToneBrushKey,
    string BannerText,
    string StatusText,
    IReadOnlyList<string> LogLines,
    bool AnyFreedUnavailable = false);

/// <summary>
/// Pure batch execution and presentation helper for disk cleanup (main cleanup and tray actions):
/// guarantees green success checkmarks are shown only for genuinely succeeded items,
/// surfaces errors, skips, and unmeasurable freed volume sizes consistently.
/// </summary>
internal static class CleanBatchRunner
{
    internal const string UnstartedMessage = "Очистка остановлена до запуска этого пункта";

    internal static List<CleanTarget> GetQuickCleanTargets(IEnumerable<CleanTarget>? catalog) =>
        catalog == null
            ? new List<CleanTarget>()
            : catalog.Where(x => x != null && x.Default && !x.Recycle && !x.Dism && !x.Leftovers).ToList();

    internal static IReadOnlyList<string> GetAffectedTargetIds(CleanBatchSummary? summary)
    {
        if (summary == null || summary.Items.Count == 0)
            return Array.Empty<string>();
        return summary.Items
            .Where(i => i.Kind == CleanItemOutcomeKind.Succeeded || i.Kind == CleanItemOutcomeKind.Failed)
            .Select(i => i.TargetId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static (CleanItemOutcomeKind Kind, string? Message) ClassifyOutcome(
        long priorMeasuredSize,
        int priorMeasuredCount,
        Cleaner.CleanOutcome outcome)
    {
        if (outcome.Failed)
            return (CleanItemOutcomeKind.Failed, string.IsNullOrWhiteSpace(outcome.Message) ? "Ошибка очистки" : outcome.Message);

        if (outcome.Skipped)
            return (CleanItemOutcomeKind.Skipped, string.IsNullOrWhiteSpace(outcome.Message) ? "Пропущено" : outcome.Message);

        if (!outcome.FreedUnavailable && priorMeasuredSize == 0 && priorMeasuredCount == 0 && outcome.Freed == 0)
            return (CleanItemOutcomeKind.Skipped, "Нечего очищать");

        return (CleanItemOutcomeKind.Succeeded, outcome.Message);
    }

    internal static CleanRowPresentation FormatRowPresentation(CleanItemExecutionResult item) => item.Kind switch
    {
        CleanItemOutcomeKind.Succeeded when item.FreedUnavailable && item.FreedBytes == 0 => new CleanRowPresentation(
            Text: "✓ Очищено",
            BrushKey: "Ok",
            HasGreenCheckmark: true,
            ToolTip: string.IsNullOrWhiteSpace(item.Message) ? "Не удалось измерить освобождённое место" : item.Message),
        CleanItemOutcomeKind.Succeeded when item.FreedUnavailable => new CleanRowPresentation(
            Text: "✓ от " + Sh.Size(Math.Max(0, item.FreedBytes)),
            BrushKey: "Ok",
            HasGreenCheckmark: true,
            ToolTip: string.IsNullOrWhiteSpace(item.Message) ? "Часть томов не удалось измерить" : item.Message),
        CleanItemOutcomeKind.Succeeded => new CleanRowPresentation(
            Text: "✓ " + Sh.Size(Math.Max(0, item.FreedBytes)),
            BrushKey: "Ok",
            HasGreenCheckmark: true,
            ToolTip: null),
        CleanItemOutcomeKind.Skipped => new CleanRowPresentation(
            Text: "Пропущено",
            BrushKey: "Warn",
            HasGreenCheckmark: false,
            ToolTip: string.IsNullOrWhiteSpace(item.Message) ? "Пропущено" : item.Message),
        CleanItemOutcomeKind.Failed => new CleanRowPresentation(
            Text: "Ошибка",
            BrushKey: "Bad",
            HasGreenCheckmark: false,
            ToolTip: string.IsNullOrWhiteSpace(item.Message) ? "Ошибка очистки" : item.Message),
        _ => new CleanRowPresentation(
            Text: "Остановлено",
            BrushKey: "Sub",
            HasGreenCheckmark: false,
            ToolTip: string.IsNullOrWhiteSpace(item.Message) ? UnstartedMessage : item.Message)
    };

    internal static CleanBatchSummary Execute(
        IReadOnlyList<CleanTarget> targets,
        Func<bool> isStopRequested,
        Func<CleanTarget, int, int, Cleaner.CleanOutcome> executeItem,
        Action<int, CleanTarget, int>? onItemStarting = null,
        Action<int, CleanTarget, CleanItemExecutionResult>? onItemFinished = null,
        Action<CleanTarget, Exception>? onItemException = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(isStopRequested);
        ArgumentNullException.ThrowIfNull(executeItem);

        var results = new List<CleanItemExecutionResult>(targets.Count);
        long totalFreed = 0;

        for (int i = 0; i < targets.Count; i++)
        {
            var c = targets[i];
            if (isStopRequested())
            {
                for (int j = i; j < targets.Count; j++)
                {
                    var remaining = targets[j];
                    var unstarted = new CleanItemExecutionResult(
                        remaining.Id,
                        remaining.Name,
                        CleanItemOutcomeKind.Unstarted,
                        0,
                        UnstartedMessage);
                    results.Add(unstarted);
                    onItemFinished?.Invoke(j, remaining, unstarted);
                }
                break;
            }

            onItemStarting?.Invoke(i, c, targets.Count);

            long priorSize = c.Size;
            int priorCount = c.Count;
            Cleaner.CleanOutcome raw;
            try
            {
                raw = executeItem(c, i, targets.Count);
            }
            catch (Exception ex)
            {
                onItemException?.Invoke(c, ex);
                string errMsg = MainWindow.ForPerson(ex, "Ошибка очистки");
                raw = new Cleaner.CleanOutcome(0, Skipped: false, Failed: true, Message: errMsg);
            }

            long freed = Math.Max(0, raw.Freed);
            totalFreed += freed;
            var (kind, message) = ClassifyOutcome(priorSize, priorCount, raw);
            var itemResult = new CleanItemExecutionResult(c.Id, c.Name, kind, freed, message, raw.FreedUnavailable);
            results.Add(itemResult);
            onItemFinished?.Invoke(i, c, itemResult);
        }

        return Summarize(results, totalFreed);
    }

    internal static CleanBatchSummary Summarize(IReadOnlyList<CleanItemExecutionResult> items, long totalFreed)
    {
        long freed = Math.Max(0, totalFreed);
        int succeeded = 0, skipped = 0, failed = 0, unstarted = 0;
        bool anyFreedUnavailable = false;
        var logLines = new List<string>(items.Count + 1);

        foreach (var item in items)
        {
            if (item.FreedUnavailable) anyFreedUnavailable = true;
            switch (item.Kind)
            {
                case CleanItemOutcomeKind.Succeeded:
                    succeeded++;
                    if (item.FreedUnavailable && item.FreedBytes == 0)
                        logLines.Add($"  {item.TargetName}: готово, измерить освобождённое место не удалось");
                    else if (item.FreedUnavailable)
                        logLines.Add($"  {item.TargetName}: готово, освобождено {Sh.Size(item.FreedBytes)} (часть томов не удалось измерить)");
                    else
                        logLines.Add($"  {item.TargetName}: готово, освобождено {Sh.Size(item.FreedBytes)}");
                    break;
                case CleanItemOutcomeKind.Skipped:
                    skipped++;
                    logLines.Add($"  {item.TargetName}: пропущено ({item.Message ?? "пропущено"})");
                    break;
                case CleanItemOutcomeKind.Failed:
                    failed++;
                    logLines.Add($"  {item.TargetName}: ошибка ({item.Message ?? "ошибка очистки"})");
                    break;
                default:
                    unstarted++;
                    logLines.Add($"  {item.TargetName}: не запущено (остановлено)");
                    break;
            }
        }

        string logFreedPart = freed == 0 && anyFreedUnavailable
            ? "измерить освобождённое место не удалось"
            : anyFreedUnavailable
                ? $"освобождено {Sh.Size(freed)} (часть томов не удалось измерить)"
                : $"освобождено {Sh.Size(freed)}";
        logLines.Add($"  Итого: готово {succeeded}, пропущено {skipped}, ошибок {failed}, не запущено {unstarted}, {logFreedPart}");

        bool stopped = unstarted > 0;
        bool isFullSuccess = failed == 0 && skipped == 0 && unstarted == 0 && succeeded > 0;
        string toneBrushKey = failed > 0
            ? "Bad"
            : (!isFullSuccess ? "Warn" : "Ok");

        var details = new List<string>(3);
        if (failed > 0) details.Add($"ошибок: {failed}");
        if (skipped > 0) details.Add($"пропущено: {skipped}");
        if (unstarted > 0) details.Add($"не запущено: {unstarted}");

        string prefix;
        if (stopped && failed > 0)
            prefix = $"Очистка остановлена с ошибками ({string.Join(", ", details)}).";
        else if (stopped)
            prefix = $"Очистка остановлена ({string.Join(", ", details)}).";
        else if (failed > 0)
            prefix = $"Очистка завершена с ошибками ({string.Join(", ", details)}).";
        else if (skipped > 0)
            prefix = $"Очистка завершена ({string.Join(", ", details)}).";
        else
            prefix = "Очистка завершена.";

        string freedSentence = freed == 0 && anyFreedUnavailable
            ? "Измерить освобождённое место не удалось."
            : anyFreedUnavailable
                ? $"Освобождено {Sh.Size(freed)} (часть томов не удалось измерить)."
                : $"Освобождено {Sh.Size(freed)}.";

        string bannerText = isFullSuccess && !anyFreedUnavailable
            ? $"Очистка завершена: освобождено {Sh.Size(freed)}."
            : $"{prefix} {freedSentence}";

        var top = items
            .Where(x => x.FreedBytes > 0)
            .OrderByDescending(x => x.FreedBytes)
            .Select(x => $"{x.TargetName}: {Sh.Size(x.FreedBytes)}")
            .ToList();

        string statusText = top.Count == 0
            ? $"{prefix} {freedSentence}"
            : $"{prefix} {freedSentence.TrimEnd('.')}: {string.Join("; ", top)}";

        return new CleanBatchSummary(
            Items: items,
            TotalFreedBytes: freed,
            SucceededCount: succeeded,
            SkippedCount: skipped,
            FailedCount: failed,
            UnstartedCount: unstarted,
            Stopped: stopped,
            IsFullSuccess: isFullSuccess,
            BannerToneBrushKey: toneBrushKey,
            BannerText: bannerText,
            StatusText: statusText,
            LogLines: logLines,
            AnyFreedUnavailable: anyFreedUnavailable);
    }

    internal static (CleanBatchSummary Summary, IReadOnlyList<string> AffectedIds, string Message) RunTrayQuickClean(
        IEnumerable<CleanTarget> catalog,
        Func<CleanTarget, Cleaner.CleanOutcome> executeTarget,
        Action<CleanTarget, Exception>? onException = null)
    {
        var targets = GetQuickCleanTargets(catalog);
        var summary = Execute(
            targets,
            isStopRequested: () => false,
            executeItem: (c, _, _) => executeTarget(c),
            onItemException: onException);
        var affected = GetAffectedTargetIds(summary);
        return (summary, affected, summary.StatusText);
    }

    internal static string FormatTrayRecycleMessage(CleanBatchSummary summary)
    {
        if (summary.Items.Count == 0)
            return "Не удалось найти категорию корзины.";
        var item = summary.Items[0];
        if (item.Kind == CleanItemOutcomeKind.Failed)
            return string.IsNullOrWhiteSpace(item.Message) ? "Не удалось очистить корзину." : item.Message;
        if (item.Kind == CleanItemOutcomeKind.Skipped)
            return string.Equals(item.Message, "Нечего очищать", StringComparison.OrdinalIgnoreCase)
                ? "Корзина уже пустая."
                : $"Корзина не очищена: {item.Message}.";
        if (item.FreedUnavailable && item.FreedBytes == 0)
            return "Корзина очищена, но измерить освобождённое место не удалось.";
        if (item.FreedUnavailable)
            return $"Корзина очищена. Освобождено {Sh.Size(item.FreedBytes)} (часть томов не удалось измерить).";
        return item.FreedBytes > 0
            ? $"Корзина очищена. Освобождено {Sh.Size(item.FreedBytes)}."
            : "Корзина очищена.";
    }

    internal static (CleanBatchSummary Summary, IReadOnlyList<string> AffectedIds, string Message) RunTrayRecycle(
        CleanTarget recycleTarget,
        Func<Cleaner.RecycleBinEstimate> measureEstimate,
        Func<CleanTarget, Cleaner.CleanOutcome> executeTarget,
        Action<CleanTarget, Exception>? onException = null)
    {
        var estimate = measureEstimate();
        if (recycleTarget.Size == -2)
        {
            if (estimate.MeasurementUnavailable || estimate.AnyUnavailable)
                recycleTarget.Size = -1;
            else
                recycleTarget.Size = estimate.TotalBytes ?? 0;
        }

        var summary = Execute(
            new[] { recycleTarget },
            isStopRequested: () => false,
            executeItem: (c, _, _) => executeTarget(c),
            onItemException: onException);
        var affected = GetAffectedTargetIds(summary);
        return (summary, affected, FormatTrayRecycleMessage(summary));
    }
}
