// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Merno.Core;

namespace Merno;

public partial class MainWindow : Window
{
    private readonly Ctx _ctx = new();
    private readonly CancellationTokenSource _windowCts = new();
    private bool _isClosed;
    private readonly Lazy<List<Tweak>> _tweakCatalog = new(Catalog.All);
    private List<Tweak> _tweaks => _tweakCatalog.Value;
    private readonly Dictionary<string, CheckBox> _tweakChecks = new();
    private readonly Dictionary<string, FrameworkElement> _tweakRows = new();
    private readonly Dictionary<string, FrameworkElement> _catHeaders = new();
    private readonly Lazy<List<CleanTarget>> _cleanTargets = new(Cleaner.Targets);
    private List<CleanTarget> _clean => _cleanTargets.Value;
    private readonly Dictionary<string, CheckBox> _cleanChecks = new();
    private readonly Dictionary<string, TextBlock> _cleanSizes = new();
    private List<StartupItem> _startup = new();
    private string? _lastReport;
    private bool _busy, _ready;
    private System.Windows.Threading.DispatcherTimer? _cleanTotalTimer;
    private readonly List<Button> _actionButtons = new();
    private Storyboard? _spin, _pulse;
    private readonly AppSettings _settings;
    private bool _appsBuilt;
    private bool _cleanBuilt, _systemBuilt, _startupBuilt;
    private bool _sysInfoUiApplied;
    private readonly StartupSysInfoCoordinator<SysInfo> _sysInfoCoordinator = new();
    private readonly TweakStateCoordinator _tweakCoordinator = new();
    private string[]? _tweakIds;
    private string[] TweakIds => _tweakIds ??= _tweaks.Select(t => t.Id).ToArray();
    private Task? _appxInitTask;
    private bool _isResizing;
    private bool? _homeCardTight;
    private System.Windows.Threading.DispatcherTimer? _tourResizeTimer;
    private System.Windows.Threading.DispatcherTimer? _tourWatchTimer;
    private int _tourStep;
    private bool _tourResultPhase;
    private bool _tourPendingAfterSplash;
    private bool _tourWaitingForCheck;
    private bool _tourCheckSawBusy;
    private bool _tourSkipConfirming;

    // Interactive 6-step onboarding tour: each step has an action phase (click through hole) and a result phase (instant "Дальше").
    private static readonly (string Title, string ActionText, string ResultText)[] TourSteps =
    {
        ("Проверьте компьютер",
         "Нажмите «Проверить» — Merno оценит временные файлы, автозагрузку и драйверы, ничего не меняя.",
         "Проверка завершена. Ничего не изменилось без вашего согласия."),
        ("Мастер настройки",
         "Откройте «Мастер настройки» — здесь можно настроить Windows за один проход.",
         "Выберите профиль: «Обычный», «Игровой» или «Свой набор». Ненужные шаги можно пропустить."),
        ("Программы",
         "Нажмите «Программы», чтобы увидеть каталог программ и доступные обновления.",
         "Установка и обновление программ, а также компоненты для игр в подменю слева."),
        ("Инструменты",
         "Откройте «Инструменты» — быстрые действия и обслуживание собраны в одном месте.",
         "Быстрые действия и таймер выключения. В подменю есть «Быстрый доступ», «Откат изменений» и «Журнал»."),
        ("Быстрый поиск",
         "Нажмите сюда или Ctrl+K, чтобы найти любой раздел, настройку или окно Windows.",
         "Попробуйте ввести, например: частота, автозагрузка или Chrome."),
        ("Откат изменений",
         "Нажмите «Откат изменений» в подменю слева.",
         "Сохранённые настройки, службы и изменения автозагрузки можно вернуть как было. Очистку файлов и удаление приложений откат не отменяет."),
    };
    private Dictionary<string, (bool ok, bool applied)> _state = new();
    private bool _navSync;
    // поколения сборки списков: если страницу перестроили ещё раз, старая сборка молча выходит
    private int _genStore, _genMenu, _genUn, _genApps, _genRuntime, _genFr;

    internal static string ResolveThemeId(AppSettings settings) =>
        ShotDir != null && Environment.GetEnvironmentVariable("MERNO_SHOT_THEME") is { Length: > 0 } id
            ? id : settings.Theme;

    public MainWindow() : this(AppSettings.Load(), collectEarly: false) { }

    internal MainWindow(AppSettings settings, bool collectEarly)
    {
        _settings = settings;
        _activeThemeId = ResolveThemeId(settings);
        // Обычный запуск: WMI работает параллельно с разбором XAML. В трее ждём показа окна.
        if (collectEarly) _ = GetOrStartSysInfoTask();
        InitializeComponent();
        InitWindowLifetime();
        InitNavigation();
        InitShellActions();
        InitAppSearch();
        InitTourControls();
        InitWindowPreferences();
        InitActionButtons();
        InitHomeControls();
        InitPageServices();
        InitAppTabs();
        InitSystemActions();
        InitToolLinks();
    }

    private void InitWindowLifetime()
    {
        VerText.Text = App.Version;
        Title = $"Merno {App.Version}";
        Log.Written += OnLog;
        PageLog.IsVisibleChanged += (_, _) =>
        {
            _logVisible = PageLog.IsVisible;
            if (_logVisible && _logStale) Dispatcher.BeginInvoke(RefreshLogBox, System.Windows.Threading.DispatcherPriority.Background);
        };
        Apps.Progress += OnAppProgress;   // ход установки/обновления программ — в строку состояния (MainWindow.Apps.cs)
        Apps.ProgressPercent += OnAppProgressPercent;
        FitToWorkArea();
        SourceInitialized += (_, _) =>
        {
            DarkTitleBar(this);
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            source?.AddHook(WndProcResizeHook);
        };
        ApplyThemeLogo();   // значок в цветах темы (MainWindow.Look.cs)
        ShowStartupSplash();   // плавный стартовый экран (пропускается в --shot) — MainWindow.Splash.cs
        Loaded += (_, _) => Fire(InitAsync, "Запуск");
        // новое окно после смены темы — сразу там, где тему выбирали (MainWindow.Look.cs)
        Loaded += (_, _) => { if (OpenLookOnStart) { SetTabLook.IsChecked = true; ShowPage(PageSettings); } };
        if (ShotDir != null)
        {
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -20000;
            Top = 0;
            ShowActivated = false;
            Loaded += (_, _) => Fire(RunShotsAsync, "Снимки");   // служебный режим --shot (MainWindow.Shots.cs)
        }
        SizeChanged += (_, _) =>
        {
            if (Tour.Visibility != Visibility.Visible) return;
            if (_isResizing) ScheduleTourResize();
            else ShowTour();
        };
    }

    private void InitNavigation()
    {
        foreach (var (nav, page) in new (RadioButton, FrameworkElement)[] {
            (NavTweaks, PageTweaks), (NavClean, PageClean), (NavStartup, PageStartup),
            (NavSystem, PageSystem), (NavTools, PageTools), (NavRollback, PageRollback), (NavHelp, PageHelp), (NavLog, PageLog), (NavSettings, PageSettings), (NavApps, PageApps), (NavRuntime, PageRuntime), (NavStore, PageStore), (NavMenu, PageMenu), (NavQuick, PageQuick), (NavSearch, PageSearch) })
        {
            var p = page;
            nav.Checked += (_, _) => { if (!_navSync) ShowPage(p); };
        }
        // «Драйверы» и «Обновления Windows» — одна страница с двумя частями
        NavDrivers.Checked += (_, _) => { if (_navSync) return; DrvTabDrv.IsChecked = true; ShowPage(PageDrivers); };
        NavUpdates.Checked += (_, _) => { if (_navSync) return; DrvTabWin.IsChecked = true; ShowPage(PageDrivers); };
        LinkHelpRun.Click += (_, _) => ShowPageByName("PageHelp");
        BtnLogo.Click += (_, _) =>
        {
            if (ActiveTheme.IsNewYear && OnNewYearLogoClick()) return;
            ShowPage(HomeStart());
        };
        BtnBack.Click += (_, _) => GoBack();
        BtnForward.Click += (_, _) => GoForward();
        // Alt+← / Alt+→ и боковые кнопки мыши «назад» / «вперёд»
        PreviewKeyDown += (_, e) =>
        {
            if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Alt) == 0) return;
            if (e.SystemKey == System.Windows.Input.Key.Left) { GoBack(); e.Handled = true; }
            else if (e.SystemKey == System.Windows.Input.Key.Right) { GoForward(); e.Handled = true; }
        };
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton == System.Windows.Input.MouseButton.XButton1) { GoBack(); e.Handled = true; }
            else if (e.ChangedButton == System.Windows.Input.MouseButton.XButton2) { GoForward(); e.Handled = true; }
        };
        // «Главная» делится на две части: оптимизация и сведения о компьютере.
        // У каждой части свой переключатель вверху; «Главная» в меню остаётся подсвеченной
        foreach (var (rb, pg) in new (RadioButton, FrameworkElement)[] {
            (HomeTabOpt, PageHome), (HomeTabFirst, PageFirstRun),
            (FrTabOpt, PageHome), (FrTabFirst, PageFirstRun) })
        { var target = pg; rb.Checked += (_, _) => ToHomePart(target); }
        // «Главная»: проверка и «Настройка Windows» на одной странице
        NavHome.Checked += (_, _) => { if (!_navSync) ShowPage(HomeStart()); };
        // «Главная» уже отмечена, пока открыт «Мой компьютер» — Checked не сработает, поэтому по клику
        NavHome.Click += (_, _) => { if (PageHome.Visibility != Visibility.Visible && PageFirstRun.Visibility != Visibility.Visible) ShowPage(HomeStart()); };
        BtnOpenRollback.Click += (_, _) => ShowPageByName("PageRollback");
        LinkHomeHistory.Click += (_, _) => ShowPageByName("PageRollback");
        BtnOpenLog.Click += (_, _) => ShowPageByName("PageLog");
        // «Откат» и «Журнал» открываются из «Настроек»
        void ToSettings() => ShowPage(PageSettings);
        BackFromRollback.Click += (_, _) => ToSettings();
        BackFromLog.Click += (_, _) => ToSettings();
        // «Настройки» в меню — открывают первую вкладку (если до этого была «Связаться с нами»)
        NavSettings.Click += (_, _) => { if (SetTabContact.IsChecked == true) SetTabMain.IsChecked = true; if (PageSettings.Visibility != Visibility.Visible) ShowPage(PageSettings); };
        // «Связаться с нами» в меню — это вкладка «Настроек», открываем сразу её
        NavContact.Checked += (_, _) => { if (_navSync) return; SetTabContact.IsChecked = true; if (PageSettings.Visibility != Visibility.Visible) ShowPage(PageSettings); };
        NavToggle.Click += (_, _) => SetSide(!_sideShown, true);
    }

    private void InitShellActions()
    {
        StatusBar.MouseLeftButtonUp += (_, _) => OnStatusClick();
        BtnAppSearch.Click += (_, _) => Fire(SearchAppsAsync, "Поиск программ");
        InitMonitor();   // переключение «Драйверы» / «Обновления Windows»; монитор — в «Моём компьютере» (MainWindow.Monitor.cs)
        InitWinTab();    // «Обновления Windows» — MainWindow.WinUpdate.cs
        BtnDrvRefresh.Click += (_, _) => { if (!_busy && !_drvSearching) Fire(BuildDriversAsync, "Драйверы"); };
        InitMenu();   // MainWindow.Menu.cs
        InitGlobalSearch();   // «Поиск» по всей программе — MainWindow.SearchPage.cs
        InitInstallProgress();   // ход установки: карточка в «Программах» и строка внизу — MainWindow.InstallProgress.cs
        InitStatusLogPopup();    // журнал уведомлений по клику на строку состояния — MainWindow.StatusLog.cs
        InitSmoothScroll();      // плавная прокрутка — MainWindow.SmoothScroll.cs
        BtnRuntimeAll.Click += (_, _) => Fire(InstallRuntimeAllAsync, "Компоненты");
        PreviewKeyDown += (_, e) =>
        {
            var k = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            bool ctrl = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0;
            bool win = System.Windows.Input.Keyboard.IsKeyDown(System.Windows.Input.Key.LWin) || System.Windows.Input.Keyboard.IsKeyDown(System.Windows.Input.Key.RWin);
            bool shift = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) != 0;
            if (k == System.Windows.Input.Key.Escape && Tour.Visibility == Visibility.Visible)
            {
                if (_tourSkipConfirming) HideTourSkipConfirm();
                else ShowTourSkipConfirm();
                e.Handled = true;
                return;
            }
            if (k == System.Windows.Input.Key.Escape && FeatureHint.Visibility == Visibility.Visible) { ClearHint(); e.Handled = true; return; }
            if (k == System.Windows.Input.Key.Snapshot || (win && shift && k == System.Windows.Input.Key.S))
            { Sh.Open("ms-screenclip:"); e.Handled = true; }
        };
    }

    private void InitAppSearch()
    {
        AppSearch.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                _appsSearchDebounceCts?.Cancel();
                Fire(SearchAppsAsync, "Поиск программ");
            }
            else if (e.Key == System.Windows.Input.Key.Escape && AppSearch.Text.Length > 0)
            {
                AppSearch.Text = "";
                e.Handled = true;
            }
        };
        void SyncHint() => AppSearchHint.Visibility = AppSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        // подсказка прячется, как только в поле встаёт курсор, — иначе курсор мигает поверх текста подсказки
        AppSearch.TextChanged += (_, _) => { SyncHint(); OnAppSearchTextChanged(); };
        AppSearch.GotKeyboardFocus += (_, _) => SyncHint();
        AppSearch.LostKeyboardFocus += (_, _) => SyncHint();
    }

    private void InitTourControls()
    {
        BtnTour.Click += (_, _) => StartTour(0);
        FeatureHintClose.Click += (_, _) => ClearHint();
        FeatureHintGo.Click += (_, _) =>
        {
            _pendingReminder = false;   // пользователь сам идёт смотреть список — баннер больше не нужен
            ShowPageByName("PageHome");
        };
        TourNext.Click += (_, _) => NextTour();
        TourSkip.Click += (_, _) => ShowTourSkipConfirm();
        TourResumeBtn.Click += (_, _) => HideTourSkipConfirm();
        TourConfirmSkipBtn.Click += (_, _) => EndTour(skipped: true);
    }

    private void InitWindowPreferences()
    {
        AboutText.Text = $"Merno {App.Version}";
        SetSide(true, false);   // при каждом запуске меню развёрнуто; свернуть можно стрелкой на время работы
        InitUiScale(); Loaded += (_, _) => ApplyUiScale(resize: false);
        RestoreNetLimit();
        InitBanner();   // живой баннер Главной (луна и вода) — MainWindow.Banner.cs
        SetAdvancedMode(_settings.Advanced, save: false);
        SetAdvanced.IsChecked = _settings.Advanced; SetSideOpen.IsChecked = _settings.SideOpen;
        SetSmoothAnimations.IsChecked = _settings.SmoothAnimations;
        SetSmoothAnimations.Checked += (_, _) =>
        {
            _settings.SmoothAnimations = true;
            _settings.Save();
        };
        SetSmoothAnimations.Unchecked += (_, _) =>
        {
            _settings.SmoothAnimations = false;
            _settings.Save();
            CancelHomeAdviceAnimations();
            StopCleanAnimations();
            CancelAllMenuPreviewRowTimers();
            UpdateHubIndicator(animate: false);
            UpdateSubNavIndicator(animate: false);
        };
        SetAdvanced.Checked += (_, _) =>
        {
            if (_settings.Advanced) return;
            if (ConfirmAdvanced()) SetAdvancedMode(true);
            else SetAdvanced.IsChecked = false;   // отказались — переключатель остаётся выключенным
        };
        SetAdvanced.Unchecked += (_, _) => { if (_settings.Advanced) SetAdvancedMode(false); };
        SetSideOpen.Checked += (_, _) => SetSide(true, true); SetSideOpen.Unchecked += (_, _) => SetSide(false, true);
        // Боковое меню заменено верхней панелью навигации — скрываем устаревшую строку «Показывать названия в меню»
        if (SetSideOpen.Parent is FrameworkElement sideDp && sideDp.Parent is Border sideRow)
            sideRow.Visibility = Visibility.Collapsed;
        else
            SetSideOpen.Visibility = Visibility.Collapsed;
        // в «Настройках» галочка слева, а щёлкнуть можно по всей строке
        foreach (var c in new[] { SetAdvanced, SetAutostart, SetAutoUpdate, SetSmoothAnimations })
        {
            var cb = c;
            if (cb.Parent is FrameworkElement dp && dp.Parent is Border row)
            {
                row.Cursor = System.Windows.Input.Cursors.Hand;
                row.MouseLeftButtonUp += (_, e) => { if (cb.IsEnabled && !(e.OriginalSource is DependencyObject d && IsInside(d, cb))) cb.IsChecked = cb.IsChecked != true; };
            }
        }
    }

    private void InitActionButtons()
    {
        _actionButtons.AddRange(new[] { BtnCheck, BtnWhySlow, BtnGo, BtnApply, BtnTweakDockApply, BtnStartApply, BtnMenuApply, BtnMenuDockApply, BtnClean, BtnScan, BtnRollback, BtnStartRefresh,
                                        BtnRuntimeAll, BtnMenuReset, BtnMenuExplorer, BtnAppSearch, BtnDrvRefresh, BtnWinRefresh, BtnStartAdd, BtnUnRefresh, BtnUnDockRemove });
        SetOwn(BtnRuntimeAll, false);   // доступны после проверки
    }

    private void InitHomeControls()
    {
        BtnCheck.Click += (_, _) => Fire(CheckAsync, "Проверка");
        InitWhySlow();  // "Почему тормозит" diagnostic card on PageHome (MainWindow.WhySlow.cs)
        InitHubs();     // H2 5-Hub header & Concept 3 HubSubNav (MainWindow.Hubs.cs)
        InitNavFit();   // адаптивная ширина шапки и HubSubNav (MainWindow.NavFit.cs)
        InitKeyboard(); // keyboard navigation (MainWindow.Keyboard.cs)
        // узкий баннер: картинка меньше, кнопка «Проверить» уходит под текст
        HomeStateCard.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            bool tight = e.NewSize.Width < 640;
            if (_homeCardTight == tight) return;
            _homeCardTight = tight;
            HomeArtCol.Width = new GridLength(tight ? 150 : 220);
            DockPanel.SetDock(BtnCheck, tight ? Dock.Bottom : Dock.Right);
            BtnCheck.HorizontalAlignment = tight ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            BtnCheck.Margin = new Thickness(0, tight ? 12 : 0, 0, 0);
        };
        BtnGo.Click += (_, _) => Fire(OptimizeAsync, "Оптимизация");
        BtnPreview.Click += (_, _) =>
        {
            if (PlanExpander.Visibility != Visibility.Visible) { SetStatus("Сейчас нечего менять: выбранный режим уже применён."); return; }
            PlanExpander.IsExpanded = true;
            PlanExpander.BringIntoView();
        };
        void PlanChanged(object _, RoutedEventArgs __) => UpdatePlan();
        HomeClean.Checked += PlanChanged; HomeClean.Unchecked += PlanChanged;
        HomeRP.Checked += PlanChanged; HomeRP.Unchecked += PlanChanged;
        ProfRec.Checked += PlanChanged; ProfGame.Checked += PlanChanged; ProfMin.Checked += PlanChanged;
        // после оптимизации — быстрый путь к откату
        if (BtnOpenReport.Parent is Panel donePanel)
        {
            BtnOpenReport.Margin = new Thickness(0, 0, 10, 0);
            var undoBtn = new Button { Content = "Отменить изменения" };
            undoBtn.Click += (_, _) => NavRollback.IsChecked = true;
            donePanel.Children.Add(undoBtn);
        }
        BtnReboot.Click += (_, _) => AskReboot(true);
        BtnOpenReport.Click += (_, _) =>
        {
            if (_lastReport != null) Sh.Open(_lastReport);
            else SetStatus("Отчёт не сохранён. Проверьте, доступен ли рабочий стол и запущен ли Проводник.");
        };
    }

    private void InitPageServices()
    {
        InitClean();

        BtnStartRefresh.Click += (_, _) => BuildStartup();
        InitStartup();   // MainWindow.Startup.cs
        BtnUnRefresh.Click += (_, _) => Fire(BuildUninstallAsync, "Удаление программ");
        // новые части — каждая в своём partial-файле
        InitFirstRun();
        InitHomeCommand(); // MainWindow.HomeCommand.cs
        InitWhatsNew();   // MainWindow.WhatsNew.cs
        InitUpdate();     // MainWindow.Update.cs
        InitSorting();    // MainWindow.Builtin.cs
        InitAbout();      // MainWindow.About.cs
        if (ShotDir == null) InitTray();       // MainWindow.Tray.cs
    }

    private void InitAppTabs()
    {
        // переключатель частей «Программ»: «Программы» в меню остаются подсвеченными
        void ToPart(FrameworkElement pg) { if (pg.Visibility != Visibility.Visible) { if (NavApps.IsChecked != true) NavApps.IsChecked = true; ShowPage(pg); } }
        foreach (var (rb, pg) in new (RadioButton, FrameworkElement)[] { (ApAInst, PageApps), (ApADel, PageUninstall), (ApAWin, PageStore),
                                                                          (ApDInst, PageApps), (ApDDel, PageUninstall), (ApDWin, PageStore),
                                                                          (ApWInst, PageApps), (ApWDel, PageUninstall), (ApWWin, PageStore) })
        { var target = pg; rb.Checked += (_, _) => ToPart(target); }
        // «Программы» в меню уже отмечены, пока открыта другая часть, — Checked не сработает, поэтому ловим клик
        NavApps.Click += (_, _) => { if (PageApps.Visibility != Visibility.Visible) ShowPage(PageApps); };
        StoreFilter.TextChanged += (_, _) => ApplyFilter(StoreFilter, StoreFilterHint, StoreList);
        UnFilter.TextChanged += (_, _) => ApplyFilter(UnFilter, UnFilterHint, UnList);
    }

    private void InitSystemActions()
    {
        BtnStartAdd.Click += (_, _) =>
        {
            if (BlockIfForeignProfile("Добавление в автозагрузку")) return;
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Какую программу запускать вместе с Windows?", Filter = "Программы и ярлыки (*.exe;*.lnk)|*.exe;*.lnk",
                                                           InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) };
            if (dlg.ShowDialog(this) != true) return;
            try { var n = Startup.Add(dlg.FileName); SetStatus($"«{n}» будет запускаться вместе с Windows"); BuildStartup(); }
            catch (Exception ex) { Log.Warn("Автозагрузка, добавление: " + ex); Warn("Не получилось добавить программу. Попробуйте выбрать другой файл."); }
        };
        BtnCopyInfo.Click += (_, _) =>
        {
            if (_ctx.S == null) return;
            try { Clipboard.SetText(_ctx.S.ToText()); SetStatus("Скопировано. Вставьте сведения в сообщение."); }
            catch (Exception ex) { Log.Warn("Буфер обмена: " + ex.Message); SetStatus("Не получилось скопировать. Попробуйте ещё раз."); }
        };
    }

    private void InitToolLinks()
    {
        BtnRollback.Click += (_, _) => Fire(RollbackAsync, "Откат");
        BtnSysRestore.Click += (_, _) => Sh.Open(Sh.Sys32("rstrui.exe"));
        BtnOpenLogs.Click += (_, _) => Sh.Open(Log.LogDir);

        // боковые переходы страниц на каркасе PageShell
        BtnToolsRollback.Click += (_, _) => NavRollback.IsChecked = true;
        BtnToolsContact.Click += (_, _) => NavContact.IsChecked = true;
    }

    // ================================================================== ИНФРАСТРУКТУРА
    private const int WM_ENTERSIZEMOVE = 0x0231, WM_EXITSIZEMOVE = 0x0232;

    private IntPtr WndProcResizeHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_ENTERSIZEMOVE)
        {
            _isResizing = true;
            UpdateBanner();
        }
        else if (msg == WM_EXITSIZEMOVE)
        {
            _isResizing = false;
            UpdateBanner();
            FlushNavFitAfterResize();
            if (Tour.Visibility == Visibility.Visible)
            {
                _tourResizeTimer?.Stop();
                ShowTour();
            }
        }
        return IntPtr.Zero;
    }

    private void ScheduleTourResize()
    {
        if (_tourResizeTimer == null)
        {
            _tourResizeTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(24)
            };
            _tourResizeTimer.Tick += (_, _) =>
            {
                _tourResizeTimer.Stop();
                if (Tour.Visibility == Visibility.Visible) ShowTour();
            };
        }
        if (!_tourResizeTimer.IsEnabled)
            _tourResizeTimer.Start();
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    private static void DarkTitleBar(Window w)
    {
        try
        {
            var h = new WindowInteropHelper(w).Handle;
            int on = 1;
            if (DwmSetWindowAttribute(h, 20, ref on, 4) != 0) DwmSetWindowAttribute(h, 19, ref on, 4);
            // цвет заголовка окна — как боковое меню текущей темы (BGR)
            var side = (Application.Current.TryFindResource("Side") as SolidColorBrush)?.Color ?? Color.FromRgb(0x10, 0x11, 0x14);
            int color = side.B << 16 | side.G << 8 | side.R;
            DwmSetWindowAttribute(h, 35, ref color, 4);
        }
        catch (Exception ex) { Log.Skip($"Цвет заголовка окна: {ex.GetType().Name}"); }
    }

    private Brush B(string key) => (Brush)FindResource(key);

    /// <summary>Окно не больше рабочей области экрана (маленькие ноутбуки, масштаб 150%) и по центру.</summary>
    private void FitToWorkArea()
    {
        var wa = SystemParameters.WorkArea;   // уже в независимых пикселях
        const double margin = 24;
        double maxW = Math.Max(400, wa.Width - margin), maxH = Math.Max(300, wa.Height - margin);
        if (MinWidth > maxW) MinWidth = maxW;
        if (MinHeight > maxH) MinHeight = maxH;
        if (double.IsNaN(Width) || Width > maxW) Width = maxW;
        if (double.IsNaN(Height) || Height > maxH) Height = maxH;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = wa.Left + (wa.Width - Width) / 2;
        Top = wa.Top + (wa.Height - Height) / 2;
    }

    /// <summary>Запуск задачи «в фоне» без потери ошибок: исключение пишется в журнал, а не роняет программу.</summary>
    private async void Fire(Func<Task> f, string what)
    {
        try { await f(); }
        catch (Exception ex) { Log.Warn($"Фоновая операция: {ex.GetType().Name} (0x{ex.HResult:X8})"); SetError($"Не удалось выполнить действие «{what}»."); }
    }

    /// <summary>Ошибка вместо списка — с кнопкой «Повторить».</summary>
    private void ShowError(Panel panel, string msg, Func<Task> retry)
    {
        SetError(msg);
        panel.Children.Clear();
        var row = new Border { Style = (Style)FindResource("Row") };
        var dp = new DockPanel();
        if (retry != null)
        {
            var btn = new Button { Content = "Повторить", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            btn.Click += (_, _) => Fire(retry, "Повтор");
            DockPanel.SetDock(btn, Dock.Right);
            dp.Children.Add(btn);
        }
        dp.Children.Add(new TextBlock { Text = msg, Foreground = B("Warn"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        row.Child = dp;
        panel.Children.Add(row);
    }

    // поиск по спискам: строки помечены именем в Tag
    private static void ApplyFilter(TextBox box, TextBlock hint, StackPanel list)
    {
        hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var q = box.Text.Trim();
        foreach (var el in list.Children.OfType<FrameworkElement>())
            if (el.Tag is string name) el.Visibility = q.Length == 0 || name.Contains(q, StringComparison.CurrentCultureIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
    }

    // кнопки, выключенные по своей причине (нечего ставить, идёт поиск), не включаются обратно после занятости
    private readonly Dictionary<Button, bool> _own = new();
    // У панели и инспектора одинаковые правила. Поиск и очередь остаются доступны.
    internal static bool ActionEnabled(string name, bool available, bool busy) =>
        available && (!busy || name is not (nameof(BtnApply) or nameof(BtnTweakDockApply)
            or nameof(BtnMenuApply) or nameof(BtnMenuDockApply)));

    private void SetOwn(Button b, bool on)
    {
        _own[b] = on;
        b.IsEnabled = _actionButtons.Contains(b) ? ActionEnabled(b.Name, on, _busy) : on && !_busy;
    }

    private bool _sysTempsBuilt;
    private readonly NavigationHistory _history = new();
    private bool _navigatingHistory;
    private FrameworkElement[]? _pages;
    private FrameworkElement[] Pages => _pages ??= new FrameworkElement[] { PageHome, PageSystem, PageFirstRun, PageClean, PageSmartAudit, PageStartup, PageApps, PageAppUpdates, PageUninstall, PageStore, PageRuntime, PageDrivers, PageTools, PageTweaks, PageMenu, PageQuick, PageHelp, PageSettings, PageRollback, PageLog, PageSearch };

    internal static string ResolveHistoryPageName(string pageName, bool isDriversWinTab, bool isSettingsLookTab, bool isSettingsContactTab) =>
        pageName switch
        {
            "PageDrivers" when isDriversWinTab => "Windows",
            "PageSettings" when isSettingsLookTab => "Look",
            "PageSettings" when isSettingsContactTab => "Contact",
            _ => pageName
        };

    private string PageName(FrameworkElement page) =>
        ResolveHistoryPageName(
            page.Name,
            isDriversWinTab: DrvTabWin.IsChecked == true,
            isSettingsLookTab: SetTabLook.IsChecked == true,
            isSettingsContactTab: SetTabContact.IsChecked == true);

    private string? CurrentPageName() =>
        Pages.FirstOrDefault(p => p.Visibility == Visibility.Visible) is { } page ? PageName(page) : null;

    private void UpdateNavButtons()
    {
        BtnBack.IsEnabled = _history.CanGoBack;
        BtnForward.IsEnabled = _history.CanGoForward;
    }

    private void GoBack() => NavigateHistory(_history.Back(CurrentPageName()));
    private void GoForward() => NavigateHistory(_history.Forward(CurrentPageName()));

    private void NavigateHistory(string? name)
    {
        if (name == null) return;
        _navigatingHistory = true;
        try { ShowPageByName(name); }
        finally
        {
            _navigatingHistory = false;
            UpdateNavButtons();
        }
    }

    private readonly HashSet<FrameworkElement> _initializedPages = new();

    private void EnsurePageContent(FrameworkElement page)
    {
        if (page == PageTweaks) EnsureTweakRows();
        else if (page == PageHelp && _initializedPages.Add(page))
        {
            BuildFaq();
            BuildHelp();
        }
        else if (page == PageQuick && _initializedPages.Add(page))
        {
            InitQuickAdd();
            BtnQuickEdit.Click += (_, _) => EditQuick();
            QuickSearch.TextChanged += (_, _) => BuildQuickAdv();
            BuildQuick();
        }
        else if (page == PageTools && _initializedPages.Add(page))
        {
            BuildTools();
            InitToolsPage();
        }
        else if (page == PageSettings)
            EnsureSettingsContent();
    }

    private void EnsureSettingsContent()
    {
        if (SetTabLook.IsChecked == true)
        {
            if (_initializedPages.Add(SetPanelLook)) BuildLook();
        }
        else if (SetTabMain.IsChecked == true && _initializedPages.Add(SetPanelMain))
        {
            InitTransfer();
            InitNetLimitControls();
        }
    }

    private void ShowPage(FrameworkElement page)
    {
        if (page == PageStore)
        {
            UnViewBuiltin.IsChecked = true;
            page = PageUninstall;
        }
        EnsurePageContent(page);
        var pages = Pages;
        int from = Array.FindIndex(pages, p => p.Visibility == Visibility.Visible), to = Array.IndexOf(pages, page);
        if (from >= 0 && from != to && !_navigatingHistory)
            _history.Leave(PageName(pages[from]));
        UpdateNavButtons();
        foreach (var p in pages)
            p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
        bool keepPending = _pendingReminder;   // напоминание «осталось доделать» переживает переход в другой раздел
        ClearHint();   // подсказка «где исправить» живёт до перехода в другой раздел
        if (keepPending && page != PageHome) ShowPendingHint(_pendingLead);
        // плавная смена: раздел проявляется и чуть выезжает — справа, если идём вниз по меню, слева — если вверх
        if (from >= 0 && from != to && ShotDir == null && _settings.SmoothAnimations)
        {
            if (page.RenderTransform is not TranslateTransform tt) page.RenderTransform = tt = new TranslateTransform();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to > from ? 20 : -20, 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease }, HandoffBehavior.SnapshotAndReplace);
            page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease }, HandoffBehavior.SnapshotAndReplace);
        }
        // «Откат» и «Журнал» — часть «Настроек»: подсвечиваем их в меню
        if ((page == PageRollback || page == PageLog) && NavSettings.IsChecked != true)
        { _navSync = true; try { NavSettings.IsChecked = true; } finally { _navSync = false; } }
        if (page == PageHome) { HomeTabOpt.IsChecked = true; if (_ready) BuildHomeRecent(); UpdateHomeTourResume(); }
        if (page == PageSystem)
        {
            EnsureSystemBuilt();
            BuildMonitors();   // частота могла поменяться — читаем заново (MainWindow.Monitor.cs)
            if (!_sysTempsBuilt) { _sysTempsBuilt = true; AddTempsBlock(SysTemps); }   // живая температура (MainWindow.Temps.cs)
        }
        if (page == PageFirstRun) { FrTabFirst.IsChecked = true; OnFirstRunShown(); }
        if (page == PageFirstRun && NavHome.IsChecked != true)
        { _navSync = true; try { NavHome.IsChecked = true; } finally { _navSync = false; } }
        // «Программы»: три части с общим переключателем
        if (page == PageApps) ApAInst.IsChecked = true;
        if (page == PageUninstall) { ApDDel.IsChecked = true; Fire(BuildUninstallAsync, "Удаление программ"); }   // список свежий при каждом открытии
        if (page == PageRollback) BuildBackups();
        if ((page == PageApps || page == PageAppUpdates) && !_appsBuilt) Fire(BuildAppsAsync, "Программы");
        if (page == PageRuntime && !_runtimeBuilt) Fire(BuildRuntimeAsync, "Компоненты");
        if (page == PageMenu && _menuItems.Count == 0) Fire(BuildMenuAsync, "Контекстное меню");
        if (page == PageTweaks && !HasCompleteTweakState()) Fire(() => EnsureTweaksBuiltAsync(showStatusError: true), "Настройки Windows");
        if (page == PageClean) { EnsureCleanBuilt(); OnCleanShown(); }   // MainWindow.Clean.cs: пересортировка и подсчёт размера в фоне
        if (page == PageDrivers)
        {
            if (DrvTabWin.IsChecked == true)
            {
                if (!_winBuilt && !_winSearching) Fire(BuildWinTabAsync, "Windows");
            }
            else if (!_drvBuilt) Fire(BuildDriversAsync, "Драйверы");
        }
        if (page == PageHome) Fire(RefreshPendingAsync, "Что осталось сделать");
        if (page == PageStartup && (_ready || !_startupBuilt)) { _startupBuilt = true; BuildStartup(); }
        SyncHubState(page);
    }

    private const int LogKeep = 1500;
    private readonly Queue<string> _logLines = new();
    private volatile bool _logStale = true;
    private volatile bool _logVisible;
    private int _logBoxLines;

    private void RefreshLogBox()
    {
        string text;
        lock (_logLines) text = string.Join(Environment.NewLine, _logLines) + Environment.NewLine;
        LogBox.Text = text;
        _logBoxLines = LogKeep;
        LogBox.ScrollToEnd();
        _logStale = false;
    }

    internal static string FormatLogUiLine(string line, DateTime time)
    {
        // Очень длинные строки не отдаём в TextBox целиком: иначе окно «Журнал» может не открыться.
        // Пометка объясняет, где искать продолжение, и не выглядит как обрезанное многоточие.
        string body = line.Length > 600 ? line[..600] + " [сокращено; полностью — в файле журнала]" : line;
        if (body.StartsWith("[+] ", StringComparison.Ordinal)) body = "+ " + body[4..];
        else if (body.StartsWith("[!] ", StringComparison.Ordinal)) body = "! " + body[4..];
        else if (body.StartsWith("[-] ", StringComparison.Ordinal)) body = "- " + body[4..];
        else if (body.StartsWith("    ", StringComparison.Ordinal)) body = "  " + body[4..];
        return $"{time:HH:mm:ss} {body}";
    }

    private void OnLog(string line, LogLevel level)
    {
        // в окне — только последние LogKeep строк, каждая не длиннее 600 знаков; полный журнал — в файле.
        // Огромный текст в TextBox валил Merno при открытии «Журнала» («Не удаётся создать страницу для защиты стека»).
        string shown = FormatLogUiLine(line, DateTime.Now);
        lock (_logLines)
        {
            _logLines.Enqueue(shown);
            while (_logLines.Count > LogKeep) _logLines.Dequeue();
        }
        if (!_logVisible && level == LogLevel.Skip)
        {
            _logStale = true;
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed) return;
            // пока «Журнал» закрыт, текстовое поле не трогаем — заполним при открытии (RefreshLogBox)
            if (PageLog.IsVisible)
            {
                if (++_logBoxLines > LogKeep + 300) RefreshLogBox();
                else { LogBox.AppendText(shown + Environment.NewLine); LogBox.ScrollToEnd(); }
            }
            else _logStale = true;
            // строки журнала — это ход работы, а не ошибка для пользователя: красным их не подсвечиваем
            if (level != LogLevel.Skip) SetStatus(line.Length > 4 ? line[4..] : line, detectError: false);
        });
    }

    private bool HasActiveTasks => _busy || _qRunning || _winInstalling;

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        _busyText = busy ? (status ?? "") : "";
        foreach (var b in _actionButtons)
            b.IsEnabled = ActionEnabled(b.Name, !_own.TryGetValue(b, out var own) || own, busy);
        BusyIcon.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StatusDot.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;   // пока работаем — крутится значок, кружок прячем
        if (busy)
        {
            _error = null;   // новое действие — старая ошибка больше не актуальна
            _spin ??= new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
            if (_spin.Children.Count == 0)
            {
                var a = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1));
                Storyboard.SetTarget(a, BusyIcon);
                Storyboard.SetTargetProperty(a, new PropertyPath("RenderTransform.Angle"));
                _spin.Children.Add(a);
            }
            _pulse ??= new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
            if (_pulse.Children.Count == 0)
            {
                var growX = new DoubleAnimation(0.78, 1.24, TimeSpan.FromSeconds(1.45));
                var growY = new DoubleAnimation(0.78, 1.24, TimeSpan.FromSeconds(1.45));
                var fade = new DoubleAnimation(0.65, 0, TimeSpan.FromSeconds(1.45));
                Storyboard.SetTarget(growX, BusyHalo); Storyboard.SetTargetProperty(growX, new PropertyPath("RenderTransform.ScaleX"));
                Storyboard.SetTarget(growY, BusyHalo); Storyboard.SetTargetProperty(growY, new PropertyPath("RenderTransform.ScaleY"));
                Storyboard.SetTarget(fade, BusyHalo); Storyboard.SetTargetProperty(fade, new PropertyPath("Opacity"));
                _pulse.Children.Add(growX); _pulse.Children.Add(growY); _pulse.Children.Add(fade);
            }
            _spin.Begin();
            SetStatus(status ?? "Работаю…", detectError: false);
            OnBusyStarted(status ?? "Работаю…");
        }
        else
        {
            _spin?.Stop();
            _pulse?.Stop();
            OnBusyEnded();
            SetStatus(status ?? "Готово");
            ScheduleQueueDrain();
        }
        Cursor = busy ? System.Windows.Input.Cursors.AppStarting : null;
    }

    // ---------- строка состояния внизу ----------
    // В покое — кружок и короткое состояние: зелёный — всё хорошо, жёлтый — есть советы, красный — проблема или ошибка.
    // Пока Merno работает — пишет, что делает, а справа показывает ход и ETA;
    // после действия итог висит 10 секунд и исчезает. Ошибка висит, пока не начнётся следующее действие или по ней не нажмут.
    private const int StatusHoldSec = 10;
    private System.Windows.Threading.DispatcherTimer? _statusTimer;
    private string? _error;
    private readonly Dictionary<string, (int Sev, string Text)> _health = new();

    private static bool IsErrorText(string t) =>
        t.StartsWith("Не получилось", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Не удалось", StringComparison.OrdinalIgnoreCase) ||
        t.StartsWith("Не удаётся", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Не получается", StringComparison.OrdinalIgnoreCase);

    /// <summary>Сообщение в строке состояния. Когда Merno не занят — через 10 секунд строка вернётся к покою.</summary>
    private void SetStatus(string text, bool detectError = true)
    {
        if (_isClosed) return;
        var line = FirstSentence(text);
        if (string.IsNullOrWhiteSpace(line)) { ShowIdle(); return; }
        if (detectError && IsErrorText(line)) { SetError(line); return; }
        RecordStatusEntry(line, false);
        _statusTimer?.Stop();
        Status.Text = line;
        Status.Foreground = B("Sub");
        if (_busy) return;
        if (_error == null) StatusDot.Fill = HealthBrush();
        _statusTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(StatusHoldSec) };
        _statusTimer.Tick -= StatusTimerTick; _statusTimer.Tick += StatusTimerTick;
        _statusTimer.Start();
    }
    private void StatusTimerTick(object? sender, EventArgs e) { _statusTimer?.Stop(); if (!_busy) ShowIdle(); }

    /// <summary>Ошибка: красный кружок и текст, пока не начнётся следующее действие.</summary>
    private void SetError(string text)
    {
        _error = FirstSentence(text);
        RecordStatusEntry(_error, true);
        if (!_busy) ShowIdle();
    }

    /// <summary>Постоянное состояние компьютера по итогам проверки. sev: 0 — всё хорошо, 1 — совет, 2 — проблема.</summary>
    private void SetHealth(string key, int sev, string text)
    {
        if (sev <= 0 || string.IsNullOrEmpty(text)) _health.Remove(key); else _health[key] = (sev, text);
        UpdateHomeState();
        if (!_busy && !(_statusTimer?.IsEnabled ?? false)) ShowIdle();
        else if (!_busy && _error == null) StatusDot.Fill = HealthBrush();
    }

    private (int Sev, string Text) WorstHealth() => _health.Values.OrderByDescending(x => x.Sev).FirstOrDefault();
    private Brush HealthBrush() { var w = WorstHealth(); return w.Sev >= 2 ? B("Bad") : w.Sev == 1 ? B("Warn") : B("Ok"); }

    /// <summary>Покой: кружок, а текст — только если есть ошибка или проблема.</summary>
    private void ShowIdle()
    {
        _statusTimer?.Stop();
        if (HasActiveTasks) return;
        StatusDot.Visibility = Visibility.Visible;
        if (_error != null) { StatusDot.Fill = B("Bad"); Status.Text = _error; Status.Foreground = B("Bad"); Status.ToolTip = "Нажмите, чтобы скрыть"; return; }
        var w = WorstHealth();
        StatusDot.Fill = HealthBrush();
        Status.Text = w.Sev > 0 ? w.Text : "Готово к работе";
        Status.Foreground = w.Sev >= 2 ? B("Bad") : w.Sev == 1 ? B("Warn") : B("Sub");
        Status.ToolTip = w.Sev > 0 ? "Подробнее в разделе «Обзор»" : null;
    }

    /// <summary>Нажатие на строку состояния: ошибку — скрыть, проблему — показать на «Главной».</summary>
    private void OnStatusClick()
    {
        if (HasActiveTasks) return;
        if (_error != null) { _error = null; ShowIdle(); return; }
        if (WorstHealth().Sev > 0) ShowPageByName("PageHome");
    }

    private static string FirstSentence(string t)
    {
        // Для строки состояния берём первую строку сообщения целиком. Она переносится,
        // поэтому обрезать текст многоточием не нужно.
        return (t ?? "").Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
    }

    /// <summary>Выполняет работу в фоне, пока окно «занято». false — не запущено: уже идёт другая операция.</summary>
    private async Task<bool> Busy(string status, Action work)
    {
        if (_busy) { SetStatus("Дождитесь завершения текущей операции"); return false; }
        SetBusy(true, status);
        Exception? error = null;
        try { await Task.Run(work); }
        catch (Exception ex) { error = ex; Log.Warn($"Операция прервана: {ex.GetType().Name} (0x{ex.HResult:X8})"); }
        finally { SetBusy(false); }
        // ошибка — не «Готово»: false, и вызывающий не покажет итог успеха (откат, оптимизация, мастер)
        if (error != null) { Warn(ForPerson(error, "Не получилось.") + "\n\nПодробности: «Настройки» → «Журнал»."); return false; }
        return true;
    }

    /// <summary>Creates a restore point with optional user choice, staged progress, and unified failure prompt.</summary>
    private async Task<(bool Proceed, bool Created)> EnsureRestorePointAdminAsync(string? operationTitle = null, bool askUser = true)
    {
        if (askUser)
        {
            var choice = AskRestorePointChoice(string.IsNullOrWhiteSpace(operationTitle) ? "Перед изменениями в системе" : operationTitle);
            var decision = RestorePointPolicy.ResolveChoice(policyRecommends: true, choice);
            if (!decision.Proceed) return (false, false);
            if (!decision.CreateRestorePoint)
            {
                Log.Write("Точка восстановления пропущена по выбору пользователя");
                return (true, false);
            }
        }

        bool created = false;
        if (!await Busy(RestorePointPolicy.ProgressStepText, () =>
            created = Backup.CreateRestorePoint(stage => Dispatcher.BeginInvoke(() => StartActivityPhase(stage)))))
            return (false, false);
        if (created) return (true, true);
        string prompt = RestorePointPolicy.BuildFailurePrompt(Backup.LastRestorePointError);
        bool proceed = Ask(prompt, "Точка восстановления", MessageBoxImage.Warning, "Продолжить", "Отмена");
        return (proceed, false);
    }

    private void AskReboot(bool direct = false)
    {
        if (direct || Ask("Чтобы всё заработало, перезагрузите компьютер.\n\nСохраните документы. Перезагрузить сейчас?", "Merno", MessageBoxImage.Question, "Перезагрузить", "Позже"))
            Sh.Run(Sh.Sys32("shutdown.exe"), "/r /t 5 /c \"Merno: перезагрузка для применения настроек\"");
    }

    // ================================================================== ЗАПУСК
    private void EnsureSystemBuilt()
    {
        if (_systemBuilt || _ctx.S == null) return;
        _systemBuilt = true;
        BuildSystem();
    }

    private void EnsureCleanBuilt()
    {
        if (_cleanBuilt) return;
        _cleanBuilt = true;
        BuildCleanList();
    }

    private bool HasCompleteTweakState() =>
        _tweakCoordinator.Current is { } snap && snap.IsCompleteFor(TweakIds);

    // Старт, переход и импорт должны дождаться одного и того же снимка.
    // После ошибки без снимка следующая попытка запускает проверку заново.
    private async Task<TweakLoadOutcome> EnsureTweaksBuiltAsync(bool showStatusError = false)
    {
        if (_tweakCoordinator.IsDisposed) return new(TweakLoadStatus.Cancelled, null);
        var outcome = await _tweakCoordinator.EnsureLoadedAsync(TweakIds, ct => CaptureTweakStateAsync(ct, waitForAppx: true));
        if (_tweakCoordinator.IsDisposed) return new(TweakLoadStatus.Cancelled, null);
        if (outcome.IsReady)
        {
            ApplyTweakSnapshot(outcome.Snapshot!, showStatusError);
            UpdatePlan();
        }
        else if (outcome.Status == TweakLoadStatus.Failed && outcome.Error != null)
        {
            ShowTweakLoadError(outcome.Error, showStatusError: showStatusError);
        }
        return outcome;
    }
    private Task<SysInfo>? _sysTask;
    private readonly Lazy<List<MonitorInfo>> _startupMonitors = new(Display.Monitors);

    private Task<SysInfo> GetOrStartSysInfoTask()
    {
        if (_sysTask == null || _sysTask.IsFaulted || _sysTask.IsCanceled)
            _sysTask = Task.Run(() => SysInfo.Collect(_startupMonitors));
        return _sysTask;
    }

    private void ApplySysInfo(SysInfo s)
    {
        _ctx.S = s;
        HomeSys.Text = s.OneLine() + "  •  " + System.Text.RegularExpressions.Regex.Replace(s.OS ?? "", @"\s*\(сборка.*\)", "").Trim();
        if (s.IsVM) Log.Warn("Обнаружена виртуальная машина. Часть настроек недоступна");
        _tweakCoordinator.Invalidate(onlyIfMissingSystemInfo: true);
        if (_tweakRowsRequested && !_tweakCoordinator.IsDisposed)
            Fire(() => EnsureTweaksBuiltAsync(showStatusError: PageTweaks.IsVisible), "Настройки Windows");
    }

    private void PostToUiIfOpen(Action action)
    {
        if (_isClosed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        try
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                action();
            });
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { }
    }

    private void OnLateSysInfoArrived(SysInfo s)
    {
        if (_isClosed) return;
        // Keep a fresher SysInfo if manual CheckAsync already finished first.
        if (_ctx.S != null && !ReferenceEquals(_ctx.S, s)) return;
        if (_ctx.S == null) ApplySysInfo(s);
        if (_sysInfoUiApplied) return;
        _sysInfoUiApplied = true;

        BuildHwTags();
        UpdateIssueHealth();
        UpdateHomeState();
        RefreshHomeStatusFromCache();
        UpdatePlan();
        if (PageSystem.IsVisible) BuildSystem();
        else _systemBuilt = false;
        if (!_busy) ShowIdle();
        Fire(() => CheckTweakDriftAsync(manualCheck: false), "Проверка настроек");
        if (!_tweakCoordinator.IsDisposed)
            Fire(() => EnsureTweaksBuiltAsync(showStatusError: PageTweaks.IsVisible), "Настройки Windows");
    }

    private async Task InitAsync()
    {
        SetBusy(true, "Смотрю, что у тебя за компьютер…");
        UpdateSplashStatus("Собираю сведения о системе…");
        string done = "Готово к работе";
        try
        {
            Log.Skip($"Merno {App.Version} запущен.");
            BtnGo.Style = (Style)FindResource("Big");
            SetMark(1, 1); SetMark(2, 0); SetMark(3, 0);

            // Параллельный сбор независимых данных: железо/реестр, список Appx и проверка «Осталось доделать»
            var sysTask = GetOrStartSysInfoTask();
            _appxInitTask = Task.Run(() =>
            {
                try { _ctx.RefreshAppx(); }
                catch (Exception ex) { Log.Skip("Appx: " + ex.GetType().Name); }
            });
            var pendingTask = RefreshPendingAsync(_startupMonitors);

            try
            {
                var sysOutcome = await _sysInfoCoordinator.LoadAsync(
                    sysTask,
                    ct =>
                    {
                        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _windowCts.Token);
                        return Task.Delay(TimeSpan.FromSeconds(12), linked.Token)
                            .ContinueWith(_ => linked.Dispose(), TaskScheduler.Default);
                    },
                    onInitial: s =>
                    {
                        ApplySysInfo(s);
                        _sysInfoUiApplied = true;
                    },
                    postToUi: PostToUiIfOpen,
                    onLate: OnLateSysInfoArrived,
                    onError: ex =>
                    {
                        Log.Warn("Сведения о компьютере: " + ex.GetType().Name);
                        done = "Не получилось узнать сведения о компьютере. Нажми «Проверить».";
                    },
                    onLateError: ex =>
                    {
                        Log.Warn("Сведения о компьютере (отложенно): " + ex.GetType().Name);
                        if (!_busy && _ctx.S == null)
                            SetStatus("Не получилось узнать сведения о компьютере. Нажми «Проверить».");
                    });
                if (sysOutcome == StartupSysInfoCoordinator<SysInfo>.InitialOutcome.TimedOut)
                {
                    Log.Warn("Сведения о компьютере собираются слишком долго; продолжаю запуск.");
                    done = "Сведения о компьютере ещё загружаются…";
                }
            }
            catch (OperationCanceledException) when (_isClosed) { return; }

            if (_isClosed) return;
            UpdateSplashStatus("Готовлю главную страницу…");
            BuildHwTags();
            UpdateIssueHealth();
            UpdateHomeState();
            BuildHomeRecent();
            await pendingTask;
            if (_isClosed) return;
            UpdatePlan();
            _ready = true;
            _ = CheckTweakDriftAsync(manualCheck: false);
            UpdateHomeTourResume();
            DismissStartupSplash();
            if (!_settings.Onboarded && ShotDir == null)
            {
                if (_splashRoot != null) _tourPendingAfterSplash = true;
                else StartTour(0);
            }
            HelpLine.Visibility = Visibility.Collapsed;

            // В фоне собираем состояния для плана. Строки WPF создаются по запросу.
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (!_isClosed && !_tweakCoordinator.IsDisposed)
                    Fire(() => EnsureTweaksBuiltAsync(showStatusError: false), "Настройки Windows");
            }, System.Windows.Threading.DispatcherPriority.Background);
        }
        finally
        {
            DismissStartupSplash();
            if (!_isClosed)
                SetBusy(false, _sysInfoUiApplied && done == "Сведения о компьютере ещё загружаются…" ? "Готово к работе" : done);
        }
    }

}

/// <summary>
/// Coordinates bounded-wait startup SysInfo loading with safe late arrival handling.
/// If SysInfo finishes after the startup timeout, delivers the result on the UI dispatcher
/// unless the window has been closed or superseded by a newer SysInfo instance.
/// </summary>
internal sealed class StartupSysInfoCoordinator<T> where T : class
{
    public enum InitialOutcome { Completed, TimedOut, Faulted }

    private int _disposed;
    private int _applied;
    private T? _current;

    public T? Current => Volatile.Read(ref _current);
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    internal Task? LateObservationTask { get; private set; }

    public void SetExternal(T value)
    {
        Volatile.Write(ref _current, value);
        Volatile.Write(ref _applied, 1);
    }

    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);

    public async Task<InitialOutcome> LoadAsync(
        Task<T> sysInfoTask,
        Func<CancellationToken, Task> delayFactory,
        Action<T> onInitial,
        Action<Action> postToUi,
        Action<T> onLate,
        Action<Exception>? onError = null,
        Action<Exception>? onLateError = null)
    {
        using var delayCts = new CancellationTokenSource();
        Task delayTask = delayFactory(delayCts.Token);
        Task completed = await Task.WhenAny(sysInfoTask, delayTask).ConfigureAwait(true);

        if (completed == sysInfoTask)
        {
            delayCts.Cancel();
            try
            {
                T result = await sysInfoTask.ConfigureAwait(true);
                if (IsDisposed) return InitialOutcome.Completed;
                Volatile.Write(ref _current, result);
                Volatile.Write(ref _applied, 1);
                onInitial(result);
                return InitialOutcome.Completed;
            }
            catch (Exception ex)
            {
                if (!IsDisposed) onError?.Invoke(ex);
                return InitialOutcome.Faulted;
            }
        }

        LateObservationTask = ObserveLateAsync(sysInfoTask, postToUi, onLate, onLateError);
        return InitialOutcome.TimedOut;
    }

    private async Task ObserveLateAsync(
        Task<T> sysInfoTask,
        Action<Action> postToUi,
        Action<T> onLate,
        Action<Exception>? onLateError)
    {
        try
        {
            T late = await sysInfoTask.ConfigureAwait(false);
            if (IsDisposed) return;

            SafePost(postToUi, () =>
            {
                if (IsDisposed) return;
                var existing = Volatile.Read(ref _current);
                if (existing != null && !ReferenceEquals(existing, late)) return;
                if (Interlocked.Exchange(ref _applied, 1) != 0) return;
                Volatile.Write(ref _current, late);
                onLate(late);
            });
        }
        catch (Exception ex)
        {
            if (IsDisposed || onLateError == null) return;
            SafePost(postToUi, () =>
            {
                if (!IsDisposed) onLateError(ex);
            });
        }
    }

    private static void SafePost(Action<Action> postToUi, Action work)
    {
        try { postToUi(work); }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { }
    }
}
