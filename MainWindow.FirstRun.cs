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

// «Мастер настройки» — пошаговая настройка Windows после переустановки:
// 4 кликабельных шага, кнопка «Пропустить шаг», живой «План настройки» справа,
// режим выполнения со списком этапов и советами, и финальный экран с перезагрузкой.
public partial class MainWindow
{
    private enum FrView { Wizard, Running, Done }
    private enum FrStageState { Wait, Now, Done, Fail }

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
         "Перед правкой реестра и служб Merno сохраняет исходные значения — их можно вернуть в один клик в разделе «Инструменты» → «Откат изменений». Удаление встроенных приложений откатить нельзя."),
        ("Можно спокойно переключаться по вкладкам",
         "Пока мастер ставит компоненты, программы и обновления, ход работы виден в нижней полоске окна. Вернётесь сюда — экран покажет актуальный этап."),
        ("Драйвер видеокарты лучше ставить отдельно",
         "Если игры или программы работают нестабильно, после перезагрузки загляните в «Система → Драйверы» и проверьте рекомендованные версии. Исправно работающий драйвер менять необязательно."),
        ("Проверьте автозагрузку после установки своих программ",
         "Многие лаунчеры и утилиты добавляют себя в автозапуск при первом открытии. Загляните потом в «Система» → «Автозагрузка», чтобы отключить то, что вам не нужно при старте."),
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

    internal static bool IsFirstRunLookTweakId(string id) =>
        id.StartsWith("conv_", StringComparison.Ordinal) || id is "classic_menu" or "file_ext" or "this_pc";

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

    internal static (bool Ok, string? ExtraError) EvaluateElevatedGpuSound(ElevatedResult jr, Func<bool> hasActiveVideoSound)
    {
        bool messageHasGpuError = !string.IsNullOrEmpty(jr.Message) &&
                                  jr.Message.Contains("Звук видеокарты", StringComparison.OrdinalIgnoreCase);
        if (!jr.Ok || messageHasGpuError)
            return (false, null);

        if (!jr.Reboot && hasActiveVideoSound())
            return (false, "Звук видеокарты не удалось отключить.");

        return (true, null);
    }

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
                ShowError(FirstRunPanel, "Не получилось подготовить шаги. Попробуйте через минуту.", async () => { _frBuilding = false; await BuildFirstRunAsync(); });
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
            if (isChecked) _frSelectedDebloat.Add(id);
            else _frSelectedDebloat.Remove(id);
        }
        if (FrModeTweaks("custom").Any(t => t.Id == id))
        {
            if (isChecked) _frDisabledModeTweaks.Remove(id);
            else _frDisabledModeTweaks.Add(id);
        }
    }

    private FirstRunPreset BuildCurrentFirstRunPreset()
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

        List<string> modeTweaks;
        List<string> lookTweaks;
        List<string> debloatTweaks;
        var selectedRuntimes = new HashSet<string>(_runtimeSel, StringComparer.OrdinalIgnoreCase);
        var selectedApps = new HashSet<string>(_appSel, StringComparer.OrdinalIgnoreCase);
        bool installRuntimes = _frInstallRuntimes;
        bool installWinUpdates = _frWinUpdates;
        bool installDrivers = _frDriversWu;
        bool muteGpuSound = _frMuteGpuSound;

        if (_frBuilt)
        {
            var plan = BuildFirstRunPlan();
            modeTweaks = plan.ModeTweaks.Select(t => t.Id).ToList();
            lookTweaks = plan.LookTweaks.Select(t => t.Id).ToList();
            debloatTweaks = plan.DebloatTweaks.Select(t => t.Id).ToList();
            foreach (var id in modeTweaks.Concat(lookTweaks).Concat(debloatTweaks))
                allSelectedTweaks.Add(id);
            foreach (var r in plan.Runtimes) selectedRuntimes.Add(r.name);
            foreach (var a in plan.Apps) selectedApps.Add(a.name);
            installRuntimes = _frInstallRuntimes && selectedRuntimes.Count > 0;
            installWinUpdates = plan.InstallWindowsUpdates;
            installDrivers = plan.InstallDrivers;
            muteGpuSound = plan.MuteGpuSound;
        }
        else
        {
            modeTweaks = allSelectedTweaks.ToList();
            lookTweaks = new List<string>();
            debloatTweaks = new List<string>();
            installRuntimes = selectedRuntimes.Count > 0;
        }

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

        return new FirstRunPreset
        {
            Version = 2,
            Name = _frMode switch { "gaming" => "Игровой", "custom" => "Свой набор", _ => "Обычный" },
            Mode = _frMode,
            SelectedModeTweaks = modeTweaks,
            SelectedTweaks = allSelectedTweaks.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            RestorePoint = _frRestorePoint,
            SelectedLook = lookTweaks,
            SelectedDebloat = debloatTweaks,
            InstallRuntimes = installRuntimes,
            SelectedRuntimes = selectedRuntimes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            SelectedApps = selectedApps.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            StartupDisabled = startupDisabled.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            HiddenContextMenu = hiddenMenu,
            InstallWindowsUpdates = installWinUpdates,
            InstallDrivers = installDrivers,
            MuteGpuSound = muteGpuSound,
            AppSettings = new AppSettingsSnapshot
            {
                Theme = _settings.Theme,
                Logo = _settings.Logo,
                UiScale = _settings.UiScale,
                DownloadLimitMbps = _settings.DownloadLimitMbps,
                CloseAction = _settings.CloseAction,
                AutoUpdateCheck = _settings.AutoUpdateCheck,
                Advanced = _settings.Advanced,
                RamCleanMask = _settings.RamCleanMask,
                SortStartup = _settings.SortStartup,
                SortUninstall = _settings.SortUninstall,
                SortClean = _settings.SortClean
            }
        };
    }

    private void ApplyFirstRunPreset(FirstRunPreset preset)
    {
        _frMode = "custom";
        _frSkipped.Clear();
        _frTweaksExpanded = true;

        var combinedTweaks = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in preset.SelectedTweaks ?? new List<string>()) combinedTweaks.Add(id);
        foreach (var id in preset.SelectedModeTweaks ?? new List<string>()) combinedTweaks.Add(id);
        foreach (var id in preset.SelectedLook ?? new List<string>()) combinedTweaks.Add(id);
        foreach (var id in preset.SelectedDebloat ?? new List<string>()) combinedTweaks.Add(id);

        var selectedModeIds = (preset.SelectedModeTweaks != null && preset.SelectedModeTweaks.Count > 0
            ? preset.SelectedModeTweaks
            : preset.SelectedTweaks ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
        _frDisabledModeTweaks.Clear();
        foreach (var t in FrModeTweaks("custom"))
        {
            if (!selectedModeIds.Contains(t.Id) && !combinedTweaks.Contains(t.Id))
                _frDisabledModeTweaks.Add(t.Id);
        }

        var lookIds = (preset.SelectedLook ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
        _frSelectedLook.Clear();
        foreach (var t in _frLookTweaks.Where(t => lookIds.Contains(t.Id) || combinedTweaks.Contains(t.Id)))
            _frSelectedLook.Add(t.Id);

        var debIds = (preset.SelectedDebloat ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
        _frSelectedDebloat.Clear();
        foreach (var t in _frDebloatTweaks.Where(t => debIds.Contains(t.Id) || combinedTweaks.Contains(t.Id)))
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

        // Синхронизируем галочки в «Настройках Windows»
        if (combinedTweaks.Count > 0)
            SetPreset(combinedTweaks);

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
            _settings.RamCleanMask = s.RamCleanMask;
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
    }

    private void ExportFirstRunPresetDialog()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = FirstRunPreset.FileFilter,
            FileName = $"Набор настроек Merno — {DateTime.Now:yyyy-MM-dd}.json",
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
            Warn("Не удалось сохранить файл настроек. Выберите другую папку.");
        }
    }

    private async Task ImportFirstRunPresetDialogAsync(bool navigateToWizard = false)
    {
        if (!_frBuilt && !_frBuilding)
            await BuildFirstRunAsync();
        if (!_frBuilt)
        {
            Warn("Мастер настройки ещё готовится. Попробуйте через пару секунд.");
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
            ApplyFirstRunPreset(preset);
            if (navigateToWizard)
                ShowPage(PageFirstRun);
            SetStatus($"Набор настроек «{System.IO.Path.GetFileName(dlg.FileName)}» загружен в мастер");
        }
        catch (Exception ex)
        {
            Log.Warn("Загрузка набора настроек: " + ex.Message);
            Warn("Не удалось прочитать файл. Убедитесь, что это файл настроек Merno.");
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
            if (FirstRunHeaderSub != null) FirstRunHeaderSub.Text = "Можно переключаться на другие вкладки — ход работы виден в нижней полоске.";
            RenderRunningView();
            return;
        }
        if (_frView == FrView.Done)
        {
            PageFirstRun.SideHidden = false;
            FirstRunTopHost.Children.Clear();
            FirstRunStepper.Visibility = Visibility.Collapsed;
            if (FirstRunHeaderSub != null) FirstRunHeaderSub.Text = "Настройка завершена.";
            RenderDoneView();
            return;
        }

        StopTipTimer();
        PageFirstRun.SideHidden = true;
        FirstRunStepper.Visibility = Visibility.Visible;
        if (FirstRunHeaderSub != null) FirstRunHeaderSub.Text = "Пока вы не нажали «Начать настройку», в системе ничего не меняется.";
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
                Text = "Этот шаг пропущен — его пункты не войдут в план. Измените любую настройку или верните шаг.",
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

    // ───────── ШАГ 1: ОПТИМИЗАЦИЯ ─────────
    private void BuildStep1ModeCards(StackPanel host)
    {
        host.Children.Add(new TextBlock { Text = "РЕЖИМ ОПТИМИЗАЦИИ", Style = (Style)FindResource("RailSecTitle"), Margin = new Thickness(0, 0, 0, 8) });
        var modesGrid = new UniformGrid { Columns = _frCompactModes ? 1 : 3, Margin = new Thickness(0, 0, _frCompactModes ? 0 : -10, 8) };
        var defs = new (string Id, string Name, string Badge, string Desc)[]
        {
            ("rec", "Обычный", "По умолчанию", "Отключает часть телеметрии, рекламных блоков и фоновых задач. Подойдёт большинству."),
            ("gaming", "Игровой", "Для игр", "Добавляет настройки для игр и питания. Прирост кадров не гарантируется."),
            ("custom", "Свой набор", "Вручную", "Выберите пункты с нуля, сохраните в файл или загрузите готовый набор.")
        };

        for (int i = 0; i < defs.Length; i++)
        {
            var d = defs[i];
            bool active = _frMode == d.Id;
            int count = FrModeTweaks(d.Id).Count;

            var card = new Border
            {
                Background = active ? B("AccentSoft") : B("Panel"),
                BorderBrush = active ? B("Accent") : B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 13, 14, 13),
                Margin = new Thickness(0, 0, _frCompactModes ? 0 : 10, 8),
                Cursor = Cursors.Hand,
                SnapsToDevicePixels = true
            };
            var sp = new StackPanel();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var chip = new Border
            {
                Background = active ? B("AccentSoft") : B("Bg"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = d.Badge, FontSize = 11, Foreground = active ? B("Accent") : B("Sub"), FontWeight = FontWeights.Medium }
            };
            DockPanel.SetDock(chip, Dock.Right);
            top.Children.Add(chip);
            top.Children.Add(new TextBlock { Text = d.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(top);

            sp.Children.Add(new TextBlock { Text = Typo.Nbsp(d.Desc), Style = (Style)FindResource("SubText"), FontSize = 12, LineHeight = 18 });

            var modePlan = active
                ? BuildFirstRunPlan()
                : d.Id == "custom"
                    ? FirstRunPlan.Build(
                        Array.Empty<Tweak>(),
                        Array.Empty<Tweak>(),
                        Array.Empty<Tweak>(),
                        Array.Empty<AppItem>(),
                        Array.Empty<AppItem>(),
                        restorePointRequested: false,
                        installDrivers: false,
                        muteGpuSound: false,
                        installWindowsUpdates: false,
                        skippedSteps: null)
                    : FirstRunPlan.Build(
                        FrModeTweaks(d.Id),
                        FrSelectedLookItems(),
                        FrSelectedDebloatItems(),
                        FrSelectedRuntimeItems(),
                        FrDefaultAppItemsForMode(d.Id),
                        restorePointRequested: _frRestorePoint,
                        installDrivers: _frDriversWu,
                        muteGpuSound: _frHasGpuSoundOption && _frMuteGpuSound,
                        installWindowsUpdates: _frWinUpdates,
                        skippedSteps: _frSkipped);
            var modeOverview = modePlan.BuildOverview(_frSkipped);
            var modeSummary = d.Id == "custom" && !active
                ? "Старт с нуля · свой набор или импорт из файла"
                : $"1. Оптимизация: {modeOverview[0].ItemCount} · 2. Внешний вид и очистка: {modeOverview[1].ItemCount} · 3. Компоненты и программы: {modeOverview[2].ItemCount} · 4. Драйверы и обновления: {modeOverview[3].ItemCount}";
            sp.Children.Add(new TextBlock
            {
                Text = modeSummary,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = active ? B("Accent") : B("Sub"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0)
            });
            card.Child = sp;

            card.MouseEnter += (_, _) => { if (!active) card.Background = B("CardHover"); };
            card.MouseLeave += (_, _) => { if (!active) card.Background = B("Panel"); };
            card.MouseLeftButtonUp += (_, _) =>
            {
                FrAutoUnskip(0);
                if (_frMode != d.Id)
                {
                    bool wasCustom = _frMode == "custom";
                    _frMode = d.Id;
                    if (d.Id == "custom")
                    {
                        ApplyFirstRunEmptyCustomMode();
                        _frTweaksExpanded = true;
                    }
                    else if (wasCustom)
                    {
                        ApplyFirstRunDefaultsForStandardMode();
                    }
                    else
                    {
                        _frDisabledModeTweaks.Clear();
                        ApplyFirstRunModeApps(d.Id);
                    }
                }
                RenderFirstRunAll();
            };
            modesGrid.Children.Add(card);
        }
        host.Children.Add(modesGrid);

        if (_frMode == "custom")
        {
            var customBar = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var cdp = new DockPanel();
            var cBtns = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(cBtns, Dock.Right);

            var loadBtn = new Button { Content = "Загрузить из файла", Style = (Style)FindResource("Outline"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
            loadBtn.Click += (_, _) => Fire(() => ImportFirstRunPresetDialogAsync(navigateToWizard: false), "Загрузка набора настроек");
            var saveBtn = new Button { Content = "Сохранить в файл", Style = (Style)FindResource("Ghost"), Padding = new Thickness(12, 5, 12, 5) };
            saveBtn.Click += (_, _) => ExportFirstRunPresetDialog();

            cBtns.Children.Add(loadBtn);
            cBtns.Children.Add(saveBtn);
            cdp.Children.Add(cBtns);
            cdp.Children.Add(new TextBlock
            {
                Text = "Свой набор: отметьте нужные пункты на четырёх этапах с нуля или загрузите сохранённый файл настроек Merno.",
                FontSize = 12,
                Foreground = B("Sub"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            });
            customBar.Child = cdp;
            host.Children.Add(customBar);
        }
    }

    private void BuildStep1Optimize(StackPanel host)
    {
        // Раскрывашка списка твиков режима с галочками
        var allModeTweaks = FrModeTweaks();
        var activeCount = FrActiveModeTweaks().Count;
        string modeLabel = _frMode switch { "gaming" => "Игровой", "custom" => "Свой набор", _ => "Обычный" };

        var expBox = new Border
        {
            Style = (Style)FindResource("GroupedSurface"),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var expStack = new StackPanel();
        var expHead = new Border { Padding = new Thickness(14, 11, 14, 11), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        var expDp = new DockPanel();
        var toggleTb = new TextBlock
        {
            Text = _frTweaksExpanded ? "Свернуть ▲" : "Показать и настроить ▼",
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = B("Accent"),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(toggleTb, Dock.Right);
        expDp.Children.Add(toggleTb);

        var leftHead = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftHead.Children.Add(new TextBlock { Text = $"Что войдёт в режим «{modeLabel}»", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text") });
        leftHead.Children.Add(new TextBlock { Text = $"Выбрано {activeCount} из {allModeTweaks.Count}", FontSize = 12, Foreground = B("Sub"), Margin = new Thickness(10, 1, 0, 0) });
        expDp.Children.Add(leftHead);
        expHead.Child = expDp;
        expHead.MouseLeftButtonUp += (_, _) => { _frTweaksExpanded = !_frTweaksExpanded; RenderStepBody(); };
        expStack.Children.Add(expHead);

        if (_frTweaksExpanded)
        {
            var listWrap = new StackPanel();
            foreach (var t in allModeTweaks)
            {
                var tweak = t;
                var row = new Border
                {
                    BorderBrush = B("Line"),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(14, 9, 14, 9),
                    Cursor = Cursors.Hand,
                    Background = Brushes.Transparent
                };
                var dp = new DockPanel();
                var cb = new CheckBox
                {
                    Style = (Style)FindResource("Check"),
                    IsChecked = !_frDisabledModeTweaks.Contains(tweak.Id),
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 2, 12, 0)
                };
                cb.Checked += (_, _) => { FrAutoUnskip(0); _frDisabledModeTweaks.Remove(tweak.Id); RenderPlanSide(); RenderStepper(); };
                cb.Unchecked += (_, _) => { FrAutoUnskip(0); _frDisabledModeTweaks.Add(tweak.Id); RenderPlanSide(); RenderStepper(); };
                row.MouseLeftButtonUp += (_, e) => { if (!(e.OriginalSource is FrameworkElement fe && IsInside(fe, cb))) cb.IsChecked = cb.IsChecked != true; };
                DockPanel.SetDock(cb, Dock.Left);
                dp.Children.Add(cb);

                var tsp = new StackPanel();
                tsp.Children.Add(new TextBlock { Text = tweak.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
                if (!string.IsNullOrWhiteSpace(tweak.Desc))
                    tsp.Children.Add(new TextBlock { Text = Typo.Nbsp(tweak.Desc), Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
                dp.Children.Add(tsp);
                row.Child = dp;
                listWrap.Children.Add(row);
            }
            expStack.Children.Add(listWrap);
        }

        expBox.Child = expStack;
        host.Children.Add(expBox);

        // Точка восстановления
        host.Children.Add(FrPlateCheck(
            "Создать точку восстановления перед важными изменениями",
            "Сработает, если в плане есть драйверы или системные правки. Обычные настройки и так откатываются в Merno.",
            _frRestorePoint,
            on => { FrAutoUnskip(0); _frRestorePoint = on; RenderPlanSide(); RenderStepper(); }));
    }

    // ───────── ШАГ 2: ВНЕШНИЙ ВИД И ОЧИСТКА ─────────
    private void BuildStep2LookAndDebloat(StackPanel host)
    {
        host.Children.Add(FrGroupHeader("Внешний вид и удобство", null));
        var lookTodo = _frLookTweaks.Where(t => !_frAppliedTweaks.Contains(t.Id)).ToList();
        if (lookTodo.Count == 0)
        {
            host.Children.Add(new TextBlock { Text = "Все настройки внешнего вида уже применены.", Style = (Style)FindResource("SubText"), Margin = new Thickness(0, 0, 0, 14) });
        }
        else
        {
            foreach (var t in lookTodo)
            {
                var tw = t;
                host.Children.Add(FrPlateCheck(tw.Name, tw.Desc, _frSelectedLook.Contains(tw.Id), on =>
                {
                    FrAutoUnskip(1);
                    if (on) _frSelectedLook.Add(tw.Id); else _frSelectedLook.Remove(tw.Id);
                    RenderPlanSide(); RenderStepper();
                }));
            }
        }

        host.Children.Add(FrGroupHeader("Встроенные приложения Windows", "Удаление нельзя отменить в «Откате изменений»", warn: true, topMargin: 14));
        var debTodo = _frDebloatTweaks.Where(t => !_frAppliedTweaks.Contains(t.Id)).ToList();
        if (debTodo.Count == 0)
        {
            host.Children.Add(new TextBlock { Text = "Встроенные приложения из списка уже удалены.", Style = (Style)FindResource("SubText") });
        }
        else
        {
            foreach (var t in debTodo)
            {
                var tw = t;
                host.Children.Add(FrPlateCheck(tw.Name, tw.Desc, _frSelectedDebloat.Contains(tw.Id), on =>
                {
                    FrAutoUnskip(1);
                    if (on) _frSelectedDebloat.Add(tw.Id); else _frSelectedDebloat.Remove(tw.Id);
                    RenderPlanSide(); RenderStepper();
                }));
            }
        }
    }

    // ───────── ШАГ 3: КОМПОНЕНТЫ И ПРОГРАММЫ ─────────
    private void BuildStep3RuntimeAndApps(StackPanel host)
    {
        // 1. Блок «Базовые компоненты»
        int rtMissing = _frBaseRuntimes.Count(r => !_frInstalledApps.Contains(r.name));
        int rtSelected = FrSelectedRuntimeItems().Count;

        var rtBox = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 0, 12),
            SnapsToDevicePixels = true
        };
        var rtStack = new StackPanel();
        var rtTop = new DockPanel { Margin = new Thickness(14, 11, 14, 11) };

        var rtToggle = new Button
        {
            Content = _frRuntimesExpanded ? "Свернуть" : "Состав",
            Style = (Style)FindResource("Link"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        rtToggle.Click += (_, _) => { _frRuntimesExpanded = !_frRuntimesExpanded; RenderStepBody(); };
        DockPanel.SetDock(rtToggle, Dock.Right);
        rtTop.Children.Add(rtToggle);

        var rtCb = new CheckBox
        {
            Style = (Style)FindResource("Check"),
            IsChecked = _frInstallRuntimes && rtMissing > 0,
            IsEnabled = rtMissing > 0,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        rtCb.Checked += (_, _) =>
        {
            FrAutoUnskip(2);
            _frInstallRuntimes = true;
            if (_frSelectedRuntimes.Count == 0)
                foreach (var r in _frBaseRuntimes.Where(x => !_frInstalledApps.Contains(x.name))) _frSelectedRuntimes.Add(r.name);
            RenderFirstRunAll();
        };
        rtCb.Unchecked += (_, _) =>
        {
            FrAutoUnskip(2);
            _frInstallRuntimes = false;
            RenderFirstRunAll();
        };
        DockPanel.SetDock(rtCb, Dock.Left);
        rtTop.Children.Add(rtCb);

        var rtText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var rtTitle = new TextBlock { Text = "Базовые компоненты (Visual C++, DirectX, .NET, WebView2)", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap };
        rtText.Children.Add(rtMissing == 0
            ? new TitleLine(rtTitle, Chip("Уже стоят", "Ok"))
            : new TitleLine(rtTitle, Chip("Рекомендуем", "Accent")));
        rtText.Children.Add(new TextBlock
        {
            Text = rtMissing == 0
                ? "Все базовые компоненты уже установлены на этом компьютере."
                : $"Чтобы игры и программы запускались без ошибок отсутствующих DLL (выбрано {rtSelected} из {rtMissing}).",
            Style = (Style)FindResource("SubText"),
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 0)
        });
        rtTop.Children.Add(rtText);
        rtStack.Children.Add(rtTop);

        if (_frRuntimesExpanded)
        {
            foreach (var rt in _frBaseRuntimes)
            {
                var item = rt;
                bool inst = _frInstalledApps.Contains(item.name);
                var row = new Border
                {
                    BorderBrush = B("Line"),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(14, 8, 14, 8),
                    Background = B("Bg")
                };
                var dp = new DockPanel();
                var cb = new CheckBox
                {
                    Style = (Style)FindResource("Check"),
                    IsChecked = !inst && _frInstallRuntimes && _frSelectedRuntimes.Contains(item.name),
                    IsEnabled = !inst,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 12, 0)
                };
                cb.Checked += (_, _) =>
                {
                    FrAutoUnskip(2);
                    _frInstallRuntimes = true;
                    _frSelectedRuntimes.Add(item.name);
                    RenderFirstRunAll();
                };
                cb.Unchecked += (_, _) =>
                {
                    FrAutoUnskip(2);
                    _frSelectedRuntimes.Remove(item.name);
                    if (_frSelectedRuntimes.Count == 0) _frInstallRuntimes = false;
                    RenderFirstRunAll();
                };
                DockPanel.SetDock(cb, Dock.Left);
                dp.Children.Add(cb);
                var sp = new StackPanel();
                var nm = new TextBlock { Text = item.name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = inst ? B("Sub") : B("Text") };
                sp.Children.Add(inst ? new TitleLine(nm, Chip("Установлен", "Ok")) : new TitleLine(nm));
                if (!string.IsNullOrWhiteSpace(item.desc))
                    sp.Children.Add(new TextBlock { Text = Typo.Nbsp(FirstPhrase(item.desc)), Style = (Style)FindResource("SubText"), FontSize = 12 });
                dp.Children.Add(sp);
                row.Child = dp;
                rtStack.Children.Add(row);
            }
        }
        rtBox.Child = rtStack;
        host.Children.Add(rtBox);

        if (!_frWingetOk)
            host.Children.Add(WingetBanner());

        // 2. Строка поиска по каталогу Merno + «Найти в winget»
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var wgBtn = new Button
        {
            Content = _frWingetSearching ? "Ищу…" : "Найти в winget",
            Style = (Style)FindResource("Outline"),
            Padding = new Thickness(13, 7, 13, 7),
            Margin = new Thickness(8, 0, 0, 0),
            IsEnabled = !_frWingetSearching && _frSearchQuery.Trim().Length >= 2,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(wgBtn, Dock.Right);
        searchRow.Children.Add(wgBtn);

        var searchGrid = new Grid { Height = 38 };

        var searchBox = new TextBox
        {
            Style = (Style)FindResource("SearchBox"),
            Text = _frSearchQuery,
            Padding = new Thickness(36, 0, 34, 0),
            ToolTip = "Например: PotPlayer, Brave, OBS"
        };

        var searchIco = new TextBlock
        {
            Text = "\uE721",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 13,
            Foreground = B("Sub"),
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 1, 0, 0)
        };

        var searchHint = new TextBlock
        {
            Text = "Поиск программы или winget",
            Foreground = B("Sub"),
            Opacity = 0.7,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(40, 0, 36, 0),
            IsHitTestVisible = false,
            Visibility = string.IsNullOrEmpty(_frSearchQuery) ? Visibility.Visible : Visibility.Collapsed
        };

        var clearBtn = new Button
        {
            Content = "\uE711",
            FontFamily = (FontFamily)FindResource("Icons"),
            Style = (Style)FindResource("Ghost"),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 4, 0),
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Очистить поиск (Esc)",
            Visibility = string.IsNullOrEmpty(_frSearchQuery) ? Visibility.Collapsed : Visibility.Visible
        };

        searchGrid.Children.Add(searchBox);
        searchGrid.Children.Add(searchIco);
        searchGrid.Children.Add(searchHint);
        searchGrid.Children.Add(clearBtn);
        searchRow.Children.Add(searchGrid);
        host.Children.Add(searchRow);

        var appsBody = new StackPanel();
        host.Children.Add(appsBody);

        void RefreshAppsArea()
        {
            appsBody.Children.Clear();
            string q = _frSearchQuery.Trim();
            bool isSearching = q.Length > 0;

            // Блок «Выбрано из поиска» (когда поиск очищен или всегда сверху)
            if (_frSearchPickedApps.Count > 0)
            {
                appsBody.Children.Add(FrGroupHeader($"Выбрано из поиска · {_frSearchPickedApps.Count}", null, accent: true, topMargin: 0));
                var pickedGrid = new UniformGrid { Columns = _frCompactApps ? 1 : 2, Margin = new Thickness(0, 0, 0, 10) };
                foreach (var item in _frSearchPickedApps.Values.ToList())
                {
                    var key = item.winget ?? item.name;
                    pickedGrid.Children.Add(FrAppTile(item, isSelected: true, isInstalled: false, highlight: true, badgeText: "winget", onToggle: on =>
                    {
                        FrAutoUnskip(2);
                        if (!on) _frSearchPickedApps.Remove(key);
                        RefreshAppsArea(); RenderPlanSide(); RenderStepper();
                    }));
                }
                appsBody.Children.Add(pickedGrid);
            }

            if (isSearching)
            {
                // Локальные совпадения из всего каталога (35 программ)
                var localMatches = _frAllMainApps
                    .Where(a => (a.name?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)
                                || (a.desc?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)
                                || (a.category?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false))
                    .ToList();

                if (localMatches.Count > 0)
                {
                    appsBody.Children.Add(FrGroupHeader($"В каталоге Merno · {localMatches.Count}", null, topMargin: 2));
                    var g = new UniformGrid { Columns = _frCompactApps ? 1 : 2, Margin = new Thickness(0, 0, 0, 10) };
                    foreach (var a in localMatches)
                    {
                        var app = a;
                        bool inst = _frInstalledApps.Contains(app.name);
                        bool sel = !inst && _frSelectedCatalogApps.Contains(app.name);
                        g.Children.Add(FrAppTile(app, sel, inst, highlight: false, badgeText: app.category, onToggle: on =>
                        {
                            FrAutoUnskip(2);
                            if (on) _frSelectedCatalogApps.Add(app.name); else _frSelectedCatalogApps.Remove(app.name);
                            RenderPlanSide(); RenderStepper();
                        }));
                    }
                    appsBody.Children.Add(g);
                }

                // Результаты из winget (дедупликация по winget Id с локальными совпадениями)
                var localWingetIds = new HashSet<string>(
                    localMatches.Where(a => !string.IsNullOrWhiteSpace(a.winget)).Select(a => a.winget!),
                    StringComparer.OrdinalIgnoreCase);
                var dedupWinget = _frWingetResults
                    .Where(a => !Apps.IsYandex(a.name ?? "") && !Apps.IsYandex(a.winget ?? "")
                                && (string.IsNullOrWhiteSpace(a.winget) || !localWingetIds.Contains(a.winget!)))
                    .GroupBy(a => a.winget ?? a.name, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();

                if (_frWingetSearching)
                {
                    appsBody.Children.Add(FrGroupHeader("Результаты из winget", null, topMargin: 2));
                    var spinRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 2, 0, 8) };
                    spinRow.Children.Add(new ProgressBar { IsIndeterminate = true, Width = 54, Height = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
                    spinRow.Children.Add(new TextBlock { Text = $"Ищу «{q}» в winget…", Style = (Style)FindResource("SubText"), VerticalAlignment = VerticalAlignment.Center });
                    appsBody.Children.Add(spinRow);
                }
                else if (!string.IsNullOrEmpty(_frWingetSearchNote))
                {
                    appsBody.Children.Add(FrGroupHeader("Результаты из winget", null, topMargin: 2));
                    appsBody.Children.Add(new TextBlock { Text = _frWingetSearchNote, Style = (Style)FindResource("SubText"), Margin = new Thickness(2, 2, 0, 8) });
                }
                else if (dedupWinget.Count > 0)
                {
                    appsBody.Children.Add(FrGroupHeader($"Результаты из winget · {dedupWinget.Count}", null, topMargin: 2));
                    var wgGrid = new UniformGrid { Columns = _frCompactApps ? 1 : 2, Margin = new Thickness(0, 0, 0, 8) };
                    foreach (var a in dedupWinget.Take(10))
                    {
                        var app = a;
                        var key = app.winget ?? app.name;
                        bool sel = _frSearchPickedApps.ContainsKey(key);
                        wgGrid.Children.Add(FrAppTile(app, sel, isInstalled: false, highlight: sel, badgeText: "winget", onToggle: on =>
                        {
                            FrAutoUnskip(2);
                            if (on) _frSearchPickedApps[key] = app; else _frSearchPickedApps.Remove(key);
                            RefreshAppsArea(); RenderPlanSide(); RenderStepper();
                        }));
                    }
                    appsBody.Children.Add(wgGrid);
                }
                else if (localMatches.Count == 0 && q.Length < 2)
                {
                    appsBody.Children.Add(new TextBlock
                    {
                        Text = "Введите минимум 2 символа для поиска в winget.",
                        Style = (Style)FindResource("SubText"),
                        Margin = new Thickness(2, 4, 0, 8)
                    });
                }
                return;
            }

            // Популярные программы (14 штук: базовые + стандарты профилей)
            int popSel = _frPopularApps.Count(a => !_frInstalledApps.Contains(a.name) && _frSelectedCatalogApps.Contains(a.name));
            var headDp = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);
            var btnPop = new Button { Content = "Отметить стандарт профиля", Style = (Style)FindResource("Link"), FontSize = 12, Margin = new Thickness(0, 0, 14, 0) };
            btnPop.Click += (_, _) =>
            {
                FrAutoUnskip(2);
                var presetNames = new HashSet<string>(
                    _frMode == "custom" ? FrOrdinaryAppNames : FrDefaultAppNamesForMode(_frMode),
                    StringComparer.OrdinalIgnoreCase);
                foreach (var a in _frPopularApps.Where(x => !_frInstalledApps.Contains(x.name)))
                    if (presetNames.Contains(a.name))
                        _frSelectedCatalogApps.Add(a.name);
                RefreshAppsArea(); RenderPlanSide(); RenderStepper();
            };
            var btnClear = new Button { Content = "Снять все", Style = (Style)FindResource("Link"), Foreground = B("Sub"), FontSize = 12 };
            btnClear.Click += (_, _) =>
            {
                FrAutoUnskip(2);
                _frSelectedCatalogApps.Clear();
                _frSearchPickedApps.Clear();
                RefreshAppsArea(); RenderPlanSide(); RenderStepper();
            };
            actions.Children.Add(btnPop);
            actions.Children.Add(btnClear);
            headDp.Children.Add(actions);
            headDp.Children.Add(new TextBlock
            {
                Text = $"ПОПУЛЯРНЫЕ ПРОГРАММЫ · ВЫБРАНО {popSel}",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center
            });
            appsBody.Children.Add(headDp);

            var grid = new UniformGrid { Columns = _frCompactApps ? 1 : 2 };
            foreach (var a in _frPopularApps)
            {
                var app = a;
                bool inst = _frInstalledApps.Contains(app.name);
                bool sel = !inst && _frSelectedCatalogApps.Contains(app.name);
                grid.Children.Add(FrAppTile(app, sel, inst, highlight: false, badgeText: ShortAppCat(app.category), onToggle: on =>
                {
                    FrAutoUnskip(2);
                    if (on) _frSelectedCatalogApps.Add(app.name); else _frSelectedCatalogApps.Remove(app.name);
                    RefreshAppsArea(); RenderPlanSide(); RenderStepper();
                }));
            }
            appsBody.Children.Add(grid);

            var moreLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 10, 0, 0) };
            moreLine.Children.Add(new TextBlock { Text = "Нужны другие программы? Полный каталог — в разделе ", Style = (Style)FindResource("SubText"), FontSize = 12 });
            var moreLink = new Button { Content = "«Программы»", Style = (Style)FindResource("Link"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            moreLink.Click += (_, _) => ShowPageByName("PageApps");
            moreLine.Children.Add(moreLink);
            appsBody.Children.Add(moreLine);
        }

        async Task RunWingetSearchAsync(CancellationToken ct = default)
        {
            string q = _frSearchQuery.Trim();
            if (q.Length < 2 || ct.IsCancellationRequested) return;
            if (Apps.IsYandex(q))
            {
                _frWingetResults.Clear();
                _frWingetSearchNote = "Программы Яндекса в Merno не поддерживаются.";
                RefreshAppsArea();
                return;
            }
            if (!_frWingetOk)
            {
                _frWingetResults.Clear();
                _frWingetSearchNote = "Установщик winget ещё не стоит — Merno поставит его при запуске мастера, а пока можно выбрать программы из каталога.";
                RefreshAppsArea();
                return;
            }
            int sgen = ++_frWingetSearchGen;
            _frWingetSearching = true;
            _frWingetSearchNote = null;
            wgBtn.Content = "Ищу…";
            wgBtn.IsEnabled = false;
            RefreshAppsArea();
            try
            {
                var found = await Task.Run(() => Apps.Search(q) ?? new List<AppItem>(), ct);
                if (ct.IsCancellationRequested || sgen != _frWingetSearchGen) return;
                _frWingetResults = found
                    .Where(a => !Apps.IsYandex(a.name ?? "") && !Apps.IsYandex(a.winget ?? ""))
                    .GroupBy(a => a.winget ?? a.name, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();
                if (_frWingetResults.Count == 0) _frWingetSearchNote = $"В winget по запросу «{q}» ничего не нашлось.";
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (sgen != _frWingetSearchGen) return;
                Log.Warn("Поиск в мастере: " + ex.Message);
                _frWingetSearchNote = "Не удалось выполнить поиск в winget. Попробуйте ещё раз.";
            }
            finally
            {
                if (sgen == _frWingetSearchGen)
                {
                    _frWingetSearching = false;
                    wgBtn.Content = "Найти в winget";
                    wgBtn.IsEnabled = _frSearchQuery.Trim().Length >= 2;
                    RefreshAppsArea();
                }
            }
        }

        async void ScheduleWingetDebounce()
        {
            _frWingetDebounceCts?.Cancel();
            _frWingetDebounceCts?.Dispose();
            _frWingetDebounceCts = null;
            string q = _frSearchQuery.Trim();
            if (q.Length < 2) return;
            var cts = new CancellationTokenSource();
            _frWingetDebounceCts = cts;
            try
            {
                await Task.Delay(450, cts.Token);
                if (!cts.Token.IsCancellationRequested)
                    await RunWingetSearchAsync(cts.Token);
            }
            catch (OperationCanceledException) { }
        }

        searchBox.TextChanged += (_, _) =>
        {
            _frSearchQuery = searchBox.Text;
            searchHint.Visibility = string.IsNullOrEmpty(_frSearchQuery) ? Visibility.Visible : Visibility.Collapsed;
            clearBtn.Visibility = string.IsNullOrEmpty(_frSearchQuery) ? Visibility.Collapsed : Visibility.Visible;
            wgBtn.IsEnabled = !_frWingetSearching && _frSearchQuery.Trim().Length >= 2;
            _frWingetResults.Clear();
            _frWingetSearchNote = null;
            RefreshAppsArea();
            ScheduleWingetDebounce();
        };
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _frSearchQuery.Trim().Length >= 2)
            {
                e.Handled = true;
                _frWingetDebounceCts?.Cancel();
                _ = RunWingetSearchAsync();
            }
            else if (e.Key == Key.Escape && !string.IsNullOrEmpty(_frSearchQuery)) { searchBox.Text = ""; e.Handled = true; }
        };
        clearBtn.Click += (_, _) => { _frWingetDebounceCts?.Cancel(); searchBox.Text = ""; searchBox.Focus(); };
        wgBtn.Click += (_, _) => { _frWingetDebounceCts?.Cancel(); _ = RunWingetSearchAsync(); };

        RefreshAppsArea();
    }

    private static string ShortAppCat(string? cat) => cat switch
    {
        "Браузеры и общение" => "Интернет",
        "Игры и медиа" or "Игры и лаунчеры" => "Игры",
        "Полезные утилиты" => "Утилиты",
        "Железо и диагностика" => "Железо",
        "Сеть и приватность" => "Сеть",
        "Для разработчиков" => "Разработка",
        _ => cat ?? ""
    };

    private Border FrAppTile(AppItem a, bool isSelected, bool isInstalled, bool highlight, string? badgeText, Action<bool> onToggle)
    {
        var row = new Border
        {
            Background = highlight ? B("AccentSoft") : B("Panel"),
            BorderBrush = highlight ? B("Accent") : B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 8, 11, 8),
            Margin = new Thickness(0, 0, 8, 8),
            Cursor = isInstalled ? Cursors.Arrow : Cursors.Hand,
            Opacity = isInstalled ? 0.72 : 1.0,
            ToolTip = string.IsNullOrEmpty(a.desc) ? a.winget : Typo.Nbsp(a.desc),
            SnapsToDevicePixels = true
        };
        var dp = new DockPanel();
        var cb = new CheckBox
        {
            Style = (Style)FindResource("Check"),
            IsChecked = isSelected,
            IsEnabled = !isInstalled,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        cb.Checked += (_, _) => onToggle(true);
        cb.Unchecked += (_, _) => onToggle(false);
        if (!isInstalled)
        {
            row.MouseLeftButtonUp += (_, e) => { if (!(e.OriginalSource is FrameworkElement fe && IsInside(fe, cb))) cb.IsChecked = cb.IsChecked != true; };
            row.MouseEnter += (_, _) => { if (!highlight) row.Background = B("CardHover"); };
            row.MouseLeave += (_, _) => { if (!highlight) row.Background = B("Panel"); };
        }
        DockPanel.SetDock(cb, Dock.Left);
        dp.Children.Add(cb);

        var icon = AppIcon(a, size: 26);
        if (icon is FrameworkElement feIcon) feIcon.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(icon, Dock.Left);
        dp.Children.Add(icon);

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var top = new DockPanel();
        if (isInstalled)
        {
            var instChip = Chip("Установлена", "Ok");
            DockPanel.SetDock(instChip, Dock.Right);
            top.Children.Add(instChip);
        }
        else if (!string.IsNullOrWhiteSpace(badgeText))
        {
            var catTb = new TextBlock { Text = badgeText, FontSize = 11, Foreground = B("Sub"), Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(catTb, Dock.Right);
            top.Children.Add(catTb);
        }
        top.Children.Add(new TextBlock { Text = a.name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(top);

        string sub = !string.IsNullOrWhiteSpace(a.desc) ? FirstPhrase(a.desc) : (a.winget ?? "");
        if (sub.Length > 0)
            sp.Children.Add(new TextBlock { Text = Typo.Nbsp(sub), Style = (Style)FindResource("SubText"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
        dp.Children.Add(sp);
        row.Child = dp;
        return row;
    }

    // ───────── ШАГ 4: ДРАЙВЕРЫ И ОБНОВЛЕНИЯ ─────────
    private void BuildStep4DriversAndUpdates(StackPanel host)
    {
        host.Children.Add(FrPlateCheck(
            "Установить обновления Windows",
            "Найдёт и установит доступные обновления Windows. Может занять 15–30 минут и потребовать перезагрузки.",
            _frWinUpdates,
            on => { FrAutoUnskip(3); _frWinUpdates = on; RenderPlanSide(); RenderStepper(); },
            badgeText: "Ориентир: 15–30 мин · перезагрузка",
            badgeTone: "Warn"));

        host.Children.Add(FrPlateCheck(
            "Проверить и установить драйверы через Windows Update",
            "Проверит и установит доступные драйверы, которые Windows предлагает для устройств. Время зависит от числа обновлений.",
            _frDriversWu,
            on => { FrAutoUnskip(3); _frDriversWu = on; RenderPlanSide(); RenderStepper(); }));

        if (_frHasGpuSoundOption)
        {
            host.Children.Add(FrPlateCheck(
                "Отключить звук через монитор или телевизор (HDMI/DisplayPort)",
                "Отключит аудиовыход видеокарты после установки драйверов. Если звук идёт через встроенные динамики монитора или телевизора, он пропадёт. Вернуть можно в «Драйверы» → «Звук».",
                _frMuteGpuSound,
                on => { FrAutoUnskip(3); _frMuteGpuSound = on; RenderPlanSide(); RenderStepper(); }));
        }

        // Быстрые переходы (вне очереди)
        var fastMons = _frMonitors.Where(m => m.CanFaster).ToList();
        string gpuName = (_ctx.S?.Gpu ?? "").Trim();
        if (gpuName.Length > 0 || fastMons.Count > 0)
        {
            host.Children.Add(FrGroupHeader("Сделать отдельно (быстрые переходы)", null, topMargin: 12));

            if (gpuName.Length > 0)
            {
                var openDrv = new Button { Content = "Открыть «Драйверы»", Style = (Style)FindResource("Outline"), Padding = new Thickness(12, 6, 12, 6), VerticalAlignment = VerticalAlignment.Center };
                openDrv.Click += (_, _) => ShowPageByName("PageDrivers");
                host.Children.Add(FrHintActionCard(
                    $"Видеокарта: {gpuName}",
                    "Драйвер видеокарты лучше обновлять со страницы производителя. Рекомендуемые Merno версии есть в разделе «Драйверы».",
                    openDrv, warn: false));
            }

            foreach (var m in fastMons)
            {
                var openMon = new Button { Content = "Открыть «Монитор»", Style = (Style)FindResource("Outline"), Padding = new Thickness(12, 6, 12, 6), VerticalAlignment = VerticalAlignment.Center };
                openMon.Click += (_, _) => ShowPageByName("Monitor");
                host.Children.Add(FrHintActionCard(
                    $"{m.Name}: сейчас {m.Now}\u00A0Гц, доступно до {m.Max}\u00A0Гц",
                    "После переустановки Windows часто сбрасывает герцовку. Меняется отдельно, чтобы сразу проверить картинку.",
                    openMon, warn: true));
            }
        }
    }

    private void RenderPlanOverview()
    {
        if (_frOverviewHost == null) return;
        _frOverviewHost.Children.Clear();

        var plan = BuildFirstRunPlan();
        var overview = plan.BuildOverview(_frSkipped);
        string modeName = _frMode switch { "gaming" => "Игровой", "custom" => "Свой набор", _ => "Обычный" };
        int totalActions = plan.TotalActionCount;

        var surface = new Border { Style = (Style)FindResource("GroupedSurface") };
        var stack = new StackPanel();

        var head = new Border
        {
            Padding = new Thickness(14, 11, 14, 11),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent
        };
        var headDp = new DockPanel();
        var toggleTb = new TextBlock
        {
            Text = _frOverviewExpanded ? "Свернуть ▲" : "Показать все 4 этапа ▼",
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = B("Accent"),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(toggleTb, Dock.Right);
        headDp.Children.Add(toggleTb);

        var leftHead = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftHead.Children.Add(new TextBlock
        {
            Text = "Общий план настройки",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            VerticalAlignment = VerticalAlignment.Center
        });
        leftHead.Children.Add(new Border
        {
            Background = B("AccentSoft"),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"Режим: {modeName}",
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = B("Accent")
            }
        });
        leftHead.Children.Add(new TextBlock
        {
            Text = totalActions > 0 ? $"Действий: {totalActions}" : "Ничего не выбрано",
            FontSize = 12,
            Foreground = B("Sub"),
            Margin = new Thickness(10, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        headDp.Children.Add(leftHead);
        head.Child = headDp;
        head.MouseLeftButtonUp += (_, _) =>
        {
            _frOverviewExpanded = !_frOverviewExpanded;
            RenderPlanOverview();
        };
        stack.Children.Add(head);

        if (_frOverviewExpanded)
        {
            for (int i = 0; i < overview.Count; i++)
            {
                var stage = overview[i];
                bool isCurrent = stage.StepIndex == _frStep;
                var row = new Border
                {
                    BorderBrush = B("Line"),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(14, 10, 14, 10),
                    Background = isCurrent ? B("Surface2") : Brushes.Transparent,
                    Opacity = stage.IsSkipped ? 0.6 : 1.0
                };

                var rowSp = new StackPanel();
                var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };

                if (stage.IsSkipped)
                {
                    var skippedChip = Chip("Пропущен", "Sub");
                    DockPanel.SetDock(skippedChip, Dock.Right);
                    top.Children.Add(skippedChip);
                }
                else if (isCurrent)
                {
                    var curChip = Chip("Текущий этап", "Accent");
                    DockPanel.SetDock(curChip, Dock.Right);
                    top.Children.Add(curChip);
                }
                else
                {
                    int target = stage.StepIndex;
                    var goBtn = new Button
                    {
                        Content = "Настроить →",
                        Style = (Style)FindResource("Ghost"),
                        Padding = new Thickness(8, 2, 8, 2),
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    goBtn.Click += (_, _) => FrGoStep(target);
                    DockPanel.SetDock(goBtn, Dock.Right);
                    top.Children.Add(goBtn);
                }

                top.Children.Add(new TextBlock
                {
                    Text = stage.Title,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isCurrent ? B("Accent") : B("Text"),
                    VerticalAlignment = VerticalAlignment.Center
                });
                rowSp.Children.Add(top);

                if (stage.IsSkipped)
                {
                    rowSp.Children.Add(new TextBlock
                    {
                        Text = "Этап пропущен — действия не выполнятся.",
                        FontSize = 12,
                        Foreground = B("Sub")
                    });
                }
                else if (stage.Groups.Count == 0)
                {
                    rowSp.Children.Add(new TextBlock
                    {
                        Text = "Действий не запланировано.",
                        FontSize = 12,
                        Foreground = B("Sub")
                    });
                }
                else
                {
                    foreach (var group in stage.Groups)
                    {
                        string tone = group.Kind switch
                        {
                            FirstRunActionKind.Remove => "Warn",
                            FirstRunActionKind.Install => "Ok",
                            FirstRunActionKind.Safety => "Sub",
                            _ => "Accent"
                        };

                        var gSp = new StackPanel { Margin = new Thickness(0, 5, 0, 2) };
                        var gHead = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                        var badge = Chip($"{group.Label} · {group.Items.Count}", tone);
                        badge.VerticalAlignment = VerticalAlignment.Center;
                        gHead.Children.Add(badge);
                        gSp.Children.Add(gHead);

                        int itemCols = _frCompactModes || group.Items.Count == 1 ? 1 : 2;
                        var itemsGrid = new UniformGrid { Columns = itemCols, Margin = new Thickness(2, 0, 0, 0) };
                        foreach (var itemName in group.Items)
                        {
                            var itemRow = new DockPanel { Margin = new Thickness(0, 1, 14, 1) };
                            var dot = new TextBlock
                            {
                                Text = "•",
                                FontSize = 12,
                                Foreground = B("Accent"),
                                Margin = new Thickness(0, 0, 6, 0),
                                VerticalAlignment = VerticalAlignment.Top
                            };
                            DockPanel.SetDock(dot, Dock.Left);
                            itemRow.Children.Add(dot);
                            itemRow.Children.Add(new TextBlock
                            {
                                Text = itemName,
                                FontSize = 12,
                                Foreground = B("Text"),
                                TextWrapping = TextWrapping.Wrap
                            });
                            itemsGrid.Children.Add(itemRow);
                        }
                        gSp.Children.Add(itemsGrid);
                        rowSp.Children.Add(gSp);
                    }
                }

                row.Child = rowSp;
                stack.Children.Add(row);
            }
        }

        surface.Child = stack;
        _frOverviewHost.Children.Add(surface);
    }

    private static string FormatPlanPreview(IReadOnlyList<string> items, int maxItems = 3)
    {
        if (items.Count == 0) return "";
        if (items.Count <= maxItems) return string.Join(", ", items);
        return $"{string.Join(", ", items.Take(maxItems))} и ещё {items.Count - maxItems}";
    }

    private void UpdateWizardFooter()
    {
        var plan = BuildFirstRunPlan();
        int stages = plan.StageCount;
        int totalActions = plan.TotalActionCount;

        if (_frStartWizardBtn != null)
            _frStartWizardBtn.IsEnabled = stages > 0;

        if (_frWizardMetaTb == null) return;

        if (stages == 0)
        {
            _frWizardMetaTb.Text = "Выберите хотя бы один пункт на любом этапе, чтобы запустить настройку.";
            return;
        }

        var parts = new List<string> { $"В плане: {totalActions} действ. ({stages} этап.)" };
        if (plan.NeedsReboot) parts.Add("потребуется перезагрузка");
        if (plan.HasIrreversibleChanges) parts.Add("удаление встроенных приложений нельзя откатить");
        if (plan.InstallWindowsUpdates) parts.Add("обновления Windows могут занять 15–30 мин");
        parts.Add("настройки Windows можно вернуть позже в «Инструменты» → «Откат изменений»");
        _frWizardMetaTb.Text = Typo.Nbsp(string.Join(" · ", parts) + ".");
    }

    // ─────────────────────────── ПРАВАЯ ПАНЕЛЬ: ПЛАН НАСТРОЙКИ ───────────────────────────

    private void RenderPlanSide()
    {
        RenderPlanOverview();
        UpdateWizardFooter();
        if (PageFirstRun.SideHidden)
        {
            FirstRunSide.Children.Clear();
            return;
        }

        FirstRunSide.Children.Clear();
        var sp = FirstRunSide;

        var plan = BuildFirstRunPlan();
        var overview = plan.BuildOverview(_frSkipped);
        int stages = plan.StageCount;
        int totalActions = plan.TotalActionCount;

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var cnt = new TextBlock
        {
            Text = stages > 0 ? $"{stages} ЭТАП. · {totalActions} ДЕЙСТ." : "ПУСТО",
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = stages > 0 ? B("Accent") : B("Sub"),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(cnt, Dock.Right);
        head.Children.Add(cnt);
        head.Children.Add(new TextBlock { Text = "ПЛАН НАСТРОЙКИ", Style = (Style)FindResource("RailSecTitle"), Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(head);

        int optCount = plan.ModeTweaks.Count + plan.LookTweaks.Count + (plan.MuteGpuSound ? 1 : 0);
        int remCount = plan.DebloatTweaks.Count;
        int instCount = plan.Runtimes.Count + plan.Apps.Count;
        int updCount = (plan.InstallWindowsUpdates ? 1 : 0) + (plan.InstallDrivers ? 1 : 0);

        var catParts = new List<string>();
        if (optCount > 0) catParts.Add($"оптимизация: {optCount}");
        if (remCount > 0) catParts.Add($"удаление: {remCount}");
        if (instCount > 0) catParts.Add($"установка: {instCount}");
        if (updCount > 0) catParts.Add($"обновление: {updCount}");
        if (plan.WillCreateRestorePoint) catParts.Add("точка восст.");

        if (catParts.Count > 0)
        {
            sp.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", catParts),
                FontSize = 11,
                Foreground = B("Sub"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
        }

        string modeName = _frMode switch { "gaming" => "Игровой", "custom" => "Свой набор", _ => "Обычный" };

        foreach (var stage in overview)
        {
            int target = stage.StepIndex;
            bool active = plan.StepHasSelection(target);

            string summary;
            if (stage.IsSkipped)
            {
                summary = "Пропущено";
            }
            else if (stage.Groups.Count == 0)
            {
                summary = "Ничего не выбрано";
            }
            else
            {
                var parts = new List<string>();
                if (target == 0 && plan.ModeTweaks.Count > 0)
                    parts.Add($"режим «{modeName}» ({plan.ModeTweaks.Count})");
                foreach (var g in stage.Groups)
                {
                    if (target == 0 && g.Kind == FirstRunActionKind.Optimize)
                        parts.Add(FormatPlanPreview(g.Items, 2));
                    else
                        parts.Add($"{g.Label.ToLowerInvariant()}: {FormatPlanPreview(g.Items, 2)}");
                }
                summary = string.Join("; ", parts);
            }

            var item = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 5, 6, 5), Margin = new Thickness(-6, 0, -6, 2), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var isp = new StackPanel();
            isp.Children.Add(new TextBlock { Text = stage.Title, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = target == _frStep ? B("Accent") : B("Sub") });
            isp.Children.Add(new TextBlock { Text = summary, FontSize = 12, Foreground = active ? B("Text") : B("Sub"), Opacity = active ? 1.0 : 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
            item.Child = isp;
            item.MouseEnter += (_, _) => item.Background = B("CardHover");
            item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
            item.MouseLeftButtonUp += (_, _) => FrGoStep(target);
            sp.Children.Add(item);
        }

        // Контекстные предупреждения (только то, что реально выбрано)
        var warns = new List<string>();
        if (plan.NeedsReboot) warns.Add("После завершения потребуется перезагрузка ПК.");
        if (plan.HasIrreversibleChanges) warns.Add("Удаление встроенных приложений нельзя откатить.");
        if (plan.InstallWindowsUpdates) warns.Add("Обновления Windows могут занять 15–30 минут.");

        if (warns.Count > 0)
        {
            sp.Children.Add(new Border { Style = (Style)FindResource("RailDivider"), Margin = new Thickness(0, 12, 0, 12) });
            foreach (var w in warns)
            {
                var wp = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = B("Warn"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 8, 0) };
                DockPanel.SetDock(dot, Dock.Left);
                wp.Children.Add(dot);
                wp.Children.Add(new TextBlock { Text = Typo.Nbsp(w), FontSize = 11, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap });
                sp.Children.Add(wp);
            }
        }

        if (_frStep == FrStepMeta.Length - 1)
        {
            sp.Children.Add(new Border { Style = (Style)FindResource("RailDivider"), Margin = new Thickness(0, 12, 0, 14) });
            _frStartSideBtn = new Button
            {
                Content = "Начать настройку",
                Style = (Style)FindResource("Primary"),
                Padding = new Thickness(16, 10, 16, 10),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsEnabled = stages > 0
            };
            _frStartSideBtn.Click += (_, _) => Fire(FirstRunGoAsync, "Мастер настройки");
            sp.Children.Add(_frStartSideBtn);
        }
        else
        {
            _frStartSideBtn = null;
        }

        sp.Children.Add(new TextBlock
        {
            Text = Typo.Nbsp("Настройки Windows можно вернуть позже в «Инструменты» → «Откат изменений»."),
            FontSize = 11,
            Foreground = B("Sub"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 9, 0, 0)
        });

        if (_frNextBtn != null && _frStep == FrStepMeta.Length - 1)
            _frNextBtn.IsEnabled = stages > 0;
    }

    // ─────────────────────────── ВЫПОЛНЕНИЕ И СОВЕТЫ СПРАВА ───────────────────────────

    private void RenderRunningView()
    {
        FirstRunPanel.Children.Clear();
        FirstRunSide.Children.Clear();

        var card = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(22, 18, 22, 20),
            SnapsToDevicePixels = true
        };
        var sp = new StackPanel();

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        _frRunCounter = new TextBlock { FontSize = 13, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_frRunCounter, Dock.Right);
        top.Children.Add(_frRunCounter);
        top.Children.Add(new TextBlock { Text = "Настраиваю Windows…", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = B("Text") });
        sp.Children.Add(top);

        sp.Children.Add(new TextBlock
        {
            Text = "Не закрывайте Merno до завершения установки программ и обновлений.",
            Style = (Style)FindResource("SubText"),
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 14)
        });

        var track = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = B("Bg"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 16),
            ClipToBounds = true
        };
        _frRunBarFill = new Border
        {
            Background = B("Accent"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0
        };
        track.Child = _frRunBarFill;
        track.SizeChanged += (_, _) => UpdateRunProgressVisuals();
        sp.Children.Add(track);

        foreach (var st in _frRunStages)
        {
            var row = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 7),
                SnapsToDevicePixels = true
            };
            var dp = new DockPanel();
            var ico = new TextBlock
            {
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 13,
                Width = 20,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            DockPanel.SetDock(ico, Dock.Left);
            dp.Children.Add(ico);

            var tsp = new StackPanel();
            var titleTb = new TextBlock { Text = st.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            var detailTb = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed };
            tsp.Children.Add(titleTb);
            tsp.Children.Add(detailTb);
            dp.Children.Add(tsp);

            row.Child = dp;
            st.Row = row;
            st.Icon = ico;
            st.TitleTb = titleTb;
            st.DetailTb = detailTb;
            sp.Children.Add(row);
        }

        card.Child = sp;
        FirstRunPanel.Children.Add(card);

        // Правая колонка: «Пока идёт настройка» (листалка советов) + «Не забудьте после перезагрузки»
        BuildRunningTipsSide();
        UpdateRunProgressVisuals();
    }

    private void BuildRunningTipsSide()
    {
        var tipCard = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16, 18, 16),
            Margin = new Thickness(0, 0, 0, 12),
            SnapsToDevicePixels = true
        };
        var sp = new StackPanel();

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var pager = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(pager, Dock.Right);
        var prev = new Button { Content = "‹", Style = (Style)FindResource("Outline"), Width = 24, Height = 24, Padding = new Thickness(0), FontSize = 13 };
        _frTipCounterTb = new TextBlock { FontSize = 12, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        var next = new Button { Content = "›", Style = (Style)FindResource("Outline"), Width = 24, Height = 24, Padding = new Thickness(0), FontSize = 13 };
        prev.Click += (_, _) => { _frTipIndex = (_frTipIndex - 1 + FrTips.Length) % FrTips.Length; UpdateTipCard(); };
        next.Click += (_, _) => { _frTipIndex = (_frTipIndex + 1) % FrTips.Length; UpdateTipCard(); };
        pager.Children.Add(prev);
        pager.Children.Add(_frTipCounterTb);
        pager.Children.Add(next);
        top.Children.Add(pager);

        top.Children.Add(new TextBlock { Text = "ПОКА ИДЁТ НАСТРОЙКА", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Accent"), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(top);

        _frTipTitleTb = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        _frTipBodyTb = new TextBlock { FontSize = 12, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, LineHeight = 19 };
        _frTipDotsPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        sp.Children.Add(_frTipTitleTb);
        sp.Children.Add(_frTipBodyTb);
        sp.Children.Add(_frTipDotsPanel);
        tipCard.Child = sp;
        FirstRunSide.Children.Add(tipCard);

        FirstRunSide.Children.Add(BuildAfterRebootSideCard(clickableLinks: false));
        UpdateTipCard();
        StartTipTimer();
    }

    private Border BuildAfterRebootSideCard(bool clickableLinks)
    {
        var card = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16, 18, 16),
            SnapsToDevicePixels = true
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = "НЕ ЗАБУДЬТЕ ПОСЛЕ ПЕРЕЗАГРУЗКИ", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"), Margin = new Thickness(0, 0, 0, 10) });

        void AddNext(string lead, string body, bool warn, string? pageTarget)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
            var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = warn ? B("Warn") : B("Accent"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 9, 0) };
            DockPanel.SetDock(dot, Dock.Left);
            dp.Children.Add(dot);

            var tb = new TextBlock { FontSize = 12, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
            tb.Inlines.Add(new System.Windows.Documents.Run(lead + " ") { Foreground = B("Text"), FontWeight = FontWeights.SemiBold });
            tb.Inlines.Add(new System.Windows.Documents.Run(Typo.Nbsp(body)));
            var box = new StackPanel();
            box.Children.Add(tb);
            if (clickableLinks && pageTarget != null)
            {
                var lnk = new Button { Content = "Открыть →", Style = (Style)FindResource("Link"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3, 0, 0) };
                lnk.Click += (_, _) => ShowPageByName(pageTarget);
                box.Children.Add(lnk);
            }
            dp.Children.Add(box);
            sp.Children.Add(dp);
        }

        var fastMon = _frMonitors.FirstOrDefault(m => m.CanFaster);
        if (fastMon != null)
            AddNext("Частота монитора:", $"сейчас {fastMon.Now}\u00A0Гц вместо {fastMon.Max}\u00A0Гц — поднимите в «Моём компьютере».", warn: true, pageTarget: "Monitor");

        string gpu = (_ctx.S?.Gpu ?? "").Trim();
        if (gpu.Length > 0)
            AddNext("Драйвер видеокарты:", $"посмотрите рекомендуемые версии для {gpu} в разделе «Драйверы».", warn: false, pageTarget: "PageDrivers");

        AddNext("Автозагрузка:", "когда доставите свои игры и программы, проверьте «Система» → «Автозагрузка».", warn: false, pageTarget: "PageStartup");

        card.Child = sp;
        return card;
    }

    private void UpdateTipCard()
    {
        if (_frTipTitleTb == null || _frTipBodyTb == null || _frTipCounterTb == null || _frTipDotsPanel == null) return;
        var tip = FrTips[_frTipIndex];
        _frTipTitleTb.Text = tip.Title;
        _frTipBodyTb.Text = Typo.Nbsp(tip.Body);
        _frTipCounterTb.Text = $"{_frTipIndex + 1} / {FrTips.Length}";
        _frTipDotsPanel.Children.Clear();
        for (int i = 0; i < FrTips.Length; i++)
        {
            bool cur = i == _frTipIndex;
            _frTipDotsPanel.Children.Add(new Border
            {
                Width = cur ? 22 : 10,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(i > 0 ? 5 : 0, 0, 0, 0),
                Background = cur ? B("Accent") : B("Line")
            });
        }
    }

    private void StartTipTimer()
    {
        StopTipTimer();
        _frTipTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        _frTipTimer.Tick += (_, _) =>
        {
            if (_frView != FrView.Running) { StopTipTimer(); return; }
            _frTipIndex = (_frTipIndex + 1) % FrTips.Length;
            UpdateTipCard();
            UpdateRunProgressVisuals();
        };
        _frTipTimer.Start();
    }

    private void StopTipTimer()
    {
        if (_frTipTimer != null) { _frTipTimer.Stop(); _frTipTimer = null; }
    }

    private void UpdateRunProgressVisuals()
    {
        if (_frView != FrView.Running) return;
        int total = Math.Max(1, _frRunStages.Count);
        int done = _frRunStages.Count(s => s.State is FrStageState.Done or FrStageState.Fail);
        int activeIdx = _frRunStages.FindIndex(s => s.State == FrStageState.Now);
        int shownStep = activeIdx >= 0 ? activeIdx + 1 : Math.Min(done + 1, total);
        var mins = (int)(DateTime.UtcNow - _frRunStartedUtc).TotalMinutes;
        if (_frRunCounter != null)
            _frRunCounter.Text = mins > 0 ? $"Этап {shownStep} из {total} · прошло {mins} мин" : $"Этап {shownStep} из {total}";

        if (_frRunBarFill != null && _frRunBarFill.Parent is Border track && track.ActualWidth > 0)
        {
            double frac = (done + (activeIdx >= 0 ? 0.35 : 0.0)) / total;
            _frRunBarFill.Width = Math.Clamp(frac, 0, 1) * track.ActualWidth;
        }

        foreach (var st in _frRunStages)
        {
            if (st.Row == null || st.Icon == null || st.TitleTb == null || st.DetailTb == null) continue;
            st.Row.Background = st.State == FrStageState.Now ? B("AccentSoft") : B("Bg");
            st.Row.BorderBrush = st.State == FrStageState.Now ? B("Accent") : st.State == FrStageState.Fail ? B("Bad") : B("Line");

            st.Icon.Text = st.State switch
            {
                FrStageState.Done => "\uE73E",
                FrStageState.Now => "\uE895",
                FrStageState.Fail => "\uE711",
                _ => "\uE915"
            };
            st.Icon.Foreground = st.State switch
            {
                FrStageState.Done => B("Ok"),
                FrStageState.Now => B("Accent"),
                FrStageState.Fail => B("Bad"),
                _ => B("Sub")
            };
            st.TitleTb.Foreground = st.State switch
            {
                FrStageState.Now => B("Text"),
                FrStageState.Done => B("Sub"),
                FrStageState.Fail => B("Text"),
                _ => B("Sub")
            };
            st.DetailTb.Text = st.Detail;
            st.DetailTb.Visibility = string.IsNullOrWhiteSpace(st.Detail) ? Visibility.Collapsed : Visibility.Visible;
            st.DetailTb.Foreground = st.State switch
            {
                FrStageState.Done => B("Ok"),
                FrStageState.Now => B("Accent"),
                FrStageState.Fail => B("Bad"),
                _ => B("Sub")
            };
        }
    }

    private void FrSetStage(string id, FrStageState state, string detail = "")
    {
        Dispatcher.Invoke(() =>
        {
            var st = _frRunStages.FirstOrDefault(x => x.Id == id);
            if (st == null) return;
            st.State = state;
            st.Detail = detail;
            UpdateRunProgressVisuals();
        });
    }

    // ─────────────────────────── ФИНАЛЬНЫЙ ЭКРАН ───────────────────────────

    private void RenderDoneView()
    {
        StopTipTimer();
        FirstRunPanel.Children.Clear();
        FirstRunSide.Children.Clear();

        var card = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(22, 20, 22, 20),
            SnapsToDevicePixels = true
        };
        var sp = new StackPanel();

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var icoBox = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Background = B("Bg"),
            BorderBrush = _frDoneErrors.Count > 0 ? B("Warn") : B("Ok"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 2, 14, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = _frDoneErrors.Count > 0 ? "\uE7BA" : "\uE73E",
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 18,
                Foreground = _frDoneErrors.Count > 0 ? B("Warn") : B("Ok"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        DockPanel.SetDock(icoBox, Dock.Left);
        head.Children.Add(icoBox);

        var hsp = new StackPanel();
        hsp.Children.Add(new TextBlock
        {
            Text = _frDoneErrors.Count > 0 ? "Настройка завершена с замечаниями" : "Настройка завершена",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text")
        });
        hsp.Children.Add(new TextBlock
        {
            Text = _frDoneNeedsReboot
                ? "Чтобы все системные настройки и обновления вступили в силу, перезагрузите компьютер."
                : "Все выбранные пункты выполнены.",
            Style = (Style)FindResource("SubText"),
            Margin = new Thickness(0, 3, 0, 0)
        });
        head.Children.Add(hsp);
        sp.Children.Add(head);

        foreach (var line in _frDoneLines)
        {
            var row = new Border
            {
                Background = B("Bg"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(13, 9, 13, 9),
                Margin = new Thickness(0, 0, 0, 7)
            };
            var dp = new DockPanel();
            var okIco = new TextBlock { Text = "\uE73E", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, Foreground = B("Ok"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            DockPanel.SetDock(okIco, Dock.Left);
            dp.Children.Add(okIco);
            dp.Children.Add(new TextBlock { Text = line, FontSize = 14, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
            row.Child = dp;
            sp.Children.Add(row);
        }

        if (_frDoneErrors.Count > 0)
        {
            var errBox = new Border
            {
                Background = B("Bg"),
                BorderBrush = B("Warn"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(13, 10, 13, 10),
                Margin = new Thickness(0, 6, 0, 12)
            };
            var esp = new StackPanel();
            esp.Children.Add(new TextBlock { Text = "Не всё получилось:", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = B("Warn"), Margin = new Thickness(0, 0, 0, 4) });
            foreach (var e in _frDoneErrors)
                esp.Children.Add(new TextBlock { Text = "• " + e, FontSize = 12, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            var logBtn = new Button { Content = "Открыть журнал →", Style = (Style)FindResource("Link"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            logBtn.Click += (_, _) => ShowPageByName("PageLog");
            esp.Children.Add(logBtn);
            errBox.Child = esp;
            sp.Children.Add(errBox);
        }

        var btns = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        if (_frDoneNeedsReboot)
        {
            var rebootBtn = new Button { Content = "Перезагрузить компьютер", Style = (Style)FindResource("Primary"), Margin = new Thickness(0, 0, 10, 8) };
            rebootBtn.Click += (_, _) =>
            {
                if (!Ask("Перезагрузить компьютер сейчас? Закройте открытые документы перед перезагрузкой.", "Перезагрузка", MessageBoxImage.Question, "Перезагрузить")) return;
                Sh.Run(Sh.Sys32("shutdown.exe"), "/r /t 5 /c \"Merno: перезагрузка для применения настроек\"");
                SetStatus("Перезагрузка через 5 секунд…");
            };
            btns.Children.Add(rebootBtn);
        }

        if (_frDoneAppliedTweaks)
        {
            var rollbackBtn = new Button { Content = "Откат изменений", Style = (Style)FindResource("Outline"), Margin = new Thickness(0, 0, 10, 8) };
            rollbackBtn.Click += (_, _) => ShowPageByName("PageRollback");
            btns.Children.Add(rollbackBtn);
        }

        var backBtn = new Button { Content = "Вернуться к мастеру", Style = (Style)FindResource("Outline"), Margin = new Thickness(0, 0, 10, 8) };
        backBtn.Click += (_, _) =>
        {
            _frView = FrView.Wizard;
            _frStep = 0;
            if (!_frBuilt && !_frBuilding) Fire(BuildFirstRunAsync, "Мастер настройки");
            else RenderFirstRunAll();
        };
        btns.Children.Add(backBtn);

        var saveCfgBtn = new Button { Content = "Сохранить в файл", Style = (Style)FindResource("Outline"), Margin = new Thickness(0, 0, 10, 8) };
        saveCfgBtn.Click += (_, _) => ExportFirstRunPresetDialog();
        btns.Children.Add(saveCfgBtn);

        var homeBtn = new Button { Content = "Перейти к обзору", Style = (Style)FindResource("Ghost"), Margin = new Thickness(0, 0, 0, 8) };
        homeBtn.Click += (_, _) => ShowPageByName("PageHome");
        btns.Children.Add(homeBtn);

        sp.Children.Add(btns);
        card.Child = sp;
        FirstRunPanel.Children.Add(card);

        FirstRunSide.Children.Add(BuildAfterRebootSideCard(clickableLinks: true));
    }

    // ─────────────────────────── ЗАПУСК НАСТРОЙКИ ───────────────────────────

    private async Task FirstRunGoAsync()
    {
        if (_busy || _externalJobActive) { EnqueueOrRun("Первая настройка", FirstRunGoAsync, "firstrun:go"); return; }

        var plan = BuildFirstRunPlan();
        var modeTweaks = plan.ModeTweaks;
        var lookTweaks = plan.LookTweaks;
        var debTweaks = plan.DebloatTweaks;
        var allTweaks = plan.AllTweaks;
        var runtimes = plan.Runtimes;
        var apps = plan.Apps;
        bool drivers = plan.InstallDrivers;
        bool muteGpu = plan.MuteGpuSound;
        bool winUpdates = plan.InstallWindowsUpdates;

        if (plan.StageCount == 0)
        {
            SetStatus("Отметьте хотя бы один пункт на любом этапе");
            return;
        }

        bool rp = plan.WillCreateRestorePoint;

        string timeHint = winUpdates
            ? "В плане есть обновления Windows — настройка может занять 15–40 минут."
            : "Это займёт от пары минут до 15 минут, в зависимости от выбранных программ и драйверов.";
        if (!Ask($"Начать настройку? {timeHint}\n\nСистемные настройки можно вернуть позже в «Откате изменений». Удаление встроенных приложений отменить нельзя.",
                 "Мастер настройки", MessageBoxImage.Question, "Начать настройку")) return;

        // Строим список этапов в правильном порядке
        _frRunStages = new List<FrRunStage>();
        if (rp) _frRunStages.Add(new FrRunStage { Id = "rp", Title = "Точка восстановления" });
        if (modeTweaks.Count > 0)
        {
            string mName = _frMode switch { "gaming" => "Игровой", "custom" => "Свой набор", _ => "Обычный" };
            _frRunStages.Add(new FrRunStage { Id = "opt", Title = $"Оптимизация ({mName})" });
        }
        if (lookTweaks.Count + debTweaks.Count > 0) _frRunStages.Add(new FrRunStage { Id = "look", Title = "Внешний вид и очистка" });
        if (runtimes.Count > 0) _frRunStages.Add(new FrRunStage { Id = "rt", Title = $"Базовые компоненты ({runtimes.Count})" });
        if (apps.Count > 0) _frRunStages.Add(new FrRunStage { Id = "apps", Title = $"Программы ({apps.Count}): " + string.Join(", ", apps.Take(4).Select(a => a.name)) + (apps.Count > 4 ? $" и ещё {apps.Count - 4}" : "") });
        if (drivers) _frRunStages.Add(new FrRunStage { Id = "drv", Title = "Драйверы из Windows Update" });
        if (muteGpu) _frRunStages.Add(new FrRunStage { Id = "snd", Title = "Звук видеокарты" });
        if (winUpdates) _frRunStages.Add(new FrRunStage { Id = "wu", Title = "Обновления Windows" });

        _frRunStartedUtc = DateTime.UtcNow;
        _frDoneLines = new();
        _frDoneErrors = new();
        _frDoneNeedsReboot = false;
        _frDoneAppliedTweaks = false;
        _frView = FrView.Running;
        RenderFirstRunAll();
        if (PageFirstRun.IsVisible) FirstRunMainScroll.ScrollToTop();

        // Вариант 1: без прав администратора -> ElevatedJob
        if (!App.IsAdmin)
        {
            var catalogSet = _frAllMainApps.Concat(_frBaseRuntimes).Select(a => a.name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var catalogInstall = new List<string>();
            var wingetInstall = new List<string>();
            foreach (var a in runtimes.Concat(apps))
            {
                if (catalogSet.Contains(a.name)) catalogInstall.Add(a.name);
                else if (!string.IsNullOrWhiteSpace(a.winget)) wingetInstall.Add(a.winget);
            }

            if (_frRunStages.Count > 0) FrSetStage(_frRunStages[0].Id, FrStageState.Now, "Выполняю с правами администратора…");
            var job = new ElevatedJob
            {
                Apply = allTweaks.Select(t => t.Id).Distinct().ToList(),
                InstallApps = catalogInstall,
                InstallWingetIds = wingetInstall,
                InstallDriverUpdates = drivers,
                MuteGpuSound = muteGpu,
                WindowsUpdates = winUpdates,
                RestorePoint = rp
            };
            using var frCancelCts = new CancellationTokenSource();
            var jr = await RunElevatedJobAsync(
                job,
                "Настраиваю компьютер с правами администратора…",
                onStage: ev =>
                {
                    var st = ev.State switch
                    {
                        "Now" => FrStageState.Now,
                        "Done" => FrStageState.Done,
                        "Fail" => FrStageState.Fail,
                        _ => FrStageState.Wait
                    };
                    string? detail = ev.Detail;
                    if (ev.Total > 0 && ev.Current > 0 && !string.IsNullOrWhiteSpace(detail))
                        detail = $"{ev.Current} из {ev.Total} · {detail}";
                    FrSetStage(ev.StageId, st, detail ?? "");
                },
                cancel: frCancelCts.Token,
                returnOnPartialFailure: true);
            if (jr == null)
            {
                _frView = FrView.Wizard;
                RenderFirstRunAll();
                return;
            }

            if (NeedsAppxRefresh(allTweaks))
                await Task.Run(() => _ctx.RefreshAppx(force: true));

            if (jr.Applied > 0)
            {
                _frDoneAppliedTweaks = true;
                _frDoneLines.Add($"Применено настроек Windows: {jr.Applied}");
            }
            int totalPkgs = catalogInstall.Count + wingetInstall.Count;
            if (totalPkgs > 0) _frDoneLines.Add($"Установлено программ и компонентов: {jr.AppsInstalled} из {totalPkgs}");
            if (drivers) _frDoneLines.Add(jr.DriversInstalled > 0 ? $"Установлено драйверов: {jr.DriversInstalled}" : "Новых драйверов от Windows нет");
            if (muteGpu)
            {
                bool checkedActiveVideo = false;
                bool activeVideo = false;
                if (jr.Ok && !jr.Reboot && (string.IsNullOrEmpty(jr.Message) || !jr.Message.Contains("Звук видеокарты", StringComparison.OrdinalIgnoreCase)))
                {
                    activeVideo = await Task.Run(() =>
                    {
                        try { return Sound.VideoDevices(Sound.List()).Any(d => !d.Disabled && d.Present); }
                        catch { return false; }
                    });
                    checkedActiveVideo = true;
                }
                var (gpuOk, extraErr) = EvaluateElevatedGpuSound(jr, () => checkedActiveVideo && activeVideo);
                if (gpuOk) _frDoneLines.Add("Звук видеокарты отключён");
                if (extraErr != null) _frDoneErrors.Add(extraErr);
            }
            if (winUpdates && jr.WindowsUpdatesOk)
                _frDoneLines.Add(jr.WindowsUpdatesInstalled > 0
                    ? $"Установлено обновлений Windows: {jr.WindowsUpdatesInstalled}"
                    : "Новых обновлений Windows нет");
            if (!string.IsNullOrEmpty(jr.Message)) _frDoneErrors.Add(jr.Message);
            _frDoneNeedsReboot = jr.Reboot || jr.Applied > 0 || (winUpdates && jr.WindowsUpdatesInstalled > 0);

            await FinishFirstRunAsync();
            return;
        }

        // Вариант 2: с правами администратора — пошаговое живое выполнение + нижняя полоска Merno
        var queueLayout = FirstRunRunner.BuildQueueLayout(plan);
        QueueStart("Мастер настройки", queueLayout.Items);

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, detail) => FrSetStage(id, state switch
            {
                FirstRunStageState.Now => FrStageState.Now,
                FirstRunStageState.Done => FrStageState.Done,
                FirstRunStageState.Fail => FrStageState.Fail,
                _ => FrStageState.Wait
            }, detail),
            OnQueue = (index, state, note) => QueueSet(index, state switch
            {
                FirstRunQueueState.Now => QState.Now,
                FirstRunQueueState.Done => QState.Done,
                _ => QState.Fail
            }, string.IsNullOrEmpty(note) ? null : note)
        };

        FirstRunResult? result = null;
        bool ran = await Busy("Настраиваю компьютер…", () =>
        {
            result = FirstRunRunner.Run(plan, FirstRunOps.CreateDefault(_ctx, ForPerson), callbacks, queueLayout);
        });

        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        QueueFinish();
        if (!ran || result == null)
        {
            _frView = FrView.Wizard;
            RenderFirstRunAll();
            return;
        }

        _frDoneLines.AddRange(result.DoneLines);
        _frDoneErrors.AddRange(result.Errors);
        _frDoneAppliedTweaks = result.AppliedTweaks;
        _frDoneNeedsReboot = result.NeedsReboot;
        await FinishFirstRunAsync();
    }

    private async Task FinishFirstRunAsync()
    {
        SetStatus("Настройка завершена");
        if (!_settings.FirstRunDone) { _settings.FirstRunDone = true; _settings.Save(); }
        _frView = FrView.Done;
        RenderFirstRunAll();
        if (PageFirstRun.IsVisible) FirstRunMainScroll.ScrollToTop();

        _appsBuilt = false;
        _frBuilt = false;
        MarkStartupDirty();
        await BuildTweaksAsync();
        BuildCleanList();
        UpdatePlan();
    }

    // ─────────────────────────── МЕЛКИЕ UI-ХЕЛПЕРЫ ───────────────────────────

    private Border FrPlateCheck(string title, string sub, bool isChecked, Action<bool> onChanged, string? badgeText = null, string? badgeTone = null)
    {
        var row = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand,
            SnapsToDevicePixels = true
        };
        var dp = new DockPanel();
        var cb = new CheckBox { Style = (Style)FindResource("Check"), IsChecked = isChecked, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
        cb.Checked += (_, _) => onChanged(true);
        cb.Unchecked += (_, _) => onChanged(false);
        row.MouseLeftButtonUp += (_, e) => { if (!(e.OriginalSource is FrameworkElement fe && IsInside(fe, cb))) cb.IsChecked = cb.IsChecked != true; };
        row.MouseEnter += (_, _) => row.Background = B("CardHover");
        row.MouseLeave += (_, _) => row.Background = B("Panel");
        DockPanel.SetDock(cb, Dock.Left);
        dp.Children.Add(cb);

        var sp = new StackPanel();
        var titleTb = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap };
        if (!string.IsNullOrEmpty(badgeText))
            sp.Children.Add(new TitleLine(titleTb, Chip(badgeText, badgeTone ?? "Accent")));
        else
            sp.Children.Add(titleTb);
        if (!string.IsNullOrEmpty(sub))
            sp.Children.Add(new TextBlock { Text = Typo.Nbsp(sub), Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
        dp.Children.Add(sp);
        row.Child = dp;
        return row;
    }

    private Border FrHintActionCard(string title, string sub, Button actionBtn, bool warn)
    {
        var row = new Border
        {
            Background = B("Panel"),
            BorderBrush = warn ? B("Warn") : B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 8),
            SnapsToDevicePixels = true
        };
        var dp = new DockPanel();
        DockPanel.SetDock(actionBtn, Dock.Right);
        dp.Children.Add(actionBtn);

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        if (warn)
        {
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = B("Warn"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) });
            titleRow.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(titleRow);
        }
        else
        {
            sp.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
        }
        sp.Children.Add(new TextBlock { Text = Typo.Nbsp(sub), Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
        dp.Children.Add(sp);
        row.Child = dp;
        return row;
    }

    private FrameworkElement FrGroupHeader(string title, string? rightNote, bool warn = false, bool accent = false, double topMargin = 0)
    {
        var dp = new DockPanel { Margin = new Thickness(0, topMargin, 0, 7) };
        if (!string.IsNullOrEmpty(rightNote))
        {
            var r = new TextBlock { Text = rightNote, FontSize = 12, Foreground = warn ? B("Warn") : B("Sub"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(r, Dock.Right);
            dp.Children.Add(r);
        }
        dp.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = accent ? B("Accent") : B("Sub"),
            VerticalAlignment = VerticalAlignment.Center
        });
        return dp;
    }

    /// <summary>Первая фраза описания: в мастере — только главное, подробности — в подсказке и в «Программах».</summary>
    internal static string FirstPhrase(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = s.Trim();
        var m = System.Text.RegularExpressions.Regex.Match(s, @"^.+?[.!?](?=\s|$)");
        return (m.Success ? m.Value : s).TrimEnd('.');
    }
}
