// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Merno.Core;

namespace Merno;

public partial class MainWindow
{
    private enum FrView { Wizard, Running, Done }
    private enum FrStageState { Wait, Now, Done, Fail, Stopped }

    private sealed class FrRunStage
    {
        public string Id = "";
        public string Title = "";
        public string Detail = "";
        public FrStageState State = FrStageState.Wait;
        public Border? Row;
        public TextBlock? Icon;
        public TextBlock? TitleTb;
        public TextBlock? DetailTb;
    }

    private static readonly (string Title, string Short)[] FrStepMeta =
    {
        ("Оптимизация", "Режим и защита"),
        ("Внешний вид и встроенные приложения", "Интерфейс и приложения"),
        ("Компоненты и программы", "Библиотеки и программы"),
        ("Драйверы и обновления", "Система и устройства")
    };

    // Базовые компоненты для игр и программ (имена из Assets/apps.json)
    private static readonly string[] FrBaseRuntimeNames =
    {
        "Visual C++ 2015–2022",
        "DirectX (старые компоненты)",
        ".NET Desktop Runtime 8",
        "Microsoft Edge WebView2"
    };

    // Популярные базовые программы (имена из Assets/apps.json, чётное число для сетки в 2 колонки)
    private static readonly string[] FrPopularAppNames =
    {
        "Google Chrome",
        "Mozilla Firefox",
        "7-Zip",
        "Everything",
        "VLC media player",
        "MPC-HC",
        "Telegram Desktop",
        "Discord",
        "Steam",
        "ShareX",
        "Microsoft PowerToys",
        "EarTrumpet",
        "HWiNFO",
        "MSI Afterburner"
    };

    // Стандарт приложений для профиля «Обычный» (по подборкам Reddit для повседневного ПК)
    private static readonly string[] FrOrdinaryAppNames =
    {
        "Mozilla Firefox",
        "7-Zip",
        "Everything",
        "VLC media player",
        "ShareX",
        "Microsoft PowerToys",
        "Telegram Desktop",
        "EarTrumpet"
    };

    // Стандарт приложений для профиля «Игровой» (по подборкам Reddit r/pcmasterrace и r/buildapc)
    private static readonly string[] FrGamingAppNames =
    {
        "Mozilla Firefox",
        "Steam",
        "Discord",
        "7-Zip",
        "Everything",
        "HWiNFO",
        "MSI Afterburner",
        "MPC-HC"
    };

    private static string[] FrDefaultAppNamesForMode(string mode) => mode switch
    {
        "gaming" => FrGamingAppNames,
        "custom" => Array.Empty<string>(),
        _ => FrOrdinaryAppNames
    };

    private List<AppItem> FrDefaultAppItemsForMode(string mode)
    {
        var names = new HashSet<string>(FrDefaultAppNamesForMode(mode), StringComparer.OrdinalIgnoreCase);
        return _frAllMainApps.Where(a => !_frInstalledApps.Contains(a.name) && names.Contains(a.name)).ToList();
    }

    private static readonly (string Title, string Body)[] FrTips =
    {
        ("Настройки Windows можно откатить",
         "Перед правкой реестра и служб Merno сохраняет исходные значения, их можно вернуть в один клик в разделе «Инструменты» → «Откат изменений». Удаление встроенных приложений откатить нельзя."),
        ("Можно спокойно переключаться по вкладкам",
         "Пока мастер ставит компоненты, программы и обновления, ход работы виден в нижней полоске окна. Вернёшься сюда, экран покажет текущий этап."),
        ("Драйвер видеокарты лучше ставить отдельно",
         "Если игры или программы работают нестабильно, после перезагрузки загляните в «Система → Драйверы» и проверь рекомендованные версии. Исправно работающий драйвер менять необязательно."),
        ("Проверь автозагрузку после установки своих программ",
         "Многие лаунчеры и утилиты добавляют себя в автозапуск при первом открытии. Загляни потом в «Система» → «Автозагрузка», чтобы выключить то, что не нужно при старте."),
        ("Настройки Merno можно сохранить для переноса",
         "В «Настройках» можно сохранить выбранные настройки в файл, чтобы позже перенести их на другой компьютер.")
    };

    private FrView _frView = FrView.Wizard;
    private int _frStep;
    private readonly HashSet<int> _frVisited = new() { 0 };
    private readonly HashSet<int> _frSkipped = new();

    // Данные, собранные при подготовке мастера
    private List<Tweak> _frLookTweaks = new();
    private List<Tweak> _frDebloatTweaks = new();
    private List<AppItem> _frAllMainApps = new();
    private List<AppItem> _frPopularApps = new();
    private List<AppItem> _frBaseRuntimes = new();
    private HashSet<string> _frAppliedTweaks = new();
    private HashSet<string> _frInstalledApps = new(StringComparer.OrdinalIgnoreCase);
    private List<MonitorInfo> _frMonitors = new();
    private bool _frHasGpuSoundOption;
    private bool _frWingetOk = true;

    // Выбор пользователя
    private string _frMode = "rec";
    private bool _frTweaksExpanded;
    private bool _frOverviewExpanded = true;
    private StackPanel? _frOverviewHost;
    private TextBlock? _frWizardMetaTb;
    private Button? _frStartWizardBtn;
    private readonly HashSet<string> _frDisabledModeTweaks = new();
    private bool _frRestorePoint = true;
    private readonly HashSet<string> _frSelectedLook = new();
    private readonly HashSet<string> _frSelectedDebloat = new();
    private bool _frInstallRuntimes = true;
    private bool _frRuntimesExpanded;
    private readonly HashSet<string> _frSelectedRuntimes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _frSelectedCatalogApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AppItem> _frSearchPickedApps = new(StringComparer.OrdinalIgnoreCase); // key = winget or name
    private bool _frAppsPickedExplicitly;
    private bool _frWinUpdates; // снята по умолчанию, чтобы не задерживать на 20-40 минут без ведома пользователя
    private bool _frDriversWu;
    private bool _frMuteGpuSound;

    // Поиск на Шаге 3
    private string _frSearchQuery = "";
    private CancellationTokenSource? _frWingetDebounceCts;
    private bool _frWingetSearching;
    private string? _frWingetSearchNote;
    private List<AppItem> _frWingetResults = new();
    private int _frWingetSearchGen;

    // Выполнение и финал
    private List<FrRunStage> _frRunStages = new();
    private Border? _frRunBarFill;
    private TextBlock? _frRunCounter;
    private DateTime _frRunStartedUtc;
    private DispatcherTimer? _frTipTimer;
    private int _frTipIndex;
    private TextBlock? _frTipTitleTb, _frTipBodyTb, _frTipCounterTb;
    private StackPanel? _frTipDotsPanel;
    private bool _frDoneNeedsReboot;
    private bool _frDoneAppliedTweaks;
    private bool _frDoneStopped;
    private string _frDoneSummary = "";
    private List<string> _frPresetSkippedIrreversible = new();
    private List<string> _frDoneLines = new();
    private List<string> _frDoneErrors = new();

    private Button? _frStartSideBtn;
    private Button? _frNextBtn;
    private bool _frBuilt, _frBuilding, _frSelectionInitialized, _frImporting;

    private bool _frCompactHeader, _frCompactStepper, _frCompactModes, _frCompactApps;

    private void InitFirstRun()
    {
        FirstRunStepper.SizeChanged += (_, _) => UpdateFirstRunResponsive();
        FirstRunPanel.SizeChanged += (_, _) => UpdateFirstRunResponsive();

        FirstRunPanel.Children.Clear();
        FirstRunPanel.Children.Add(new TextBlock { Text = "Готовлю мастер настройки…", Foreground = B("Sub") });
    }

    private void UpdateFirstRunResponsive()
    {
        double w = FirstRunPanel.ActualWidth > 0 ? FirstRunPanel.ActualWidth : FirstRunStepper.ActualWidth;
        if (w <= 0) return;

        double stepperW = FirstRunStepper.ActualWidth > 0 ? FirstRunStepper.ActualWidth : w;
        bool compactHeader = stepperW < 740;
        bool compactStepper = stepperW < 720;
        bool compactModes = w < 640;
        bool compactApps = w < 560;

        if (FirstRunHeaderSub != null)
            FirstRunHeaderSub.Visibility = compactHeader ? Visibility.Collapsed : Visibility.Visible;
        // FirstRunStepper wraps a single GroupedSurface child; keep 1 column so it spans full width.
        FirstRunStepper.Columns = 1;

        bool needStepperRefresh = _frBuilt && _frView == FrView.Wizard && compactStepper != _frCompactStepper;
        bool needBodyRefresh = _frBuilt && _frView == FrView.Wizard && (compactModes != _frCompactModes || compactApps != _frCompactApps);
        _frCompactHeader = compactHeader;
        _frCompactStepper = compactStepper;
        _frCompactModes = compactModes;
        _frCompactApps = compactApps;
        if (needStepperRefresh)
            RenderStepper();
        if (needBodyRefresh)
            RenderStepBody();
    }

    private void OnFirstRunShown()
    {
        // мастеру нужны настройки и сведения о ПК — строим после загрузки
        if (_ready && !_frBuilt && !_frBuilding && _frView == FrView.Wizard) Fire(BuildFirstRunAsync, "Настройка Windows");
        else if (_frBuilt && _frView == FrView.Wizard) RenderFirstRunAll();
    }

    internal static bool IsFirstRunLookTweakId(string id) => FirstRunPreset.IsLookTweakId(id);

    internal static List<Tweak> FilterFirstRunModeTweaks(IEnumerable<Tweak> allTweaks, string mode, SysInfo? sysInfo)
    {
        var list = allTweaks.ToList();
        if (string.Equals(mode, "custom", StringComparison.OrdinalIgnoreCase))
        {
            var allPresetIds = Catalog.Preset("rec", list)
                .Concat(Catalog.Preset("gaming", list))
                .Concat(Catalog.Preset("minimal", list))
                .ToHashSet();
            return list.Where(t => (allPresetIds.Contains(t.Id) || t.Cat != "Защита Windows")
                                   && t.CanRevert && t.Risk < 2 && t.Cat != "Защита Windows"
                                   && !IsFirstRunLookTweakId(t.Id) && t.Applicable(sysInfo)).ToList();
        }
        var ids = Catalog.Preset(mode, list).ToHashSet();
        return list.Where(t => ids.Contains(t.Id) && t.CanRevert && t.Risk < 2 && t.Cat != "Защита Windows"
                               && !IsFirstRunLookTweakId(t.Id) && t.Applicable(sysInfo)).ToList();
    }

    internal static List<Tweak> FilterFirstRunLookTweaks(IEnumerable<Tweak> allTweaks, SysInfo? sysInfo) =>
        allTweaks.Where(t => IsFirstRunLookTweakId(t.Id) && t.Applicable(sysInfo)).ToList();

    internal static (bool Ok, bool Reboot, string? Error, string StageDetail) DisableGpuSoundCore(
        IReadOnlyList<SoundDevice> all,
        Func<SoundDevice, (bool Ok, bool Reboot, string? Error)> setEnabled) =>
        FirstRunRunner.DisableGpuSoundCore(all, setEnabled);

    /// <summary>Набор настроек выбранного режима, без «Внешнего вида» и без необратимого.</summary>
    private List<Tweak> FrModeTweaks(string? modeOverride = null) =>
        FilterFirstRunModeTweaks(_tweaks, modeOverride ?? _frMode, _ctx.S);

    private List<Tweak> FrActiveModeTweaks() =>
        FrModeTweaks().Where(t => !_frDisabledModeTweaks.Contains(t.Id)).ToList();

    private async Task BuildFirstRunAsync()
    {
        if (_frBuilding) return;
        _frBuilding = true;
        int gen = ++_genFr;
        try
        {
            FirstRunTopHost.Children.Clear();
            FirstRunPanel.Children.Clear();
            FirstRunSide.Children.Clear();
            FirstRunStepper.Children.Clear();
            FirstRunPanel.Children.Add(new TextBlock { Text = "Готовлю шаги…", Foreground = B("Sub") });

            if (_ctx.S == null)
            {
                var sysTask = GetOrStartSysInfoTask();
                var done = await Task.WhenAny(sysTask, Task.Delay(TimeSpan.FromSeconds(60)));
                if (done != sysTask) throw new TimeoutException("Сведения о компьютере не собраны за 60 секунд");
                ApplySysInfo(await sysTask);
            }

            var sys = _ctx.S!;
            var lookTweaks = FilterFirstRunLookTweaks(_tweaks, sys);
            var debloat = _tweaks.Where(t => t.Cat == "Приложения" && t.Applicable(sys)).ToList();
            var allLoaded = Apps.Load();
            var mainApps = allLoaded.Where(a => a.tab == null && !a.tuning && Apps.Fits(a, sys) && !string.IsNullOrEmpty(a.winget) && !Apps.IsYandex(a.name) && !Apps.IsYandex(a.winget)).ToList();
            var runtimeApps = allLoaded.Where(a => a.tab == "runtime" && Apps.Fits(a, sys)).ToList();
            var baseRuntimes = FrBaseRuntimeNames
                .Select(n => runtimeApps.FirstOrDefault(a => string.Equals(a.name, n, StringComparison.OrdinalIgnoreCase)))
                .Where(a => a != null)
                .Cast<AppItem>()
                .ToList();
            if (baseRuntimes.Count == 0) baseRuntimes = runtimeApps.Take(4).ToList();

            var popularApps = FrPopularAppNames
                .Select(n => mainApps.FirstOrDefault(a => string.Equals(a.name, n, StringComparison.OrdinalIgnoreCase)))
                .Where(a => a != null)
                .Cast<AppItem>()
                .ToList();
            if (popularApps.Count == 0) popularApps = mainApps.Take(8).ToList();

            var applied = new HashSet<string>();
            HashSet<string> installed = new(StringComparer.OrdinalIgnoreCase);
            List<MonitorInfo> mons = new();
            List<SoundDevice> sound = new();
            bool wgOk = true;
            await Task.Run(() =>
            {
                foreach (var t in lookTweaks.Concat(debloat))
                    if (t.IsApplied(_ctx)) applied.Add(t.Id);
                installed = Apps.Installed(mainApps.Concat(baseRuntimes));
                try { mons = Display.Monitors(); }
                catch (Exception ex) { Log.Warn("Мастер, мониторы: " + ex.GetType().Name); }
                try { sound = Sound.List(); }
                catch (Exception ex) { Log.Warn("Мастер, звук: " + ex.GetType().Name); }
                try { wgOk = Apps.WingetAvailable(); }
                catch (Exception ex) { wgOk = false; Log.Warn("Мастер, установщик: " + ex.GetType().Name); }
            });
            if (gen != _genFr) return;

            _frLookTweaks = lookTweaks;
            _frDebloatTweaks = debloat;
            _frAllMainApps = mainApps;
            _frPopularApps = popularApps;
            _frBaseRuntimes = baseRuntimes;
            _frAppliedTweaks = applied;
            _frInstalledApps = installed;
            _frMonitors = mons;
            _frWingetOk = wgOk;
            _frHasGpuSoundOption = Sound.VideoDevices(sound).Any(d => !d.Disabled && d.Present)
                                   && sound.Any(d => !d.Video && !d.Disabled && d.Present && (d.Endpoints.Count == 0 || d.Endpoints.Any(Sound.IsActiveEndpoint)));

            // Дефолтные галочки (только если мастер ещё не строился)
            if (!_frSelectionInitialized)
            {
                ApplyFirstRunDefaultsForStandardMode();
                _frSelectionInitialized = true;
            }
            else
            {
                // Обновление каталога после прогона не должно выбирать все твики
                // пользовательского набора или заново предлагать удаление.
                _frSelectedDebloat.Clear();
                foreach (var key in _frSearchPickedApps.Where(p => installed.Contains(p.Value.name)).Select(p => p.Key).ToList())
                    _frSearchPickedApps.Remove(key);
                _frSelectedRuntimes.RemoveWhere(n => installed.Contains(n));
                _frSelectedCatalogApps.RemoveWhere(n => installed.Contains(n));
                if (_frSelectedRuntimes.Count == 0) _frInstallRuntimes = false;
            }

            _frBuilt = true;
            if (_frView == FrView.Wizard)
                RenderFirstRunAll();
        }
        catch (Exception ex)
        {
            Log.Warn("Первый запуск: " + ex.GetType().Name);
            if (gen == _genFr)
                ShowError(FirstRunPanel, "Не получилось подготовить шаги. Попробуй через минуту.", async () => { _frBuilding = false; await BuildFirstRunAsync(); });
        }
        finally { _frBuilding = false; }
    }

    private FirstRunPlan StandardModePlan(string mode) => FirstRunPlan.StandardDefaults(
        FrModeTweaks(mode), _frLookTweaks, _frBaseRuntimes, FrAppsForMode(mode),
        _frAppliedTweaks, _frInstalledApps);

    private List<AppItem> FrAppsForMode(string mode) =>
        _frAppsPickedExplicitly ? FrSelectedAllApps() : FrDefaultAppItemsForMode(mode);

    private void ApplyFirstRunDefaultsForStandardMode()
    {
        var defaults = StandardModePlan(_frMode);
        _frSkipped.Clear();
        _frDisabledModeTweaks.Clear();
        _frSelectedLook.Clear();
        _frSelectedLook.UnionWith(defaults.LookTweaks.Select(t => t.Id));
        _frSelectedDebloat.Clear();
        _frSelectedRuntimes.Clear();
        _frSelectedRuntimes.UnionWith(defaults.Runtimes.Select(r => r.name));
        _frInstallRuntimes = _frSelectedRuntimes.Count > 0;
        ApplyFirstRunModeApps(_frMode);
        _frRestorePoint = true;
        _frWinUpdates = defaults.InstallWindowsUpdates;
        _frDriversWu = defaults.InstallDrivers;
        _frMuteGpuSound = defaults.MuteGpuSound;
    }

    private void ApplyFirstRunModeApps(string mode)
    {
        if (_frAppsPickedExplicitly) return;
        _frSelectedCatalogApps.Clear();
        foreach (var app in FrDefaultAppItemsForMode(mode))
            _frSelectedCatalogApps.Add(app.name);
    }

    private void ApplyFirstRunEmptyCustomMode()
    {
        _frDisabledModeTweaks.Clear();
        foreach (var t in FrModeTweaks("custom"))
            _frDisabledModeTweaks.Add(t.Id);
        _frSelectedLook.Clear();
        _frSelectedDebloat.Clear();
        _frInstallRuntimes = false;
        _frSelectedRuntimes.Clear();
        ApplyFirstRunModeApps("custom");
        _frRestorePoint = false;
        _frWinUpdates = false;
        _frDriversWu = false;
        _frMuteGpuSound = false;
        _frSkipped.Clear();
    }

    /// <summary>Синхронизирует переключение галочки в «Настройках Windows» с состоянием «Мастера настройки».</summary>
    private void SyncTweakToFirstRun(string id, bool isChecked)
    {
        if (!_frBuilt || string.IsNullOrWhiteSpace(id)) return;
        if (_frLookTweaks.Any(t => t.Id == id))
        {
            if (isChecked) _frSelectedLook.Add(id);
            else _frSelectedLook.Remove(id);
        }
        if (_frDebloatTweaks.Any(t => t.Id == id))
        {
            if (isChecked && !_frAppliedTweaks.Contains(id)) _frSelectedDebloat.Add(id);
            else _frSelectedDebloat.Remove(id);
        }
        if (FrModeTweaks("custom").Any(t => t.Id == id))
        {
            if (isChecked) _frDisabledModeTweaks.Remove(id);
            else _frDisabledModeTweaks.Add(id);
        }
    }

    private FirstRunPreset BuildCurrentFirstRunPreset(bool fromWizard)
    {
        var allSelectedTweaks = new HashSet<string>(StringComparer.Ordinal);
        if (_tweakChecks.Count > 0)
        {
            foreach (var (id, cb) in _tweakChecks)
                if (cb.IsChecked == true) allSelectedTweaks.Add(id);
        }
        else
        {
            foreach (var (id, st) in _state)
                if (st.applied) allSelectedTweaks.Add(id);
            foreach (var id in _tweakSel)
                allSelectedTweaks.Add(id);
        }

        // После выполнения _frBuilt уже сброшен для обновления при следующем входе.
        // Кнопка сохранения на экране результата всё ещё относится к выбору мастера.
        var wizard = fromWizard && (_frBuilt || _frView == FrView.Done) ? BuildFirstRunPlan() : null;
        var explicitRemovals = _tweaks.Where(t => t.Cat == "Приложения" && _tweakSel.Contains(t.Id)
            && !TweakOn(t.Id) && _tweakChecks.TryGetValue(t.Id, out var cb) && cb.IsChecked == true)
            .Select(t => t.Id);
        var preset = FirstRunPreset.ForExport(_tweaks, allSelectedTweaks, explicitRemovals,
            _runtimeSel, _runtimeInstalled, _appSel, _appsInstalled, wizard);
        preset.SourceAppliedTweaks = _state.Where(kv => kv.Value.applied).Select(kv => kv.Key)
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        preset.ExplicitIrreversibleTweaks = preset.SelectedDebloat
            .Where(id => _tweaks.Any(t => t.Id == id && !t.CanRevert))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        var startupDisabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_startChecks.Count > 0)
        {
            foreach (var (it, cb) in _startChecks)
                if (cb.IsChecked != true && !string.IsNullOrWhiteSpace(it.Name))
                    startupDisabled.Add(it.Name);
        }
        else
        {
            foreach (var it in _startup)
                if (!it.Enabled && !string.IsNullOrWhiteSpace(it.Name))
                    startupDisabled.Add(it.Name);
        }

        var hiddenMenu = _menuItems
            .Where(m => m.Hidden)
            .Select(Transfer.MenuKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        preset.Mode = wizard == null ? "custom" : _frMode;
        preset.Name = preset.Mode switch { "gaming" => "Игровой", "custom" => "Свой набор", _ => "Обычный" };
        preset.RestorePoint = wizard != null && _frRestorePoint;
        preset.StartupDisabled = startupDisabled.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        preset.HiddenContextMenu = hiddenMenu;
        preset.AppSettings = new AppSettingsSnapshot
        {
            Theme = _settings.Theme,
            Logo = _settings.Logo,
            UiScale = _settings.UiScale,
            DownloadLimitMbps = _settings.DownloadLimitMbps,
            CloseAction = _settings.CloseAction,
            AutoUpdateCheck = _settings.AutoUpdateCheck,
            Advanced = _settings.Advanced,
            SortStartup = _settings.SortStartup,
            SortUninstall = _settings.SortUninstall,
            SortClean = _settings.SortClean
        };
        return preset;
    }

    private void ApplyFirstRunPreset(FirstRunPlan plan, FirstRunPreset preset, List<StartupItem> startup, IReadOnlyList<Tweak> extraTweaks)
    {
        _frMode = "custom";
        ApplyFirstRunEmptyCustomMode();
        _frAppsPickedExplicitly = true;
        _frSelectedCatalogApps.Clear();
        _frSearchPickedApps.Clear();
        _frTweaksExpanded = true;
        _frDisabledModeTweaks.ExceptWith(plan.ModeTweaks.Select(t => t.Id));
        _frSelectedLook.UnionWith(plan.LookTweaks.Select(t => t.Id));
        _frSelectedDebloat.UnionWith(plan.DebloatTweaks.Select(t => t.Id));
        _frSelectedRuntimes.UnionWith(plan.Runtimes.Select(r => r.name));
        _frInstallRuntimes = _frSelectedRuntimes.Count > 0;
        _frSelectedCatalogApps.UnionWith(plan.Apps.Select(a => a.name));
        // Отдельно ставим только галочки из раздела предпросмотра «вне мастера».
        SetPreset(extraTweaks.Select(t => t.Id));
        foreach (var item in startup) _startSel.Add(item);
        if (startup.Count > 0) RenderStartup();

        if (preset.AppSettings is { } s && s.Changes(_settings).Any())
        {
            // ChooseTheme пересоздаёт окно и теряет только что загруженный план.
            if (s.Theme != null) _settings.Theme = s.Theme;
            if (s.Logo != null && _settings.Logo != s.Logo) ChooseIcon(s.Logo);
            if (s.UiScale is int scale && _settings.UiScale != scale)
            {
                _settings.UiScale = scale;
                _uiScaleGuard = true;
                try
                {
                    UiScaleAuto.IsChecked = scale == 0;
                    UiScaleSlider.IsEnabled = scale != 0;
                    int pct = (int)Math.Round(WantedScale() * 100);
                    UiScaleSlider.Value = pct;
                    UiScaleVal.Text = $"{pct} %";
                }
                finally { _uiScaleGuard = false; }
                ApplyUiScale(resize: false);
            }
            if (s.CloseAction is int close && close != _settings.CloseAction)
            {
                _settings.CloseAction = close;
                (close switch { 1 => SetCloseTray, 2 => SetCloseExit, _ => SetCloseAsk }).IsChecked = true;
            }
            if (s.AutoUpdateCheck is bool check)
            {
                _settings.AutoUpdateCheck = check;
                SetAutoUpdate.IsChecked = check;
            }
            if (s.Advanced is bool advanced && _settings.Advanced != advanced)
                SetAdvancedMode(advanced, save: false);
            if (s.SortStartup is int startupSort) _settings.SortStartup = startupSort;
            if (s.SortUninstall is int uninstallSort) _settings.SortUninstall = uninstallSort;
            if (s.SortClean is int cleanSort) _settings.SortClean = cleanSort;
            _settings.Save();
        }

        _frRestorePoint = preset.RestorePoint;
        _frWinUpdates = plan.InstallWindowsUpdates;
        _frDriversWu = plan.InstallDrivers;
        _frMuteGpuSound = plan.MuteGpuSound;
        _frView = FrView.Wizard;
        _frStep = 0;
        RenderFirstRunAll();
    }

    private void ExportFirstRunPresetDialog(bool fromWizard = false)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = FirstRunPreset.FileFilter,
            FileName = $"Набор настроек Merno {DateTime.Now:yyyy-MM-dd}.json",
            Title = "Сохранить набор настроек Merno"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var preset = BuildCurrentFirstRunPreset(fromWizard);
            FirstRunPreset.Save(dlg.FileName, preset);
            Info($"Файл настроек Merno сохранён:\n{dlg.FileName}\n\nЕго можно загрузить позже через «Свой набор» или в разделе «Настройки».", "Набор настроек");
        }
        catch (Exception ex)
        {
            Log.Warn("Сохранение набора настроек: " + ex.GetType().Name);
            Warn("Не удалось сохранить файл настроек. Выбери другую папку.");
        }
    }

    private async Task ImportFirstRunPresetDialogAsync(bool navigateToWizard = false)
    {
        if (_busy || _frImporting || _frView == FrView.Running) { SetStatus("Дождись завершения текущей задачи"); return; }
        _frImporting = true;
        try
        {
        if (!_frBuilt && !_frBuilding)
            await BuildFirstRunAsync();
        if (_tweakCoordinator.IsDisposed) return;
        if (!_frBuilt)
        {
            Warn("Мастер настройки ещё готовится. Попробуй через пару секунд.");
            return;
        }

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = FirstRunPreset.FileFilter,
            Title = "Загрузить набор настроек Merno"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            string path = dlg.FileName;
            var preset = await Task.Run(() => FirstRunPreset.Load(path));
            if (_tweakCoordinator.IsDisposed) return;
            if (_busy || _frView == FrView.Running) { SetStatus("Дождись завершения текущей задачи"); return; }
            var mode = FrModeTweaks("custom");
            var targets = _frAllMainApps.Concat(_frBaseRuntimes).ToList();
            var applied = new HashSet<string>();
            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!await Busy("Проверяю набор настроек…", () =>
            {
                installed = Apps.Installed(targets);
                foreach (var t in mode.Concat(_frLookTweaks).Concat(_frDebloatTweaks)
                    .Concat(_tweaks.Where(x => !x.CanRevert && x.Applicable(_ctx.S)))
                    .DistinctBy(x => x.Id))
                    if (t.IsApplied(_ctx)) applied.Add(t.Id);
            })) return;
            if (_tweakCoordinator.IsDisposed) return;

            var plan = preset.Resolve(mode, _frLookTweaks, _frDebloatTweaks, _frBaseRuntimes, _frAllMainApps,
                applied, installed, _frHasGpuSoundOption);
            var startupIds = preset.StartupDisabled.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (startupIds.Count > 0 && !_startupLoaded) await LoadStartupAsync(force: true);
            if (_tweakCoordinator.IsDisposed) return;
            if (preset.HiddenContextMenu.Count > 0 && _menuItems.Count == 0) await BuildMenuAsync();
            if (_tweakCoordinator.IsDisposed) return;
            var extraIds = preset.SelectedTweaks.Except(mode.Concat(_frLookTweaks).Select(t => t.Id)).ToHashSet();
            IReadOnlyList<Tweak> extra = Array.Empty<Tweak>();
            if (extraIds.Count != 0)
            {
                var tweakOutcome = await EnsureTweaksBuiltAsync(showStatusError: false);
                if (_tweakCoordinator.IsDisposed || tweakOutcome.Status == TweakLoadStatus.Cancelled) return;
                var extraResult = TweakStateCoordinator.SelectExtraImportTweaks(
                    _tweaks, extraIds, tweakOutcome.Snapshot, _tweakSel);
                if (extraResult.Status != ExtraTweaksStatus.Ready)
                {
                    Warn("Не удалось проверить дополнительные настройки Windows. Повтори загрузку набора.");
                    return;
                }
                extra = extraResult.Tweaks;
            }
            if (_busy || _startLoading || _frView == FrView.Running) { SetStatus("Дождись завершения текущей задачи"); return; }
            var startup = _startup.Where(it => it.Enabled && !it.Protected && !_startSel.Contains(it)
                && startupIds.Contains(it.Name)).ToList();
            var hidden = preset.HiddenContextMenu.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var menu = _menuChecks.Where(x => !x.It.Hidden && x.Cb.IsChecked == true && hidden.Contains(Transfer.MenuKey(x.It))).ToList();
            if (preset.AppSettings is { } settings)
            {
                settings.Theme = Theme.All.FirstOrDefault(t => string.Equals(t.Id, settings.Theme, StringComparison.OrdinalIgnoreCase))?.Id;
                settings.Logo = Icons.FirstOrDefault(i => string.Equals(i.Id, settings.Logo, StringComparison.OrdinalIgnoreCase)).Id;
            }

            // При отказе от удаления остальные выбранные настройки остаются в плане.
            if (plan.DebloatTweaks.Count > 0)
            {
                string removals = string.Join("\n\n", plan.DebloatTweaks.Select(t => $"• {t.Name}\n{t.Desc}"));
                if (!Ask("Включить удаление приложений в план? Отменить удаление через Merno нельзя.\n\n" + removals,
                    "Проверка набора", MessageBoxImage.Warning, "Включить удаление", "Пропустить удаление"))
                {
                    plan = preset.Resolve(mode, _frLookTweaks, _frDebloatTweaks, _frBaseRuntimes, _frAllMainApps,
                        applied, installed, _frHasGpuSoundOption, includeRemovals: false);
                }
            }

            var skippedIrreversible = FirstRunPreset.ResolveImport(preset, _tweaks, _ctx.S, applied, plan)
                .SkippedIrreversibleNames.ToList();

            var lines = new List<string>();
            lines.AddRange(FirstRunRunner.BuildQueueLayout(plan).Items.Select(item => "• " + item));
            if (plan.NeedsReboot) lines.Add("Может понадобиться перезагрузка.");
            if (extra.Count > 0 || startup.Count > 0 || menu.Count > 0)
            {
                lines.Add("\nОтметить для отдельного применения вне мастера");
                lines.AddRange(extra.Select(t => $"• {t.Name}"));
                lines.AddRange(startup.Select(x => $"• Отключить автозапуск — {x.Title ?? x.Name} ({x.Scope})"));
                lines.AddRange(menu.Select(x => $"• Скрыть в меню — {x.It.Name} ({x.It.Where})"));
            }
            var changes = preset.AppSettings?.Changes(_settings).ToList();
            if (changes is { Count: > 0 })
            {
                lines.Add("\nИзменить сейчас в Merno");
                lines.AddRange(changes.Select(change => "• " + change));
            }
            if (lines.Count == 0)
            {
                Info(skippedIrreversible.Count > 0
                    ? "В наборе нет других доступных изменений для этого компьютера.\n\nПропущенные необратимые действия:\n"
                      + string.Join("\n", skippedIrreversible.Select(name => "• " + name))
                    : "В наборе нет доступных изменений для этого компьютера.");
                return;
            }
            if (skippedIrreversible.Count > 0)
            {
                lines.Add("\nНе отмечены автоматически (необратимые действия)");
                lines.AddRange(skippedIrreversible.Select(name => "• " + name));
            }
            if (startupIds.Count > 0 && !_startupLoaded)
                lines.Add("\nАвтозагрузка не загружена. Чтобы включить её в набор, открой раздел «Автозагрузка» и повтори импорт.");
            if (!Ask("Заменить текущий выбор в мастере? Системные изменения начнутся только после запуска мастера или отдельного подтверждения.\n\n"
                + string.Join("\n", lines), "Загрузить набор настроек", MessageBoxImage.Warning, "Загрузить")) return;
            _frAppliedTweaks = applied;
            _frInstalledApps = installed;
            _frPresetSkippedIrreversible = skippedIrreversible;
            ApplyFirstRunPreset(plan, preset, startup, extra);
            foreach (var (_, cb) in menu) cb.IsChecked = false;
            if (navigateToWizard)
                ShowPage(PageFirstRun);
            SetStatus(skippedIrreversible.Count > 0
                ? $"Набор загружен. Пропущено необратимых действий: {skippedIrreversible.Count}"
                : "Набор настроек загружен в мастер");
        }
        catch (Exception ex)
        {
            Log.Warn("Загрузка набора настроек: " + ex.GetType().Name);
            Warn("Не удалось прочитать файл. Убедись, что это файл настроек Merno.");
        }
        }
        finally { _frImporting = false; }
    }

    // ─────────────────────────── ОСНОВНОЙ РЕНДЕР ───────────────────────────

    private void RenderFirstRunAll()
    {
        if (!_frBuilt) return;
        if (_frView == FrView.Running)
        {
            PageFirstRun.SideHidden = false;
            FirstRunTopHost.Children.Clear();
            FirstRunStepper.Visibility = Visibility.Collapsed;
            if (FirstRunHeaderSub != null) FirstRunHeaderSub.Text = "Можно переключаться на другие вкладки, ход работы виден в нижней полоске.";
            RenderRunningView();
            return;
        }
        if (_frView == FrView.Done)
        {
            PageFirstRun.SideHidden = false;
            FirstRunTopHost.Children.Clear();
            FirstRunStepper.Visibility = Visibility.Collapsed;
            if (FirstRunHeaderSub != null) FirstRunHeaderSub.Text = FirstRunOutcomeTitle;
            RenderDoneView();
            return;
        }

        StopTipTimer();
        PageFirstRun.SideHidden = true;
        FirstRunStepper.Visibility = Visibility.Visible;
        if (FirstRunHeaderSub != null) FirstRunHeaderSub.Text = "Пока не нажал «Начать настройку», в системе ничего не меняется.";
        RenderStepper();
        RenderStepBody();
        RenderPlanSide();
    }

    private void FrAutoUnskip(int stepIdx) => _frSkipped.Remove(stepIdx);

    private void FrAppSelectionEdited()
    {
        _frAppsPickedExplicitly = true;
        FrAutoUnskip(2);
    }

    private FirstRunPlan BuildFirstRunPlan() => FirstRunPlan.Build(
        FrActiveModeTweaks(),
        FrSelectedLookItems(),
        FrSelectedDebloatItems(),
        FrSelectedRuntimeItems(),
        FrSelectedAllApps(),
        restorePointRequested: _frRestorePoint,
        installDrivers: _frDriversWu,
        muteGpuSound: _frHasGpuSoundOption && _frMuteGpuSound,
        installWindowsUpdates: _frWinUpdates,
        skippedSteps: _frSkipped);

    private bool FrStepHasSelection(int idx) => BuildFirstRunPlan().StepHasSelection(idx);

    private List<Tweak> FrSelectedLookItems() =>
        _frLookTweaks.Where(t => !_frAppliedTweaks.Contains(t.Id) && _frSelectedLook.Contains(t.Id)).ToList();

    private List<Tweak> FrSelectedDebloatItems() =>
        _frDebloatTweaks.Where(t => !_frAppliedTweaks.Contains(t.Id) && _frSelectedDebloat.Contains(t.Id)).ToList();

    private List<AppItem> FrSelectedRuntimeItems() =>
        _frInstallRuntimes
            ? _frBaseRuntimes.Where(r => !_frInstalledApps.Contains(r.name) && _frSelectedRuntimes.Contains(r.name)).ToList()
            : new();

    private List<AppItem> FrSelectedAllApps()
    {
        var list = new List<AppItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _frSearchPickedApps)
        {
            var k = kv.Value.winget ?? kv.Value.name;
            if (seen.Add(k)) list.Add(kv.Value);
        }
        foreach (var a in _frAllMainApps)
        {
            if (!_frInstalledApps.Contains(a.name) && _frSelectedCatalogApps.Contains(a.name))
            {
                var k = a.winget ?? a.name;
                if (seen.Add(k)) list.Add(a);
            }
        }
        return list;
    }

    private int FrPlannedStageCount() => BuildFirstRunPlan().StageCount;

    // ─────────────────────────── СТЕППЕР ───────────────────────────

    private void RenderStepper()
    {
        FirstRunStepper.Children.Clear();
        var plan = BuildFirstRunPlan();
        var overview = plan.BuildOverview(_frSkipped);
        var surface = new Border { Style = (Style)FindResource("GroupedSurface") };
        int cols = _frCompactStepper ? 2 : FrStepMeta.Length;
        var grid = new UniformGrid { Columns = cols };
        for (int i = 0; i < FrStepMeta.Length; i++)
        {
            int idx = i;
            bool isActive = _frStep == idx;
            bool isSkipped = _frSkipped.Contains(idx);
            int stepCount = overview[idx].ItemCount;
            bool hasItems = !isSkipped && stepCount > 0;

            bool rightBorder = cols == 2 ? (i % 2 == 0) : (i < FrStepMeta.Length - 1);
            bool bottomBorder = cols == 2 && i < 2;
            var cell = new Border
            {
                Background = isActive ? B("AccentSoft") : Brushes.Transparent,
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(0, 0, rightBorder ? 1 : 0, bottomBorder ? 1 : 0),
                CornerRadius = new CornerRadius(0),
                Padding = new Thickness(12, 9, 12, 9),
                Opacity = isSkipped ? 0.62 : 1.0,
                Cursor = Cursors.Hand,
                SnapsToDevicePixels = true
            };

            var dp = new DockPanel();
            var badge = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = isActive ? B("Accent") : B("Bg"),
                BorderBrush = isActive ? B("Accent") : hasItems ? B("Ok") : B("Line"),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = isSkipped ? "—" : (idx + 1).ToString(),
                    FontFamily = MonoFont,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isActive ? B("OnAccent") : hasItems ? B("Ok") : B("Sub"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            DockPanel.SetDock(badge, Dock.Left);
            dp.Children.Add(badge);

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock
            {
                Text = FrStepMeta[idx].Title,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap
            });
            sp.Children.Add(new TextBlock
            {
                Text = isSkipped ? "Пропущен" : hasItems ? $"В плане: {stepCount}" : "Не выбрано",
                FontSize = 11,
                Foreground = hasItems ? B("Ok") : B("Sub"),
                TextWrapping = TextWrapping.Wrap
            });
            dp.Children.Add(sp);
            cell.Child = dp;

            cell.MouseEnter += (_, _) => { if (!isActive) cell.Background = B("CardHover"); };
            cell.MouseLeave += (_, _) => { if (!isActive) cell.Background = Brushes.Transparent; };
            cell.MouseLeftButtonUp += (_, _) => FrGoStep(idx);
            grid.Children.Add(cell);
        }
        surface.Child = grid;
        FirstRunStepper.Children.Add(surface);
    }

    private void FrGoStep(int idx)
    {
        _frStep = Math.Clamp(idx, 0, FrStepMeta.Length - 1);
        _frVisited.Add(_frStep);
        RenderFirstRunAll();
    }

    // ─────────────────────────── ТЕЛО ТЕКУЩЕГО ШАГА ───────────────────────────

    private void RenderStepBody()
    {
        FirstRunTopHost.Children.Clear();
        FirstRunPanel.Children.Clear();

        BuildStep1ModeCards(FirstRunTopHost);

        _frOverviewHost = new StackPanel { Margin = new Thickness(0, 4, 0, 14) };
        FirstRunTopHost.Children.Add(_frOverviewHost);
        RenderPlanOverview();

        bool isSkipped = _frSkipped.Contains(_frStep);
        if (isSkipped)
        {
            var banner = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 12)
            };
            var dp = new DockPanel();
            var unskipBtn = new Button { Content = "Вернуть шаг", Style = (Style)FindResource("Outline"), VerticalAlignment = VerticalAlignment.Center };
            unskipBtn.Click += (_, _) => { _frSkipped.Remove(_frStep); RenderFirstRunAll(); };
            DockPanel.SetDock(unskipBtn, Dock.Right);
            dp.Children.Add(unskipBtn);
            dp.Children.Add(new TextBlock
            {
                Text = "Этот шаг пропущен, его пункты не войдут в план. Измени любую настройку или верни шаг.",
                Foreground = B("Text"),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            });
            banner.Child = dp;
            FirstRunPanel.Children.Add(banner);
        }

        FirstRunPanel.Children.Add(FrGroupHeader(
            $"Настройка этапа {_frStep + 1}: {FrStepMeta[_frStep].Title}",
            "Изменения сразу обновляют общий план выше",
            accent: true,
            topMargin: 2));

        var contentHost = new StackPanel { Opacity = isSkipped ? 0.52 : 1.0 };
        switch (_frStep)
        {
            case 0: BuildStep1Optimize(contentHost); break;
            case 1: BuildStep2LookAndDebloat(contentHost); break;
            case 2: BuildStep3RuntimeAndApps(contentHost); break;
            case 3: BuildStep4DriversAndUpdates(contentHost); break;
        }
        FirstRunPanel.Children.Add(contentHost);

        // Нижняя панель навигации и запуска: ← Назад | Пропустить шаг | Дальше → | Начать настройку
        var navBorder = new Border
        {
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(0, 18, 0, 0),
            Padding = new Thickness(0, 14, 0, 0),
            SnapsToDevicePixels = true
        };
        var navStack = new StackPanel();
        _frWizardMetaTb = new TextBlock
        {
            FontSize = 12,
            Foreground = B("Sub"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        navStack.Children.Add(_frWizardMetaTb);

        var nav = new DockPanel { LastChildFill = false };
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(rightBtns, Dock.Right);

        bool isLast = _frStep == FrStepMeta.Length - 1;
        var skipBtn = new Button
        {
            Content = isSkipped ? "Вернуть шаг" : "Пропустить шаг",
            Style = (Style)FindResource("Ghost"),
            Margin = new Thickness(0, 0, 8, 0),
            Visibility = isLast ? Visibility.Collapsed : Visibility.Visible
        };
        skipBtn.Click += (_, _) =>
        {
            if (_frSkipped.Contains(_frStep))
            {
                _frSkipped.Remove(_frStep);
                RenderFirstRunAll();
            }
            else
            {
                _frSkipped.Add(_frStep);
                if (_frStep < FrStepMeta.Length - 1)
                {
                    _frStep++;
                    _frVisited.Add(_frStep);
                }
                RenderFirstRunAll();
            }
        };

        var savePresetBtn = new Button
        {
            Content = "Сохранить в файл",
            Style = (Style)FindResource("Outline"),
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "Сохранить текущий набор настроек в файл, чтобы использовать его позже"
        };
        savePresetBtn.Click += (_, _) => ExportFirstRunPresetDialog(fromWizard: true);

        if (!isLast)
        {
            _frNextBtn = new Button
            {
                Content = "Дальше →",
                Style = (Style)FindResource("Primary"),
                Padding = new Thickness(18, 8, 18, 8)
            };
            _frNextBtn.Click += (_, _) => FrGoStep(_frStep + 1);
            _frStartWizardBtn = null;
        }
        else
        {
            _frNextBtn = null;
            _frStartWizardBtn = new Button
            {
                Content = "Начать настройку",
                Style = (Style)FindResource("Primary"),
                Padding = new Thickness(18, 8, 18, 8),
                IsEnabled = FrPlannedStageCount() > 0
            };
            _frStartWizardBtn.Click += (_, _) => Fire(FirstRunGoAsync, "Мастер настройки");
        }

        rightBtns.Children.Add(skipBtn);
        rightBtns.Children.Add(savePresetBtn);
        rightBtns.Children.Add(isLast ? _frStartWizardBtn! : _frNextBtn!);
        nav.Children.Add(rightBtns);

        if (_frStep > 0)
        {
            var backBtn = new Button
            {
                Content = "← Назад",
                Style = (Style)FindResource("Outline"),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            backBtn.Click += (_, _) => FrGoStep(_frStep - 1);
            nav.Children.Add(backBtn);
        }

        navStack.Children.Add(nav);
        navBorder.Child = navStack;
        FirstRunPanel.Children.Add(navBorder);
        UpdateWizardFooter();
    }

}
