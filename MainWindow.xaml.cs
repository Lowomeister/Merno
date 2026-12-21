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
    private List<Tweak> _tweaks = Catalog.All();
    private readonly Dictionary<string, CheckBox> _tweakChecks = new();
    private readonly Dictionary<string, FrameworkElement> _tweakRows = new();
    private readonly Dictionary<string, FrameworkElement> _catHeaders = new();
    private readonly List<CleanTarget> _clean = Cleaner.Targets();
    private readonly Dictionary<string, CheckBox> _cleanChecks = new();
    private readonly Dictionary<string, TextBlock> _cleanSizes = new();
    private List<StartupItem> _startup = new();
    private string? _lastReport;
    private bool _busy, _ready;
    private System.Windows.Threading.DispatcherTimer? _cleanTotalTimer;
    private readonly List<Button> _actionButtons = new();
    private Storyboard? _spin, _pulse;
    private AppSettings _settings = new();
    private bool _appsBuilt;
    private bool _tweaksBuilt, _cleanBuilt, _systemBuilt, _startupBuilt;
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
    private bool _adminBannerDismissed;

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
         "Быстрые действия, очистка памяти (ОЗУ) и таймер выключения. В подменю есть «Быстрый доступ», «Откат изменений» и «Журнал»."),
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
    private int _genStore, _genMenu, _genUn, _genApps, _genRuntime, _genTweaks, _genFr;

    public MainWindow()
    {
        InitializeComponent();
        VerText.Text = App.Version;
        Title = $"Merno {App.Version}";
        Log.Written += OnLog;
        PageLog.IsVisibleChanged += (_, _) =>
        {
            _logVisible = PageLog.IsVisible;
            if (_logVisible && _logStale) Dispatcher.BeginInvoke(RefreshLogBox, System.Windows.Threading.DispatcherPriority.Background);
        };
        Apps.Progress += OnAppProgress;   // ход установки/обновления программ — в строку состояния (MainWindow.Apps.cs)
        FitToWorkArea();
        SourceInitialized += (_, _) =>
        {
            DarkTitleBar(this);
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            source?.AddHook(WndProcResizeHook);
        };
        _settings = AppSettings.Load();
        _settingsLoaded = true;
        _activeThemeId = _settings.Theme;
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

        // навигация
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
        StatusBar.MouseLeftButtonUp += (_, _) => OnStatusClick();
        BtnAppSearch.Click += (_, _) => Fire(SearchAppsAsync, "Поиск программ");
        InitMonitor();   // переключение «Драйверы» / «Обновления Windows»; монитор — в «Моём компьютере» (MainWindow.Monitor.cs)
        InitWinTab();    // «Обновления Windows» — MainWindow.WinUpdate.cs
        BtnDrvRefresh.Click += (_, _) => { if (!_busy && !_drvSearching) Fire(BuildDriversAsync, "Драйверы"); };
        InitMenu();   // MainWindow.Menu.cs
        InitGlobalSearch();   // «Поиск» по всей программе — MainWindow.SearchPage.cs
        InitInstallProgress();   // ход установки: карточка в «Программах» и строка внизу — MainWindow.InstallProgress.cs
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
        AboutText.Text = $"Merno {App.Version}";
        Elevation.IsBusyCheck = () => HasPendingOrActiveTasks;
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(AdminBadge, true);
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(BtnSettingsAdminToggle, true);
        AdminBadge.Click += (_, _) => ToggleAdminMode();
        AdminBannerClose.Click += (_, _) =>
        {
            _adminBannerDismissed = true;
            AdminBanner.Visibility = Visibility.Collapsed;
        };
        BtnSettingsAdminToggle.Click += (_, _) => ToggleAdminMode();
        SyncAdminModeUi();
        BuildLook();   // «Внешний вид» — после загрузки настроек, чтобы отметить выбранную тему
        SetSide(true, false);   // при каждом запуске меню развёрнуто; свернуть можно стрелкой на время работы
        InitUiScale(); Loaded += (_, _) => ApplyUiScale(resize: false);
        InitNetLimit();   // «Ограничить скорость скачивания» — MainWindow.NetLimit.cs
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

        _actionButtons.AddRange(new[] { BtnCheck, BtnGo, BtnApply, BtnStartApply, BtnMenuApply, BtnClean, BtnScan, BtnRollback, BtnStartRefresh,
                                        BtnRuntimeAll, BtnMenuJunk, BtnMenuReset, BtnMenuExplorer, BtnAppSearch, BtnDrvRefresh, BtnWinRefresh, BtnStartAdd, BtnUnRefresh });
        SetOwn(BtnRuntimeAll, false);   // доступны после проверки

        BtnCheck.Click += (_, _) => Fire(CheckAsync, "Проверка");
        InitHubs();     // H2 5-Hub header & Concept 3 HubSubNav (MainWindow.Hubs.cs)
        InitNavFit();   // адаптивная ширина шапки и HubSubNav (MainWindow.NavFit.cs)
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

        InitTweaks(); InitClean();   // MainWindow.Tweaks.cs, MainWindow.Clean.cs

        BtnStartRefresh.Click += (_, _) => BuildStartup();
        InitStartup();   // MainWindow.Startup.cs
        BuildFaq(); BuildQuick();
        BtnUnRefresh.Click += (_, _) => Fire(BuildUninstallAsync, "Удаление программ");
        // новые части — каждая в своём partial-файле
        InitFirstRun(); InitTransfer();
        InitHomeCommand(); // MainWindow.HomeCommand.cs
        InitWhatsNew();   // MainWindow.WhatsNew.cs
        InitUpdate();     // MainWindow.Update.cs
        InitSorting();    // MainWindow.Builtin.cs
        InitAbout();      // MainWindow.About.cs
        if (ShotDir == null) InitTray();       // MainWindow.Tray.cs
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

        BtnRollback.Click += (_, _) => Fire(RollbackAsync, "Откат");
        BtnSysRestore.Click += (_, _) => Sh.Open(Sh.Sys32("rstrui.exe"));
        BtnOpenLogs.Click += (_, _) => Sh.Open(Log.LogDir);

        BuildHelp();
        BuildTools();
        InitToolsPage();   // MainWindow.Tools.cs: таймер выключения и быстрые системные утилиты
        InitTaskMgrPage(); // MainWindow.TaskMgr.cs: процессы и службы Windows (для опытных)
        // боковые переходы страниц на каркасе PageShell
        BtnToolsRollback.Click += (_, _) => NavRollback.IsChecked = true;
        BtnToolsContact.Click += (_, _) => NavContact.IsChecked = true;
        BtnQuickEdit.Click += (_, _) => EditQuick();
        InitQuickAdd();   // карточка «Добавить своё» — MainWindow.Quick.cs
        QuickSearch.TextChanged += (_, _) => BuildQuickAdv();   // поиск в «Быстром доступе» — MainWindow.Quick.cs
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
        catch { }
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
        catch (Exception ex) { Log.Warn($"{what}: {ex.Message}"); Log.Skip(ex.ToString()); }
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
    private void SetOwn(Button b, bool on) { _own[b] = on; b.IsEnabled = on && !_busy; }

    private bool _sysTempsBuilt;
    private readonly List<string> _history = new();
    /// <summary>Куда идти по «Вперёд»: разделы, из которых вернулись «Назад». Обычный переход очищает.</summary>
    private readonly List<string> _forward = new();
    private bool _goingBack, _goingForward;

    private static readonly string[] PageOrder = { "PageHome", "PageSystem", "PageFirstRun", "PageClean", "PageStartup", "PageApps", "PageAppUpdates", "PageUninstall", "PageStore", "PageRuntime", "PageDrivers", "PageTools", "PageTaskMgr", "PageTweaks", "PageMenu", "PageQuick", "PageHelp", "PageSettings", "PageRollback", "PageLog", "PageSearch" };

    /// <summary>Имя открытого раздела в том же виде, что в истории («Windows» — «Обновления Windows»).</summary>
    private string? CurrentPageName()
    {
        foreach (var n in PageOrder)
            if (FindName(n) is FrameworkElement p && p.Visibility == Visibility.Visible)
                return p == PageDrivers && DrvTabWin.IsChecked == true ? "Windows" : n;
        return null;
    }

    private void UpdateNavButtons()
    {
        BtnBack.IsEnabled = _history.Count > 0;
        BtnForward.IsEnabled = _forward.Count > 0;
    }

    private void GoBack()
    {
        if (_history.Count == 0) return;
        var name = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        if (CurrentPageName() is string cur) { _forward.Add(cur); if (_forward.Count > 30) _forward.RemoveAt(0); }
        _goingBack = true;
        try { ShowPageByName(name); }
        finally { _goingBack = false; }
        UpdateNavButtons();
    }

    private void GoForward()
    {
        if (_forward.Count == 0) return;
        var name = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        _goingForward = true;   // текущий раздел уходит в историю «Назад», а список «Вперёд» не очищается
        try { ShowPageByName(name); }
        finally { _goingForward = false; }
        UpdateNavButtons();
    }

    private void ShowPage(FrameworkElement page)
    {
        if (page == PageStore)
        {
            UnViewBuiltin.IsChecked = true;
            page = PageUninstall;
        }
        var pages = new FrameworkElement[] { PageHome, PageSystem, PageFirstRun, PageClean, PageStartup, PageApps, PageAppUpdates, PageUninstall, PageStore, PageRuntime, PageDrivers, PageTools, PageTaskMgr, PageTweaks, PageMenu, PageQuick, PageHelp, PageSettings, PageRollback, PageLog, PageSearch };
        int from = Array.FindIndex(pages, p => p.Visibility == Visibility.Visible), to = Array.IndexOf(pages, page);
        // история для «Назад»
        if (from >= 0 && from != to && !_goingBack)
        {
            _history.Add(pages[from] == PageDrivers && DrvTabWin.IsChecked == true ? "Windows" : pages[from].Name);
            if (_history.Count > 30) _history.RemoveAt(0);
            if (!_goingForward && !_goingBack) _forward.Clear();   // новый переход — «Вперёд» больше некуда
        }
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
        if (page == PageStore) ApWWin.IsChecked = true;
        if (page == PageRollback) BuildBackups();
        if ((page == PageApps || page == PageAppUpdates) && !_appsBuilt) Fire(BuildAppsAsync, "Программы");
        if (page == PageRuntime && !_runtimeBuilt) Fire(BuildRuntimeAsync, "Компоненты");
        if (page == PageStore) Fire(BuildStoreAsync, "Приложения Windows");
        if (page == PageMenu && _menuItems.Count == 0) Fire(BuildMenuAsync, "Контекстное меню");
        if (page == PageTweaks && !_tweaksBuilt) Fire(EnsureTweaksBuiltAsync, "Настройки Windows");
        if (page == PageClean) { EnsureCleanBuilt(); OnCleanShown(); }   // MainWindow.Clean.cs: пересортировка и подсчёт размера в фоне
        if (page == PageDrivers)
        {
            if (DrvTabWin.IsChecked == true) Fire(BuildWinTabAsync, "Windows");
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

    private bool HasActiveTasks => _busy || _qRunning || _winInstalling || _externalJobActive;

    private void SyncAdminModeUi()
    {
        AdminBadge.Visibility = App.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
        AdminBanner.Visibility = App.ModeSwitched && !_adminBannerDismissed ? Visibility.Visible : Visibility.Collapsed;
        if (App.IsAdmin)
        {
            AdminBannerText.Text = "Merno перезапущен в режиме администратора";
            BtnSettingsAdminToggle.Content = "Выйти из режима администратора";
            SetAdminSub.Text = "Merno сейчас запущен с правами администратора. Вы можете вернуться в обычный режим.";
        }
        else
        {
            AdminBannerText.Text = "Merno перезапущен в обычном режиме";
            BtnSettingsAdminToggle.Content = "Войти в режим администратора";
            SetAdminSub.Text = "Merno сейчас работает в обычном режиме. Права администратора можно включить здесь или по кнопке справа.";
        }
        UpdateAdminLoginEnabled();
    }

    private void ToggleAdminMode()
    {
        if (HasPendingOrActiveTasks)
        {
            SetStatus("Сначала дождитесь завершения текущих и отложенных задач");
            return;
        }
        if (App.IsAdmin)
        {
            if (Ask("Перезапустить Merno в обычном режиме (без прав администратора)?",
                    "Режим администратора", MessageBoxImage.Question, "Выйти из режима администратора", "Отмена"))
                Elevation.RestartAsUser();
        }
        else
        {
            if (Ask("Перезапустить Merno с правами администратора?",
                    "Режим администратора", MessageBoxImage.Question, "Войти в режим администратора", "Отмена"))
                Elevation.RestartAsAdmin();
        }
    }

    private void UpdateAdminLoginEnabled()
    {
        bool blocked = HasPendingOrActiveTasks;
        string? blockedTip = blocked ? "Сначала дождитесь завершения текущих и отложенных задач" : null;
        if (AdminBadge != null)
        {
            AdminBadge.IsEnabled = !blocked;
            AdminBadge.ToolTip = blockedTip ?? "Merno работает от имени администратора. Нажмите, чтобы вернуться в обычный режим";
        }
        if (BtnSettingsAdminToggle != null)
        {
            BtnSettingsAdminToggle.IsEnabled = !blocked;
            BtnSettingsAdminToggle.ToolTip = blockedTip;
        }
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        _busyText = busy ? (status ?? "") : "";
        bool locked = busy || _externalJobActive;
        // Keep action buttons clickable so new requests can be queued instead of blocked.
        foreach (var b in _actionButtons) b.IsEnabled = !_own.TryGetValue(b, out var own) || own;
        UpdateAdminLoginEnabled();
        BusyIcon.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        StatusDot.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;   // пока работаем — крутится значок, кружок прячем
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
            _pulse.Begin();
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
        var line = FirstSentence(text);
        if (string.IsNullOrWhiteSpace(line)) { ShowIdle(); return; }
        if (detectError && IsErrorText(line)) { SetError(line); return; }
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
    private async Task<bool> Busy(string status, Action work, bool adminRequired = true)
    {
        if (_busy || _externalJobActive) { SetStatus("Дождитесь завершения текущей операции"); return false; }
        if (adminRequired && !App.IsAdmin) { Elevation.Ensure(status.TrimEnd('…', ':')); return false; }
        SetBusy(true, status);
        Exception? error = null;
        try { await Task.Run(work); }
        catch (Exception ex) { error = ex; Log.Warn("Ошибка: " + ex.Message); Log.Skip(ex.ToString()); }
        finally { SetBusy(false); }
        // ошибка — не «Готово»: false, и вызывающий не покажет итог успеха (откат, оптимизация, мастер)
        if (error != null) { Warn(ForPerson(error, "Не получилось.") + "\n\nПодробности: «Настройки» → «Журнал»."); return false; }
        return true;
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

    private async Task EnsureTweaksBuiltAsync()
    {
        if (_tweaksBuilt) return;
        _tweaksBuilt = true;
        if (_appxInitTask != null)
        {
            try { await _appxInitTask; } catch { }
        }
        await BuildTweaksAsync();
        UpdatePlan();
    }

    private Task<SysInfo>? _sysTask;

    private Task<SysInfo> GetOrStartSysInfoTask()
    {
        if (_sysTask == null || _sysTask.IsFaulted || _sysTask.IsCanceled)
            _sysTask = Task.Run(SysInfo.Collect);
        return _sysTask;
    }

    private void ApplySysInfo(SysInfo s)
    {
        _ctx.S = s;
        HomeSys.Text = s.OneLine() + "  •  " + System.Text.RegularExpressions.Regex.Replace(s.OS ?? "", @"\s*\(сборка.*\)", "").Trim();
        if (s.IsVM) Log.Warn("Обнаружена виртуальная машина. Часть настроек недоступна");
    }

    private async Task InitAsync()
    {
        SetBusy(true, "Смотрю, что у вас за компьютер…");
        UpdateSplashStatus("Собираю сведения о системе…");
        string done = "Готово к работе";
        try
        {
            Log.Skip($"Merno {App.Version} запущен. Журнал: {Log.LogFile}");
            BtnGo.Style = (Style)FindResource("Big");
            SetMark(1, 1); SetMark(2, 0); SetMark(3, 0);

            // Параллельный сбор независимых данных: железо/реестр, список Appx и проверка «Осталось доделать»
            var sysTask = GetOrStartSysInfoTask();
            _appxInitTask = Task.Run(() =>
            {
                try { _ctx.RefreshAppx(); }
                catch (Exception ex) { Log.Skip("Appx: " + ex.Message); }
            });
            var pendingTask = RefreshPendingAsync();

            try
            {
                var completed = await Task.WhenAny(sysTask, Task.Delay(TimeSpan.FromSeconds(12)));
                if (completed == sysTask) ApplySysInfo(await sysTask);
                else
                {
                    _ = sysTask.ContinueWith(t =>
                    {
                        if (t.IsFaulted) { _ = t.Exception; return; }
                        if (t.IsCompletedSuccessfully)
                            Dispatcher.BeginInvoke(() => { if (_ctx.S == null) ApplySysInfo(t.Result); });
                    });
                    Log.Warn("Сведения о компьютере собираются слишком долго; продолжаю запуск.");
                    done = "Сведения о компьютере ещё загружаются…";
                }
            }
            catch (Exception ex) { Log.Warn("Сведения о компьютере: " + ex.Message); Log.Skip(ex.ToString()); done = "Не получилось узнать сведения о компьютере. Нажмите «Проверить»."; }

            UpdateSplashStatus("Готовлю главную страницу…");
            BuildHwTags();
            UpdateIssueHealth();
            UpdateHomeState();
            BuildHomeRecent();
            await pendingTask;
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

            // Фоновый прогрев «Настроек Windows» после первого показа Главной (для UpdatePlan и быстрого открытия раздела)
            _ = Dispatcher.BeginInvoke(() => Fire(EnsureTweaksBuiltAsync, "Настройки Windows"), System.Windows.Threading.DispatcherPriority.Background);
        }
        finally
        {
            DismissStartupSplash();
            SetBusy(false, done);
        }
    }

    // ================================================================== ГЛАВНАЯ



    private static string Plural(int n, string one, string few, string many)
    {
        n = Math.Abs(n) % 100; int n1 = n % 10;
        if (n > 10 && n < 20) return many;
        if (n1 > 1 && n1 < 5) return few;
        return n1 == 1 ? one : many;
    }

    // ---------- полезные программы ----------
    private bool _wingetOk;
    private StackPanel? _searchBox;



    // ---------- системные компоненты ----------






    /// <summary>«Драйвер под игры»: рекомендуемый свежий; в расширенном режиме ещё старый 566.36 (Drivers.GameDrivers).</summary>








    private System.Windows.Documents.Adorner? _hintAdorner;
    private System.Windows.Threading.DispatcherTimer? _hintTimer;
    private bool _hintMouseHooked;

    /// <summary>Подсказка не висит вечно: уходит через N секунд или по любому щелчку в окне (кроме самой подсказки).
    /// Закрывать её кнопкой не нужно.</summary>
    private void StartHintTimer(int seconds)
    {
        _hintTimer ??= new System.Windows.Threading.DispatcherTimer();
        _hintTimer.Stop();
        _hintTimer.Interval = TimeSpan.FromSeconds(seconds);
        _hintTimer.Tick -= HintTimerTick; _hintTimer.Tick += HintTimerTick;
        _hintTimer.Start();
        if (!_hintMouseHooked)
        {
            _hintMouseHooked = true;
            PreviewMouseDown += (_, e) =>
            {
                if (FeatureHint.Visibility != Visibility.Visible) return;
                if (FeatureHint.IsMouseOver) return;   // щелчок по самой подсказке (её кнопкам) — пусть кнопки отработают
                ClearHint();   // щелчок не перехватываем — он идёт туда, куда нажали
            };
        }
    }
    private void HintTimerTick(object? s, EventArgs e) { _hintTimer?.Stop(); ClearHint(); }

    /// <summary>Убирает рамку и подсказку. Вызывается при переходе в другой раздел, закрытии и Esc.</summary>
    private void ClearHint()
    {
        try
        {
            if (_hintAdorner != null)
            {
                var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(_hintAdorner.AdornedElement);
                layer?.Remove(_hintAdorner);
            }
        }
        catch { }
        _hintAdorner = null;
        _hintTimer?.Stop();
        _pendingReminder = false;
        if (FeatureHint != null) FeatureHint.Visibility = Visibility.Collapsed;
        if (FeatureHintGo != null) FeatureHintGo.Visibility = Visibility.Collapsed;
    }

    private sealed class HintAdorner : System.Windows.Documents.Adorner
    {
        private readonly Pen _pen;
        private readonly Brush _glow;
        public HintAdorner(UIElement el, Brush accent) : base(el)
        {
            IsHitTestVisible = false;
            _pen = new Pen(accent, 2); _pen.Freeze();
            var c = accent is SolidColorBrush sb ? sb.Color : Colors.Teal;
            _glow = new SolidColorBrush(Color.FromArgb(0x30, c.R, c.G, c.B)); _glow.Freeze();
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = c, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.9 };
        }
        protected override void OnRender(DrawingContext dc)
        {
            var r = new Rect(AdornedElement.RenderSize); r.Inflate(3, 3);
            dc.DrawRoundedRectangle(_glow, _pen, r, 8, 8);
        }
    }

    /// <summary>Подтверждение перед включением расширенного режима. true — пользователь согласился.</summary>
    private bool ConfirmAdvanced()
    {
        return MernoDialog(
            "В расширенном режиме появятся разделы:\n" +
            "• «Настройки Windows» — ручное изменение параметров системы и интерфейса.\n" +
            "• «Контекстное меню» — скрытие неиспользуемых пунктов в меню правой кнопки мыши.\n" +
            "• «Процессы и службы», а также расширенные вкладки драйверов — для опытных пользователей.\n\n" +
            "Большинство изменений можно вернуть в разделе «Откат изменений». Настройки, которые снижают защиту или удаляют встроенные приложения, отмечены отдельным предупреждением.",
            "Расширенный режим", "Включить", "Отмена", true);
    }

    /// <summary>Меню показано раскрытым (в узком окне оно сворачивается само, выбор пользователя не меняется).</summary>
    private bool _sideShown = true;
    private const double AutoCollapseBelow = 1000;

    private void AutoSide() => UpdateNavFit();
    private void ApplySide(bool open, bool animate) => UpdateNavFit();

    private void SetSide(bool open, bool save)
    {
        _settings.SideOpen = open;
        if (SetSideOpen.IsChecked != open) SetSideOpen.IsChecked = open;
        if (save) _settings.Save();
        UpdateNavFit();
    }

    private void SetAdvancedMode(bool on, bool save = true)
    {
        _settings.Advanced = on;
        if (SetAdvanced.IsChecked != on) SetAdvanced.IsChecked = on;
        if (!on && (NavTweaks.IsChecked == true || NavMenu.IsChecked == true)) NavHome.IsChecked = true;
        if (!on && (PageTweaks.Visibility == Visibility.Visible || PageMenu.Visibility == Visibility.Visible || PageTaskMgr.Visibility == Visibility.Visible))
            ShowPage(PageHome);
        OnAdvancedModeChangedForRamAutoClean();
        UpdateNavFit();
        if (save) _settings.Save();
    }

    private void StartTour(int startStep = 0)
    {
        _tourPendingAfterSplash = false;
        _tourStep = Math.Clamp(startStep, 0, TourSteps.Length - 1);
        _tourResultPhase = false;
        _tourWaitingForCheck = false;
        _tourCheckSawBusy = false;
        _tourSkipConfirming = false;
        TourSkipConfirm.Visibility = Visibility.Collapsed;
        TourFooter.Visibility = Visibility.Visible;
        TourWaitText.Visibility = Visibility.Collapsed;
        Tour.Visibility = Visibility.Visible;
        UpdateHomeTourResume();
        LayoutUpdated -= TourFollow;
        LayoutUpdated += TourFollow;
        EnsureTourWatchTimer();
        Dispatcher.BeginInvoke(new Action(ShowTourStep), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void EnsureTourWatchTimer()
    {
        if (_tourWatchTimer != null)
        {
            _tourWatchTimer.Start();
            return;
        }
        _tourWatchTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _tourWatchTimer.Tick += (_, _) => CheckTourActionCompletion();
        _tourWatchTimer.Start();
    }

    private void StopTourWatchTimer()
    {
        _tourWatchTimer?.Stop();
    }

    private FrameworkElement? FindRollbackSubNavButton()
    {
        if (HubSubNavList == null) return null;
        foreach (UIElement child in HubSubNavList.Children)
        {
            if (child is RadioButton rb && rb.Content is TextBlock tb && tb.Text == "Откат изменений")
                return rb;
        }
        return null;
    }

    private FrameworkElement TourActionTarget() => _tourStep switch
    {
        0 => BtnCheck,
        1 => HomeTabFirst,
        2 => HubApps,
        3 => HubTools,
        4 => NavSearch,
        5 => FindRollbackSubNavButton() ?? HubTools,
        _ => BtnCheck
    };

    private FrameworkElement TourResultTarget() => _tourStep switch
    {
        0 => CheckResults.Visibility == Visibility.Visible
            ? CheckResults
            : (FindName("HomeTipsInline") as FrameworkElement is { Visibility: Visibility.Visible } inline ? inline : HomeStateText),
        1 => FirstRunTopHost.ActualHeight > 10 ? FirstRunTopHost : PageFirstRun,
        2 => AppsList.ActualHeight > 10 ? AppsList : PageApps,
        3 => ToolList.ActualHeight > 10 ? ToolList : PageTools,
        4 => GlobalSearch,
        5 => BtnRollback,
        _ => PageHome
    };

    private FrameworkElement TourTarget() => _tourResultPhase ? TourResultTarget() : TourActionTarget();

    private void PrepareTourActionPage()
    {
        switch (_tourStep)
        {
            case 0:
            case 1:
                HomeTabOpt.IsChecked = true;
                NavHome.IsChecked = true;
                ShowPage(PageHome);
                PageHome.ScrollToTop();
                break;
            case 2:
            case 3:
            case 4:
                break;
            case 5:
                if (PageTools.Visibility != Visibility.Visible) ShowPage(PageTools);
                break;
        }
    }

    private int _tourToken;

    private void BringTourTargetIntoView()
    {
        try
        {
            var t = TourTarget();
            if (t.IsDescendantOf(SideBar) || t.IsDescendantOf(HubSubNav)) return;
            for (DependencyObject p = VisualTreeHelper.GetParent(t); p != null; p = VisualTreeHelper.GetParent(p))
            {
                if (p is not ScrollViewer sv) continue;
                var top = t.TransformToAncestor(sv).Transform(new Point(0, 0)).Y;
                if (top < 0 || top + Math.Min(t.ActualHeight, sv.ViewportHeight) > sv.ViewportHeight)
                    sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset + top - 12));
                break;
            }
        }
        catch { }
    }

    private Rect _tourLast;
    private bool _tourMovePending;
    private void TourFollow(object? sender, EventArgs e)
    {
        if (Tour.Visibility != Visibility.Visible || _tourMovePending || _tourStep < 0 || _tourStep >= TourSteps.Length) return;
        Rect now;
        try { var t = TourTarget(); now = t.TransformToVisual(Tour).TransformBounds(new Rect(0, 0, t.ActualWidth, t.ActualHeight)); }
        catch { return; }
        if (Math.Abs(now.X - _tourLast.X) < 1 && Math.Abs(now.Y - _tourLast.Y) < 1 && Math.Abs(now.Width - _tourLast.Width) < 1 && Math.Abs(now.Height - _tourLast.Height) < 1) return;
        _tourMovePending = true;
        Dispatcher.BeginInvoke(() => { _tourMovePending = false; if (Tour.Visibility == Visibility.Visible) ShowTour(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private async void ShowTourStep()
    {
        int token = ++_tourToken;
        _tourResultPhase = false;
        _tourWaitingForCheck = false;
        _tourCheckSawBusy = false;
        _tourSkipConfirming = false;
        TourSkipConfirm.Visibility = Visibility.Collapsed;
        TourFooter.Visibility = Visibility.Visible;
        TourNext.Visibility = Visibility.Collapsed;
        TourWaitText.Visibility = Visibility.Collapsed;

        PrepareTourActionPage();
        await Dispatcher.InvokeAsync(BringTourTargetIntoView, System.Windows.Threading.DispatcherPriority.Loaded);
        if (token != _tourToken || Tour.Visibility != Visibility.Visible) return;
        await Task.Delay(180);
        if (token != _tourToken || Tour.Visibility != Visibility.Visible) return;
        ShowTour();
    }

    private void CheckTourActionCompletion()
    {
        if (Tour.Visibility != Visibility.Visible || _tourResultPhase || _tourSkipConfirming) return;
        switch (_tourStep)
        {
            case 0:
                if (!_tourWaitingForCheck)
                {
                    if (_busy)
                    {
                        _tourWaitingForCheck = true;
                        _tourCheckSawBusy = true;
                        TourWaitText.Visibility = Visibility.Visible;
                    }
                }
                else
                {
                    if (_busy) _tourCheckSawBusy = true;
                    else if (_tourCheckSawBusy) EnterTourResultPhase();
                }
                break;
            case 1:
                if (PageFirstRun.Visibility == Visibility.Visible) EnterTourResultPhase();
                break;
            case 2:
                if (PageApps.Visibility == Visibility.Visible) EnterTourResultPhase();
                break;
            case 3:
                if (PageTools.Visibility == Visibility.Visible) EnterTourResultPhase();
                break;
            case 4:
                if (PageSearch.Visibility == Visibility.Visible) EnterTourResultPhase();
                break;
            case 5:
                if (PageRollback.Visibility == Visibility.Visible) EnterTourResultPhase();
                break;
        }
    }

    private async void EnterTourResultPhase()
    {
        if (_tourResultPhase || Tour.Visibility != Visibility.Visible) return;
        int token = ++_tourToken;
        _tourResultPhase = true;
        _tourWaitingForCheck = false;
        TourWaitText.Visibility = Visibility.Collapsed;
        TourNext.Content = _tourStep == TourSteps.Length - 1 ? "Готово" : "Дальше";
        TourNext.Visibility = Visibility.Visible;
        TourNext.IsEnabled = true;

        await Task.Delay(260);
        if (token != _tourToken || Tour.Visibility != Visibility.Visible) return;
        await Dispatcher.InvokeAsync(BringTourTargetIntoView, System.Windows.Threading.DispatcherPriority.Loaded);
        if (token != _tourToken || Tour.Visibility != Visibility.Visible) return;
        ShowTour();
        TourNext.Focus();
    }

    private string CurrentTourBodyText()
    {
        var (_, actionText, resultText) = TourSteps[_tourStep];
        if (!_tourResultPhase) return actionText;
        if (_tourStep == 0)
        {
            int count = CheckResults.Visibility == Visibility.Visible
                ? Math.Max(0, CheckResults.Children.OfType<DockPanel>().Count() - 1)
                : 0;
            if (count == 0)
                count = AdvicePolicy.VisibleIssues(_settings, _ctx.S?.Issues ?? new()).Count();
            if (count > 0)
                return $"Нашли {count} {Plural(count, "совет", "совета", "советов")}. Ничего не изменилось без вашего согласия.";
            return "Среди доступных проверок проблем не обнаружено. Ничего не изменилось без вашего согласия.";
        }
        return resultText;
    }

    /// <summary>Darkens the window except the cutout over the current target, keeping clicks pass-through inside the hole.</summary>
    private void ShowTour()
    {
        if (_tourStep < 0 || _tourStep >= TourSteps.Length) return;
        var (title, _, _) = TourSteps[_tourStep];
        TourStep.Text = $"ШАГ {_tourStep + 1} ИЗ {TourSteps.Length}";
        TourTitle.Text = title;
        TourText.Text = CurrentTourBodyText();
        TourNext.Content = _tourStep == TourSteps.Length - 1 ? "Готово" : "Дальше";
        TourNext.Visibility = _tourResultPhase && !_tourSkipConfirming ? Visibility.Visible : Visibility.Collapsed;

        double trackW = TourTrack.ActualWidth > 0 ? TourTrack.ActualWidth : 180;
        double progress = (_tourStep + (_tourResultPhase ? 1.0 : 0.35)) / TourSteps.Length;
        double targetFill = Math.Max(8, Math.Min(trackW, trackW * progress));
        bool animateTour = _settings.SmoothAnimations && string.IsNullOrEmpty(ShotDir);
        if (animateTour && !double.IsNaN(TourFill.Width) && TourFill.Width > 0)
            TourFill.BeginAnimation(WidthProperty, new System.Windows.Media.Animation.DoubleAnimation(targetFill, TimeSpan.FromMilliseconds(220)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
        else
            TourFill.Width = targetFill;

        UpdateLayout();
        double W = Tour.ActualWidth, H = Tour.ActualHeight;
        var t = TourTarget();
        Rect r;
        try { r = t.TransformToVisual(Tour).TransformBounds(new Rect(0, 0, t.ActualWidth, t.ActualHeight)); }
        catch { r = new Rect(W / 2, H / 2, 0, 0); }
        _tourLast = r;

        bool inTopBar = t != SideBar && t.IsDescendantOf(SideBar);
        bool inSubNav = HubSubNav.Visibility == Visibility.Visible && t != HubSubNav && t.IsDescendantOf(HubSubNav);
        Rect topRect = default, subRect = default;
        if (inTopBar)
        {
            topRect = SideBar.TransformToVisual(Tour).TransformBounds(new Rect(0, 0, SideBar.ActualWidth, SideBar.ActualHeight));
            r.Intersect(topRect);
            if (r.IsEmpty) r = topRect;
        }
        else if (inSubNav)
        {
            subRect = HubSubNav.TransformToVisual(Tour).TransformBounds(new Rect(0, 0, HubSubNav.ActualWidth, HubSubNav.ActualHeight));
            r.Intersect(subRect);
            if (r.IsEmpty) r = subRect;
        }
        r.Inflate(6, inTopBar ? 4 : 6);
        r.Intersect(new Rect(0, 0, W, H));
        if (r.IsEmpty) r = new Rect(W / 2, H / 2, 0, 0);

        TourShade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, W, H)), new RectangleGeometry(r, 10, 10));
        bool hadRingPos = !double.IsNaN(Canvas.GetLeft(TourRing)) && !double.IsNaN(Canvas.GetTop(TourRing));
        if (animateTour && hadRingPos)
        {
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(220);
            TourRing.BeginAnimation(Canvas.LeftProperty, new System.Windows.Media.Animation.DoubleAnimation(r.X, dur) { EasingFunction = ease });
            TourRing.BeginAnimation(Canvas.TopProperty, new System.Windows.Media.Animation.DoubleAnimation(r.Y, dur) { EasingFunction = ease });
            TourRing.BeginAnimation(WidthProperty, new System.Windows.Media.Animation.DoubleAnimation(r.Width, dur) { EasingFunction = ease });
            TourRing.BeginAnimation(HeightProperty, new System.Windows.Media.Animation.DoubleAnimation(r.Height, dur) { EasingFunction = ease });
        }
        else
        {
            TourRing.BeginAnimation(Canvas.LeftProperty, null);
            TourRing.BeginAnimation(Canvas.TopProperty, null);
            TourRing.BeginAnimation(WidthProperty, null);
            TourRing.BeginAnimation(HeightProperty, null);
            Canvas.SetLeft(TourRing, r.X); Canvas.SetTop(TourRing, r.Y); TourRing.Width = r.Width; TourRing.Height = r.Height;
        }

        const double cw = 380;
        TourCard.Measure(new Size(cw, double.PositiveInfinity));
        double ch = TourCard.DesiredSize.Height, x, y;
        TourArrow.Visibility = Visibility.Collapsed;
        if (inTopBar)
        {
            double cx = r.X + r.Width / 2;
            x = Math.Min(Math.Max(16, cx - cw / 2), W - cw - 16);
            y = Math.Min(topRect.Bottom + 18, H - ch - 16);
            TourArrow.Data = Geometry.Parse("M 0,10 L 9,0 L 18,10 Z");
            Canvas.SetLeft(TourArrow, Math.Min(Math.Max(cx - 9, x + 14), x + cw - 32));
            Canvas.SetTop(TourArrow, y - 9);
            TourArrow.Visibility = Visibility.Visible;
        }
        else if (inSubNav)
        {
            double cy = r.Y + r.Height / 2;
            x = subRect.Right + 18;
            y = Math.Min(Math.Max(16, cy - 40), H - ch - 16);
            TourArrow.Data = Geometry.Parse("M 10,0 L 0,9 L 10,18 Z");
            Canvas.SetLeft(TourArrow, x - 9);
            Canvas.SetTop(TourArrow, Math.Min(Math.Max(cy - 9, y + 14), y + ch - 32));
            TourArrow.Visibility = Visibility.Visible;
        }
        else if (r.Right + 24 + cw < W) { x = r.Right + 24; y = Math.Min(Math.Max(16, r.Y), H - ch - 16); }
        else if (r.Left - 24 - cw > 0) { x = r.Left - 24 - cw; y = Math.Min(Math.Max(16, r.Y), H - ch - 16); }
        else if (r.Bottom + 24 + ch < H) { x = Math.Min(Math.Max(16, r.Right - cw), W - cw - 16); y = r.Bottom + 24; }
        else if (r.Y - 24 - ch > 0) { x = Math.Min(Math.Max(16, r.Right - cw), W - cw - 16); y = r.Y - 24 - ch; }
        else { x = (W - cw) / 2; y = Math.Max(16, r.Y + Math.Min(120, r.Height / 3)); }
        bool hadCardPos = !double.IsNaN(Canvas.GetLeft(TourCard)) && !double.IsNaN(Canvas.GetTop(TourCard));
        if (animateTour && hadCardPos)
        {
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(220);
            TourCard.BeginAnimation(Canvas.LeftProperty, new System.Windows.Media.Animation.DoubleAnimation(x, dur) { EasingFunction = ease });
            TourCard.BeginAnimation(Canvas.TopProperty, new System.Windows.Media.Animation.DoubleAnimation(y, dur) { EasingFunction = ease });
            TourCard.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.75, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        }
        else
        {
            TourCard.BeginAnimation(Canvas.LeftProperty, null);
            TourCard.BeginAnimation(Canvas.TopProperty, null);
            TourCard.BeginAnimation(OpacityProperty, null);
            Canvas.SetLeft(TourCard, x); Canvas.SetTop(TourCard, y);
        }
    }

    private void ShowTourSkipConfirm()
    {
        if (Tour.Visibility != Visibility.Visible) return;
        _tourSkipConfirming = true;
        int left = Math.Max(1, TourSteps.Length - _tourStep);
        int secs = Math.Max(15, left * 8);
        TourSkipConfirmText.Text = $"Осталось {left} {Plural(left, "шаг", "шага", "шагов")}, это ~{secs} секунд";
        TourFooter.Visibility = Visibility.Collapsed;
        TourSkipConfirm.Visibility = Visibility.Visible;
        ShowTour();
        TourResumeBtn.Focus();
    }

    private void HideTourSkipConfirm()
    {
        _tourSkipConfirming = false;
        TourSkipConfirm.Visibility = Visibility.Collapsed;
        TourFooter.Visibility = Visibility.Visible;
        ShowTour();
    }

    private void NextTour()
    {
        if (++_tourStep >= TourSteps.Length) EndTour(skipped: false);
        else ShowTourStep();
    }

    private void EndTour(bool skipped)
    {
        _tourToken++;
        _tourSkipConfirming = false;
        _tourWaitingForCheck = false;
        StopTourWatchTimer();
        LayoutUpdated -= TourFollow;
        Tour.Visibility = Visibility.Collapsed;

        _settings.Onboarded = true;
        if (skipped)
        {
            _settings.TourResumeStep = Math.Clamp(_tourStep, 0, TourSteps.Length - 1);
            _settings.TourResumeDismissed = false;
        }
        else
        {
            _settings.TourResumeStep = -1;
            _settings.TourResumeDismissed = false;
        }
        _settings.Save();

        var start = HomeStart();
        if (start == PageHome) HomeTabOpt.IsChecked = true;
        NavHome.IsChecked = true;
        ShowPage(start);
        UpdateHomeTourResume();
        HelpLine.Visibility = Visibility.Collapsed;
    }

    private void UpdateHomeTourResume()
    {
        if (FindName("HomeTourResume") is not Border host) return;
        bool show = _settings.TourResumeStep >= 0
                    && _settings.TourResumeStep < TourSteps.Length
                    && !_settings.TourResumeDismissed
                    && Tour.Visibility != Visibility.Visible;
        if (!show)
        {
            host.Visibility = Visibility.Collapsed;
            return;
        }

        int stepNum = _settings.TourResumeStep + 1;
        var row = new DockPanel { LastChildFill = true };
        var closeBtn = new Button
        {
            Content = "\uE711",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 11,
            Style = (Style)FindResource("Ghost"),
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Скрыть"
        };
        closeBtn.Click += (_, _) =>
        {
            _settings.TourResumeDismissed = true;
            _settings.Save();
            host.Visibility = Visibility.Collapsed;
        };
        DockPanel.SetDock(closeBtn, Dock.Right);
        row.Children.Add(closeBtn);

        var resumeBtn = new Button
        {
            Content = "Продолжить",
            Style = (Style)FindResource("Outline"),
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        int resumeStep = _settings.TourResumeStep;
        resumeBtn.Click += (_, _) => StartTour(resumeStep);
        DockPanel.SetDock(resumeBtn, Dock.Right);
        row.Children.Add(resumeBtn);

        row.Children.Add(new TextBlock
        {
            Text = $"Продолжить знакомство с Merno ({stepNum}/{TourSteps.Length})",
            FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = B("Text"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });

        host.Background = B("AccentSoft");
        host.BorderBrush = B("Accent");
        host.BorderThickness = new Thickness(1);
        host.CornerRadius = new CornerRadius(8);
        host.Padding = new Thickness(14, 9, 10, 9);
        host.Margin = new Thickness(0, 0, 0, 14);
        host.Child = row;
        host.Visibility = Visibility.Visible;
    }





    private static bool IsInside(DependencyObject? el, DependencyObject parent)
    {
        while (el != null)
        {
            if (el == parent) return true;
            if (el is Visual || el is System.Windows.Media.Media3D.Visual3D)
                el = VisualTreeHelper.GetParent(el);
            else if (el is FrameworkContentElement fce)
                el = fce.Parent ?? LogicalTreeHelper.GetParent(el);
            else
                el = LogicalTreeHelper.GetParent(el);
        }
        return false;
    }

    // ================================================================== МОЙ КОМПЬЮТЕР
    private bool _sysHeroWired;
    private int _sysHeroCols;

    private void BuildSysHero(SysInfo s)
    {
        if (SysHeroCard == null || SysHeroGrid == null) return;
        if (!_sysHeroWired)
        {
            _sysHeroWired = true;
            SysHeroCard.SizeChanged += (_, e) => { if (e.WidthChanged) LayoutSysHero(); };
        }

        string cpu = System.Text.RegularExpressions.Regex.Replace(s.Cpu ?? "", @"\s+\d+-Core Processor|\(R\)|\(TM\)|CPU @.*$", "").Trim();
        if (string.IsNullOrEmpty(cpu)) cpu = "—";
        string cpuSub = s.Cores > 0
            ? $"{s.Cores} {Plural(s.Cores, "ядро", "ядра", "ядер")} · {s.Threads} {Plural(s.Threads, "поток", "потока", "потоков")}"
            : "";

        string gpu = string.IsNullOrWhiteSpace(s.Gpu) ? "Встроенная графика" : s.Gpu;
        if (gpu.Contains(" + ", StringComparison.Ordinal))
        {
            var gpus = gpu.Split(" + ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            gpu = gpus.FirstOrDefault(g => g.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                                           || g.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase)
                                           || g.Contains("Arc ", StringComparison.OrdinalIgnoreCase)) ?? gpus[0];
        }
        string gpuSub = ShortDriver(s.GpuDriver) ?? (s.HasDGpu ? "дискретная" : "интегрированная");

        string ram = s.RamGB > 0
            ? $"{s.RamGB} ГБ" + (string.IsNullOrWhiteSpace(s.RamType) ? "" : $" {s.RamType}")
            : "—";
        var ramParts = new List<string>();
        if (s.RamSpeed > 0) ramParts.Add($"{s.RamSpeed} МГц");
        if (s.RamSticks > 0) ramParts.Add($"{s.RamSticks} {Plural(s.RamSticks, "планка", "планки", "планок")}");
        string ramSub = string.Join(" · ", ramParts);

        string os = System.Text.RegularExpressions.Regex.Replace(s.OS ?? "", @"\s*\(сборка.*\)", "").Trim();
        if (string.IsNullOrEmpty(os)) os = "Windows";
        var osParts = new List<string>();
        string diskTag = s.SysDisk != SysInfo.UnknownDisk ? $"{s.SysDisk} {s.SysBus}".Trim() : "";
        if (!string.IsNullOrEmpty(diskTag)) osParts.Add(diskTag);
        if (s.Build > 0) osParts.Add($"сборка {s.Build}");
        string osSub = string.Join(" · ", osParts);

        var pillars = new (string Glyph, string Label, string Value, string Sub, string? Tip)[]
        {
            ("\uE950", "ПРОЦЕССОР", cpu, cpuSub, string.IsNullOrWhiteSpace(s.Cpu) ? null : s.Cpu),
            ("\uE7F4", "ВИДЕОКАРТА", gpu, gpuSub, string.IsNullOrWhiteSpace(s.Gpu) ? null : s.Gpu),
            ("\uE964", "ПАМЯТЬ", ram, ramSub, string.IsNullOrWhiteSpace(s.RamModels) ? null : s.RamModels),
            ("\uE770", "СИСТЕМА", os, osSub, string.IsNullOrWhiteSpace(s.OS) ? null : s.OS),
        };

        SysHeroGrid.Children.Clear();
        foreach (var (glyph, label, value, sub, tip) in pillars)
        {
            var cell = new Border
            {
                BorderBrush = B("Line"),
                Padding = new Thickness(16, 13, 16, 13),
                SnapsToDevicePixels = true,
                ToolTip = tip
            };
            var st = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            head.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 12,
                Foreground = B("Accent"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });
            head.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center
            });
            st.Children.Add(head);
            st.Children.Add(new TextBlock
            {
                Text = value,
                FontFamily = (FontFamily)FindResource("Display"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrEmpty(sub))
            {
                st.Children.Add(new TextBlock
                {
                    Text = sub,
                    FontSize = 12,
                    Foreground = B("Sub"),
                    Margin = new Thickness(0, 3, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            cell.Child = st;
            SysHeroGrid.Children.Add(cell);
        }

        SysHeroCard.Visibility = Visibility.Visible;
        _sysHeroCols = 0;
        LayoutSysHero();
    }

    private void LayoutSysHero()
    {
        if (SysHeroGrid == null || SysHeroGrid.Children.Count != 4) return;
        double w = SysHeroCard.ActualWidth;
        int cols = w > 0 && w < 680 ? 2 : 4;
        if (_sysHeroCols == cols) return;
        _sysHeroCols = cols;

        SysHeroGrid.ColumnDefinitions.Clear();
        SysHeroGrid.RowDefinitions.Clear();
        for (int c = 0; c < cols; c++)
            SysHeroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int rows = cols == 4 ? 1 : 2;
        for (int r = 0; r < rows; r++)
            SysHeroGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int idx = 0; idx < 4; idx++)
        {
            if (SysHeroGrid.Children[idx] is not Border cell) continue;
            int r = idx / cols, c = idx % cols;
            Grid.SetRow(cell, r);
            Grid.SetColumn(cell, c);
            cell.BorderThickness = new Thickness(c > 0 ? 1 : 0, r > 0 ? 1 : 0, 0, 0);
        }
    }

    private bool _sysSplitWired;
    private int _sysSplitCols;

    private void LayoutSysSplit()
    {
        if (SysCards == null || SysLeftCol == null || SysRightCol == null) return;
        double w = SysCards.ActualWidth;
        int cols = w > 0 && w < 820 ? 1 : 2;
        if (_sysSplitCols == cols) return;
        _sysSplitCols = cols;

        SysCards.ColumnDefinitions.Clear();
        SysCards.RowDefinitions.Clear();
        if (cols == 2)
        {
            SysCards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            SysCards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            SysCards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            SysCards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(SysLeftCol, 0); Grid.SetColumn(SysLeftCol, 0);
            Grid.SetRow(SysRightCol, 0); Grid.SetColumn(SysRightCol, 2);
        }
        else
        {
            SysCards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            SysCards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            SysCards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(SysLeftCol, 0); Grid.SetColumn(SysLeftCol, 0);
            Grid.SetRow(SysRightCol, 1); Grid.SetColumn(SysRightCol, 0);
        }
    }

    private void BuildSystem()
    {
        var s = _ctx.S; if (s == null) return;
        _systemBuilt = true;
        if (!_sysSplitWired && SysCards != null)
        {
            _sysSplitWired = true;
            SysCards.SizeChanged += (_, e) => { if (e.WidthChanged) LayoutSysSplit(); };
        }
        BuildSysHero(s);
        SysIssues.Children.Clear(); SysColL.Children.Clear(); SysColR.Children.Clear();

        var visibleIssues = AdvicePolicy.VisibleIssues(_settings, s.Issues).ToList();
        var realIssues = visibleIssues.Where(i => i.Severity > 0).ToList();
        if (SysHealthDot != null && SysHealthText != null)
        {
            if (realIssues.Count == 0)
            {
                SysHealthDot.Fill = B("Ok");
                SysHealthText.Text = "Проблем с железом не найдено";
            }
            else
            {
                int maxSev = realIssues.Max(i => i.Severity);
                SysHealthDot.Fill = maxSev >= 2 ? B("Bad") : B("Warn");
                SysHealthText.Text = $"Найдено {realIssues.Count} {Plural(realIssues.Count, "замечание", "замечания", "замечаний")}";
            }
        }

        foreach (var i in realIssues)
        {
            if (SysIssues.Children.Count > 0)
                SysIssues.Children.Add(new Border { Height = 1, Background = B("Line"), Margin = new Thickness(0, 10, 0, 10), SnapsToDevicePixels = true });
            var color = i.Severity == 2 ? B("Bad") : i.Severity == 1 ? B("Warn") : B("Ok");
            var dp = new DockPanel();
            var ic = new TextBlock { Text = i.Severity == 0 ? "\uE73E" : "\uE7BA", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 14, Foreground = color, Width = 22, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(ic, Dock.Left);
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = i.Text, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrEmpty(i.Advice))
                sp.Children.Add(new TextBlock { Text = i.Advice, Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 3, 0, 0) });
            dp.Children.Add(ic); dp.Children.Add(sp);
            SysIssues.Children.Add(dp);
        }
        SysIssuesEmpty.Visibility = realIssues.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (SysIssuesCard != null)
            SysIssuesCard.Visibility = realIssues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        int sectionIndex = 0;
        void Section(string glyph, string title, params (string k, string v)[] rows)
        {
            var validRows = rows.Where(r => !string.IsNullOrWhiteSpace(r.v)).ToArray();
            if (validRows.Length == 0) return;

            var wrap = new Border
            {
                BorderBrush = B("Line"),
                BorderThickness = sectionIndex++ > 0 ? new Thickness(0, 1, 0, 0) : new Thickness(0),
                Padding = new Thickness(16, 12, 14, 12),
                SnapsToDevicePixels = true
            };
            var sp = new StackPanel();
            var hd = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var hdIc = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 12,
                Foreground = B("Accent"),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(hdIc, Dock.Left);
            hd.Children.Add(hdIc);

            string secText = title + "\n" + string.Join("\n", validRows.Select(r => $"{r.k}: {(IsSecret(r.k) ? MaskSecret(r.v) : r.v.Replace("\n", "; "))}"));
            var copyBtn = new Button
            {
                Content = "\uE8C8",
                FontFamily = (FontFamily)FindResource("Icons"),
                Style = (Style)FindResource("GhostCompact"),
                ToolTip = $"Скопировать «{title}»",
                VerticalAlignment = VerticalAlignment.Center
            };
            copyBtn.Click += (_, _) => CopyText(secText);
            DockPanel.SetDock(copyBtn, Dock.Right);
            hd.Children.Add(copyBtn);
            hd.Children.Add(new TextBlock
            {
                Text = title.ToUpperInvariant(),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            sp.Children.Add(hd);

            foreach (var (k, v) in validRows)
            {
                var g = new Grid { Margin = new Thickness(0, 0, 0, 5), Background = Brushes.Transparent, ToolTip = "Щёлкните правой кнопкой мыши, чтобы скопировать" };
                var cm = new ContextMenu();
                var miOne = new MenuItem { Header = $"Скопировать «{k}»" }; string val = v; miOne.Click += (_, _) => CopyText(val);
                var miAll = new MenuItem { Header = $"Скопировать раздел «{title}»" }; miAll.Click += (_, _) => CopyText(secText);
                cm.Items.Add(miOne); cm.Items.Add(miAll); g.ContextMenu = cm;
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var kt = new TextBlock { Text = k, FontSize = 12, Foreground = B("Sub"), Margin = new Thickness(0, 1, 8, 0) };
                var vt = new TextBlock { Text = v, FontSize = 13, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(vt, 1);
                g.Children.Add(kt); g.Children.Add(vt);
                if (IsSecret(k))
                {
                    vt.Text = MaskSecret(v);
                    if (ShotDir == null)
                    {
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        var show = new Button { Content = "Показать", Style = (Style)FindResource("Link"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, FontSize = 12 };
                        bool open = false;
                        show.Click += (_, _) => { open = !open; vt.Text = open ? val : MaskSecret(val); show.Content = open ? "Скрыть" : "Показать"; };
                        Grid.SetColumn(show, 2);
                        g.Children.Add(show);
                    }
                }
                sp.Children.Add(g);
            }
            wrap.Child = sp;
            SysColL.Children.Add(wrap);
        }

        Section("\uE950", "Процессор", ("Модель", s.Cpu), ("Ядра", $"{s.Cores} {Plural(s.Cores, "ядро", "ядра", "ядер")}, {s.Threads} {Plural(s.Threads, "поток", "потока", "потоков")}"));
        Section("\uE7F4", "Видеокарта и экран", ("Видеокарта", s.Gpu), ("Драйвер", s.GpuDriver), ("Экран", s.Screens));
        Section("\uE964", "Оперативная память", ("Объём", $"{s.RamGB} ГБ"), ("Планок", s.RamSticks.ToString()), ("Тип", s.RamType), ("Частота", s.RamSpeed > 0 ? $"{s.RamSpeed} МГц" + (s.RamMaxSpeed > s.RamSpeed ? $" (можно до {s.RamMaxSpeed} МГц)" : "") : "?"),
             ("Модель", s.RamModels));
        Section("\uEDA2", "Диски", ("Устройства", s.Disks.Replace("; ", "\n")), ("Место", s.Volumes.Replace("; ", "\n")), ("Системный", $"{s.SysDisk} {s.SysBus}"));
        Section("\uE770", "Windows", ("Версия", System.Text.RegularExpressions.Regex.Replace(s.OS ?? "", @"\s*\(сборка.*\)", "").Trim()), ("Редакция", s.Edition), ("Установлена", s.InstallDate == DateTime.MinValue ? "?" : s.InstallDate.ToString("dd.MM.yyyy")),
             ("Питание", s.PowerPlan), ("Компьютер", (s.Laptop ? "Ноутбук" : "Настольный компьютер") + (s.IsVM ? ", виртуальная машина" : "")));
        Section("\uE72E", "Безопасность и плата", ("VBS", s.Vbs), ("Целостность", s.Hvci), ("Secure Boot", s.SecureBoot), ("TPM", s.Tpm), ("Плата", s.Board), ("BIOS", s.Bios));
        if (s.Nics.Count > 0)
            Section("\uE968", "Сеть", s.Nics.SelectMany(n => new[] { ("Адаптер", n.Name), ("MAC-адрес", n.Mac), ("IP в сети", n.Ip) }).ToArray());

        _sysSplitCols = 0;
        LayoutSysSplit();
    }

    private FrameworkElement HomeStart() => PageHome;   // «Настройка Windows» теперь внутри «Главной»

    /// <summary>Что в «Моём компьютере» скрыто по умолчанию (кнопка «Показать»).</summary>
    private static bool IsSecret(string key) => key is "MAC-адрес";

    /// <summary>«A4-5E-60-12-3A-7F» → «••-••-••-••-3A-7F»: видно, какой адаптер, но не весь адрес.</summary>
    internal static string MaskSecret(string v)
    {
        if (string.IsNullOrEmpty(v)) return v;
        var parts = v.Split('-', ':');
        if (parts.Length >= 4) return string.Join("-", parts.Select((p, i) => i < parts.Length - 2 ? "••" : p));
        return v.Length <= 4 ? new string('•', v.Length) : new string('•', v.Length - 4) + v[^4..];
    }

    private void CopyText(string text)
    {
        try { Clipboard.SetText(text); SetStatus("Скопировано"); }
        catch (Exception ex) { Log.Warn("Буфер обмена: " + ex.Message); SetStatus("Не получилось скопировать. Попробуйте ещё раз."); }
    }

    // ================================================================== ИНСТРУМЕНТЫ
    private void BuildTools()
    {
        // Compact tile: icon left, title + 1-line description, arrow right; full description goes to ToolTip.
        // confirm — подробно, что сделает инструмент: перед запуском всегда спрашиваем «Запустить / Отмена»,
        // чтобы случайное нажатие на плитку ничего не начинало.
        int insertAt = 0;
        void Tool(string glyph, string title, string desc, string btn, Func<Task> act, string? confirm = null, bool warn = false, string? iconSpec = null, string? tip = null)
        {
            string cleanDesc = Typo.Nbsp(desc) ?? desc;
            string cleanTip = Typo.Nbsp(tip ?? desc) ?? (tip ?? desc);
            var content = BuildCompactTileContent(glyph, title, cleanDesc, showArrow: true, iconSpec: iconSpec);
            var tile = new Button
            {
                Style = (Style)FindResource("CompactTile"),
                Content = content,
                Margin = new Thickness(0, 0, 10, 10),
                ToolTip = cleanTip
            };
            tile.Click += (_, _) =>
            {
                if (_busy || _externalJobActive) { EnqueueOrRun(title, act, $"tool:{title}"); return; }
                if (confirm != null && !MernoDialog(Typo.Nbsp(confirm) ?? confirm, title, btn, "Отмена", safe: warn)) return;
                Fire(act, title);
            };
            _actionButtons.Add(tile);
            ToolList.Children.Insert(insertAt++, tile);
        }
        Tool("", "Проверить и починить Windows", "Ошибки Windows · обычно 10–30 мин", "Запустить",
             () => RunToolAsync("repair", "Проверка системных файлов… обычно от 10 до 30 минут", async () =>
             {
                 (bool Ok, string Message) res = (false, "");
                 bool ran = await Busy("Проверка системных файлов… обычно от 10 до 30 минут", () => res = Tools.Repair());
                 if (!ran) return;
                 if (!res.Ok) { Warn(res.Message); SetStatus(res.Message); }
                 else SetStatus(res.Message);
             }),
             "Что сделает Merno:\n" +
             "1. Проверит образ Windows и скачает с серверов Microsoft исправные копии повреждённых файлов. Нужен интернет.\n" +
             "2. Проверит системные файлы и заменит испорченные.\n\n" +
             "Обычно занимает от 10 до 30 минут, компьютером можно пользоваться, но возможны замедления. Ваши файлы, программы и настройки не трогаются. После окончания лучше перезагрузить компьютер.\n\n" +
             "Когда помогает: Windows выдаёт ошибки, вылетают встроенные программы, не открываются «Параметры» или «Пуск».",
             iconSpec: "imageres.dll,-1022",
             tip: "Помогает при ошибках и сбоях Windows. Обычно занимает от 10 до 30 минут.");
        Tool("", "Починить интернет", "Сброс сети · нужна перезагрузка", "Сбросить",
             () => RunToolAsync("netreset", "Сброс сетевых настроек…", () => Busy("Сброс сетевых настроек…", Tools.NetReset)),
             "Что сделает Merno:\n" +
             "1. Очистит сохранённые адреса сайтов. Это может помочь, если сайт переехал, а компьютер «помнит» старый адрес.\n" +
             "2. Сбросит сетевые настройки Windows. Это может помочь, если их изменила программа или вирус.\n\n" +
             "После этого нужно перезагрузить компьютер. До перезагрузки интернет может не работать.\n\n" +
             "Учтите: VPN, прокси и вручную прописанные сетевые адреса могут сброситься. Их придётся настроить заново. Пароль от Wi-Fi останется.", warn: true,
             iconSpec: "ncpa.cpl,0",
             tip: "Помогает, если интернет есть, а сайты не открываются. Нужна перезагрузка. VPN и прокси, возможно, придётся настроить заново.");
        Tool("", "Создать точку восстановления", "Сохранить текущее состояние системы", "Создать",
             () => RunToolAsync("restorepoint", "Создаю точку восстановления…", () => Busy("Создаю точку восстановления…", () => Backup.CreateRestorePoint())),
             "Что сделает Merno:\n" +
             "Попросит Windows запомнить текущее состояние системы: настройки, драйверы и системные файлы.\n\n" +
             "Если потом что-то сломается, Windows можно вернуть к этому моменту («Откат изменений» → «Восстановление системы»). Ваши документы, фото и игры точка не сохраняет и при откате не трогает.\n\n" +
             "Займёт около минуты. Если защита системы выключена, программа включит её для системного диска.",
             iconSpec: "rstrui.exe,0",
             tip: "Если что-то сломается, вы сможете вернуть системные файлы и настройки к этому моменту.");
        bool inSafe = GetSystemMetrics(67 /* SM_CLEANBOOT */) != 0;
        Tool("", inSafe ? "Вернуться в обычную Windows" : "Перезагрузить в безопасный режим",
             inSafe ? "Вернуть обычный запуск Windows"
                    : "Запуск только с базовыми службами", "Перезагрузить",
             () => inSafe
                 ? RunToolAsync("safemode_off", "Готовлю перезагрузку…", () => Busy("Готовлю перезагрузку…", () => Tools.SafeMode(false)))
                 : EnterSafeModeWithUpdateCheckAsync(),
             inSafe
                 ? "Что сделает Merno:\n• Уберёт отметку «запускаться в безопасном режиме» и перезагрузит компьютер в обычную Windows.\n\nСохраните открытые файлы. Компьютер перезагрузится."
                 : "Что сделает Merno:\n" +
                   "1. Попросит Windows один раз запуститься в безопасном режиме только с самыми нужными драйверами и службами.\n" +
                   "2. Перезагрузит компьютер.\n\n" +
                   "Сохраните открытые файлы. В безопасном режиме не будет интернета, звука и обычного разрешения экрана. Это нормально.\n\n" +
                   "Это только на один раз: следующая перезагрузка будет уже в обычную Windows.\n\nЕсли включён BitLocker или шифрование устройства, заранее сохраните ключ восстановления. Windows может запросить его при загрузке.", warn: true,
             iconSpec: "msconfig.exe,0",
             tip: inSafe
                 ? "Сейчас Windows в безопасном режиме. Merno вернёт обычный запуск и перезагрузит компьютер."
                 : "Windows запустится только с базовыми драйверами и службами. Удобно, чтобы удалить драйвер видеокарты или проблемную программу.");
        Tool("", "Отчёт о компьютере", "Сведения о ПК в файле на рабочем столе", "Сохранить",
             () => Busy("Сохраняю отчёт…", () =>
             {
                 _lastReport = Report.Write(_ctx.S ?? SysInfo.Collect(), null, 0);
                 if (_lastReport != null) Sh.Open(_lastReport);
                 else SetStatus("Отчёт не сохранён. Проверьте, доступен ли рабочий стол и запущен ли Проводник.");
             }, adminRequired: false),
             "Что сделает Merno:\n" +
             "1. Сохранит на рабочий стол текстовый файл со сведениями о компьютере: процессор, видеокарта, память, диски, версии Windows и драйверов, результаты проверок.\n" +
             "2. Откроет его, чтобы вы сразу увидели, что внутри.\n\n" +
             "В Windows ничего не меняется. Файл можно показать тому, кто помогает, или приложить к сообщению в Telegram («Связаться с нами»).",
             iconSpec: "msinfo32.exe,0",
             tip: "Сохранит файл со сведениями о компьютере на рабочем столе. Удобно показать тому, кто помогает.");
    }

    private Task EnterSafeModeWithUpdateCheckAsync()
    {
        if (WinUpdate.RebootPending())
        {
            var choice = AskSafeModePendingUpdates();
            if (choice == 0) return Task.CompletedTask;
            if (choice == 1)
            {
                return RunToolAsync("safemode_on", "Ставлю обновления на паузу и готовлю перезагрузку…", () => Busy("Готовлю перезагрузку…", () =>
                {
                    if (App.IsAdmin)
                    {
                        var (paused, err) = SafeBoot.PauseUpdatesForOneDay();
                        if (!paused) Log.Warn("Пауза обновлений: " + (err ?? "ошибка"));
                    }
                    Tools.SafeMode(true);
                }));
            }
        }
        return RunToolAsync("safemode_on", "Готовлю перезагрузку…", () => Busy("Готовлю перезагрузку…", () => Tools.SafeMode(true)));
    }

    /// <summary>0 = Отмена, 1 = Пауза на 1 день и перезагрузить, 2 = Перезагрузить без паузы.</summary>
    private int AskSafeModePendingUpdates()
    {
        int result = 0;
        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 18) };
        root.Children.Add(new TextBlock
        {
            Text = "Есть ожидающие обновления Windows",
            Style = (Style)FindResource("H2"),
            FontSize = 18
        });
        root.Children.Add(new TextBlock
        {
            Text = "Windows ждёт перезагрузку для установки обновлений. Если сейчас зайти в безопасный режим, перезагрузка может затянуться или откатить обновления.\n\n" +
                   "Можно поставить обновления на паузу на минимальный срок (1 день) и перезагрузиться сразу.",
            FontSize = 13.5,
            Foreground = B("Text"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 16)
        });
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", Style = (Style)FindResource("Ghost"), Padding = new Thickness(12, 7, 12, 7), IsCancel = true };
        var skip = new Button { Content = "Без паузы", Style = (Style)FindResource("ActionNeutral"), Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(8, 0, 0, 0) };
        var pause = new Button { Content = "Пауза на 1 день и перезагрузить", Style = (Style)FindResource("Primary"), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0) };
        btns.Children.Add(cancel);
        btns.Children.Add(skip);
        btns.Children.Add(pause);
        root.Children.Add(btns);

        var win = new Window
        {
            Title = "Ожидающие обновления Windows",
            Owner = this,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = B("Bg"),
            Foreground = B("Text"),
            FontFamily = FontFamily,
            ShowInTaskbar = false,
            Content = root
        };
        win.SourceInitialized += (_, _) => DarkTitleBar(win);
        pause.Click += (_, _) => { result = 1; win.Close(); };
        skip.Click += (_, _) => { result = 2; win.Close(); };
        win.ShowDialog();
        return result;
    }

    // ================================================================== ОТКАТ
    private int _backupGeneration;
    private async void BuildBackups()
    {
        int generation = ++_backupGeneration;
        BakList.Items.Clear();
        List<(string File, BackupData Data)> list;
        try { list = await Task.Run(Backup.List); }
        catch (Exception ex) { Log.Warn("Не удалось прочитать копии отката: " + ex.Message); return; }
        if (generation != _backupGeneration) return;
        // кнопке «Вернуть как было» нечего возвращать, пока записей нет (SetOwn: иначе конец любой операции включит её снова)
        SetOwn(BtnRollback, list.Count > 0);
        if (list.Count == 0)
        {
            BakList.Items.Add(new ListBoxItem { Content = new TextBlock
            {
                Text = "Пока нет сохранённых изменений. Перед каждым изменением настроек Merno сохраняет копию, и она появится здесь.",
                Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap
            }, IsEnabled = false });
            return;
        }
        var names = _tweaks.ToDictionary(t => t.Id, t => t.Name);
        foreach (var (file, d) in list)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = d.Date.ToString("dd MMMM yyyy, HH:mm"), FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text") });
            var what = d.Tweaks.Distinct().Select(id => names.TryGetValue(id, out var n) ? n : id).ToList();
            string sum = d.Title != null ? d.Title : what.Count > 0
                ? $"{what.Count} {Plural(what.Count, "настройка", "настройки", "настроек")}: " + string.Join(", ", what.Take(4)) + (what.Count > 4 ? " и др." : "")
                : d.Reg.Any(r => r.Path?.Contains("StartupApproved") == true) ? "Изменения автозагрузки" : $"Изменений: {d.Reg.Count}";
            var sumTb = new TextBlock { Text = sum, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = B("Sub"), Margin = new Thickness(0, 3, 0, 0), ToolTip = sum };
            sp.Children.Add(sumTb);
            BakList.Items.Add(new ListBoxItem { Content = sp, Tag = file });
        }
        BakList.SelectedIndex = 0;   // самая свежая запись выбрана сразу — кнопке «Вернуть как было» есть что вернуть
    }

    private async Task RollbackAsync()
    {
        if (_busy) return;
        if (BakList.SelectedItem is not ListBoxItem { Tag: string file }) { SetStatus("Выберите запись в списке"); return; }
        if (!Ask("Вернуть сохранённые настройки из выбранной записи?\n\nОчистку файлов и удаление приложений откат не отменяет.", "Откат изменений", MessageBoxImage.Question, "Вернуть как было")) return;
        if (!App.IsAdmin)
        {
            if (await RunElevatedJobAsync(new ElevatedJob { RollbackFile = file }, "Возвращаю как было…") == null) return;
            BuildBackups();
            await BuildTweaksAsync();
            BuildStartup();
            AskReboot();
            return;
        }
        if (!await Busy("Возвращаю как было…", () => Backup.Rollback(file))) return;
        BuildBackups();
        await BuildTweaksAsync();
        BuildStartup();
        AskReboot();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!_themeSwap) Diag.ExitStep("окно закрыто");
        Log.Written -= OnLog;
        Apps.Progress -= OnAppProgress;   // после смены темы окно закрывается, а программа работает дальше — не держим старое окно
        DisposeTray();   // MainWindow.Tray.cs
        if (!_themeSwap) Diag.ExitStep("значок в трее убран");
        base.OnClosed(e);
    }

    // ================================================================== ИНСТРУКЦИЯ
    // Страница «Частые вопросы»: «Как начать» → «Что есть в программе» → вопросы (FaqBox, BuildFaq) → «Если что-то пошло не так».
    // Справа «Разделы» — прокрутка к этим блокам.
    private void BuildHelp()
    {
        HelpStart.Children.Clear(); HelpSections.Children.Clear(); HelpPanel.Children.Clear(); HelpJump.Children.Clear();

        // Как начать — три шага; плитка с цифрой вместо значка
        var steps = new[]
        {
            ("Пройдите «Мастер настройки»", "В разделе «Обзор» → «Мастер настройки»: оптимизация, внешний вид и очистка, компоненты и программы, драйверы и обновления. Ничего не меняется, пока не нажмёте «Начать настройку»."),
            ("Перезагрузите компьютер", "Так все изменения вступят в силу."),
            ("Иногда нажимайте «Проверить»","Merno покажет, если появятся временные файлы, неиспользуемые пункты в автозагрузке или устаревший драйвер."),
        };
        for (int i = 0; i < steps.Length; i++)
        {
            var num = new TextBlock { Style = (Style)FindResource("IconGlyph"), Text = (i + 1).ToString(), FontFamily = (FontFamily)FindResource("Display"), FontWeight = FontWeights.SemiBold };
            HelpStart.Children.Add(HelpRow(num, steps[i].Item1, steps[i].Item2, i == 0 ? "Открыть" : null, i == 0 ? () => OpenFeature("PageFirstRun", null) : null));
        }

        // Что есть в программе — по 5 хабам и их вкладкам
        var secs = new (string Glyph, string Title, string Sub, string Page, string? Target)[]
        {
            ("", "Обзор: Главная", "Состояние компьютера, быстрая проверка, обновления и последние изменения.", "PageHome", null),
            ("", "Обзор: Мастер настройки", "Пошаговая настройка Windows: оптимизация, внешний вид и очистка, компоненты и программы, драйверы и обновления.", "PageFirstRun", null),
            ("", "Программы: Установить", "Поиск и каталог программ. Можно отметить несколько сразу.", "PageApps", "AppsList"),
            ("", "Программы: Обновления", "Проверка и обновление установленных программ через установщик.", "PageAppUpdates", null),
            ("", "Программы: Установленные и Приложения Windows", "Удаление установленных программ, встроенных приложений Windows и возврат многих из них через Microsoft Store.", "PageUninstall", null),
            ("", "Программы: Компоненты и DLL", "Библиотеки, которые часто нужны играм и программам: Visual C++, DirectX, .NET.", "PageRuntime", null),
            ("", "Диск: Очистка и тяжёлые папки", "Временные файлы, кэш, остатки программ, обслуживание диска и анализ больших папок. Личные файлы не трогает.", "PageClean", "CleanList"),
            ("", "Система: Мой компьютер", "Процессор, память, видеокарта, диски, сеть, монитор и температура.", "Pc", null),
            ("", "Система: Автозагрузка", "Что запускается вместе с Windows. Меньше программ может ускорить загрузку.", "PageStartup", "StartList"),
            ("", "Система: Драйверы", "Сведения об устройствах и ссылки на страницы загрузки драйверов.", "PageDrivers", "DrvCardGpu"),
            ("", "Система: Обновления Windows", "Обновления системы и драйверов от Windows. Показывает состояние активации Windows.", "Windows", null),
            ("", "Система: Настройки Windows", "Для опытных: каждая настройка по отдельности. Нужен «Расширенный режим».", "PageTweaks", null),
            ("", "Система: Контекстное меню", "Для опытных: скрытие неиспользуемых пунктов меню правой кнопки мыши. Нужен «Расширенный режим».", "PageMenu", null),
            ("", "Инструменты: Обслуживание", "Быстрые действия, очистка памяти (ОЗУ) и таймер выключения.", "PageTools", null),
            ("", "Инструменты: Быстрый доступ", "Окна Windows и ваши программы, папки и сайты в одном месте.", "PageQuick", null),
            ("", "Инструменты: Откат изменений", "Вернуть сохранённые настройки и изменения, которые можно отменить.", "PageRollback", "BakList"),
            ("", "Инструменты: Журнал", "Подробная запись действий Merno по шагам.", "PageLog", null),
        };
        foreach (var s in secs)
        {
            var (pg, tg) = (s.Page, s.Target);
            var g = new TextBlock { Style = (Style)FindResource("IconGlyph"), Text = s.Glyph };
            HelpSections.Children.Add(HelpRow(g, s.Title, s.Sub, "Открыть", () => OpenFeature(pg, tg)));
        }

        // Если что-то пошло не так
        var fix = new (string Glyph, string Title, string Sub, string Page, string? Target)[]
        {
            ("", "Откат изменений", "Вернуть сохранённые настройки и изменения, которые можно отменить. Затем перезагрузите компьютер.", "PageRollback", "BakList"),
            ("", "Восстановление системы", "Если Windows работает неправильно, можно вернуться к точке восстановления.", "PageRollback", "BtnSysRestore"),
            ("", "Журнал", "Подробная запись действий Merno по шагам.", "PageLog", null),
            ("", "Связаться с нами", "Ошибка, идея или вопрос. Напишите нам в Telegram или откройте задачу на GitHub.", "PageContact", null),
        };
        foreach (var s in fix)
        {
            var (pg, tg) = (s.Page, s.Target);
            var g = new TextBlock { Style = (Style)FindResource("IconGlyph"), Text = s.Glyph };
            HelpPanel.Children.Add(HelpRow(g, s.Title, s.Sub, "Открыть", () => OpenFeature(pg, tg)));
        }

        foreach (var h in new[] { HelpStartHead, HelpSecHead, HelpHead })
            HelpJump.Children.Add(SideJump(h.Text, h, out _));
    }

    /// <summary>Строка-плашка страницы «Частые вопросы»: значок, название, пояснение и ссылка «Открыть →» справа.</summary>
    private Border HelpRow(TextBlock glyph, string title, string sub, string? link, Action? open)
    {
        var dp = new DockPanel();
        var tile = new Border { Style = (Style)FindResource("IconTile"), Child = glyph };
        DockPanel.SetDock(tile, Dock.Left);
        dp.Children.Add(tile);
        if (link != null)
        {
            var h = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(link + " →")) { Foreground = B("Accent"), TextDecorations = null };
            h.Click += (_, _) => open?.Invoke();
            var lt = new TextBlock(h) { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0), FontSize = 13 };
            DockPanel.SetDock(lt, Dock.Right);
            dp.Children.Add(lt);
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Style = (Style)FindResource("RowTitle"), Text = Typo.Nbsp(title) });
        text.Children.Add(new TextBlock { Style = (Style)FindResource("RowSub"), Text = Typo.Nbsp(sub) });
        dp.Children.Add(text);
        return new Border { Style = (Style)FindResource("RowStatic"), Child = dp };
    }
}
