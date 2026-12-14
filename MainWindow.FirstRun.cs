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
        ("Вид и лишнее", "Интерфейс и мусор"),
        ("Компоненты и программы", "Базовый минимум"),
        ("Драйверы и обновления", "Система и железо")
    };

    // Базовые компоненты для игр и программ (имена из Assets/apps.json)
    private static readonly string[] FrBaseRuntimeNames =
    {
        "Visual C++ 2015–2022",
        "DirectX (старые компоненты)",
        ".NET Desktop Runtime 8",
        "Microsoft Edge WebView2"
    };

    // Популярные базовые программы (имена из Assets/apps.json)
    private static readonly string[] FrPopularAppNames =
    {
        "Google Chrome",
        "Mozilla Firefox",
        "7-Zip",
        "VLC media player",
        "Telegram Desktop",
        "Discord",
        "Steam",
        "Everything"
    };

    private static readonly (string Title, string Body)[] FrTips =
    {
        ("Всё, что меняет Merno, можно откатить",
         "Перед правкой реестра и служб Merno сохраняет исходные значения. Любую настройку можно вернуть в один клик в разделе «Инструменты» → «Откат изменений»."),
        ("Можно спокойно переключаться по вкладкам",
         "Пока мастер ставит компоненты, программы и обновления, ход работы виден в нижней полоске окна. Вернётесь сюда — экран покажет актуальный этап."),
        ("Драйвер видеокарты лучше ставить отдельно",
         "Windows Update часто ставит старую базовую версию драйвера. После перезагрузки откройте «Драйверы» — там подберётся свежая стабильная версия."),
        ("Проверьте автозагрузку после установки своих программ",
         "Многие лаунчеры и утилиты тихо добавляют себя в автозапуск при первом запуске. Загляните потом в «Система» → «Автозагрузка», чтобы убрать лишнее."),
        ("Настройки Merno можно сохранить для переноса",
         "В «Настройках» есть экспорт профиля: если потом будете настраивать другой компьютер, свои предпочтения можно перенести файлом за минуту.")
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

        bool compactHeader = w < 740;
        bool compactStepper = w < 720;
        bool compactModes = w < 640;
        bool compactApps = w < 560;

        if (FirstRunHeaderSub != null)
            FirstRunHeaderSub.Visibility = compactHeader ? Visibility.Collapsed : Visibility.Visible;
        FirstRunStepper.Columns = compactStepper ? 2 : 4;

        bool needBodyRefresh = _frBuilt && _frView == FrView.Wizard && (compactModes != _frCompactModes || compactApps != _frCompactApps);
        _frCompactHeader = compactHeader;
        _frCompactStepper = compactStepper;
        _frCompactModes = compactModes;
        _frCompactApps = compactApps;
        if (needBodyRefresh)
            RenderStepBody();
    }

    private void OnFirstRunShown()
    {
        // мастеру нужны настройки и сведения о ПК — строим после загрузки (InitAsync зовёт ещё раз)
        if (_ready && !_frBuilt && !_frBuilding) Fire(BuildFirstRunAsync, "Настройка Windows");
        else if (_frBuilt && _frView == FrView.Wizard) RenderFirstRunAll();
    }

    internal static bool IsFirstRunLookTweakId(string id) =>
        id.StartsWith("conv_", StringComparison.Ordinal) || id is "classic_menu" or "file_ext" or "this_pc";

    internal static List<Tweak> FilterFirstRunModeTweaks(IEnumerable<Tweak> allTweaks, string mode, SysInfo? sysInfo)
    {
        var list = allTweaks.ToList();
        var ids = Catalog.Preset(mode, list).ToHashSet();
        return list.Where(t => ids.Contains(t.Id) && t.CanRevert && t.Risk < 2 && t.Cat != "Защита Windows"
                               && !IsFirstRunLookTweakId(t.Id) && t.Applicable(sysInfo)).ToList();
    }

    internal static List<Tweak> FilterFirstRunLookTweaks(IEnumerable<Tweak> allTweaks, SysInfo? sysInfo) =>
        allTweaks.Where(t => IsFirstRunLookTweakId(t.Id) && t.Applicable(sysInfo)).ToList();

    internal static (bool Ok, bool Reboot, string? Error, string StageDetail) DisableGpuSoundCore(
        IReadOnlyList<SoundDevice> all,
        Func<SoundDevice, (bool Ok, bool Reboot, string? Error)> setEnabled)
    {
        if (!all.Any(d => !d.Video && !d.Disabled && d.Present && (d.Endpoints.Count == 0 || d.Endpoints.Any(Sound.IsActiveEndpoint))))
            return (false, false, "Звук видеокарты не выключен: другого звука в компьютере нет", "Пропущено: нет другого звука");

        var videoDevices = Sound.VideoDevices(all.ToList());
        var targets = videoDevices.Where(d => !d.Disabled && d.Present).ToList();
        if (targets.Count == 0)
        {
            if (videoDevices.Any(d => d.Present && d.Disabled))
                return (true, false, null, "Звук видеокарты уже отключён");
            return (false, false, "Звуковое устройство видеокарты не найдено", "Устройство не найдено");
        }

        bool anyReboot = false;
        var failures = new List<string>();
        foreach (var d in targets)
        {
            var (ok, reboot, error) = setEnabled(d);
            anyReboot |= reboot;
            if (!ok)
                failures.Add(string.IsNullOrWhiteSpace(error) ? $"{d.Name}: не удалось отключить" : $"{d.Name}: {error}");
        }

        if (failures.Count > 0)
            return (false, anyReboot, string.Join("; ", failures), "Не удалось отключить звук видеокарты");

        string detail = anyReboot ? "Звук видеокарты отключён (нужна перезагрузка)" : "Звук видеокарты отключён";
        return (true, anyReboot, null, detail);
    }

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
            FirstRunPanel.Children.Clear();
            FirstRunSide.Children.Clear();
            FirstRunStepper.Children.Clear();
            FirstRunPanel.Children.Add(new TextBlock { Text = "Готовлю шаги…", Foreground = B("Sub") });

            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (_ctx.S == null)
            {
                if (waited.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException("Сведения о компьютере не собраны за 60 секунд");
                await Task.Delay(300);
            }

            var lookTweaks = FilterFirstRunLookTweaks(_tweaks, _ctx.S);
            var debloat = _tweaks.Where(t => t.Cat == "Приложения" && t.Applicable(_ctx.S)).ToList();
            var allLoaded = Apps.Load();
            var mainApps = allLoaded.Where(a => a.tab == null && !a.tuning && Apps.Fits(a, _ctx.S) && !string.IsNullOrEmpty(a.winget) && !Apps.IsYandex(a.name) && !Apps.IsYandex(a.winget)).ToList();
            var runtimeApps = allLoaded.Where(a => a.tab == "runtime" && Apps.Fits(a, _ctx.S)).ToList();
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
                _frSelectedLook.Clear();
                foreach (var t in _frLookTweaks.Where(t => !applied.Contains(t.Id) && (t.Id is "file_ext" or "this_pc" or "classic_menu")))
                    _frSelectedLook.Add(t.Id);

                _frSelectedDebloat.Clear();
                foreach (var t in _frDebloatTweaks.Where(t => !applied.Contains(t.Id) && t.Id == "debloat"))
                    _frSelectedDebloat.Add(t.Id);

                _frSelectedRuntimes.Clear();
                foreach (var rt in _frBaseRuntimes.Where(r => !installed.Contains(r.name)))
                    _frSelectedRuntimes.Add(rt.name);
                _frInstallRuntimes = _frSelectedRuntimes.Count > 0;

                // Популярные программы по умолчанию сняты (пользователь сам отмечает или жмёт «Отметить популярное»)
                _frSelectedCatalogApps.Clear();
                _frSearchPickedApps.Clear();
                _frWinUpdates = false;
                _frDriversWu = true;
                _frMuteGpuSound = false;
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

    // ─────────────────────────── ОСНОВНОЙ РЕНДЕР ───────────────────────────

    private void RenderFirstRunAll()
    {
        if (!_frBuilt) return;
        if (_frView == FrView.Running)
        {
            FirstRunStepper.Visibility = Visibility.Collapsed;
            if (FirstRunHeaderSub != null) FirstRunHeaderSub.Text = "Можно переключаться на другие вкладки — ход работы виден в нижней полоске.";
            RenderRunningView();
            return;
        }
        if (_frView == FrView.Done)
        {
            FirstRunStepper.Visibility = Visibility.Collapsed;
            if (FirstRunHeaderSub != null) FirstRunHeaderSub.Text = "Настройка завершена.";
            RenderDoneView();
            return;
        }

        StopTipTimer();
        FirstRunStepper.Visibility = Visibility.Visible;
        if (FirstRunHeaderSub != null) FirstRunHeaderSub.Text = "Пока вы не нажали «Начать настройку», в системе ничего не меняется.";
        RenderStepper();
        RenderStepBody();
        RenderPlanSide();
    }

    private void FrAutoUnskip(int stepIdx) => _frSkipped.Remove(stepIdx);

    private bool FrStepHasSelection(int idx)
    {
        if (_frSkipped.Contains(idx)) return false;
        return idx switch
        {
            0 => FrActiveModeTweaks().Count > 0 || _frRestorePoint,
            1 => FrSelectedLookItems().Count > 0 || FrSelectedDebloatItems().Count > 0,
            2 => FrSelectedRuntimeItems().Count > 0 || FrSelectedAllApps().Count > 0,
            3 => _frWinUpdates || _frDriversWu || (_frHasGpuSoundOption && _frMuteGpuSound),
            _ => false
        };
    }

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

    private int FrPlannedStageCount()
    {
        int n = 0;
        var modeTw = !_frSkipped.Contains(0) ? FrActiveModeTweaks() : new();
        var lookTw = !_frSkipped.Contains(1) ? FrSelectedLookItems() : new();
        var debTw = !_frSkipped.Contains(1) ? FrSelectedDebloatItems() : new();
        var rts = !_frSkipped.Contains(2) ? FrSelectedRuntimeItems() : new();
        var apps = !_frSkipped.Contains(2) ? FrSelectedAllApps() : new();
        bool drv = !_frSkipped.Contains(3) && _frDriversWu;
        bool snd = !_frSkipped.Contains(3) && _frHasGpuSoundOption && _frMuteGpuSound;
        bool wu = !_frSkipped.Contains(3) && _frWinUpdates;
        var allTw = modeTw.Concat(lookTw).Concat(debTw).ToList();
        bool rp = !_frSkipped.Contains(0) && _frRestorePoint && (allTw.Any(t => t.Risk >= 1 || !t.CanRevert) || drv);

        if (rp) n++;
        if (modeTw.Count > 0) n++;
        if (lookTw.Count + debTw.Count > 0) n++;
        if (rts.Count > 0) n++;
        if (apps.Count > 0) n++;
        if (drv) n++;
        if (snd) n++;
        if (wu) n++;
        return n;
    }

    // ─────────────────────────── СТЕППЕР ───────────────────────────

    private void RenderStepper()
    {
        FirstRunStepper.Children.Clear();
        for (int i = 0; i < FrStepMeta.Length; i++)
        {
            int idx = i;
            bool isActive = _frStep == idx;
            bool isSkipped = _frSkipped.Contains(idx);
            bool isDone = !isActive && !isSkipped && _frVisited.Contains(idx) && FrStepHasSelection(idx);

            var card = new Border
            {
                Background = isActive ? B("AccentSoft") : B("Panel"),
                BorderBrush = isActive ? B("Accent") : B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(11, 9, 11, 9),
                Margin = new Thickness(0, 0, 8, 6),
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
                BorderBrush = isActive ? B("Accent") : isDone ? B("Ok") : B("Line"),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = isDone ? "\uE73E" : isSkipped ? "—" : (idx + 1).ToString(),
                    FontFamily = isDone ? (FontFamily)FindResource("Icons") : FontFamily,
                    FontSize = isDone ? 11 : 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isActive ? B("OnAccent") : isDone ? B("Ok") : B("Sub"),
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
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            sp.Children.Add(new TextBlock
            {
                Text = isSkipped ? "Пропущен" : isDone ? "Настроен" : FrStepMeta[idx].Short,
                FontSize = 11,
                Foreground = isDone ? B("Ok") : B("Sub"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            dp.Children.Add(sp);
            card.Child = dp;

            card.MouseEnter += (_, _) => { if (!isActive) card.Background = B("CardHover"); };
            card.MouseLeave += (_, _) => { if (!isActive) card.Background = B("Panel"); };
            card.MouseLeftButtonUp += (_, _) => FrGoStep(idx);
            FirstRunStepper.Children.Add(card);
        }
    }

    private void FrGoStep(int idx)
    {
        _frStep = Math.Clamp(idx, 0, FrStepMeta.Length - 1);
        _frVisited.Add(_frStep);
        RenderFirstRunAll();
        if (PageFirstRun.IsVisible) PageFirstRun.ScrollToTop();
    }

    // ─────────────────────────── ТЕЛО ТЕКУЩЕГО ШАГА ───────────────────────────

    private void RenderStepBody()
    {
        FirstRunPanel.Children.Clear();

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

        var contentHost = new StackPanel { Opacity = isSkipped ? 0.52 : 1.0 };
        switch (_frStep)
        {
            case 0: BuildStep1Optimize(contentHost); break;
            case 1: BuildStep2LookAndDebloat(contentHost); break;
            case 2: BuildStep3RuntimeAndApps(contentHost); break;
            case 3: BuildStep4DriversAndUpdates(contentHost); break;
        }
        FirstRunPanel.Children.Add(contentHost);

        // Нижняя панель навигации: ← Назад | Пропустить шаг | Дальше → / Начать настройку
        var navBorder = new Border
        {
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(0, 16, 0, 0),
            Padding = new Thickness(0, 14, 0, 0),
            SnapsToDevicePixels = true
        };
        var nav = new DockPanel { LastChildFill = false };
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(rightBtns, Dock.Right);

        var skipBtn = new Button
        {
            Content = isSkipped ? "Вернуть шаг" : "Пропустить шаг",
            Style = (Style)FindResource("Ghost"),
            Margin = new Thickness(0, 0, 8, 0)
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
                if (PageFirstRun.IsVisible) PageFirstRun.ScrollToTop();
            }
        };

        bool isLast = _frStep == FrStepMeta.Length - 1;
        _frNextBtn = new Button
        {
            Content = isLast ? "Начать настройку" : "Дальше →",
            Style = (Style)FindResource("Primary"),
            IsEnabled = !isLast || FrPlannedStageCount() > 0
        };
        _frNextBtn.Click += (_, _) =>
        {
            if (isLast) Fire(FirstRunGoAsync, "Мастер настройки");
            else FrGoStep(_frStep + 1);
        };

        rightBtns.Children.Add(skipBtn);
        rightBtns.Children.Add(_frNextBtn);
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

        navBorder.Child = nav;
        FirstRunPanel.Children.Add(navBorder);
    }

    // ───────── ШАГ 1: ОПТИМИЗАЦИЯ ─────────
    private void BuildStep1Optimize(StackPanel host)
    {
        var modesGrid = new UniformGrid { Columns = _frCompactModes ? 1 : 3, Margin = new Thickness(0, 0, _frCompactModes ? 0 : -10, 8) };
        var defs = new (string Id, string Name, string Badge, string Desc)[]
        {
            ("rec", "Обычный", "По умолчанию", "Убирает телеметрию, рекламу и лишний фон. Подойдёт почти всем."),
            ("gaming", "Игровой", "Для игр", "Настройки для плавных игр, приоритет процессу и минимум фоновых задержек."),
            ("minimal", "Бережный", "Минимум правок", "Только самое безопасное: реклама, телеметрия и навязчивые советы.")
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
            sp.Children.Add(new TextBlock
            {
                Text = $"Настроек: {count}",
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = active ? B("Accent") : B("Sub"),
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
                    _frMode = d.Id;
                    _frDisabledModeTweaks.Clear();
                }
                RenderFirstRunAll();
            };
            modesGrid.Children.Add(card);
        }
        host.Children.Add(modesGrid);

        // Раскрывашка списка твиков режима с галочками
        var allModeTweaks = FrModeTweaks();
        var activeCount = FrActiveModeTweaks().Count;
        string modeLabel = _frMode switch { "gaming" => "Игровой", "minimal" => "Бережный", _ => "Обычный" };

        var expBox = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 0, 12),
            SnapsToDevicePixels = true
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

    // ───────── ШАГ 2: ВИД И ЛИШНЕЕ ─────────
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

        host.Children.Add(FrGroupHeader("Лишние приложения Windows", "Удаление нельзя отменить в «Откате»", warn: true, topMargin: 14));
        var debTodo = _frDebloatTweaks.Where(t => !_frAppliedTweaks.Contains(t.Id)).ToList();
        if (debTodo.Count == 0)
        {
            host.Children.Add(new TextBlock { Text = "Лишние встроенные приложения уже удалены.", Style = (Style)FindResource("SubText") });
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
        var rtTitle = new TextBlock { Text = "Базовые компоненты (Visual C++, DirectX, .NET, WebView2)", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextTrimming = TextTrimming.CharacterEllipsis };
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
            Padding = new Thickness(36, 0, 34, 0)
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
            Text = "Найти программу в каталоге Merno или winget (PotPlayer, Brave, OBS…)",
            Foreground = B("Sub"),
            Opacity = 0.7,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(40, 0, 36, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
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

                // Результаты winget
                if (_frWingetSearching)
                {
                    appsBody.Children.Add(new TextBlock { Text = $"Ищу «{q}» в каталоге winget…", Style = (Style)FindResource("SubText"), Margin = new Thickness(2, 4, 0, 8) });
                }
                else if (!string.IsNullOrEmpty(_frWingetSearchNote))
                {
                    appsBody.Children.Add(new TextBlock { Text = _frWingetSearchNote, Style = (Style)FindResource("SubText"), Margin = new Thickness(2, 4, 0, 8) });
                }
                else if (_frWingetResults.Count > 0)
                {
                    appsBody.Children.Add(FrGroupHeader($"Найдено в winget · {_frWingetResults.Count}", null, topMargin: 2));
                    var wgGrid = new UniformGrid { Columns = _frCompactApps ? 1 : 2, Margin = new Thickness(0, 0, 0, 8) };
                    foreach (var a in _frWingetResults.Take(10))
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
                else if (localMatches.Count == 0)
                {
                    appsBody.Children.Add(new TextBlock
                    {
                        Text = $"В каталоге Merno по запросу «{q}» ничего нет. Нажмите «Найти в winget» или Enter.",
                        Style = (Style)FindResource("SubText"),
                        Margin = new Thickness(2, 4, 0, 8)
                    });
                }
                return;
            }

            // Популярные программы (8 штук)
            int popSel = _frPopularApps.Count(a => !_frInstalledApps.Contains(a.name) && _frSelectedCatalogApps.Contains(a.name));
            var headDp = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);
            var btnPop = new Button { Content = "Отметить популярное", Style = (Style)FindResource("Link"), FontSize = 12, Margin = new Thickness(0, 0, 14, 0) };
            btnPop.Click += (_, _) =>
            {
                FrAutoUnskip(2);
                foreach (var a in _frPopularApps.Where(x => !_frInstalledApps.Contains(x.name)))
                    if (a.name is "Google Chrome" or "7-Zip" or "VLC media player" or "Telegram Desktop" or "Discord" or "Steam")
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

        async Task RunWingetSearchAsync()
        {
            string q = _frSearchQuery.Trim();
            if (q.Length < 2) return;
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
                var found = await Task.Run(() => Apps.Search(q) ?? new List<AppItem>());
                if (sgen != _frWingetSearchGen) return;
                _frWingetResults = found;
                if (found.Count == 0) _frWingetSearchNote = $"В winget по запросу «{q}» ничего не нашлось.";
            }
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

        searchBox.TextChanged += (_, _) =>
        {
            _frSearchQuery = searchBox.Text;
            searchHint.Visibility = string.IsNullOrEmpty(_frSearchQuery) ? Visibility.Visible : Visibility.Collapsed;
            clearBtn.Visibility = string.IsNullOrEmpty(_frSearchQuery) ? Visibility.Collapsed : Visibility.Visible;
            wgBtn.IsEnabled = !_frWingetSearching && _frSearchQuery.Trim().Length >= 2;
            _frWingetResults.Clear();
            _frWingetSearchNote = null;
            RefreshAppsArea();
        };
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _frSearchQuery.Trim().Length >= 2) { e.Handled = true; _ = RunWingetSearchAsync(); }
            else if (e.Key == Key.Escape && !string.IsNullOrEmpty(_frSearchQuery)) { searchBox.Text = ""; e.Handled = true; }
        };
        clearBtn.Click += (_, _) => { searchBox.Text = ""; searchBox.Focus(); };
        wgBtn.Click += (_, _) => { _ = RunWingetSearchAsync(); };

        RefreshAppsArea();
    }

    private static string ShortAppCat(string? cat) => cat switch
    {
        "Браузеры и общение" => "Интернет",
        "Игры и лаунчеры" => "Игры",
        "Полезные утилиты" => "Утилиты",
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
        top.Children.Add(new TextBlock { Text = a.name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextTrimming = TextTrimming.CharacterEllipsis });
        sp.Children.Add(top);

        string sub = !string.IsNullOrWhiteSpace(a.desc) ? FirstPhrase(a.desc) : (a.winget ?? "");
        if (sub.Length > 0)
            sp.Children.Add(new TextBlock { Text = Typo.Nbsp(sub), Style = (Style)FindResource("SubText"), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(0, 1, 0, 0) });
        dp.Children.Add(sp);
        row.Child = dp;
        return row;
    }

    // ───────── ШАГ 4: ДРАЙВЕРЫ И ОБНОВЛЕНИЯ ─────────
    private void BuildStep4DriversAndUpdates(StackPanel host)
    {
        host.Children.Add(FrPlateCheck(
            "Установить обновления Windows",
            "Найдёт и поставит системные обновления безопасности. Может занять 15–30 минут и потребует перезагрузки.",
            _frWinUpdates,
            on => { FrAutoUnskip(3); _frWinUpdates = on; RenderPlanSide(); RenderStepper(); },
            badgeText: "15–30 мин · перезагрузка",
            badgeTone: "Warn"));

        host.Children.Add(FrPlateCheck(
            "Поставить драйверы устройств через Windows Update",
            "Чипсет, сеть, Bluetooth, звук и контроллеры. Займёт несколько минут.",
            _frDriversWu,
            on => { FrAutoUnskip(3); _frDriversWu = on; RenderPlanSide(); RenderStepper(); }));

        if (_frHasGpuSoundOption)
        {
            host.Children.Add(FrPlateCheck(
                "Не переключать звук на монитор",
                "Отключит HDMI/DisplayPort аудио видеокарты после установки драйверов, чтобы не пропадал звук в наушниках или колонках. Вернуть можно в «Драйверы» → «Звук».",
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
                    "Драйвер видеокарты лучше ставить отдельно с официального сайта — проверенная версия есть в «Драйверах».",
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

    // ─────────────────────────── ПРАВАЯ ПАНЕЛЬ: ПЛАН НАСТРОЙКИ ───────────────────────────

    private void RenderPlanSide()
    {
        FirstRunSide.Children.Clear();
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

        int stages = FrPlannedStageCount();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var cnt = new TextBlock { Text = stages > 0 ? $"Этапов: {stages}" : "Пусто", FontSize = 12, FontWeight = FontWeights.Medium, Foreground = stages > 0 ? B("Accent") : B("Sub"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(cnt, Dock.Right);
        head.Children.Add(cnt);
        head.Children.Add(new TextBlock { Text = "План настройки", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(head);

        string modeName = _frMode switch { "gaming" => "Игровой", "minimal" => "Бережный", _ => "Обычный" };
        var modeTw = FrActiveModeTweaks();
        var lookTw = FrSelectedLookItems();
        var debTw = FrSelectedDebloatItems();
        var rts = FrSelectedRuntimeItems();
        var apps = FrSelectedAllApps();

        string s1Text = _frSkipped.Contains(0)
            ? "Пропущено"
            : modeTw.Count > 0
                ? $"{modeName} ({modeTw.Count} настр.){(_frRestorePoint ? " + точка восст." : "")}"
                : _frRestorePoint ? "Только точка восстановления" : "Ничего не выбрано";

        string s2Text = _frSkipped.Contains(1)
            ? "Пропущено"
            : (lookTw.Count + debTw.Count == 0
                ? "Ничего не выбрано"
                : string.Join(", ", new[] { lookTw.Count > 0 ? $"вид: {lookTw.Count}" : null, debTw.Count > 0 ? $"удалить: {debTw.Count}" : null }.Where(x => x != null)));

        string s3Text = _frSkipped.Contains(2)
            ? "Пропущено"
            : (rts.Count + apps.Count == 0
                ? "Ничего не выбрано"
                : string.Join(", ", new[] { rts.Count > 0 ? $"компоненты: {rts.Count}" : null, apps.Count > 0 ? $"программ: {apps.Count}" : null }.Where(x => x != null)));

        var s4Parts = new List<string>();
        if (_frWinUpdates) s4Parts.Add("обновления Windows");
        if (_frDriversWu) s4Parts.Add("драйверы WU");
        if (_frHasGpuSoundOption && _frMuteGpuSound) s4Parts.Add("выкл. звук GPU");
        string s4Text = _frSkipped.Contains(3) ? "Пропущено" : s4Parts.Count > 0 ? string.Join(", ", s4Parts) : "Ничего не выбрано";

        var planRows = new (int Idx, string Label, string Val, bool Active)[]
        {
            (0, "1. Оптимизация", s1Text, FrStepHasSelection(0)),
            (1, "2. Вид и лишнее", s2Text, FrStepHasSelection(1)),
            (2, "3. Компоненты и софт", s3Text, FrStepHasSelection(2)),
            (3, "4. Драйверы и Windows", s4Text, FrStepHasSelection(3))
        };

        foreach (var pr in planRows)
        {
            int target = pr.Idx;
            var item = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 5, 6, 5), Margin = new Thickness(-6, 0, -6, 2), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var isp = new StackPanel();
            isp.Children.Add(new TextBlock { Text = pr.Label, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = target == _frStep ? B("Accent") : B("Sub") });
            isp.Children.Add(new TextBlock { Text = pr.Val, FontSize = 12, Foreground = pr.Active ? B("Text") : B("Sub"), Opacity = pr.Active ? 1.0 : 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
            item.Child = isp;
            item.MouseEnter += (_, _) => item.Background = B("CardHover");
            item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
            item.MouseLeftButtonUp += (_, _) => FrGoStep(target);
            sp.Children.Add(item);
        }

        // Контекстные предупреждения (только то, что реально выбрано)
        var warns = new List<string>();
        bool needReboot = (!_frSkipped.Contains(0) && modeTw.Count > 0) || (!_frSkipped.Contains(3) && (_frWinUpdates || _frDriversWu));
        if (needReboot) warns.Add("После завершения потребуется перезагрузка ПК.");
        if (!_frSkipped.Contains(1) && debTw.Count > 0) warns.Add("Удаление встроенных приложений нельзя откатить.");
        if (!_frSkipped.Contains(3) && _frWinUpdates) warns.Add("Обновления Windows могут занять 15–30 минут.");

        if (warns.Count > 0)
        {
            sp.Children.Add(new Border { Height = 1, Background = B("Line"), Margin = new Thickness(0, 10, 0, 10) });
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

        sp.Children.Add(new Border { Height = 1, Background = B("Line"), Margin = new Thickness(0, 10, 0, 12) });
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

        sp.Children.Add(new TextBlock
        {
            Text = Typo.Nbsp("Настройки Windows можно вернуть позже в «Инструменты» → «Откат изменений»."),
            FontSize = 11,
            Foreground = B("Sub"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 9, 0, 0)
        });

        card.Child = sp;
        FirstRunSide.Children.Add(card);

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
            AddNext("Драйвер видеокарты:", $"поставьте стабильную версию для {gpu} в разделе «Драйверы».", warn: false, pageTarget: "PageDrivers");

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

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        if (_frDoneNeedsReboot)
        {
            var rebootBtn = new Button { Content = "Перезагрузить компьютер", Style = (Style)FindResource("Primary"), Margin = new Thickness(0, 0, 10, 0) };
            rebootBtn.Click += (_, _) =>
            {
                if (!Ask("Перезагрузить компьютер сейчас? Закройте открытые документы перед перезагрузкой.", "Перезагрузка", MessageBoxImage.Question, "Перезагрузить")) return;
                Sh.Run(Sh.Sys32("shutdown.exe"), "/r /t 5 /c \"Merno: перезагрузка для применения настроек\"");
                SetStatus("Перезагрузка через 5 секунд…");
            };
            btns.Children.Add(rebootBtn);
        }

        var backBtn = new Button { Content = "Вернуться к мастеру", Style = (Style)FindResource("Outline"), Margin = new Thickness(0, 0, 10, 0) };
        backBtn.Click += (_, _) => { _frView = FrView.Wizard; _frStep = 0; RenderFirstRunAll(); };
        btns.Children.Add(backBtn);

        var homeBtn = new Button { Content = "Перейти к обзору", Style = (Style)FindResource("Ghost") };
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
        if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }

        var modeTweaks = !_frSkipped.Contains(0) ? FrActiveModeTweaks() : new();
        var lookTweaks = !_frSkipped.Contains(1) ? FrSelectedLookItems() : new();
        var debTweaks = !_frSkipped.Contains(1) ? FrSelectedDebloatItems() : new();
        var allTweaks = modeTweaks.Concat(lookTweaks).Concat(debTweaks).GroupBy(t => t.Id).Select(g => g.First()).ToList();

        var runtimes = !_frSkipped.Contains(2) ? FrSelectedRuntimeItems() : new();
        var apps = !_frSkipped.Contains(2) ? FrSelectedAllApps() : new();
        bool drivers = !_frSkipped.Contains(3) && _frDriversWu;
        bool muteGpu = !_frSkipped.Contains(3) && _frHasGpuSoundOption && _frMuteGpuSound;
        bool winUpdates = !_frSkipped.Contains(3) && _frWinUpdates;

        if (allTweaks.Count + runtimes.Count + apps.Count == 0 && !drivers && !muteGpu && !winUpdates)
        {
            SetStatus("Ничего не выбрано");
            return;
        }

        bool rp = !_frSkipped.Contains(0) && _frRestorePoint && (allTweaks.Any(t => t.Risk >= 1 || !t.CanRevert) || drivers);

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
            string mName = _frMode switch { "gaming" => "Игровой", "minimal" => "Бережный", _ => "Обычный" };
            _frRunStages.Add(new FrRunStage { Id = "opt", Title = $"Оптимизация ({mName})" });
        }
        if (lookTweaks.Count + debTweaks.Count > 0) _frRunStages.Add(new FrRunStage { Id = "look", Title = "Внешний вид и лишние приложения" });
        if (runtimes.Count > 0) _frRunStages.Add(new FrRunStage { Id = "rt", Title = $"Базовые компоненты ({runtimes.Count})" });
        if (apps.Count > 0) _frRunStages.Add(new FrRunStage { Id = "apps", Title = $"Программы ({apps.Count}): " + string.Join(", ", apps.Take(4).Select(a => a.name)) + (apps.Count > 4 ? "…" : "") });
        if (drivers) _frRunStages.Add(new FrRunStage { Id = "drv", Title = "Драйверы из Windows Update" });
        if (muteGpu) _frRunStages.Add(new FrRunStage { Id = "snd", Title = "Звук видеокарты" });
        if (winUpdates) _frRunStages.Add(new FrRunStage { Id = "wu", Title = "Обновления Windows" });

        _frRunStartedUtc = DateTime.UtcNow;
        _frDoneLines = new();
        _frDoneErrors = new();
        _frDoneNeedsReboot = false;
        _frView = FrView.Running;
        RenderFirstRunAll();
        if (PageFirstRun.IsVisible) PageFirstRun.ScrollToTop();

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
            var jr = await RunElevatedJobAsync(job, "Настраиваю компьютер с правами администратора…");
            if (jr == null)
            {
                _frView = FrView.Wizard;
                RenderFirstRunAll();
                return;
            }

            if (NeedsAppxRefresh(allTweaks))
                await Task.Run(() => _ctx.RefreshAppx(force: true));

            if (jr.Applied > 0) _frDoneLines.Add($"Применено настроек Windows: {jr.Applied}");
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
            if (winUpdates) _frDoneLines.Add("Обновления Windows проверены и установлены");
            if (!string.IsNullOrEmpty(jr.Message)) _frDoneErrors.Add(jr.Message);
            _frDoneNeedsReboot = jr.Reboot || jr.Applied > 0 || winUpdates;

            await FinishFirstRunAsync();
            return;
        }

        // Вариант 2: с правами администратора — пошаговое живое выполнение + нижняя полоска Merno
        var qn = new List<string>();
        int qRp = rp ? qn.Count : -1; if (rp) qn.Add("Точка восстановления");
        int qOpt = modeTweaks.Count > 0 ? qn.Count : -1; if (modeTweaks.Count > 0) qn.Add($"Оптимизация ({modeTweaks.Count})");
        int qLook = lookTweaks.Count + debTweaks.Count > 0 ? qn.Count : -1; if (lookTweaks.Count + debTweaks.Count > 0) qn.Add("Внешний вид и лишнее");
        int qRt = qn.Count; qn.AddRange(runtimes.Select(r => r.name));
        int qApps = qn.Count; qn.AddRange(apps.Select(a => a.name));
        int qDrv = drivers ? qn.Count : -1; if (drivers) qn.Add("Драйверы из Windows Update");
        int qSnd = muteGpu ? qn.Count : -1; if (muteGpu) qn.Add("Звук видеокарты");
        int qWu = winUpdates ? qn.Count : -1; if (winUpdates) qn.Add("Обновления Windows");
        QueueStart("Мастер настройки", qn);

        bool rpOk = false;
        int optOk = 0, lookOk = 0, drvOk = 0, wuOk = 0;
        bool drvReboot = false, sndOk = false, sndReboot = false, wuReboot = false;
        var rtOk = new List<string>(); var rtFail = new List<string>();
        var appOk = new List<string>(); var appFail = new List<string>();
        var tFail = new List<string>();
        string? drvErr = null, sndErr = null, wuErr = null;
        bool noWinget = false;

        bool ran = await Busy("Настраиваю компьютер…", () =>
        {
            Log.Head("Мастер настройки");

            // 1. Точка восстановления
            if (rp)
            {
                FrSetStage("rp", FrStageState.Now, "Создаю точку восстановления системы…");
                QueueSet(qRp, QState.Now);
                rpOk = Backup.CreateRestorePoint();
                QueueSet(qRp, rpOk ? QState.Done : QState.Fail);
                if (!rpOk)
                {
                    FrSetStage("rp", FrStageState.Fail, "Точка восстановления не создана");
                    throw new IOException("Точка восстановления не создана. Настройка остановлена; проверьте защиту системы или снимите эту галочку.");
                }
                FrSetStage("rp", FrStageState.Done, "Точка восстановления создана");
            }

            // 2. Оптимизация + 3. Вид и лишнее (одна backup-сессия)
            if (modeTweaks.Count > 0 || lookTweaks.Count + debTweaks.Count > 0)
            {
                using var backupSession = Backup.Session();

                if (modeTweaks.Count > 0)
                {
                    QueueSet(qOpt, QState.Now);
                    int i = 0;
                    foreach (var t in modeTweaks)
                    {
                        i++;
                        FrSetStage("opt", FrStageState.Now, $"{t.Name} ({i} из {modeTweaks.Count})…");
                        try { if (!t.IsApplied(_ctx)) t.Apply(_ctx); optOk++; }
                        catch (Exception ex) { tFail.Add($"{t.Name}: {ForPerson(ex, "не получилось")}"); Log.Warn($"{t.Name}: {ex.Message}"); }
                    }
                    bool okAll = optOk == modeTweaks.Count;
                    FrSetStage("opt", okAll ? FrStageState.Done : FrStageState.Fail, $"Применено настроек: {optOk} из {modeTweaks.Count}");
                    QueueSet(qOpt, okAll ? QState.Done : QState.Fail);
                }

                if (lookTweaks.Count + debTweaks.Count > 0)
                {
                    QueueSet(qLook, QState.Now);
                    var subList = lookTweaks.Concat(debTweaks).ToList();
                    int i = 0;
                    foreach (var t in subList)
                    {
                        i++;
                        FrSetStage("look", FrStageState.Now, $"{t.Name} ({i} из {subList.Count})…");
                        try { if (!t.IsApplied(_ctx)) t.Apply(_ctx); lookOk++; }
                        catch (Exception ex) { tFail.Add($"{t.Name}: {ForPerson(ex, "не получилось")}"); Log.Warn($"{t.Name}: {ex.Message}"); }
                    }
                    bool okAll = lookOk == subList.Count;
                    FrSetStage("look", okAll ? FrStageState.Done : FrStageState.Fail, $"Выполнено: {lookOk} из {subList.Count}");
                    QueueSet(qLook, okAll ? QState.Done : QState.Fail);
                }

                Backup.Save();
                _ctx.RefreshAppx(force: NeedsAppxRefresh(allTweaks));
            }

            // Подготовка winget один раз для компонентов и программ
            if (runtimes.Count + apps.Count > 0)
            {
                noWinget = !Apps.WingetAvailable();
                if (noWinget)
                {
                    string stId = runtimes.Count > 0 ? "rt" : "apps";
                    FrSetStage(stId, FrStageState.Now, "Готовлю установщик winget…");
                    var (wOk, wErr) = WingetSetup.Install(null);
                    if (wOk) { Apps.ResetWinget(); noWinget = !Apps.WingetAvailable(); }
                    else Log.Warn("Установщик программ: " + wErr);
                }
            }

            // 4. Базовые компоненты
            if (runtimes.Count > 0)
            {
                for (int ri = 0; ri < runtimes.Count; ri++)
                {
                    var r = runtimes[ri];
                    FrSetStage("rt", FrStageState.Now, $"Устанавливаю {r.name} ({ri + 1} из {runtimes.Count})…");
                    QueueSet(qRt + ri, QState.Now);
                    if (noWinget) { rtFail.Add(r.name); QueueSet(qRt + ri, QState.Fail, "Нет winget"); }
                    else
                    {
                        try
                        {
                            var (ok, msg) = Apps.Install(r);
                            (ok ? rtOk : rtFail).Add(r.name);
                            QueueSet(qRt + ri, ok ? QState.Done : QState.Fail, ok ? "" : (msg ?? ""));
                        }
                        catch (Exception ex) { rtFail.Add(r.name); Log.Warn($"{r.name}: {ex.Message}"); QueueSet(qRt + ri, QState.Fail, ForPerson(ex, "Не получилось")); }
                    }
                }
                FrSetStage("rt", rtFail.Count == 0 ? FrStageState.Done : FrStageState.Fail, $"Установлено компонентов: {rtOk.Count} из {runtimes.Count}");
            }

            // 5. Программы
            if (apps.Count > 0)
            {
                for (int ai = 0; ai < apps.Count; ai++)
                {
                    var a = apps[ai];
                    FrSetStage("apps", FrStageState.Now, $"Устанавливаю {a.name} ({ai + 1} из {apps.Count})…");
                    QueueSet(qApps + ai, QState.Now);
                    if (noWinget) { appFail.Add(a.name); QueueSet(qApps + ai, QState.Fail, "Нет winget"); }
                    else
                    {
                        try
                        {
                            var (ok, msg) = Apps.Install(a);
                            (ok ? appOk : appFail).Add(a.name);
                            QueueSet(qApps + ai, ok ? QState.Done : QState.Fail, ok ? "" : (msg ?? ""));
                        }
                        catch (Exception ex) { appFail.Add(a.name); Log.Warn($"{a.name}: {ex.Message}"); QueueSet(qApps + ai, QState.Fail, ForPerson(ex, "Не получилось")); }
                    }
                }
                FrSetStage("apps", appFail.Count == 0 ? FrStageState.Done : FrStageState.Fail, $"Установлено программ: {appOk.Count} из {apps.Count}");
            }

            // 6. Драйверы из Windows Update
            if (drivers)
            {
                FrSetStage("drv", FrStageState.Now, "Ищу драйверы в «Обновлениях Windows»…");
                QueueSet(qDrv, QState.Now);
                var (ups, err) = Drivers.FindUpdates();
                if (err != null) { drvErr = err; Log.Warn("Драйверы из WU: " + err); }
                else if (ups.Count > 0)
                {
                    FrSetStage("drv", FrStageState.Now, $"Ставлю драйверы ({ups.Count})…");
                    var r = Drivers.Install(ups.Select(u => u.Id));
                    drvOk = r.Installed; drvReboot = r.Reboot; drvErr = r.Error;
                }
                QueueSet(qDrv, drvErr == null ? QState.Done : QState.Fail, drvErr ?? "");
                FrSetStage("drv", drvErr == null ? FrStageState.Done : FrStageState.Fail,
                    drvErr != null ? "Не удалось проверить драйверы" : drvOk > 0 ? $"Установлено драйверов: {drvOk}" : "Новых драйверов нет");
            }

            // 7. Звук видеокарты (строго после драйверов)
            if (muteGpu)
            {
                FrSetStage("snd", FrStageState.Now, "Отключаю HDMI/DisplayPort аудио видеокарты…");
                QueueSet(qSnd, QState.Now);
                try
                {
                    var all = Sound.List();
                    var gpuRes = DisableGpuSoundCore(all, d => Sound.SetEnabled(d, false));
                    sndOk = gpuRes.Ok;
                    sndReboot = gpuRes.Reboot;
                    sndErr = gpuRes.Error;
                    if (sndOk)
                    {
                        FrSetStage("snd", FrStageState.Done, gpuRes.StageDetail);
                        QueueSet(qSnd, QState.Done);
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(sndErr)) Log.Warn("Звук видеокарты: " + sndErr);
                        FrSetStage("snd", FrStageState.Fail, gpuRes.StageDetail);
                        QueueSet(qSnd, QState.Fail, sndErr ?? "");
                    }
                }
                catch (Exception ex)
                {
                    sndOk = false;
                    sndErr = ForPerson(ex, "Не удалось отключить звук видеокарты");
                    Log.Warn("Звук видеокарты: " + ex.Message);
                    FrSetStage("snd", FrStageState.Fail, "Не удалось отключить звук видеокарты");
                    QueueSet(qSnd, QState.Fail, sndErr);
                }
            }

            // 8. Обновления Windows (последним этапом)
            if (winUpdates)
            {
                FrSetStage("wu", FrStageState.Now, "Ищу обновления Windows…");
                QueueSet(qWu, QState.Now);
                var (count, reboot, error) = WinUpdate.InstallAll(p =>
                {
                    string txt = p.Stage switch
                    {
                        WinStage.Searching => "Ищу обновления Windows…",
                        WinStage.Downloading => p.Total > 0 ? $"Скачиваю обновление {p.Index} из {p.Total}…" : "Скачиваю обновления Windows…",
                        WinStage.Installing => p.Total > 0 ? $"Устанавливаю обновление {p.Index} из {p.Total}…" : "Устанавливаю обновления Windows…",
                        _ => "Завершаю обновления Windows…"
                    };
                    if (!string.IsNullOrWhiteSpace(p.Title)) txt += " " + p.Title;
                    FrSetStage("wu", FrStageState.Now, txt);
                });
                wuOk = count; wuReboot = reboot; wuErr = error;
                QueueSet(qWu, wuErr == null ? QState.Done : QState.Fail, wuErr ?? "");
                FrSetStage("wu", wuErr == null ? FrStageState.Done : FrStageState.Fail,
                    wuErr != null ? "Не удалось поставить обновления" : wuOk > 0 ? $"Установлено обновлений: {wuOk}" : "Новых обновлений Windows нет");
            }

            Log.Head("Готово");
        });

        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        QueueFinish();
        if (!ran)
        {
            _frView = FrView.Wizard;
            RenderFirstRunAll();
            return;
        }

        // Формируем итог
        if (rp && rpOk) _frDoneLines.Add("Точка восстановления создана");
        if (modeTweaks.Count > 0) _frDoneLines.Add($"Оптимизация: применено настроек {optOk} из {modeTweaks.Count}");
        if (lookTweaks.Count + debTweaks.Count > 0) _frDoneLines.Add($"Внешний вид и лишние приложения: выполнено {lookOk} из {lookTweaks.Count + debTweaks.Count}");
        if (runtimes.Count > 0) _frDoneLines.Add($"Базовые компоненты: установлено {rtOk.Count} из {runtimes.Count}");
        if (apps.Count > 0) _frDoneLines.Add($"Программы: установлено {appOk.Count} из {apps.Count}");
        if (drivers && drvErr == null) _frDoneLines.Add(drvOk > 0 ? $"Драйверы из Windows Update: установлено {drvOk}" : "Драйверы из Windows Update: новых нет");
        if (muteGpu && sndOk) _frDoneLines.Add(sndReboot ? "Звук видеокарты отключён (нужна перезагрузка)" : "Звук видеокарты отключён");
        if (winUpdates && wuErr == null) _frDoneLines.Add(wuOk > 0 ? $"Обновления Windows: установлено {wuOk}" : "Обновления Windows: новых нет");

        if (tFail.Count > 0) _frDoneErrors.AddRange(tFail);
        if (noWinget && runtimes.Count + apps.Count > 0) _frDoneErrors.Add("Не удалось настроить winget — установите «Установщик приложения» из Microsoft Store.");
        else
        {
            if (rtFail.Count > 0) _frDoneErrors.Add("Компоненты не встали: " + string.Join(", ", rtFail));
            if (appFail.Count > 0) _frDoneErrors.Add("Программы не встали: " + string.Join(", ", appFail));
        }
        if (drvErr != null) _frDoneErrors.Add("Драйверы: " + drvErr);
        if (sndErr != null) _frDoneErrors.Add(sndErr.StartsWith("Звук видеокарты", StringComparison.OrdinalIgnoreCase) ? sndErr : "Звук видеокарты: " + sndErr);
        if (wuErr != null) _frDoneErrors.Add("Обновления Windows: " + wuErr);

        _frDoneNeedsReboot = optOk > 0 || lookOk > 0 || drvReboot || sndReboot || wuReboot;
        await FinishFirstRunAsync();
    }

    private async Task FinishFirstRunAsync()
    {
        SetStatus("Настройка завершена");
        if (!_settings.FirstRunDone) { _settings.FirstRunDone = true; _settings.Save(); }
        _frView = FrView.Done;
        RenderFirstRunAll();
        if (PageFirstRun.IsVisible) PageFirstRun.ScrollToTop();

        _appsBuilt = false;
        await BuildTweaksAsync();
        BuildCleanList();
        await RefreshCleanupAdviceAsync();
        UpdatePlan();
        _frBuilt = false;
        await BuildFirstRunAsync();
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
