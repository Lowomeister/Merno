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
        ("Внешний вид и очистка", "Интерфейс и приложения"),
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
    private bool _frWinUpdates; // снята по умолчанию, чтобы не задерживать на 20-40 минут без ведома пользователя
    private bool _frDriversWu = true;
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
    private Button? _frRunStopBtn;
    private List<string> _frPresetSkippedIrreversible = new();
    private List<string> _frDoneLines = new();
    private List<string> _frDoneErrors = new();

    private Button? _frStartSideBtn;
    private Button? _frNextBtn;
    private bool _frBuilt, _frBuilding;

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
                foreach (var t in lookTweaks.Concat(debloat)) try { if (t.IsApplied(_ctx)) applied.Add(t.Id); } catch { }
                try { installed = new HashSet<string>(Apps.Installed(mainApps.Concat(baseRuntimes)), StringComparer.OrdinalIgnoreCase); } catch { }
                try { mons = Display.Monitors(); } catch { }
                try { sound = Sound.List(); } catch { }
                try { wgOk = Apps.WingetAvailable(); } catch { wgOk = false; }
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
            if (!_frBuilt)
            {
                ApplyFirstRunDefaultsForStandardMode();
            }
            else
            {
                // Убираем уже установленное после прогона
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
            Log.Warn("Первый запуск: " + ex.Message); Log.Skip(ex.ToString());
            if (gen == _genFr)
                ShowError(FirstRunPanel, "Не получилось подготовить шаги. Попробуй через минуту.", async () => { _frBuilding = false; await BuildFirstRunAsync(); });
        }
        finally { _frBuilding = false; }
    }

    private void ApplyFirstRunDefaultsForStandardMode()
    {
        _frDisabledModeTweaks.Clear();
        _frSelectedLook.Clear();
        foreach (var t in _frLookTweaks.Where(t => !_frAppliedTweaks.Contains(t.Id) && (t.Id is "file_ext" or "this_pc" or "classic_menu")))
            _frSelectedLook.Add(t.Id);

        _frSelectedDebloat.Clear();
        foreach (var t in _frDebloatTweaks.Where(t => !_frAppliedTweaks.Contains(t.Id) && t.Id == "debloat"))
            _frSelectedDebloat.Add(t.Id);

        _frSelectedRuntimes.Clear();
        foreach (var rt in _frBaseRuntimes.Where(r => !_frInstalledApps.Contains(r.name)))
            _frSelectedRuntimes.Add(rt.name);
        _frInstallRuntimes = _frSelectedRuntimes.Count > 0;

        _frSelectedCatalogApps.Clear();
        _frSearchPickedApps.Clear();
        ApplyFirstRunModeApps(_frMode);
        _frRestorePoint = true;
        _frWinUpdates = false;
        _frDriversWu = true;
        _frMuteGpuSound = false;
    }

    private void ApplyFirstRunModeApps(string mode)
    {
        _frSelectedCatalogApps.Clear();
        _frSearchPickedApps.Clear();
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
        _frSelectedCatalogApps.Clear();
        _frSearchPickedApps.Clear();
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

    private Dictionary<string, (bool Applicable, bool Applied)> CollectTweakStatesForPreset()
    {
        var result = new Dictionary<string, (bool Applicable, bool Applied)>(_tweaks.Count, StringComparer.Ordinal);
        foreach (var (id, st) in _state)
            result[id] = (st.ok, st.applied);

        var sys = _ctx.S;
        foreach (var t in _tweaks)
        {
            if (result.ContainsKey(t.Id)) continue;
            if (_frBuilt && _frAppliedTweaks.Contains(t.Id))
            {
                result[t.Id] = (true, true);
                continue;
            }
            bool ok = false;
            bool applied = false;
            try
            {
                ok = t.Applicable(sys);
                applied = ok && t.IsApplied(_ctx);
            }
            catch { }
            result[t.Id] = (ok, applied);
        }
        return result;
    }

    private HashSet<string> CollectAppliedTweaksForImport(FirstRunPreset preset)
    {
        var applied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, st) in _state)
            if (st.applied) applied.Add(id);
        foreach (var id in _frAppliedTweaks)
            applied.Add(id);

        var candidates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in preset.SelectedTweaks ?? Enumerable.Empty<string>()) candidates.Add(id);
        foreach (var id in preset.SelectedModeTweaks ?? Enumerable.Empty<string>()) candidates.Add(id);
        foreach (var id in preset.SelectedLook ?? Enumerable.Empty<string>()) candidates.Add(id);
        foreach (var id in preset.SelectedDebloat ?? Enumerable.Empty<string>()) candidates.Add(id);
        foreach (var id in preset.ExplicitIrreversibleTweaks ?? Enumerable.Empty<string>()) candidates.Add(id);

        var sys = _ctx.S;
        foreach (var t in _tweaks)
        {
            if (!candidates.Contains(t.Id)) continue;
            if (_state.ContainsKey(t.Id) || (_frBuilt && (_frLookTweaks.Any(x => x.Id == t.Id) || _frDebloatTweaks.Any(x => x.Id == t.Id))))
                continue;
            try
            {
                if (t.Applicable(sys) && t.IsApplied(_ctx))
                    applied.Add(t.Id);
            }
            catch { }
        }
        return applied;
    }

    private FirstRunPreset BuildCurrentFirstRunPreset()
    {
        var tweakStates = CollectTweakStatesForPreset();
        var uiChecks = new Dictionary<string, (bool IsChecked, bool IsEnabled)>(_tweakChecks.Count, StringComparer.Ordinal);
        foreach (var (id, cb) in _tweakChecks)
            uiChecks[id] = (cb.IsChecked == true, cb.IsEnabled);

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

        return FirstRunPreset.Build(new FirstRunPresetExportInput
        {
            Mode = _frMode,
            RestorePoint = _frRestorePoint,
            InstallRuntimes = _frInstallRuntimes,
            InstallWindowsUpdates = _frWinUpdates,
            InstallDrivers = _frDriversWu,
            MuteGpuSound = _frMuteGpuSound,
            WizardBuilt = _frBuilt,
            CatalogTweaks = _tweaks,
            TweakStates = tweakStates,
            TweakUiChecks = uiChecks,
            PendingUserTweakToggles = new HashSet<string>(_tweakSel, StringComparer.Ordinal),
            WizardPlan = _frBuilt ? BuildFirstRunPlan() : null,
            SelectedRuntimes = _runtimeSel,
            SelectedApps = _appSel,
            StartupDisabled = startupDisabled,
            HiddenContextMenu = hiddenMenu,
            AppSettings = new AppSettingsSnapshot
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
            }
        });
    }

    private FirstRunPresetImportResult ApplyFirstRunPreset(FirstRunPreset preset)
    {
        _frMode = "custom";
        _frSkipped.Clear();
        _frTweaksExpanded = true;

        var targetApplied = CollectAppliedTweaksForImport(preset);
        var resolved = FirstRunPreset.ResolveImport(preset, _tweaks, _ctx.S, targetApplied);
        _frPresetSkippedIrreversible = resolved.SkippedIrreversibleNames.ToList();

        var modeIds = resolved.ModeTweakIds.ToHashSet(StringComparer.Ordinal);
        _frDisabledModeTweaks.Clear();
        foreach (var t in FrModeTweaks("custom"))
        {
            if (!modeIds.Contains(t.Id))
                _frDisabledModeTweaks.Add(t.Id);
        }

        var lookIds = resolved.LookTweakIds.ToHashSet(StringComparer.Ordinal);
        _frSelectedLook.Clear();
        foreach (var t in _frLookTweaks.Where(t => lookIds.Contains(t.Id) && !_frAppliedTweaks.Contains(t.Id)))
            _frSelectedLook.Add(t.Id);

        var debIds = resolved.DebloatTweakIds.ToHashSet(StringComparer.Ordinal);
        _frSelectedDebloat.Clear();
        foreach (var t in _frDebloatTweaks.Where(t => debIds.Contains(t.Id) && !_frAppliedTweaks.Contains(t.Id)))
            _frSelectedDebloat.Add(t.Id);

        var rtNames = (preset.SelectedRuntimes ?? new List<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _frSelectedRuntimes.Clear();
        foreach (var r in _frBaseRuntimes.Where(r => rtNames.Contains(r.name)))
            _frSelectedRuntimes.Add(r.name);
        _frInstallRuntimes = _frSelectedRuntimes.Count > 0 && preset.InstallRuntimes;
        if (rtNames.Count > 0)
        {
            _runtimeSel.Clear();
            foreach (var r in rtNames) _runtimeSel.Add(r);
        }

        var appNames = (preset.SelectedApps ?? new List<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _frSelectedCatalogApps.Clear();
        _frSearchPickedApps.Clear();
        foreach (var a in _frAllMainApps.Where(a => appNames.Contains(a.name)))
            _frSelectedCatalogApps.Add(a.name);
        if (appNames.Count > 0)
        {
            _appSel.Clear();
            foreach (var a in appNames) _appSel.Add(a);
        }

        // Sync checkboxes in «Настройки Windows» only for approved, non-ambiguous tweaks.
        if (resolved.PendingTweakIds.Count > 0)
        {
            if (_tweakChecks.Count > 0)
            {
                SetPreset(resolved.PendingTweakIds);
            }
            else
            {
                foreach (var id in resolved.PendingTweakIds)
                    if (!targetApplied.Contains(id)) _tweakSel.Add(id);
            }
        }

        // Синхронизируем выключенные пункты автозагрузки (если список уже загружен)
        if (preset.StartupDisabled != null && preset.StartupDisabled.Count > 0 && _startChecks.Count > 0)
        {
            var dis = preset.StartupDisabled.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (it, cb) in _startChecks)
                if (!string.IsNullOrWhiteSpace(it.Name) && dis.Contains(it.Name))
                    cb.IsChecked = false;
            UpdateStartSummary();
        }

        // Применяем настройки самого Merno (тема, значок, масштаб, опции)
        if (preset.AppSettings is { } s)
        {
            if (!string.IsNullOrWhiteSpace(s.Theme) && Theme.All.Any(t => string.Equals(t.Id, s.Theme, StringComparison.OrdinalIgnoreCase)) && !string.Equals(_settings.Theme, s.Theme, StringComparison.OrdinalIgnoreCase))
                ChooseTheme(s.Theme);
            if (!string.IsNullOrWhiteSpace(s.Logo) && !string.Equals(_settings.Logo, s.Logo, StringComparison.OrdinalIgnoreCase))
                ChooseIcon(s.Logo);
            if (_settings.UiScale != s.UiScale)
            {
                _settings.UiScale = s.UiScale;
                ApplyUiScale(resize: false);
            }
            _settings.CloseAction = s.CloseAction;
            _settings.AutoUpdateCheck = s.AutoUpdateCheck;
            SetAutoUpdate.IsChecked = s.AutoUpdateCheck;
            if (_settings.Advanced != s.Advanced)
            {
                SetAdvancedMode(s.Advanced, save: false);
                SetAdvanced.IsChecked = s.Advanced;
            }
            _settings.SortStartup = Math.Clamp(s.SortStartup, 0, 3);
            _settings.SortUninstall = Math.Clamp(s.SortUninstall, 0, 2);
            _settings.SortClean = s.SortClean;
            _settings.Save();
        }

        _frRestorePoint = preset.RestorePoint;
        _frWinUpdates = preset.InstallWindowsUpdates;
        _frDriversWu = preset.InstallDrivers;
        _frMuteGpuSound = preset.MuteGpuSound && _frHasGpuSoundOption;
        _frView = FrView.Wizard;
        _frStep = 0;
        RenderFirstRunAll();
        return resolved;
    }

    private void ExportFirstRunPresetDialog()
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
            var preset = BuildCurrentFirstRunPreset();
            FirstRunPreset.Save(dlg.FileName, preset);
            Info($"Файл настроек Merno сохранён:\n{dlg.FileName}\n\nЕго можно загрузить позже через «Свой набор» или в разделе «Настройки».", "Набор настроек");
        }
        catch (Exception ex)
        {
            Log.Warn("Сохранение набора настроек: " + ex.Message);
            Warn("Не удалось сохранить файл настроек. Выбери другую папку.");
        }
    }

    private async Task ImportFirstRunPresetDialogAsync(bool navigateToWizard = false)
    {
        if (!_frBuilt && !_frBuilding)
            await BuildFirstRunAsync();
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
            var preset = FirstRunPreset.Load(dlg.FileName);
            if (preset == null)
            {
                Warn("Файл настроек пустой или повреждён.");
                return;
            }
            var resolved = ApplyFirstRunPreset(preset);
            if (navigateToWizard)
                ShowPage(PageFirstRun);
            if (resolved.SkippedIrreversibleNames.Count > 0)
            {
                string skippedList = string.Join("\n", resolved.SkippedIrreversibleNames.Select(n => "• " + n));
                Info(
                    "Необратимые действия из этого файла не отмечены автоматически, чтобы случайно не удалить нужные компоненты:\n\n" +
                    skippedList +
                    "\n\nЕсли они действительно нужны на этом компьютере, отметь их вручную на шаге «Внешний вид и очистка» или в «Настройках Windows».",
                    "Набор настроек");
                SetStatus($"Набор загружен. Пропущено необратимых действий: {resolved.SkippedIrreversibleNames.Count}");
            }
            else
            {
                SetStatus($"Набор настроек «{System.IO.Path.GetFileName(dlg.FileName)}» загружен в мастер");
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Загрузка набора настроек: " + ex.Message);
            Warn("Не удалось прочитать файл. Убедись, что это файл настроек Merno.");
        }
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
            if (FirstRunHeaderSub != null)
                FirstRunHeaderSub.Text = _frDoneStopped && !string.IsNullOrWhiteSpace(_frDoneSummary) ? _frDoneSummary : "Настройка завершена.";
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
        savePresetBtn.Click += (_, _) => ExportFirstRunPresetDialog();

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
