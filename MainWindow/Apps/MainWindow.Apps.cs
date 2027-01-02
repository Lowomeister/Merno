// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// Программы: каталог, поиск, заголовки групп и категории; общая строка программы AppRow (её используют и Компоненты, и Драйверы)
public partial class MainWindow
{
    private static readonly Brush MoreIceBrush = CreateMoreIceBrush();

    private static Brush CreateMoreIceBrush()
    {
        var b = new SolidColorBrush(Color.FromRgb(142, 212, 255));
        b.Freeze();
        return b;
    }

    private int _appsViewColumns = 3;
    private int _runtimeViewColumns = 1;
    private int _storeViewColumns = 1;
    private int _unViewColumns = 1;
    private int _startViewColumns = 1;

    private Border MakeGroupedFlowSurface(out StackPanel stack, int forcedCols)
    {
        var fc = new FlowColumns { ForcedColumns = forcedCols, Gap = 10 };
        stack = fc;
        return new Border
        {
            Style = (Style)FindResource("GroupedSurface"),
            Margin = new Thickness(0, 0, 0, 4),
            SnapsToDevicePixels = true,
            Child = fc
        };
    }

    private const double ShowcaseMinColumnWidth = 500;
    private const double ShowcaseGap = 10;

    /// <summary>Число колонок по ширине карточки, а не только по ширине окна: подписи должны влезать целиком.</summary>
    internal static int CalcShowcaseColumns(int mode, double width)
    {
        int maxColumns = mode switch { 1 => 1, 2 => 2, _ => 3 };
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0) return maxColumns;
        int fit = (int)((width + ShowcaseGap) / (ShowcaseMinColumnWidth + ShowcaseGap));
        return Math.Max(1, Math.Min(maxColumns, fit));
    }

    private void OnFlowViewChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.Tag is not string tag || !int.TryParse(tag, out int cols)) return;
        if (rb.GroupName == "appsView")
        {
            _appsViewColumns = cols;
            if (AppsList != null)
            {
                double w = AppsList.ActualWidth;
                int actual = CalcShowcaseColumns(cols, w);
                foreach (var g in AppsList.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>())
                    g.Columns = actual;
            }
            return;
        }
        FlowColumns? target = null;
        switch (rb.GroupName)
        {
            case "runtimeView": _runtimeViewColumns = cols; target = RuntimeList; break;
            case "storeView": _storeViewColumns = cols; target = StoreList; break;
            case "unLayoutView": _unViewColumns = cols; target = UnList; break;
            case "startView": _startViewColumns = cols; target = StartList; break;
        }
        if (target == null) return;
        target.ForcedColumns = cols;
        foreach (var b in target.Children.OfType<Border>())
            if (b.Child is FlowColumns fc) fc.ForcedColumns = cols;
    }

    private int _appsSortMode, _runtimeSortMode, _storeSortMode;

    private void OnCatalogSortChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not RadioButton rb || rb.Tag is not string s || !int.TryParse(s, out int mode)) return;
        switch (rb.GroupName)
        {
            case "appsSort":
                if (_appsSortMode == mode) return;
                _appsSortMode = mode;
                if (_appsBuilt) RenderAppsCatalog();
                break;
            case "runtimeSort":
                if (_runtimeSortMode == mode) return;
                _runtimeSortMode = mode;
                if (_runtimeBuilt) RenderRuntimeList();
                break;
            case "storeSort":
                if (_storeSortMode == mode) return;
                _storeSortMode = mode;
                if (_storeBuilt) RenderStoreList();
                break;
            case "startSort":
                if (_settings.SortStartup == mode) return;
                _settings.SortStartup = mode;
                _settings.Save();
                if (_startupLoaded) RenderStartup();
                break;
        }
    }

    private void RenderAppsCatalog()
    {
        AppsList.Children.Clear();
        _searchBox = new StackPanel();
        AppsList.Children.Add(_searchBox);
        if (!_wingetOk)
            AppsList.Children.Add(WingetBanner(WingetSetup.Check()));
        AppsList.Children.Add(BuildAppBundleBar());
        AppsCats.Children.Clear();
        _appChecks.Clear();
        bool first = true;
        foreach (var section in AppCatalog.Sections(_appsAll, _appsInstalled, _appsSortMode))
        {
            string title = section.Category ?? (_appsSortMode switch
            {
                1 => "Все программы (А–Я)",
                2 => "Все программы (Я–А)",
                _ => "Все программы (по статусу)"
            });
            var head = GroupHeader(title, section.Rows.Count, section.InstalledCount, first);
            first = false;
            AppsList.Children.Add(head);
            if (section.Category != null) AppsCats.Children.Add(CategoryLink(title, section.Rows.Count, head));
            var grid = MakeShowcaseGrid(forApps: true);
            foreach (var (app, installed) in section.Rows)
                grid.Children.Add(AppRow(app, installed, "Сайт", showUninstall: true, selectableSet: _appSel,
                    register: cb => _appChecks[app.name] = cb, grouped: true, card: true));
            AppsList.Children.Add(grid);
        }
        UpdateSelBars();
    }

    private async Task BuildAppsAsync()
    {
        int gen = ++_genApps;
        try
        {
        AppsList.Children.Clear();
        AppsList.Children.Add(new TextBlock { Text = "Проверяю, что уже установлено…", Foreground = B("Sub") });
        var apps = AppCatalog.VisibleApps(Apps.Load(), _ctx.S);
        HashSet<string> installed = new(); bool wg = false;
        WingetSetup.State wgState = WingetSetup.State.Missing;
        await Task.Run(() => { wgState = WingetSetup.Check(); wg = wgState == WingetSetup.State.Ok; installed = Apps.Installed(apps); });
        if (gen != _genApps) return;
        _wingetOk = wg;
        _appsAll = apps;
        _appsInstalled = installed;
        _appSel.IntersectWith(apps.Select(a => a.name));
        BuildAppsSelBar();
        AppSearch.IsEnabled = _wingetOk;
        SetOwn(BtnAppSearch, _wingetOk);
        RenderAppsCatalog();
        _appsBuilt = true;
        if (_wingetOk) _ = BuildUpdatesCardAsync();
        else
        {
            _appUpdatesCount = 0;
            OnAppUpdatesCountChanged(0);
            RenderUpdatesEmpty("Для проверки обновлений включи автоматическую установку программ (winget).", warn: true);
        }
        }
        catch (Exception ex)
        {
            Log.Warn("Программы: " + ex.Message); Log.Skip(ex.ToString());
            if (gen == _genApps) { _searchBox = null; ShowError(AppsList, "Не получилось загрузить список программ.", BuildAppsAsync); }
        }
    }

    /// <summary>Спокойный заголовок категории в верхнем регистре + моноширинный счётчик справа.</summary>
    private FrameworkElement GroupHeader(string title, int total, int installed, bool first = false)
    {
        var dp = new DockPanel { Margin = new Thickness(2, first ? 2 : 18, 2, 8) };
        var cnt = new TextBlock
        {
            Text = $"{installed} ИЗ {total}",
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        DockPanel.SetDock(cnt, Dock.Right);
        dp.Children.Add(cnt);
        dp.Children.Add(new TextBlock
        {
            Text = (title ?? "").ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        return dp;
    }

    /// <summary>Строка в блоке «Категории»: название и число; щелчок прокручивает список к группе.</summary>
    private FrameworkElement CategoryLink(string title, int count, FrameworkElement target)
    {
        var dp = new DockPanel();
        var n = new TextBlock { Text = count.ToString(), Foreground = B("Sub"), Opacity = 0.85, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(n, Dock.Right);
        dp.Children.Add(n);
        var label = new TextBlock { Text = title, FontSize = 13, Foreground = B("Text"), Opacity = 0.9, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        dp.Children.Add(label);
        var b = new Border { Child = dp, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(-10, 0, -10, 1), CornerRadius = new CornerRadius(6),
                             Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand };
        b.MouseEnter += (_, _) => { b.Background = B("CardHover"); label.Opacity = 1.0; };
        b.MouseLeave += (_, _) => { b.Background = Brushes.Transparent; label.Opacity = 0.9; };
        b.MouseLeftButtonUp += (_, _) =>
        {
            // прокручиваем так, чтобы заголовок группы оказался сверху
            if (target.Parent is FrameworkElement list && list.Parent is ScrollViewer sv)
            {
                var p = target.TransformToAncestor(sv).Transform(new Point(0, 0));
                sv.ScrollToVerticalOffset(sv.VerticalOffset + p.Y - 4);
            }
            else target.BringIntoView();
        };
        return b;
    }

    private CancellationTokenSource? _appsSearchDebounceCts;
    private AppSearchCoordinator? _appsSearchCoordinatorField;
    private AppSearchCoordinator _appsSearchCoordinator => _appsSearchCoordinatorField ??= new AppSearchCoordinator();

    private void CancelAppSearchDebounce()
    {
        var prev = _appsSearchDebounceCts;
        _appsSearchDebounceCts = null;
        if (prev == null) return;
        try { prev.Cancel(); } catch (ObjectDisposedException) { }
        try { prev.Dispose(); } catch (ObjectDisposedException) { }
    }

    internal static bool ResetShortAppSearch(string query, AppSearchCoordinator coordinator, Action clearResults)
    {
        if (query.Length >= 2) return false;
        coordinator.CancelCurrent();
        clearResults();
        return true;
    }

    private void ClearAppSearchResults() => _searchBox?.Children.Clear();

    private async void OnAppSearchTextChanged()
    {
        CancelAppSearchDebounce();
        string q = AppSearch.Text.Trim();
        if (ResetShortAppSearch(q, _appsSearchCoordinator, ClearAppSearchResults) || _searchBox == null) return;
        _appsSearchDebounceCts = new CancellationTokenSource();
        var token = _appsSearchDebounceCts.Token;
        try
        {
            await Task.Delay(450, token);
            if (!_isClosed && !token.IsCancellationRequested && _wingetOk)
                await SearchAppsCoreAsync(AppSearch.Text.Trim(), fromDebounce: true);
        }
        catch (OperationCanceledException) { }
    }

    private Task SearchAppsAsync()
    {
        CancelAppSearchDebounce();
        return SearchAppsCoreAsync(AppSearch.Text.Trim(), fromDebounce: false);
    }

    private async Task SearchAppsCoreAsync(string querySnapshot, bool fromDebounce)
    {
        var q = (querySnapshot ?? "").Trim();
        if (ResetShortAppSearch(q, _appsSearchCoordinator, ClearAppSearchResults))
        {
            if (!fromDebounce && q.Length > 0) SetStatus("Введи хотя бы две буквы");
            return;
        }
        if (_searchBox == null) { SetStatus("Подожди, список ещё загружается"); return; }

        using var runCts = new CancellationTokenSource();
        var start = _appsSearchCoordinator.TryBegin(q, runCts);
        if (start.Kind != AppSearchStartKind.Started) return;

        int sgen = start.Generation;
        var ct = runCts.Token;
        try
        {
            await ExecuteSearchAppsAsync(start.Query, sgen, ct);
        }
        finally
        {
            _appsSearchCoordinator.Complete(sgen);
        }
    }

    private async Task ExecuteSearchAppsAsync(string q, int sgen, CancellationToken ct)
    {
        if (_searchBox == null || ct.IsCancellationRequested || !_appsSearchCoordinator.IsCurrent(sgen)) return;
        _searchBox.Children.Clear();
        var head = new DockPanel { Margin = new Thickness(0, 22, 0, 2) };
        var close = new Button { Content = "Скрыть результаты", VerticalAlignment = VerticalAlignment.Center };
        close.Click += (_, _) => { CancelAppSearchDebounce(); _appsSearchCoordinator.CancelCurrent(); _searchBox.Children.Clear(); AppSearch.Text = ""; };
        DockPanel.SetDock(close, Dock.Right); head.Children.Add(close);
        var headText = new TextBlock { Style = (Style)FindResource("H2"), FontSize = 18 };
        head.Children.Add(headText);

        // Яндекс — принципиально нет
        if (Apps.IsYandex(q))
        {
            headText.Text = "Ничего не найдено.";
            _searchBox.Children.Add(head);
            // замена — по тому, что искали: «Яндекс Музыка» → музыка, «Яндекс Браузер» или просто «Яндекс» → браузер,
            // «Кинопоиск» → видеоплееры. Нет подходящей подборки (Диск, Карты, Алиса) — без предложений
            var rest = System.Text.RegularExpressions.Regex.Replace(q, @"yandex|яндекс|яндкс|yndx|ya\.ru", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim(' ', '.', '-');
            if (System.Text.RegularExpressions.Regex.IsMatch(q, "кинопоиск", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) rest = "видео";
            if (rest.Length == 0) rest = "браузер";
            var alt = (Apps.Topic(rest).Apps ?? new List<AppItem>()).Take(3).ToList();
            if (alt.Count == 0) return;
            _searchBox.Children.Add(new TextBlock { Text = "Похожие программы:",
                                                    Style = (Style)FindResource("SubText"), Margin = new Thickness(0, 2, 0, 8) });
            HashSet<string> ia = new();
            try { await Task.Run(() => ia = Apps.Installed(alt), ct); }
            catch (OperationCanceledException) { return; }
            if (ct.IsCancellationRequested || !_appsSearchCoordinator.IsCurrent(sgen)) return;
            var altSurface = MakeGroupedSurface(out var altStack);
            foreach (var a in alt) altStack.Children.Add(AppRow(a, ia.Contains(a.name), "Подробнее", showUninstall: true, grouped: true));
            UpdateGroupDividers(altStack);
            _searchBox.Children.Add(altSurface);
            return;
        }

        // запрос по смыслу: «браузер», «торрент», «плеер» — подборка Merno
        var (topic, picks) = Apps.Topic(q);
        List<AppItem> found = new();
        if (picks == null)
        {
            var spinRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
            spinRow.Children.Add(new ProgressBar { IsIndeterminate = true, Width = 54, Height = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            spinRow.Children.Add(new TextBlock { Text = $"Ищу «{q}» в каталоге программ…", Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center });
            _searchBox.Children.Add(spinRow);
            HashSet<string> trusted = new();
            try { await Task.Run(() => { found = Apps.Search(q, ct) ?? new(); trusted = Apps.TrustedIds() ?? new(); }, ct); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested || !_appsSearchCoordinator.IsCurrent(sgen)) return;
                Log.Warn($"Поиск программ: {ex.GetType().Name}");
                _searchBox.Children.Clear();
                _searchBox.Children.Add(new TextBlock { Text = "Поиск не удался. Проверь интернет и попробуй ещё раз.", Foreground = B("Warn"), Margin = new Thickness(0, 16, 0, 0) });
                return;
            }
            if (ct.IsCancellationRequested || !_appsSearchCoordinator.IsCurrent(sgen)) return;
            foreach (var a in found) a.trusted = a.winget != null && trusted.Contains(a.winget);
            found = AppCatalog.WingetSearchResults(found, _ctx.S);
            _searchBox.Children.Clear();
        }
        else found = picks.Where(a => _ctx.S == null || Apps.Fits(a, _ctx.S)).ToList();

        headText.Text = picks != null ? $"Подборка Merno: {(topic ?? "").ToLowerInvariant()}"
                      : found.Count == 0 ? $"По запросу «{q}» ничего не найдено" : $"Найдено по запросу «{q}»: {found.Count}";
        _searchBox.Children.Add(head);
        if (found.Count == 0)
        {
            _searchBox.Children.Add(new TextBlock { Text = "Попробуй написать название иначе, например по-английски, или тип программы: «браузер», «плеер», «архиватор».", Style = (Style)FindResource("SubText") });
            return;
        }
        _searchBox.Children.Add(new TextBlock
        {
            Text = picks != null ? "Программы из подборки Merno для этой задачи. Если ищешь конкретную программу, напиши её название."
                 : found.Any(a => a.trusted) ? "Метка «Подборка Merno» отмечает программы из каталога Merno. Остальные не входят в подборку: устанавливайте только те программы, которым доверяете."
                 : "Эти программы не входят в подборку Merno. Устанавливайте только те, которым доверяете.",
            Style = (Style)FindResource("SubText"), Foreground = picks != null || found.Any(a => a.trusted) ? B("Sub") : B("Warn"), Margin = new Thickness(0, 0, 0, 8)
        });
        var apps = found;
        HashSet<string> inst = new();
        try { await Task.Run(() => { foreach (var a in apps) a.match ??= (a.name ?? "").Length >= 4 ? a.name : null; inst = Apps.Installed(apps); }, ct); }
        catch (OperationCanceledException) { return; }
        if (ct.IsCancellationRequested || !_appsSearchCoordinator.IsCurrent(sgen)) return;
        var searchSurface = MakeGroupedSurface(out var searchStack);
        foreach (var a in found) searchStack.Children.Add(AppRow(a, inst.Contains(a.name), "Подробнее", showUninstall: true, grouped: true));
        UpdateGroupDividers(searchStack);
        _searchBox.Children.Add(searchSurface);
    }

    // ---------- нет winget: Merno ставит его сам ----------
    /// <summary>Плашка «Установка программ выключена» с кнопкой «Включить» (WingetSetup). После установки — перестраиваем разделы.</summary>
    private Border WingetBanner(WingetSetup.State? knownState = null)
    {
        var state = knownState
            ?? WingetSetup.CachedState
            ?? (WingetSetup.Build < 17763 ? WingetSetup.State.Unsupported : WingetSetup.State.Missing);
        var row = new Border { Style = (Style)FindResource("RowStatic"), BorderThickness = new Thickness(2, 0, 0, 0), BorderBrush = B("Warn"), Margin = new Thickness(0, 0, 0, 12) };
        var dp = new DockPanel();
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
        sp.Children.Add(new TextBlock { Text = "Программы не устанавливаются автоматически", FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Warn"), TextWrapping = TextWrapping.Wrap });
        string why = state switch
        {
            WingetSetup.State.Old => "Компонент Windows для автоматической установки программ устарел. Merno обновит его автоматически.",
            WingetSetup.State.Unsupported => "На этой версии Windows 10 автоустановку программ не включить (нужна 1809 или новее). Открой сайт программы через «⋯» и скачай её вручную.",
            _ => "Для автоматической установки программ нужен компонент Windows (winget). Merno установит его автоматически (около 300 МБ, от Microsoft)."
        };
        sp.Children.Add(new TextBlock { Text = Typo.Nbsp(why), Style = (Style)FindResource("SubText"), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
        if (state != WingetSetup.State.Unsupported)
        {
            var btn = new Button { Content = state == WingetSetup.State.Old ? "Обновить установщик программ" : "Включить установку программ", Style = (Style)FindResource("Primary"),
                                   VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            DockPanel.SetDock(btn, Dock.Right);
            btn.Click += (_, _) => EnqueueOrRun("Включение установки программ", async () =>
            {
                if (!Ask(why, "Установщик программ", MessageBoxImage.Question, "Продолжить")) return;
                (bool Ok, string? Error) r = (false, null);
                if (!await Busy("Готовлю установку программ…", () => r = WingetSetup.Install(s => Dispatcher.BeginInvoke(new Action(() => SetStatus(s, detectError: false)))))) return;
                if (!r.Ok) { Warn(r.Error ?? "Не удалось включить установку программ."); return; }
                Apps.ResetWinget();
                _updLast = null;
                _updListIsPartial = false;
                _updUiDirty = true;
                _updateCoordinator.InvalidateUpdatesCache();
                SetStatus("Установка программ включена");
                _appsBuilt = false; _runtimeBuilt = false; _storeBuilt = false;
                if (PageApps.IsVisible) await BuildAppsAsync();
                else if (PageRuntime.IsVisible) await BuildRuntimeAsync();
                else if (PageStore.IsVisible) await BuildStoreAsync(force: true);
            }, TaskQueue.BuildKey("apps:winget-enable"));
            dp.Children.Add(btn);
        }
        dp.Children.Add(sp);
        row.Child = dp;
        return row;
    }

    // ---------- ход установки (Apps.Progress) ----------
    private string _busyText = "";

    /// <summary>winget сообщил, что делает (фон-поток): показываем в строке состояния и в карточке обновлений.</summary>
    private void OnAppProgress(string p)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_updRunning && _updProgText != null) _updProgText.Text = (_updStep.Length > 0 ? _updStep + " · " : "") + p;
            if (_qRunning) { QueueDetail(p); return; }   // идёт очередь установки — строку внизу ведёт она (MainWindow.InstallProgress.cs)
            if (!_busy) return;
            string head = (_busyText ?? "").TrimEnd('…', '.', ' ');
            Status.Text = head.Length > 0 && !head.Contains(p.Split(':')[0]) ? head + " · " + p : p;
        });
    }

    private void OnAppProgressPercent(double? pct)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_updRunning && _updProgBar != null && pct is double p)
                _updProgBar.Value = _updItemIndex + Math.Clamp(p / 100.0 * 0.90, 0, 0.90);
            if (_qRunning) QueueDownloadPercent(pct);
        });
    }

    private void SyncUpgradeCancelButtons()
    {
        if (!_updRunning) return;
        if (_updSkipBtn != null)
        {
            bool canSkip = HasRemainingQueueItemsAfterCurrent() && !_qStop;
            _updSkipBtn.Visibility = canSkip ? Visibility.Visible : Visibility.Collapsed;
            _updSkipBtn.Content = _qSkippingCurrent ? "Пропускаю…" : "Пропустить";
            _updSkipBtn.IsEnabled = !_qSkippingCurrent && !_qStop;
        }
        if (_updCancelBtn != null)
        {
            _updCancelBtn.Content = _qStop ? "Отменяю…" : "Отмена";
            _updCancelBtn.IsEnabled = !_qStop;
        }
    }

    // ---------- обновления установленных программ (PageAppUpdates) ----------
    internal int _appUpdatesCount;
    partial void OnAppUpdatesCountChanged(int count);

    private bool _updHiddenExpanded;
    private bool _updRunning;
    private int _appUpdBuildGen;
    private bool _updUiDirty;
    private bool _updCoordinatorWired;
    private readonly WingetUpdateCoordinator _updateCoordinator = new();
    private UpdateDescriptionViewportLoader? _updDescLoader;
    private readonly List<(Border Row, TextBlock Target, Apps.WingetUpdate Update)> _updDescriptionRows = new();
    private readonly HashSet<string> _updSel = new(StringComparer.OrdinalIgnoreCase);   // Id отмеченных; новые — отмечены
    private readonly HashSet<string> _updSeen = new(StringComparer.OrdinalIgnoreCase);
    private List<Apps.WingetUpdate> _updCurrent = new();
    private ProgressBar _updProgBar = null!;
    private TextBlock _updProgText = null!;
    private Button? _updCancelBtn;
    private Button? _updSkipBtn;
    private int _updItemIndex;
    private string _updStep = "";

    private void EnsureUpdatesCoordinatorHooked()
    {
        if (_updCoordinatorWired) return;
        _updCoordinatorWired = true;
        _updDescLoader ??= new UpdateDescriptionViewportLoader(_updateCoordinator);
        if (AppUpdScroll != null)
        {
            AppUpdScroll.ScrollChanged += OnAppUpdScrollChanged;
            AppUpdScroll.SizeChanged += OnAppUpdSizeChanged;
        }
        Closed += (_, _) =>
        {
            _updDescLoader?.Reset();
            _updateCoordinator.Dispose();
        };
    }

    private void OnAppUpdatesVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        EnsureUpdatesCoordinatorHooked();
        bool visible = PageAppUpdates.IsVisible;
        _updateCoordinator.SetUpdatesViewVisible(visible);
        if (!visible)
        {
            _updDescLoader?.CancelAllPending();
            return;
        }
        if (_updRunning) return;

        if (_updLast != null && !_updUiDirty && AppUpdList.Children.Count > 0 && !_updateCoordinator.IsListCheckInFlight &&
            (_updateCoordinator.ListVersion == 0 || _updateCoordinator.TryGetCachedList() != null))
        {
            ScheduleVisibleUpdateDescriptions(_appUpdBuildGen);
            return;
        }

        _ = BuildUpdatesCardAsync(forceRefresh: false);
    }

    private void OnAppUpdScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isClosed || !PageAppUpdates.IsVisible || _updRunning) return;
        SyncVisibleUpdateDescriptions(_appUpdBuildGen);
    }

    private void OnAppUpdSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isClosed || !PageAppUpdates.IsVisible || _updRunning) return;
        SyncVisibleUpdateDescriptions(_appUpdBuildGen);
    }

    private void OnAppUpdCheckClick(object sender, RoutedEventArgs e) => _ = BuildUpdatesCardAsync(forceRefresh: true);

    private void OnAppUpdAllClick(object sender, RoutedEventArgs e)
    {
        var picked = _updCurrent.Where(u => _updSel.Contains(u.Id)).ToList();
        if (picked.Count > 0) Fire(() => RunUpgradesAsync(picked), "Обновление программ");
    }

    private void RenderUpdatesEmpty(string text, bool warn = false)
    {
        AppUpdList.Children.Clear();
        AppUpdSub.Text = text;
        AppUpdSub.Foreground = B(warn ? "Warn" : "Sub");
        BtnAppUpdAll.Content = "Обновить все";
        BtnAppUpdAll.IsEnabled = false;
        var card = MakeGroupedSurface(out var stack);
        var row = new Border { Padding = new Thickness(18, 18, 18, 18) };
        row.Child = new TextBlock
        {
            Text = text,
            Style = (Style)FindResource("SubText"),
            Foreground = B(warn ? "Warn" : "Sub"),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        };
        stack.Children.Add(row);
        AppUpdList.Children.Add(card);
    }

    /// <summary>Полноширинная таблица «Обновления программ» (PageAppUpdates): что можно обновить (winget upgrade), галочки,
    /// моноширинный дифф версий, «Обновить» по одной и «Обновить все (N)».</summary>
    private async Task BuildUpdatesCardAsync(bool forceRefresh = false, bool queryIfMissing = true)
    {
        if (_updRunning) return;
        EnsureUpdatesCoordinatorHooked();
        int gen = ++_appUpdBuildGen;
        try
        {
            AppsUpdBar.Children.Clear();
            AppUpdList.Children.Clear();
            _updCurrent = new();
            _updDescriptionRows.Clear();
            _updDescLoader?.Reset();
            if (forceRefresh)
                _updateCoordinator.ResetUpdatesViewSession();

            var cachedSnapshot = !forceRefresh && !_updateCoordinator.IsListCheckInFlight
                ? _updateCoordinator.TryGetCachedList()
                : null;
            bool hasCachedResult = cachedSnapshot != null && (cachedSnapshot.Updates != null || !cachedSnapshot.WingetAvailable);
            List<Apps.WingetUpdate>? all = hasCachedResult
                ? cachedSnapshot!.Updates
                : (!forceRefresh && !_updateCoordinator.IsListCheckInFlight && _updateCoordinator.ListVersion == 0 ? _updLast : null);
            bool isPartial = hasCachedResult ? cachedSnapshot!.IsPartial : (all != null && _updListIsPartial);
            bool wingetAvailable = hasCachedResult ? cachedSnapshot!.WingetAvailable : _wingetOk;
            long? listVersionSnapshot = hasCachedResult ? cachedSnapshot!.Version : null;
            // Значки обновлений сверяются с установленными программами и пакетами Appx: берём уже готовый
            // список, а если его нет — загружаем в фоне, чтобы не оставлять обновления без значков.
            List<InstalledApp>? installed = _unLoaded ? _unApps : Uninstall.TryGetCachedList();
            Task<List<InstalledApp>>? installedTask = installed == null ? Task.Run(() => Uninstall.List()) : null;

            if (!hasCachedResult && all == null && (queryIfMissing || forceRefresh || _updateCoordinator.IsListCheckInFlight))
            {
                AppUpdSub.Text = "Проверяю обновления…";
                AppUpdSub.Foreground = B("Sub");
                BtnAppUpdCheck.IsEnabled = false;
                BtnAppUpdAll.IsEnabled = false;
                AppUpdList.Children.Add(new TextBlock { Text = "Проверяю доступные обновления…", Foreground = B("Sub"), Margin = new Thickness(2, 4, 0, 0) });

                var listResult = await _updateCoordinator.GetUpdatesAsync(forceRefresh: forceRefresh);
                if (_isClosed || _updRunning || gen != _appUpdBuildGen)
                    return;
                if (!_updateCoordinator.IsListResultCurrent(listResult))
                {
                    _updUiDirty = true;
                    if (PageAppUpdates.IsVisible && (_updateCoordinator.TryGetCachedList() != null || _updateCoordinator.IsListCheckInFlight))
                        _ = BuildUpdatesCardAsync(forceRefresh: false);
                    return;
                }
                wingetAvailable = listResult.WingetAvailable;
                all = listResult.Updates;
                isPartial = listResult.IsPartial;
                listVersionSnapshot = listResult.Version;
                _wingetOk = wingetAvailable;
                _homeWingetAvailable = wingetAvailable;
                _homeUpdCheckedOnce = true;
            }

            if (installedTask != null)
            {
                installed = await installedTask;
                if (_isClosed || _updRunning || gen != _appUpdBuildGen) return;
                if (listVersionSnapshot.HasValue && _updateCoordinator.ListVersion != listVersionSnapshot.Value) return;
            }

            if (!wingetAvailable)
            {
                _updLast = null;
                _updListIsPartial = false;
                _updUiDirty = false;
                _appUpdatesCount = 0;
                OnAppUpdatesCountChanged(0);
                RenderUpdatesEmpty("Для проверки обновлений включи автоматическую установку программ (winget).", warn: true);
                if (PageHome.IsVisible) RenderHomeUpdates();
                return;
            }

            var catalogById = Apps.Load()
                .Where(a => !string.IsNullOrEmpty(a.winget))
                .GroupBy(a => a.winget!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            AppUpdList.Children.Clear();
            _updLast = all;
            _updListIsPartial = isPartial;

            // Filter stuck, ignored apps, and skipped versions (a newer/different version supersedes a skipped version).
            var stuckMap = _settings.UpdStuck ??= new();
            var ignoredList = _settings.UpdIgnored ??= new();
            var skippedMap = _settings.UpdSkippedVersions ??= new();
            List<Apps.WingetUpdate> stuck = new();
            List<Apps.WingetUpdate>? list = all;
            if (all != null)
            {
                bool dirty = false;
                if (!isPartial)
                {
                    foreach (var k in stuckMap.Keys.ToList())
                        if (!all.Any(u => u.Id.Equals(k, StringComparison.OrdinalIgnoreCase) && u.From == stuckMap[k]))
                        {
                            stuckMap.Remove(k);
                            dirty = true;
                        }
                    if (Apps.PruneStaleSkippedVersions(skippedMap, all) > 0) dirty = true;
                }
                if (dirty) _settings.Save();

                var filtered = Apps.FilterUpdates(all, stuckMap, ignoredList, skippedMap);
                stuck = filtered.Stuck;
                list = filtered.Available;
            }

            _appUpdatesCount = list?.Count ?? 0;
            OnAppUpdatesCountChanged(_appUpdatesCount);

            if (list == null || list.Count == 0)
            {
                _updUiDirty = false;
                RenderUpdatesEmpty(
                    list == null ? "Не получилось проверить обновления. Попробуй через минуту." :
                    isPartial ? "В доступных источниках обновлений не найдено. Проверены не все источники." :
                    "Доступных через установщик обновлений не найдено.",
                    warn: list == null || isPartial);
                AddStuck(stuck, installed, catalogById);
                AddIgnoredAndSkippedSection(installed, catalogById);
                if (PageHome.IsVisible) RenderHomeUpdates();
                return;
            }

            _updCurrent = list;
            // новые программы в списке — сразу отмечены; снятые галочки помним
            foreach (var u in list) if (_updSeen.Add(u.Id)) _updSel.Add(u.Id);
            if (!isPartial) _updSel.IntersectWith(list.Select(u => u.Id));

            var checks = new List<CheckBox>();
            var headRow = new DockPanel { Margin = new Thickness(2, 2, 2, 8) };
            var countLabel = new TextBlock
            {
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
            DockPanel.SetDock(countLabel, Dock.Right);
            headRow.Children.Add(countLabel);

            var leftHead = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var allCb = new CheckBox
            {
                Style = (Style)FindResource("Check"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                ToolTip = "Отметить все / снять все"
            };
            leftHead.Children.Add(allCb);
            leftHead.Children.Add(new TextBlock
            {
                Text = "ДОСТУПНЫЕ ОБНОВЛЕНИЯ",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center
            });
            headRow.Children.Add(leftHead);
            AppUpdList.Children.Add(headRow);

            bool sync = false;
            void Refresh()
            {
                int n = list.Count(u => _updSel.Contains(u.Id));
                AppUpdSub.Text = $"Найдено обновлений: {list.Count}" + (isPartial ? " · проверены не все источники" : "");
                AppUpdSub.Foreground = B(isPartial ? "Warn" : "Sub");
                countLabel.Text = $"{n} ИЗ {list.Count}";
                BtnAppUpdAll.Content = n == 0 ? "Обновить все" : n == list.Count ? $"Обновить все ({n})" : $"Обновить отмеченные ({n})";
                BtnAppUpdAll.IsEnabled = n > 0;
                sync = true; allCb.IsChecked = n == list.Count ? true : n == 0 ? false : null; sync = false;
            }
            allCb.Click += (_, _) =>
            {
                if (sync) return;
                bool on = list.Any(u => !_updSel.Contains(u.Id));
                foreach (var u in list) if (on) _updSel.Add(u.Id); else _updSel.Remove(u.Id);
                foreach (var c in checks) c.IsChecked = on;
                Refresh();
            };

            var surface = MakeGroupedSurface(out var stack);
            var descTargets = new List<UpdateDescriptionTarget>();
            foreach (var u in list)
            {
                var upd = u;
                var row = new Border { Style = (Style)FindResource("RowStatic"), Padding = new Thickness(14, 9, 14, 9), MinHeight = 46 };
                var dp = new DockPanel();

                var cb = new CheckBox
                {
                    Style = (Style)FindResource("Check"),
                    IsChecked = _updSel.Contains(u.Id),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 12, 0),
                    ToolTip = "Обновить вместе с остальными отмеченными"
                };
                cb.Click += (_, _) => { if (cb.IsChecked == true) _updSel.Add(upd.Id); else _updSel.Remove(upd.Id); Refresh(); };
                checks.Add(cb);
                DockPanel.SetDock(cb, Dock.Left);
                dp.Children.Add(cb);

                var ico = UpdateRowIcon(u, installed, catalogById);
                DockPanel.SetDock(ico, Dock.Left);
                dp.Children.Add(ico);

                var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                DockPanel.SetDock(right, Dock.Right);

                var ver = new TextBlock
                {
                    FontFamily = MonoFont,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 14, 0)
                };
                ver.Inlines.Add(new System.Windows.Documents.Run(u.From) { Foreground = B("Sub") });
                ver.Inlines.Add(new System.Windows.Documents.Run("  →  ") { Foreground = B("Sub") });
                ver.Inlines.Add(new System.Windows.Documents.Run(u.To) { Foreground = B("Accent"), FontWeight = FontWeights.SemiBold });
                right.Children.Add(ver);

                var one = new Button
                {
                    Content = "Обновить",
                    Style = (Style)FindResource("ActionInstall"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                one.Click += (_, _) => Fire(() => RunUpgradesAsync(new List<Apps.WingetUpdate> { upd }), "Обновление программы");
                right.Children.Add(one);

                var more = new Button
                {
                    Content = "⋯",
                    Style = (Style)FindResource("GhostCompact"),
                    Margin = new Thickness(4, 0, 0, 0),
                    Padding = new Thickness(8, 4, 8, 4),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Пропустить версию или игнорировать программу"
                };
                var menu = new ContextMenu();
                var skipItem = new MenuItem { Header = $"Пропустить эту версию ({upd.To})" };
                skipItem.Click += (_, _) =>
                {
                    var skipped = _settings.UpdSkippedVersions ??= new();
                    Apps.SkipUpdateVersion(skipped, upd.Id, upd.To);
                    _updSel.Remove(upd.Id);
                    _settings.Save();
                    SetStatus($"«{upd.Name}» ({upd.To}) пропущено до следующей версии");
                    _ = BuildUpdatesCardAsync();
                };
                var ignoreItem = new MenuItem { Header = "Игнорировать приложение" };
                ignoreItem.Click += (_, _) =>
                {
                    var ignored = _settings.UpdIgnored ??= new();
                    var skipped = _settings.UpdSkippedVersions ??= new();
                    Apps.IgnoreUpdateApp(ignored, skipped, upd.Id);
                    _updSel.Remove(upd.Id);
                    _settings.Save();
                    SetStatus($"Обновления «{upd.Name}» игнорируются");
                    _ = BuildUpdatesCardAsync();
                };
                menu.Items.Add(skipItem);
                menu.Items.Add(ignoreItem);
                more.Click += (_, _) =>
                {
                    menu.PlacementTarget = more;
                    menu.IsOpen = true;
                };
                right.Children.Add(more);
                dp.Children.Add(right);

                var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
                sp.Children.Add(new TextBlock
                {
                    Text = u.Name,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = B("Text"),
                    TextWrapping = TextWrapping.Wrap,
                    ToolTip = u.Name
                });
                var noteTb = new TextBlock
                {
                    FontSize = 12,
                    Foreground = B("Accent"),
                    Opacity = 0.9,
                    Margin = new Thickness(0, 2, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                    Visibility = Visibility.Collapsed
                };
                sp.Children.Add(noteTb);
                if (_updateCoordinator.TryGetCachedDescription(upd.Id, upd.To, out var cachedNote))
                {
                    if (!string.IsNullOrWhiteSpace(cachedNote))
                    {
                        noteTb.Text = cachedNote;
                        noteTb.ToolTip = cachedNote;
                        noteTb.Visibility = Visibility.Visible;
                    }
                }
                else
                {
                    _updDescriptionRows.Add((row, noteTb, upd));
                    descTargets.Add(new UpdateDescriptionTarget(
                        upd.Id,
                        upd.To,
                        desc => ApplyReleaseHighlight(noteTb, desc, gen)));
                }
                if (!string.IsNullOrWhiteSpace(u.Id))
                {
                    sp.Children.Add(new TextBlock
                    {
                        Text = u.Id,
                        FontFamily = MonoFont,
                        FontSize = 12,
                        Foreground = B("Sub"),
                        Opacity = 0.78,
                        Margin = new Thickness(0, 1, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                dp.Children.Add(sp);

                row.Child = dp;
                stack.Children.Add(row);
            }
            UpdateGroupDividers(stack);
            AppUpdList.Children.Add(surface);
            _updDescLoader?.Reset(descTargets);

            Refresh();
            AddStuck(stuck, installed, catalogById);
            AddIgnoredAndSkippedSection(installed, catalogById);
            _updUiDirty = false;
            if (PageAppUpdates.IsVisible)
                ScheduleVisibleUpdateDescriptions(gen);
            if (PageHome.IsVisible)
                RenderHomeUpdates();
        }
        catch (Exception ex)
        {
            Log.Warn($"Не удалось загрузить обновления программ ({ex.GetType().Name}).");
            if (!_isClosed && gen == _appUpdBuildGen)
                RenderUpdatesEmpty("Не удалось загрузить список обновлений. Попробуй ещё раз.", warn: true);
        }
        finally
        {
            if (!_isClosed && gen == _appUpdBuildGen)
                BtnAppUpdCheck.IsEnabled = true;
        }
    }

    private List<Apps.WingetUpdate>? _updLast;   // последний ответ winget (null — не ответил)
    private bool _updListIsPartial;

    /// <summary>Блок «winget не может обновить»: программа после «обновления» осталась той же версии.</summary>
    private void AddStuck(List<Apps.WingetUpdate>? stuck, List<InstalledApp>? installed, Dictionary<string, AppItem> catalogById)
    {
        // скрытые пользователем («✕») — не показываем, пока у программы не выйдет другая версия (To)
        var hidden = _settings.UpdStuckHidden ??= new(StringComparer.OrdinalIgnoreCase);
        if (_updLast != null && !_updListIsPartial)   // забываем скрытое только после полной проверки
        foreach (var k in hidden.Keys.ToList())
            if (stuck == null || !stuck.Any(u => u.Id.Equals(k, StringComparison.OrdinalIgnoreCase) && u.To == hidden[k])) { hidden.Remove(k); _settings.Save(); }
        stuck = stuck?.Where(u => !hidden.Any(kv => kv.Key.Equals(u.Id, StringComparison.OrdinalIgnoreCase) && kv.Value == u.To)).ToList();
        if (stuck == null || stuck.Count == 0) return;

        var head = GroupHeader("Требуют ручного обновления", stuck.Count, stuck.Count, first: false);
        AppUpdList.Children.Add(head);
        var note = new TextBlock
        {
            Text = "Эти программы нужно обновить в самой программе или в Microsoft Store:",
            Style = (Style)FindResource("SubText"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 8)
        };
        AppUpdList.Children.Add(note);

        var surface = MakeGroupedSurface(out var stack);
        var rows = new List<Border>();
        foreach (var u in stuck)
        {
            var upd = u;
            var row = new Border { Style = (Style)FindResource("RowStatic"), Padding = new Thickness(14, 10, 14, 10), Opacity = 0.85, Tag = "stuck" };
            rows.Add(row);
            var dp = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(right, Dock.Right);

            var ver = new TextBlock { FontFamily = MonoFont, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Foreground = B("Sub"), Text = $"{u.From}  →  {u.To}" };
            right.Children.Add(ver);

            var again = new Button { Content = "Ещё раз", Style = (Style)FindResource("GhostCompact"), VerticalAlignment = VerticalAlignment.Center,
                                     ToolTip = "Попробовать обновить ещё раз" };
            again.Click += (_, _) => Fire(() => RunUpgradesAsync(new List<Apps.WingetUpdate> { upd }), "Обновление программы");
            right.Children.Add(again);

            var hide = new Button { Content = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 11, Style = (Style)FindResource("GhostCompact"),
                                    Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                                    ToolTip = "Скрыть до выхода новой версии программы" };
            hide.Click += (_, _) =>
            {
                hidden[upd.Id] = upd.To; _settings.Save();
                stack.Children.Remove(row); rows.Remove(row);
                UpdateGroupDividers(stack);
                if (rows.Count == 0)
                {
                    AppUpdList.Children.Remove(head);
                    AppUpdList.Children.Remove(note);
                    AppUpdList.Children.Remove(surface);
                }
                SetStatus($"«{upd.Name}» скрыто до следующей версии");
            };
            right.Children.Add(hide);
            dp.Children.Add(right);

            var ico = UpdateRowIcon(u, installed, catalogById);
            DockPanel.SetDock(ico, Dock.Left);
            dp.Children.Add(ico);

            dp.Children.Add(new TextBlock { Text = u.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, ToolTip = u.Name });
            row.Child = dp;
            stack.Children.Add(row);
        }
        UpdateGroupDividers(stack);
        AppUpdList.Children.Add(surface);
    }

    private void ScheduleVisibleUpdateDescriptions(int expectedGen)
    {
        if (_isClosed || !PageAppUpdates.IsVisible || expectedGen != _appUpdBuildGen || _updDescriptionRows.Count == 0)
            return;

        Dispatcher.BeginInvoke(
            new Action(() => SyncVisibleUpdateDescriptions(expectedGen)),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void SyncVisibleUpdateDescriptions(int expectedGen)
    {
        if (_isClosed || !PageAppUpdates.IsVisible || _updRunning || expectedGen != _appUpdBuildGen)
            return;
        if (_updDescLoader == null || _updDescriptionRows.Count == 0 || AppUpdScroll == null)
            return;
        if (!AppUpdScroll.IsVisible || AppUpdScroll.ViewportHeight <= 0)
            return;

        _updDescLoader.SyncViewport(
            viewportTop: 0,
            viewportHeight: AppUpdScroll.ViewportHeight,
            getRowBounds: index =>
            {
                if (index < 0 || index >= _updDescriptionRows.Count)
                    return default;
                var row = _updDescriptionRows[index].Row;
                // Measure the row container itself, NEVER the initially-Collapsed description TextBlock.
                if (!row.IsVisible || row.ActualHeight <= 0 || !AppUpdScroll.IsAncestorOf(row))
                    return default;
                var topLeft = row.TranslatePoint(new Point(0, 0), AppUpdScroll);
                return new UpdateRowBounds(topLeft.Y, topLeft.Y + row.ActualHeight, IsRowVisible: true);
            });
    }

    private void ApplyReleaseHighlight(TextBlock target, string description, int expectedGen)
    {
        if (_isClosed || !PageAppUpdates.IsVisible || expectedGen != _appUpdBuildGen) return;
        if (string.IsNullOrWhiteSpace(description)) return;
        target.Text = description;
        target.ToolTip = description;
        target.Visibility = Visibility.Visible;
    }

    private Task RunUpgradesAsync(List<Apps.WingetUpdate> list)
    {
        var snapshot = UpgradeBatchRunner.PrepareBatch(list);
        if (snapshot.Count == 0) return Task.CompletedTask;
        return SubmitOrExecuteSnapshotAsync(
            snapshot.Count == 1 ? $"Обновление {snapshot[0].Name}" : $"Обновление программ ({snapshot.Count})",
            "apps:upgrade",
            snapshot,
            snapshot.Select(u => u.Id),
            ExecuteUpgradesAsync);
    }

    private async Task ExecuteUpgradesAsync(List<Apps.WingetUpdate> snapshot)
    {
        if (snapshot.Count == 0) return;
        if (BlockedByWinInstall("Обнови программы")) return;

        // Re-check applicability against latest known updates so items already upgraded while queued are not re-run.
        var applicable = snapshot;
        if (_updLast != null)
        {
            var latestById = _updLast
                .Where(u => !string.IsNullOrWhiteSpace(u.Id))
                .GroupBy(u => u.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            applicable = UpgradeBatchRunner.PrepareBatch(
                snapshot.Where(u => latestById.ContainsKey(u.Id)).Select(u => latestById[u.Id]));
            if (applicable.Count == 0)
            {
                SetStatus(_updListIsPartial ? "Выбранные программы отсутствуют в неполном списке обновлений" :
                    "Выбранные программы уже обновлены", detectError: false);
                await BuildUpdatesCardAsync(forceRefresh: false);
                return;
            }
        }

        if (AppUpdateBatch.RequiresConfirmation(applicable.Count, _drainingQueue) && !Ask($"Обновить программы ({applicable.Count})?\n\nЗапущенные программы лучше закрыть, чтобы не потерять несохранённые данные. Это может занять несколько минут.", "Merno", MessageBoxImage.Question, "Обновить")) return;

        EnsureUpdatesCoordinatorHooked();
        BtnAppUpdCheck.IsEnabled = false;
        BtnAppUpdAll.IsEnabled = false;
        foreach (var el in AppUpdList.Children.OfType<UIElement>()) el.IsEnabled = false;
        _updProgBar = new ProgressBar { Height = 6, Minimum = 0, Maximum = applicable.Count, Value = 0, Margin = new Thickness(0, 0, 0, 8), Foreground = B("Accent"), Background = B("Surface2"), BorderThickness = new Thickness(0) };
        _updProgText = new TextBlock { Style = (Style)FindResource("SubText"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Text = "Начинаю…", VerticalAlignment = VerticalAlignment.Center };
        var updProgRow = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var updActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(updActions, Dock.Right);
        _updSkipBtn = applicable.Count > 1
            ? new Button
            {
                Content = "Пропустить",
                Style = (Style)FindResource("GhostCompact"),
                Margin = new Thickness(0, 0, 6, 0),
                Padding = new Thickness(10, 4, 10, 4),
                ToolTip = "Отменить текущую загрузку и перейти к следующей программе"
            }
            : null;
        if (_updSkipBtn != null)
        {
            _updSkipBtn.Click += (_, _) => RequestQueueSkipCurrent();
            updActions.Children.Add(_updSkipBtn);
        }
        _updCancelBtn = new Button
        {
            Content = "Отмена",
            Style = (Style)FindResource("ActionNeutral"),
            Padding = new Thickness(12, 4, 12, 4),
            MinHeight = 28,
            ToolTip = applicable.Count > 1 ? "Отменить текущую загрузку и остановить обновления" : "Отменить обновление"
        };
        _updCancelBtn.Click += (_, _) => RequestQueueStop();
        updActions.Children.Add(_updCancelBtn);
        updProgRow.Children.Add(updActions);
        updProgRow.Children.Add(_updProgText);
        AppUpdList.Children.Insert(0, updProgRow);
        AppUpdList.Children.Insert(0, _updProgBar);
        _updItemIndex = 0;
        _updRunning = true;
        _updDescLoader?.CancelAllPending();
        bool ran = false;
        UpgradeBatchResult? batchResult = null;
        Apps.UpdateScan? postScan = null;
        var stuckWorkingCopy = new Dictionary<string, string>(_settings.UpdStuck ?? new(), StringComparer.OrdinalIgnoreCase);

        QueueStart("Обновление", applicable.Select(u => u.Name), canCancelCurrent: true);
        var stop = QueueStopToken;
        try
        {
            ran = await Busy(applicable.Count == 1 ? $"Обновляю {applicable[0].Name}…" : $"Обновляю программы ({applicable.Count})…", () =>
            {
                batchResult = UpgradeBatchRunner.RunItems(
                    applicable,
                    upgradeItem: u =>
                    {
                        using var itemCts = BeginQueueItemToken();
                        try { return Apps.UpgradeItem(u, itemCts.Token); }
                        finally { EndQueueItemToken(); }
                    },
                    isStopRequested: () => stop.IsCancellationRequested || _qStop,
                    verifyPostUpdates: () => (postScan = Apps.ScanUpdates()).ForVerification,
                    stuckMap: stuckWorkingCopy,
                    onItemStarting: (i, u) =>
                    {
                        QueueSet(i, QState.Now);
                        Dispatcher.Invoke(() =>
                        {
                            _updItemIndex = i;
                            _updStep = applicable.Count > 1 ? $"{i + 1} из {applicable.Count}" : "";
                            _updProgBar.Value = i;
                            _updProgText.Text = (_updStep.Length > 0 ? _updStep + " · " : "") + u.Name + ": начинаю";
                            SyncUpgradeCancelButtons();
                        });
                    },
                    onItemState: (i, _, state, note) =>
                        QueueSet(i, state == QState.InstallerWaitCancelled ? QState.Unverified : state, note),
                    onVerifying: startedCount =>
                    {
                        Dispatcher.Invoke(() =>
                        {
                            _updProgBar.Value = startedCount;
                            _updProgText.Text = "Проверяю, что обновилось…";
                            if (_updSkipBtn != null) _updSkipBtn.Visibility = Visibility.Collapsed;
                            if (_updCancelBtn != null) _updCancelBtn.IsEnabled = false;
                        });
                    });

                if (batchResult != null)
                {
                    for (int i = 0; i < batchResult.Items.Count; i++)
                    {
                        var rowUpdate = UpgradeBatchRunner.GetQueueRowUpdate(batchResult.Items[i], batchResult.InstallerMayBeRunning);
                        if (rowUpdate is { } u)
                            QueueSet(i, u.State, u.Note);
                    }
                }
            });
        }
        finally
        {
            _updRunning = false;
            _updStep = "";
            _updCancelBtn = null;
            _updSkipBtn = null;
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            QueueFinish();
        }

        if (_isClosed) return;
        if (!ran || batchResult == null)
        {
            await BuildUpdatesCardAsync(forceRefresh: false);
            return;
        }

        if (batchResult.StuckMapChanged)
        {
            _settings.UpdStuck = new Dictionary<string, string>(stuckWorkingCopy, StringComparer.OrdinalIgnoreCase);
            _settings.Save();
        }

        foreach (var stuckItem in batchResult.Items.Where(x => x.Outcome == UpgradeItemOutcome.Stuck))
            Log.Warn($"{stuckItem.DisplayLabel}: установщик сообщил об успехе, но версия осталась {stuckItem.Update.From}. Обнови в самой программе");

        if (batchResult.IsFullSuccess && batchResult.HasActualUpdates)
            Log.Ok(batchResult.LogSummary);
        else if (batchResult.IsErrorStatus || (!batchResult.VerificationAvailable && !batchResult.InstallerMayBeRunning))
            Log.Warn(batchResult.LogSummary);
        else
            Log.Skip(batchResult.LogSummary);

        if (batchResult.Started.Count > 0 && (batchResult.InstallerMayBeRunning ||
            batchResult.PostUpdates != null || !batchResult.VerificationAvailable))
        {
            _updLast = postScan?.Updates;
            _updListIsPartial = postScan?.IsPartial ?? false;
            _updUiDirty = true;
            if (_updLast != null)
            {
                _updateCoordinator.SetCachedUpdates(wingetAvailable: true, _updLast, _updListIsPartial);
                await BuildUpdatesCardAsync(forceRefresh: false);
            }
            else
            {
                _updateCoordinator.InvalidateUpdatesCache();
                _updCurrent = new();
                _updDescriptionRows.Clear();
                _updDescLoader?.Reset();
                _updUiDirty = false;
                BtnAppUpdCheck.IsEnabled = true;
                RenderUpdatesEmpty(batchResult.InstallerMayBeRunning
                    ? "Установщик может ещё работать. Дождись его завершения и нажми «Проверить»."
                    : "Не получилось проверить версии после обновления. Нажми «Проверить», чтобы обновить список.", warn: true);
            }
        }
        else
        {
            await BuildUpdatesCardAsync(forceRefresh: false);
        }

        if (PageHome.IsVisible) RenderHomeUpdates();
        SetStatus(batchResult.StatusText, detectError: batchResult.IsErrorStatus);
    }

    /// <summary>Компактная адаптивная витрина программ: 3 колонки на широком экране, 2 на обычном, 1 на узком.</summary>
    private System.Windows.Controls.Primitives.UniformGrid MakeShowcaseGrid(bool forApps = false)
    {
        var g = new System.Windows.Controls.Primitives.UniformGrid
        {
            Columns = forApps ? CalcShowcaseColumns(_appsViewColumns, AppsList?.ActualWidth ?? 1200) : 3,
            Margin = new Thickness(0, 0, -8, 4)
        };
        g.SizeChanged += (_, e) =>
        {
            int cols = forApps
                ? CalcShowcaseColumns(_appsViewColumns, e.NewSize.Width)
                : (e.NewSize.Width >= 1080 ? 3 : e.NewSize.Width >= 620 ? 2 : 1);
            if (g.Columns != cols) g.Columns = cols;
        };
        return g;
    }

    private FrameworkElement UpdateRowIcon(Apps.WingetUpdate u, List<InstalledApp>? installed, Dictionary<string, AppItem> catalogById)
    {
        var tones = new[] { "AccentSoft", "Surface2", "Panel" };
        var nm = string.IsNullOrWhiteSpace(u.Name) ? "?" : u.Name;
        int h = 0; foreach (var c in nm) h = h * 31 + c;
        var letter = nm.TrimStart('.', ' ').FirstOrDefault(char.IsLetterOrDigit);
        var box = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = B(tones[Math.Abs(h % tones.Length)]),
            Child = new TextBlock
            {
                Text = char.ToUpper(letter == default ? '?' : letter).ToString(),
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                Foreground = B("Text"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var localSpec = FindLocalUpdateIconSpec(u, installed);
        if (!string.IsNullOrWhiteSpace(localSpec) && FileIcons.TryGetCached(localSpec, out var cachedLocal))
        {
            if (cachedLocal != null)
            {
                box.Background = Brushes.Transparent;
                var img = new Image { Source = cachedLocal, Width = 22, Height = 22 };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                box.Child = img;
                return box;
            }
            LoadUpdateWebIcon(u, catalogById, box);
            return box;
        }

        string? idTail = !string.IsNullOrEmpty(u.Id) && u.Id.Contains('.') ? u.Id[(u.Id.LastIndexOf('.') + 1)..] : u.Id;
        _ = Task.Run<ImageSource?>(async () =>
        {
            string? spec = localSpec ?? Uninstall.FindLocalIcon(u.Name, idTail);
            return !string.IsNullOrWhiteSpace(spec) ? await FileIcons.GetAsync(spec).ConfigureAwait(false) : null;
        }).ContinueWith(t =>
        {
            if (t.Status == TaskStatus.RanToCompletion && t.Result != null)
            {
                box.Background = Brushes.Transparent;
                var img = new Image { Source = t.Result, Width = 22, Height = 22 };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                box.Child = img;
                return;
            }
            LoadUpdateWebIcon(u, catalogById, box);
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return box;
    }

    private static string? FindLocalUpdateIconSpec(Apps.WingetUpdate u, List<InstalledApp>? installed)
    {
        if (installed == null || installed.Count == 0) return null;
        static string Norm(string s) => new(s.Where(char.IsLetterOrDigit).ToArray());
        var uNorm = Norm(u.Name);
        var idTail = u.Id.Contains('.') ? u.Id[(u.Id.LastIndexOf('.') + 1)..] : u.Id;
        var idTailNorm = Norm(idTail);

        var match = installed.FirstOrDefault(a => !string.IsNullOrEmpty(a.Icon) && string.Equals(a.Name, u.Name, StringComparison.OrdinalIgnoreCase))
                 ?? installed.FirstOrDefault(a => !string.IsNullOrEmpty(a.Icon) && !string.IsNullOrEmpty(a.Pkg) &&
                        (u.Id.StartsWith(a.Pkg, StringComparison.OrdinalIgnoreCase) || a.Pkg.StartsWith(u.Id, StringComparison.OrdinalIgnoreCase)))
                 ?? installed.FirstOrDefault(a => !string.IsNullOrEmpty(a.Icon) && u.Name.Length >= 3 &&
                        (a.Name.StartsWith(u.Name + " ", StringComparison.OrdinalIgnoreCase) ||
                         a.Name.StartsWith(u.Name + "-", StringComparison.OrdinalIgnoreCase) ||
                         u.Name.StartsWith(a.Name + " ", StringComparison.OrdinalIgnoreCase)))
                 ?? installed.FirstOrDefault(a => !string.IsNullOrEmpty(a.Icon) && uNorm.Length >= 4 &&
                        (Norm(a.Name).StartsWith(uNorm, StringComparison.OrdinalIgnoreCase) ||
                         (idTailNorm.Length >= 4 && Norm(a.Name).StartsWith(idTailNorm, StringComparison.OrdinalIgnoreCase))));
        return match?.Icon;
    }

    private void LoadUpdateWebIcon(Apps.WingetUpdate u, Dictionary<string, AppItem> catalogById, Border box)
    {
        if (!string.IsNullOrEmpty(u.Id) && catalogById.TryGetValue(u.Id, out var cat))
        {
            Fire(() => LoadIcon(cat, box), "Значок обновления");
            return;
        }
        if (string.IsNullOrEmpty(u.Id)) return;
        bool storeId = u.Id.Length is >= 10 and <= 16 && !u.Id.Contains('.');
        var item = new AppItem
        {
            name = u.Name,
            winget = u.Id,
            url = storeId ? "ms-windows-store://pdp/?ProductId=" + u.Id : "https://winstall.app/apps/" + u.Id
        };
        Fire(() => LoadIcon(item, box), "Значок обновления");
    }

    private FrameworkElement AppIcon(AppItem a, double size = 24)
    {
        var tones = new[] { "AccentSoft", "Surface2", "Panel" };
        var nm = a.name ?? "?";
        int h = 0; foreach (var c in nm) h = h * 31 + c;
        var letter = nm.TrimStart('.', ' ').FirstOrDefault(char.IsLetterOrDigit);
        var box = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
                               Background = B(tones[Math.Abs(h % tones.Length)]),
                               Child = new TextBlock { Text = char.ToUpper(letter == default ? '?' : letter).ToString(), FontWeight = FontWeights.SemiBold, FontSize = size >= 30 ? 14 : 12,
                                                       Foreground = B("Text"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var mem = Apps.TryGetMemoryCachedIcon(a);
        if (mem != null)
            SetBoxIcon(box, mem, isWeb: true);
        else
            Fire(() => LoadIcon(a, box), "Значок программы");
        return box;
    }

    private static readonly Dictionary<string, string> AppDetailTip = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Быстрая помощь"] = "Удалённое подключение к экрану другого человека. Разрешайте доступ только тем, кому доверяете.",
        ["Карты"] = "Работают без интернета после предварительной загрузки нужного региона в приложении.",
        ["Терминал"] = "Окно со вкладками для PowerShell, командной строки и других оболочек.",
        ["KeePassXC"] = "Локальный менеджер паролей. Файл базы при желании можно синхронизировать через облако.",
        ["Java 8"] = "Обычно для Minecraft 1.16.5 и более ранних версий (зависит от сборки и лаунчера).",
        ["Java 17"] = "Обычно для Minecraft 1.18–1.20.4 (зависит от сборки и лаунчера).",
        ["Java 21"] = "Обычно для Minecraft 1.20.5–1.21.11 и программ (уточняйте требования сборки).",
        ["Java 25"] = "Обычно для Minecraft 26.1 и новее (старым сборкам может не подойти).",
        ["MSI Afterburner"] = "Мониторинг и разгон видеокарты (частоты и напряжения только для опытных).",
        ["Display Driver Uninstaller (DDU)"] = "Удаление драйвера видеокарты и оставшихся файлов. Обычно нужно только при проблемах с драйвером.",
        ["StartAllBack"] = "Меняет меню «Пуск» и панель задач. Совместимость зависит от версии Windows.",
        ["ExplorerPatcher"] = "Меняет панель задач и «Пуск». Совместимость зависит от обновлений Windows.",
        ["Hiddify"] = "Сетевой клиент с поддержкой современных протоколов (для опытных пользователей)."
    };

    private static string? BuildAppInfoTip(AppItem a, bool isInst)
    {
        var lines = new List<string>(5);
        if (!string.IsNullOrWhiteSpace(a.name) && AppDetailTip.TryGetValue(a.name, out var detail))
            lines.Add(detail);
        else if (!string.IsNullOrWhiteSpace(a.desc))
            lines.Add(a.desc);
        if (!string.IsNullOrWhiteSpace(a.category))
            lines.Add("Раздел: " + a.category);
        if (string.Equals(a.loader, "spotify", StringComparison.OrdinalIgnoreCase))
        {
            lines.Add("Установка: через сторонний каталог LoaderSpot (с проверкой цифровой подписи Spotify).");
            if (!string.IsNullOrWhiteSpace(a.winget))
                lines.Add("При неудаче будет попытка поставить автоматически через установщик Windows.");
        }
        else if (!string.IsNullOrWhiteSpace(a.winget))
        {
            lines.Add(string.Equals(a.source, "msstore", StringComparison.OrdinalIgnoreCase)
                ? "Установка: Merno установит автоматически из Microsoft Store."
                : "Установка: Merno установит автоматически.");
        }
        else if (!string.IsNullOrWhiteSpace(a.url))
        {
            bool downloadPage = a.url.Contains("github.com", StringComparison.OrdinalIgnoreCase)
                || a.url.Contains("winstall.app", StringComparison.OrdinalIgnoreCase);
            lines.Add(downloadPage ? "Установка: откроется страница загрузки." : "Установка: откроется официальный сайт.");
        }
        if (isInst)
            lines.Add("Статус: уже установлено на этом компьютере.");
        else if (!string.IsNullOrWhiteSpace(a.url) && Uri.TryCreate(a.url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
            lines.Add("Сайт: " + u.Host.Replace("www.", "", StringComparison.OrdinalIgnoreCase));
        return lines.Count > 0 ? string.Join("\n", lines) : null;
    }

    private Border AppRow(AppItem a, bool isInst, string siteLabel, List<(AppItem App, Action? MarkDone)>? track = null, string installLabel = "Установить", bool removable = false, bool showUninstall = false,
                          HashSet<string>? selectableSet = null, Action<CheckBox>? register = null, bool grouped = false, bool compactSingleLine = false, bool card = false)
    {
        var rowStyle = (Style)FindResource(selectableSet != null ? "Row" : "RowStatic");
        Border row;
        if (card)
        {
            row = new Border
            {
                Style = rowStyle,
                Padding = new Thickness(12, 10, 12, 10),
                MinHeight = 52
            };
        }
        else if (grouped)
        {
            row = new Border
            {
                Style = rowStyle,
                Padding = compactSingleLine ? new Thickness(14, 8, 14, 8) : new Thickness(14, 9, 14, 9),
                MinHeight = compactSingleLine ? 44 : 46
            };
        }
        else
        {
            row = new Border { Style = rowStyle };
        }
        var dp = new DockPanel();
        var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = card ? new Thickness(0) : new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(btns, Dock.Right);
        // спокойный статус «Установлено» справа от названия с заметным отступом, чтобы не сливался
        var state = new TextBlock
        {
            Text = "Установлено",
            Foreground = B("Ok"),
            Opacity = 0.82,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Visibility = isInst ? Visibility.Visible : Visibility.Collapsed
        };
        const double actionBtnMinWidth = 92;
        // Spotify ставится своим установщиком, поэтому кнопка есть даже без winget
        bool canAuto = a.loader == "spotify" || (_wingetOk && !string.IsNullOrEmpty(a.winget));
        if (canAuto && !isInst)
        {
            var inst = new Button
            {
                Content = installLabel,
                Style = (Style)FindResource("ActionInstall"),
                MinWidth = actionBtnMinWidth,
                VerticalAlignment = VerticalAlignment.Center
            };
            Action onInstalled = () =>
            {
                track?.RemoveAll(x => x.App == a);
                if (showUninstall || removable)
                {
                    if (row.Parent != null)
                    {
                        var next = AppRow(a, true, siteLabel, track, installLabel, removable, showUninstall, selectableSet, register, grouped, compactSingleLine, card);
                        if (!card) next.BorderThickness = row.BorderThickness;
                        SwapRow(row, next);
                    }
                }
                else
                {
                    state.Text = "Установлено";
                    state.Visibility = Visibility.Visible;
                    inst.Visibility = Visibility.Collapsed;
                }
            };
            RegisterAppInstallButton(inst, a, installLabel, selectableSet, canAuto, onInstalled);
            inst.Click += (_, _) => Fire(() => RunSingleAppInstallAsync(
                a,
                inst,
                installLabel,
                selectableSet,
                canAuto,
                onInstalled: onInstalled), $"Установка {a.name}");
            btns.Children.Add(inst);
            // для «Установить всё нужное»: отметить строку установленной снаружи
            track?.Add((a, () => { state.Text = "Установлено"; state.Visibility = Visibility.Visible; inst.Visibility = Visibility.Collapsed; }));
        }
        else track?.Add((a, null));
        if (removable && isInst)
        {   // «Компоненты»: равновесная кнопка «Удалить» рядом со статусом
            var del = new Button { Content = "Удалить", Style = (Style)FindResource("ActionRemove"), MinWidth = actionBtnMinWidth, VerticalAlignment = VerticalAlignment.Center };
            del.Click += (_, _) => Fire(() => RemoveRuntimeAsync(a, row), "Удаление компонента");
            btns.Children.Add(del);
        }
        if (showUninstall && isInst)
        {   // «Программы»: установлена — «Удалить», нет — «Установить» (после действия строка перерисовывается)
            var del = new Button { Content = "Удалить", Style = (Style)FindResource("ActionRemove"), MinWidth = actionBtnMinWidth, VerticalAlignment = VerticalAlignment.Center };
            var uninstallReq = new CatalogUninstallRequest(
                a, row, del, siteLabel, track, installLabel, removable, showUninstall,
                selectableSet, register, grouped, compactSingleLine, card, canAuto);
            del.Click += (_, _) => EnqueueOrRunSnapshot(
                $"Удаление {a.name}",
                "apps:uninstall",
                uninstallReq,
                new[] { CatalogAppTargetId(a) },
                UninstallCatalogAppAsync);
            btns.Children.Add(del);
        }
        bool hasMore = false;
        if (!string.IsNullOrEmpty(a.url))
        {
            // «Сайт» — редкое действие: прячем в «⋯», чтобы в строке была одна понятная кнопка
            string url = a.url;
            bool onlySite = !btns.Children.OfType<Button>().Any();
            if (onlySite)
            {   // программу Merno не ставит сама — «Сайт» спокойная нейтральная кнопка (белый тон)
                var site = new Button { Content = siteLabel, Style = (Style)FindResource("ActionNeutral"), MinWidth = actionBtnMinWidth, VerticalAlignment = VerticalAlignment.Center, ToolTip = url };
                site.Click += (_, _) => Sh.Open(url);
                btns.Children.Add(site);
            }
            else
            {
                var more = new Button { Content = "\uE712", FontFamily = (FontFamily)FindResource("Icons"), Style = (Style)FindResource("Ghost"), Width = 24, Height = 24, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Дополнительные действия" };
                if (ActiveTheme.IsNewYear) more.Foreground = MoreIceBrush;
                var menu = new ContextMenu();
                var mi = new MenuItem { Header = siteLabel == "Сайт" ? "Открыть сайт программы" : siteLabel };
                mi.Click += (_, _) => Sh.Open(url);
                menu.Items.Add(mi);
                more.ContextMenu = menu;
                more.Click += (_, _) => { menu.PlacementTarget = more; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true; };
                btns.Children.Add(more);
                hasMore = true;
            }
        }
        if (!hasMore && btns.Children.Count > 0)
        {   // фиксированный слот под «⋯», чтобы колонка кнопок действия шла ровно по вертикали (в карточках и в списке)
            btns.Children.Add(new Border { Width = 24, Height = 24, Margin = new Thickness(4, 0, 0, 0), IsHitTestVisible = false });
        }
        if (card)
        {
            var tile = new DockPanel { LastChildFill = true };
            if (selectableSet != null)
            {
                var cb = new CheckBox
                {
                    Style = (Style)FindResource("Check"),
                    IsChecked = selectableSet.Contains(a.name),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                DockPanel.SetDock(cb, Dock.Left);
                if (!isInst && !canAuto) cb.Visibility = Visibility.Hidden;
                else
                {
                    cb.Checked += (_, _) => OnSelChanged(a.name, selectableSet, true);
                    cb.Unchecked += (_, _) => OnSelChanged(a.name, selectableSet, false);
                    register?.Invoke(cb);
                    AttachRowCheckboxToggle(row, cb);
                }
                tile.Children.Add(cb);
            }

            btns.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(btns, Dock.Right);
            tile.Children.Add(btns);

            var cardIcon = AppIcon(a, size: 28);
            if (cardIcon is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(cardIcon, Dock.Left);
            tile.Children.Add(cardIcon);

            string cardSub = !string.IsNullOrEmpty(a.desc) ? a.desc : (!string.IsNullOrEmpty(a.version) ? "Версия " + a.version : "");
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
            var titleBlock = new TextBlock
            {
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap
            };
            titleBlock.Inlines.Add(new System.Windows.Documents.Run(a.name ?? ""));
            info.Children.Add(new TitleLine(titleBlock, state));

            if (cardSub.Length > 0)
            {
                info.Children.Add(new TextBlock
                {
                    Text = Typo.Nbsp(cardSub) ?? cardSub,
                    FontSize = 12,
                    Foreground = B("Sub"),
                    Opacity = 0.82,
                    Margin = new Thickness(0, 1, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            row.ToolTip = BuildAppInfoTip(a, isInst);

            tile.Children.Add(info);
            row.Child = tile;
            return row;
        }
        if (selectableSet != null)
        {
            var cb = new CheckBox
            {
                Style = (Style)FindResource("Check"), IsChecked = selectableSet.Contains(a.name),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0)
            };
            DockPanel.SetDock(cb, Dock.Left);
            dp.Children.Add(cb);
            // ставится только с сайта (нет winget) — отметить нечего: галочку прячем, место оставляем, чтобы значки стояли ровно
            if (!isInst && !canAuto) cb.Visibility = Visibility.Hidden;
            else
            {
                cb.Checked += (_, _) => OnSelChanged(a.name, selectableSet, true);
                cb.Unchecked += (_, _) => OnSelChanged(a.name, selectableSet, false);
                register?.Invoke(cb);
                AttachRowCheckboxToggle(row, cb);
            }
        }
        var icon = AppIcon(a);
        DockPanel.SetDock(icon, Dock.Left);
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
        var title = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap };
        title.Inlines.Add(new System.Windows.Documents.Run(a.name ?? ""));
        if (!string.IsNullOrEmpty(a.author))
            title.Inlines.Add(new System.Windows.Documents.Run("   автор: " + a.author) { FontWeight = FontWeights.Normal, FontSize = 12, Foreground = B("Accent") });
        string sub = !string.IsNullOrEmpty(a.desc) ? a.desc : $"{(string.IsNullOrEmpty(a.version) ? "" : "Версия " + a.version)}";
        if (compactSingleLine && sub.Length > 0)
        {
            title.Inlines.Add(new System.Windows.Documents.Run("  ·  " + (Typo.Nbsp(sub) ?? sub))
            {
                FontWeight = FontWeights.Normal,
                FontSize = 12,
                Foreground = B("Sub")
            });
            row.ToolTip = BuildAppInfoTip(a, isInst);
        }
        // «★ Проверено» и «Установлено» не сжимаются: раньше них ужимается название
        var trusted = a.trusted ? TagText("Подборка Merno", "Accent") : null;
        var titleTags = new List<UIElement>();
        if (trusted != null) titleTags.Add(trusted);
        titleTags.Add(state);
        sp.Children.Add(new TitleLine(title, titleTags.ToArray()));
        if (!compactSingleLine && sub.Length > 0)
        {
            if (grouped)
            {
                sp.Children.Add(new TextBlock
                {
                    Text = Typo.Nbsp(sub) ?? "",
                    FontSize = 12,
                    Foreground = B("Sub"),
                    Opacity = 0.82,
                    Margin = new Thickness(0, 1, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
                row.ToolTip = BuildAppInfoTip(a, isInst);
            }
            else
            {
                sp.Children.Add(new TextBlock { Text = Typo.Nbsp(sub) ?? "", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = B("Sub"), Margin = new Thickness(0, 3, 0, 0), ToolTip = sub });
            }
        }
        dp.Children.Add(btns); dp.Children.Add(icon); dp.Children.Add(sp);
        row.Child = dp;
        return row;
    }

    private sealed record CatalogUninstallRequest(
        AppItem App,
        Border Row,
        Button Button,
        string SiteLabel,
        List<(AppItem App, Action? MarkDone)>? Track,
        string InstallLabel,
        bool Removable,
        bool ShowUninstall,
        HashSet<string>? SelectableSet,
        Action<CheckBox>? Register,
        bool Grouped,
        bool CompactSingleLine,
        bool Card,
        bool CanAuto);

    private static string CatalogAppTargetId(AppItem a) =>
        !string.IsNullOrWhiteSpace(a.winget) ? a.winget!
        : !string.IsNullOrWhiteSpace(a.match) ? a.match!
        : a.name ?? "";

    /// <summary>
    /// Unified catalog/store uninstall handler for both immediate and queued execution:
    /// checks Windows busy state, re-checks applicability, prompts confirmation, checks running processes, then executes.
    /// </summary>
    private async Task UninstallCatalogAppAsync(CatalogUninstallRequest req)
    {
        await TaskQueue.ExecuteGuardedAsync(
            req,
            isApplicableAsync: r => Task.Run(() => Apps.Installed(new[] { r.App }, onDisk: false, forceAppxRefresh: true).Contains(r.App.name)),
            confirmAsync: r => Task.FromResult(Ask(
                $"Удалить «{r.App.name}» с компьютера?\n\nГде возможно, Merno удалит программу без лишних окон. Если установщик запросит подтверждение, откроется его окно.\n\nЗапущенные программы могут закрыться, несохранённые данные пропадут.",
                $"Удалить {r.App.name}?", MessageBoxImage.Warning, "Удалить")),
            executeAsync: async r =>
            {
                (bool Ok, string? Message) res = (false, null);
                bool still = true;
                r.Button.IsEnabled = false;
                r.Button.Content = "Удаляю…";
                if (!await Busy($"Удаляю {r.App.name}…", () =>
                {
                    res = Apps.Uninstall(r.App);
                    still = Apps.Installed(new[] { r.App }, onDisk: false, forceAppxRefresh: true).Contains(r.App.name);
                }))
                {
                    r.Button.IsEnabled = true;
                    r.Button.Content = "Удалить";
                    return;
                }

                bool failed = !Apps.IsUninstallConfirmed(res.Ok, still);
                if (failed)
                    Warn(res.Ok || string.IsNullOrEmpty(res.Message) ? $"Не получилось удалить {r.App.name}. Удали программу через «Параметры» → «Приложения»." : res.Message);
                else
                {
                    OnAppRowInstalledChanged(r.App, r.SelectableSet, installed: false, r.CanAuto);
                    SetStatus($"Удалено: {r.App.name}");
                }

                if (r.Row.Parent != null)
                {
                    var swapped = AppRow(r.App, failed, r.SiteLabel, r.Track, r.InstallLabel, r.Removable, r.ShowUninstall,
                        r.SelectableSet, r.Register, r.Grouped, r.CompactSingleLine, r.Card);
                    if (!r.Card) swapped.BorderThickness = r.Row.BorderThickness;
                    SwapRow(r.Row, swapped);
                }
                else if (r.App.tab == null && _appsBuilt)
                {
                    RenderAppsCatalog();
                }

                if (!failed) await OfferLeftoverScanAsync(r.App.name, null, null);
            },
            isBlockedByWindowsAsync: () => Task.FromResult(BlockedByWinInstall("Удали программу")),
            ensureProcessesClosedAsync: r => ConfirmCloseRunningAsync(r.App),
            onNotApplicableAsync: r =>
            {
                OnAppRowInstalledChanged(r.App, r.SelectableSet, installed: false, r.CanAuto);
                if (r.Row.Parent != null)
                {
                    var swapped = AppRow(r.App, false, r.SiteLabel, r.Track, r.InstallLabel, r.Removable, r.ShowUninstall,
                        r.SelectableSet, r.Register, r.Grouped, r.CompactSingleLine, r.Card);
                    if (!r.Card) swapped.BorderThickness = r.Row.BorderThickness;
                    SwapRow(r.Row, swapped);
                }
                else if (r.App.tab == null && _appsBuilt)
                {
                    RenderAppsCatalog();
                }
                SetStatus($"«{r.App.name}» уже удалена", detectError: false);
                return Task.CompletedTask;
            });
    }

    private AppInstallQueueState? _appInstallQueueField;
    private AppInstallQueueState _appInstallQueue => _appInstallQueueField ??= new AppInstallQueueState();
    private List<WeakReference<Button>>? _appInstallButtonsField;
    private List<WeakReference<Button>> _appInstallButtons => _appInstallButtonsField ??= new();
    private System.Runtime.CompilerServices.ConditionalWeakTable<Button, AppInstallButtonBinding>? _appInstallButtonDataField;
    private System.Runtime.CompilerServices.ConditionalWeakTable<Button, AppInstallButtonBinding> _appInstallButtonData => _appInstallButtonDataField ??= new();

    private sealed class AppInstallButtonBinding
    {
        public required string TargetId { get; init; }
        public required AppItem App { get; init; }
        public required string RestoreLabel { get; init; }
        public HashSet<string>? SelectableSet { get; init; }
        public bool CanAuto { get; init; }
        public Action? OnInstalled { get; init; }
        public bool Installed { get; set; }
    }

    private void RegisterAppInstallButton(
        Button btn,
        AppItem app,
        string restoreLabel,
        HashSet<string>? selectableSet,
        bool canAuto,
        Action? onInstalled)
    {
        string targetId = CatalogAppTargetId(app);
        if (string.IsNullOrWhiteSpace(targetId)) return;
        bool alreadyTracked = _appInstallButtonData.TryGetValue(btn, out _);
        var binding = new AppInstallButtonBinding
        {
            TargetId = targetId,
            App = app,
            RestoreLabel = restoreLabel,
            SelectableSet = selectableSet,
            CanAuto = canAuto,
            OnInstalled = onInstalled
        };
        _appInstallButtonData.AddOrUpdate(btn, binding);
        if (!alreadyTracked) _appInstallButtons.Add(new WeakReference<Button>(btn));
        ApplyInstallButtonVisualState(btn, binding);
    }

    private void ApplyInstallButtonVisualState(Button btn, AppInstallButtonBinding binding)
    {
        if (binding.Installed) return;
        switch (_appInstallQueue.GetState(binding.TargetId))
        {
            case AppInstallItemState.Installing:
                btn.IsEnabled = false;
                btn.Content = "Устанавливаю…";
                break;
            case AppInstallItemState.Queued:
                btn.IsEnabled = false;
                btn.Content = "В очереди";
                break;
            default:
                btn.IsEnabled = true;
                btn.Content = binding.RestoreLabel;
                break;
        }
    }

    private void SyncAppInstallCardStates()
    {
        if (_isClosed) return;
        for (int i = _appInstallButtons.Count - 1; i >= 0; i--)
        {
            if (!_appInstallButtons[i].TryGetTarget(out var btn) ||
                !_appInstallButtonData.TryGetValue(btn, out var binding))
            {
                _appInstallButtons.RemoveAt(i);
                continue;
            }
            ApplyInstallButtonVisualState(btn, binding);
        }
    }

    private void HandleCatalogAppInstalled(AppItem app, string targetId)
    {
        if (_isClosed) return;
        if (!string.IsNullOrWhiteSpace(app.name) && _appSel.Remove(app.name))
        {
            if (_appChecks.TryGetValue(app.name, out var cb)) cb.IsChecked = false;
        }

        bool updatedSelectable = false;
        for (int i = _appInstallButtons.Count - 1; i >= 0; i--)
        {
            if (!_appInstallButtons[i].TryGetTarget(out var btn) ||
                !_appInstallButtonData.TryGetValue(btn, out var binding))
            {
                _appInstallButtons.RemoveAt(i);
                continue;
            }
            if (!string.Equals(binding.TargetId, targetId, StringComparison.OrdinalIgnoreCase))
                continue;

            binding.Installed = true;
            btn.Content = "Установлено";
            btn.IsEnabled = false;
            OnAppRowInstalledChanged(binding.App, binding.SelectableSet, installed: true, binding.CanAuto);
            updatedSelectable = true;
            binding.OnInstalled?.Invoke();
        }

        if (!updatedSelectable)
            OnAppRowInstalledChanged(app, selectableSet: null, installed: true, canAuto: true);
    }

    private void CancelPendingAppInstallsFromRequestQueue()
    {
        if (_appInstallQueue.IsSessionRunning) return;
        _appInstallQueue.ClearPending();
        SyncAppInstallCardStates();
    }

    /// <summary>Устанавливает программу из каталога или winget (в т.ч. из глобального поиска) через общую живую очередь установки.</summary>
    internal Task<bool> InstallAppFromSearchAsync(AppItem app, Button? triggerBtn = null) =>
        RunSingleAppInstallAsync(app, triggerBtn, triggerBtn?.Content?.ToString() ?? "Установить");

    private Task<bool> RunSingleAppInstallAsync(
        AppItem a,
        Button? triggerBtn,
        string restoreLabel,
        HashSet<string>? selectableSet = null,
        bool canAuto = true,
        Action? onInstalled = null)
    {
        if (a == null) return Task.FromResult(false);
        if (triggerBtn != null)
            RegisterAppInstallButton(triggerBtn, a, restoreLabel, selectableSet, canAuto, onInstalled);
        return EnqueueCatalogAppInstallsAsync(new[] { a }, askBatchConfirm: false);
    }

    private async Task<bool> EnqueueCatalogAppInstallsAsync(
        IReadOnlyList<AppItem> items,
        bool askBatchConfirm = false,
        string? batchConfirmText = null)
    {
        if (items == null || items.Count == 0) return false;
        if (BlockedByWinInstall(items.Count == 1 ? "Установи программу" : "Установи программы")) return false;

        var candidates = new List<AppItem>(items.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int alreadyActiveOrQueued = 0;
        foreach (var app in items)
        {
            if (app == null) continue;
            string id = CatalogAppTargetId(app);
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id)) continue;
            if (_appInstallQueue.GetState(id) != AppInstallItemState.Idle)
            {
                alreadyActiveOrQueued++;
                continue;
            }
            candidates.Add(app);
        }

        if (candidates.Count == 0)
        {
            if (alreadyActiveOrQueued > 0)
            {
                string msg = items.Count == 1
                    ? (_appInstallQueue.GetState(CatalogAppTargetId(items[0])) == AppInstallItemState.Installing
                        ? $"«{items[0].name}» уже устанавливается"
                        : $"«{items[0].name}» уже в очереди на установку")
                    : "Выбранные программы уже устанавливаются или стоят в очереди.";
                SetStatus(msg, detectError: false);
            }
            return false;
        }

        if (askBatchConfirm)
        {
            string prompt = string.IsNullOrWhiteSpace(batchConfirmText)
                ? $"Установить отмеченные программы ({candidates.Count})?\n\nУстановка может занять несколько минут. Установятся только отмеченные программы."
                  + BatchTargets(candidates.Select(a => a.name))
                : batchConfirmText;
            if (!Ask(prompt, "Merno", MessageBoxImage.Question, "Установить"))
                return false;
            if (BlockedByWinInstall("Установи программы")) return false;
        }

        var enq = _appInstallQueue.Enqueue(candidates, CatalogAppTargetId);
        if (enq.Added.Count == 0)
        {
            if (enq.DuplicateCount > 0)
                SetStatus(candidates.Count == 1
                    ? $"«{candidates[0].name}» уже в очереди на установку"
                    : "Выбранные программы уже устанавливаются или стоят в очереди.", detectError: false);
            return false;
        }

        bool selChanged = false;
        foreach (var entry in enq.Added)
        {
            if (entry.App.tab == null && !string.IsNullOrWhiteSpace(entry.App.name) && _appSel.Remove(entry.App.name))
            {
                selChanged = true;
                if (_appChecks.TryGetValue(entry.App.name, out var cb)) cb.IsChecked = false;
            }
        }
        if (selChanged) UpdateSelBars();

        SyncAppInstallCardStates();

        if (enq.AlreadyRunning)
        {
            QueueAppend(enq.Added.Select(x => x.App.name));
            SetStatus(enq.Added.Count == 1
                ? $"Добавлено в очередь установки: {enq.Added[0].App.name}"
                : $"Добавлено в очередь установки программ: {enq.Added.Count}", detectError: false);
            return true;
        }

        if (_requestQueue.ContainsKey("apps:install-session"))
        {
            SetStatus(enq.Added.Count == 1
                ? $"Добавлено в очередь установки: {enq.Added[0].App.name}"
                : $"Добавлено в очередь установки программ: {enq.Added.Count}", detectError: false);
            return true;
        }

        return await SubmitOrExecuteAsync(
            enq.Added.Count == 1 ? $"Установка {enq.Added[0].App.name}" : $"Установка программ ({enq.Added.Count})",
            DrainAppInstallSessionAsync,
            key: "apps:install-session",
            onCancel: CancelPendingAppInstallsFromRequestQueue);
    }

    private async Task DrainAppInstallSessionAsync()
    {
        if (BlockedByWinInstall("Установи программы"))
        {
            _appInstallQueue.ClearPending();
            SyncAppInstallCardStates();
            return;
        }

        if (!_appInstallQueue.TryBeginSession()) return;

        var initialNames = _appInstallQueue.SnapshotPendingNames();
        if (initialNames.Count == 0)
        {
            _appInstallQueue.EndSession();
            return;
        }

        var failed = new List<string>();
        var failedApps = new List<AppItem>();
        var incomplete = new List<string>();
        int totalProcessed = 0;
        int installedCount = 0;
        bool anyCatalogInstalled = false;
        string? lastAppName = null;
        string? lastFailMessage = null;
        bool lastCancelled = false;
        bool installerStillRunning = false;
        int itemIndex = 0;

        Task RetrySessionFailedAsync(List<string> retryNames)
        {
            var retrySet = new HashSet<string>(retryNames, StringComparer.OrdinalIgnoreCase);
            var targets = failedApps.Where(a => retrySet.Contains(a.name)).ToList();
            return targets.Count > 0
                ? EnqueueCatalogAppInstallsAsync(targets, askBatchConfirm: true)
                : RetryInstallAsync(retryNames);
        }

        QueueStart("Установка", initialNames, RetrySessionFailedAsync, card: true, canCancelCurrent: true);
        var stop = QueueStopToken;
        bool ranAny = false;
        try
        {
            while (!_isClosed && !stop.IsCancellationRequested)
            {
                bool ran = await Busy("Устанавливаю программы…", () =>
                {
                    while (!stop.IsCancellationRequested && _appInstallQueue.TryDequeueNext(out var entry) && entry != null)
                    {
                        int idx = Interlocked.Increment(ref itemIndex) - 1;
                        var app = entry.App;
                        totalProcessed++;
                        lastAppName = app.name;
                        QueueSet(idx, QState.Now);
                        Dispatcher.BeginInvoke(new Action(SyncAppInstallCardStates));
                        using var itemCts = BeginQueueItemToken();
                        try
                        {
                            var r = Apps.Install(app, itemCts.Token);
                            if (r.Ok)
                            {
                                installedCount++;
                                if (app.tab == null) anyCatalogInstalled = true;
                                QueueSet(idx, QState.Done);
                                Dispatcher.BeginInvoke(new Action(() => HandleCatalogAppInstalled(app, entry.TargetId)));
                            }
                            else if (r.Message == Sh.InstallerStillRunning)
                            {
                                installerStillRunning = true;
                                QueueSet(idx, QState.Unverified, r.Message);
                                break;
                            }
                            else
                            {
                                failed.Add(app.name);
                                failedApps.Add(app);
                                lastFailMessage = r.Message;
                                QueueSet(idx, QState.Fail, r.Message);
                            }
                        }
                        catch (OperationCanceledException) when (SystemOperation.InstallerFinishing)
                        {
                            installerStillRunning = true;
                            QueueSet(idx, QState.Unverified, Sh.InstallerWaitCancelled);
                            break;
                        }
                        catch (OperationCanceledException) when (itemCts.IsCancellationRequested || stop.IsCancellationRequested)
                        {
                            lastCancelled = true;
                            incomplete.Add(app.name);
                            QueueSet(idx, QState.Cancelled, "Отменено");
                            if (stop.IsCancellationRequested)
                            {
                                var remaining = _appInstallQueue.ClearPending();
                                foreach (var rem in remaining) incomplete.Add(rem.App.name);
                                break;
                            }
                        }
                        catch (Exception ex)
                        {
                            failed.Add(app.name);
                            failedApps.Add(app);
                            lastFailMessage = ForPerson(ex);
                            Log.Warn($"{app.name}: {ex.Message}");
                            QueueSet(idx, QState.Fail, lastFailMessage);
                        }
                        finally
                        {
                            _appInstallQueue.CompleteActive();
                            EndQueueItemToken();
                            Dispatcher.BeginInvoke(new Action(SyncAppInstallCardStates));
                        }
                    }
                });
                ranAny |= ran;

                if (!ran || stop.IsCancellationRequested || installerStillRunning)
                {
                    if (installerStillRunning) _qRetry = null;
                    var leftover = _appInstallQueue.ClearPending();
                    foreach (var rem in leftover) incomplete.Add(rem.App.name);
                    _appInstallQueue.EndSession();
                    break;
                }

                if (_appInstallQueue.TryEndSessionIfEmpty())
                    break;
            }
        }
        finally
        {
            if (_appInstallQueue.IsSessionRunning)
            {
                var leftover = _appInstallQueue.ClearPending();
                foreach (var rem in leftover) incomplete.Add(rem.App.name);
                _appInstallQueue.EndSession();
            }
            if (_q != null && stop.IsCancellationRequested)
            {
                var knownIncomplete = new HashSet<string>(incomplete, StringComparer.OrdinalIgnoreCase);
                foreach (var it in _q)
                {
                    if (it.State is QState.Cancelled or QState.Wait or QState.Stopped && knownIncomplete.Add(it.Name))
                        incomplete.Add(it.Name);
                }
            }
            int queueTotal = _q?.Count ?? totalProcessed;
            if (queueTotal > totalProcessed) totalProcessed = queueTotal;
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            QueueFinish();
            SyncAppInstallCardStates();
        }

        if (_isClosed || !ranAny) return;

        if (installedCount > 0 && anyCatalogInstalled && _appsBuilt)
        {
            if (_searchBox == null || _searchBox.Children.Count == 0)
            {
                _appsBuilt = false;
                await BuildAppsAsync();
            }
            else
            {
                UpdateSelBars();
                if (_wingetOk) _ = BuildUpdatesCardAsync(forceRefresh: true);
            }
        }

        if (installerStillRunning)
            SetStatus($"Очередь остановлена. Установщик «{lastAppName}» может ещё работать. Проверь результат перед повтором.", detectError: false);
        else if (totalProcessed == 1 && lastAppName != null)
        {
            if (lastCancelled && failed.Count == 0)
                SetStatus($"Установка «{lastAppName}» отменена", detectError: false);
            else if (failed.Count == 1)
            {
                SetStatus($"Не получилось установить «{lastAppName}»");
                Info(string.IsNullOrEmpty(lastFailMessage) ? "Не получилось установить программу." : lastFailMessage);
            }
            else if (installedCount == 1)
                SetStatus($"Установлено: {lastAppName}");
        }
        else if (totalProcessed > 1)
        {
            SetStatus(FormatBatchStatus("Установка программ завершена", totalProcessed, failed, incomplete));
        }
    }

    /// <summary>Updates installed sets and group/selection bars after a single-row install or uninstall action.</summary>
    private void OnAppRowInstalledChanged(AppItem a, HashSet<string>? selectableSet, bool installed, bool canAuto)
    {
        if (installed)
            (a.tab == "runtime" ? _runtimeInstalled : _appsInstalled).Add(a.name);
        else
        {
            _appsInstalled.Remove(a.name);
            _runtimeInstalled.Remove(a.name);
            if (!canAuto) selectableSet?.Remove(a.name);
        }

        if (selectableSet == _storeGrp.Sel)
        {
            if (installed) _storeGrp.Installed.Add(a.name);
            else _storeGrp.Installed.Remove(a.name);
            UpdateGroupBar(_storeGrp);
        }
        else if (selectableSet == _drvGrp.Sel)
        {
            if (installed) _drvGrp.Installed.Add(a.name);
            else _drvGrp.Installed.Remove(a.name);
            UpdateGroupBar(_drvGrp);
        }

        UpdateSelBars();
        if (a.tab == "runtime")
        {
            UpdateRuntimeAll();
            UpdateRuntimeFilterCounts();
        }
    }

    // ---------- app bundle export/import ("пакет программ") ----------
    private FrameworkElement BuildAppBundleBar()
    {
        var dp = new DockPanel { Margin = new Thickness(2, 2, 2, 8) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);

        var exportBtn = new Button
        {
            Content = "Экспорт пакета",
            Style = (Style)FindResource("GhostCompact"),
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = "Сохранить список ID выбранных (или установленных) программ в JSON"
        };
        exportBtn.Click += (_, _) => ExportAppBundle();
        actions.Children.Add(exportBtn);

        var importBtn = new Button
        {
            Content = "Импорт пакета",
            Style = (Style)FindResource("GhostCompact"),
            ToolTip = "Загрузить список ID программ из JSON и отметить найденные в каталоге"
        };
        importBtn.Click += (_, _) => ImportAppBundle();
        actions.Children.Add(importBtn);

        dp.Children.Add(actions);
        dp.Children.Add(new TextBlock
        {
            Text = "ПАКЕТ ПРОГРАММ",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        return dp;
    }

    private void ExportAppBundle()
    {
        bool fromSelection = _appSel.Count > 0;
        var ids = AppCatalog.BundleIds(_appsAll, _appSel, _appsInstalled);
        if (ids.Count == 0)
        {
            SetStatus(fromSelection
                ? "Среди отмеченных программ нет ID winget для экспорта."
                : "Среди установленных программ каталога нет ID winget для экспорта.");
            return;
        }

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Пакет программ Merno (*.json)|*.json",
            FileName = "merno-app-bundle.json",
            Title = "Экспорт пакета программ"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            string json = Apps.SerializeAppBundle(ids);
            int exportedCount = Apps.ParseAppBundle(json).ValidIds.Count;
            File.WriteAllText(dlg.FileName, json, System.Text.Encoding.UTF8);
            string origin = fromSelection ? "отмеченных" : "установленных";
            SetStatus($"Пакет программ сохранён ({exportedCount} из {origin}).");
        }
        catch (Exception ex)
        {
            Warn("Не удалось сохранить пакет программ: " + ex.Message);
        }
    }

    private void ImportAppBundle()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Пакет программ Merno (*.json)|*.json",
            Title = "Импорт пакета программ"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var info = new FileInfo(dlg.FileName);
            if (info.Length > Apps.MaxAppBundleFileBytes)
            {
                Warn("Файл пакета программ слишком большой.");
                return;
            }
            string json = File.ReadAllText(dlg.FileName, System.Text.Encoding.UTF8);
            var result = Apps.ParseAppBundle(json, Apps.Load());
            if (!result.Ok)
            {
                Warn(result.Error ?? "Не удалось прочитать пакет программ.");
                return;
            }

            int previousCount = _appSel.Count;
            _appSel.UnionWith(AppCatalog.BundleMatches(_appsAll, result.KnownIds));
            int selectedCount = _appSel.Count - previousCount;
            if (_appsBuilt) RenderAppsCatalog();
            else UpdateSelBars();

            var lines = new List<string>
            {
                $"Найдено в каталоге: {result.KnownIds.Count}. Новых отмечено: {selectedCount}."
            };
            if (result.UnknownIds.Count > 0)
            {
                var sample = string.Join(", ", result.UnknownIds.Take(8));
                string tail = result.UnknownIds.Count > 8 ? $" и ещё {result.UnknownIds.Count - 8}" : "";
                lines.Add($"Неизвестные ID (пропущены): {sample}{tail}.");
            }
            if (result.RejectedEntries.Count > 0)
            {
                lines.Add($"Отклонено некорректных записей: {result.RejectedEntries.Count}.");
            }

            string summary = string.Join("\n", lines);
            if (result.UnknownIds.Count == 0 && result.RejectedEntries.Count == 0)
                SetStatus($"Пакет загружен: отмечено программ ({selectedCount}).");
            else
                Info(summary);
        }
        catch (Exception ex)
        {
            Warn("Не удалось прочитать пакет программ: " + ex.Message);
        }
    }

    // ---------- ignored apps & skipped versions management (PageAppUpdates) ----------
    private void AddIgnoredAndSkippedSection(List<InstalledApp>? installed, Dictionary<string, AppItem> catalogById)
    {
        var ignoredList = _settings.UpdIgnored ??= new();
        var skippedMap = _settings.UpdSkippedVersions ??= new();
        var ignoredItems = ignoredList
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var skippedItems = skippedMap
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        int total = ignoredItems.Count + skippedItems.Count;
        if (total == 0) return;

        var headRow = new DockPanel { Margin = new Thickness(2, 18, 2, 8) };
        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(rightActions, Dock.Right);

        if (total > 1)
        {
            var restoreAllBtn = new Button
            {
                Content = "Вернуть все",
                Style = (Style)FindResource("ActionNeutral"),
                Margin = new Thickness(0, 0, 6, 0),
                Padding = new Thickness(10, 4, 10, 4),
                ToolTip = "Снова показывать все пропущенные и игнорируемые обновления"
            };
            restoreAllBtn.Click += (_, _) =>
            {
                ignoredList.Clear();
                skippedMap.Clear();
                _settings.Save();
                SetStatus("Все пропущенные и игнорируемые программы возвращены");
                _ = BuildUpdatesCardAsync();
            };
            rightActions.Children.Add(restoreAllBtn);
        }

        var toggleBtn = new Button
        {
            Content = _updHiddenExpanded ? "Скрыть" : "Показать",
            Style = (Style)FindResource("GhostCompact")
        };
        rightActions.Children.Add(toggleBtn);
        headRow.Children.Add(rightActions);

        headRow.Children.Add(new TextBlock
        {
            Text = $"ПРОПУЩЕННЫЕ И ИГНОРИРУЕМЫЕ ({total})",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        AppUpdList.Children.Add(headRow);

        var surface = MakeGroupedSurface(out var stack);
        surface.Visibility = _updHiddenExpanded ? Visibility.Visible : Visibility.Collapsed;
        toggleBtn.Click += (_, _) =>
        {
            _updHiddenExpanded = !_updHiddenExpanded;
            surface.Visibility = _updHiddenExpanded ? Visibility.Visible : Visibility.Collapsed;
            toggleBtn.Content = _updHiddenExpanded ? "Скрыть" : "Показать";
        };

        string ResolveDisplayName(string id)
        {
            var match = _updLast?.FirstOrDefault(u => string.Equals(u.Id, id, StringComparison.OrdinalIgnoreCase));
            if (match != null && !string.IsNullOrWhiteSpace(match.Name)) return match.Name;
            if (catalogById.TryGetValue(id, out var cat) && !string.IsNullOrWhiteSpace(cat.name)) return cat.name;
            return id;
        }

        FrameworkElement BuildHiddenIcon(string appId, string name)
            => UpdateRowIcon(new Apps.WingetUpdate(name, appId, "", ""), installed, catalogById);

        foreach (var id in ignoredItems)
        {
            string appId = id;
            string name = ResolveDisplayName(appId);
            var row = new Border { Style = (Style)FindResource("RowStatic"), Padding = new Thickness(14, 9, 14, 9), Opacity = 0.92 };
            var dp = new DockPanel();

            var restoreBtn = new Button
            {
                Content = "Вернуть",
                Style = (Style)FindResource("ActionNeutral"),
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(12, 0, 0, 0)
            };
            restoreBtn.Click += (_, _) =>
            {
                Apps.UnignoreUpdateApp(ignoredList, appId);
                _settings.Save();
                SetStatus($"«{name}» снова проверяется на обновления");
                _ = BuildUpdatesCardAsync();
            };
            DockPanel.SetDock(restoreBtn, Dock.Right);
            dp.Children.Add(restoreBtn);

            var tag = new TextBlock
            {
                Text = "игнорируется",
                FontSize = 12,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
            DockPanel.SetDock(tag, Dock.Right);
            dp.Children.Add(tag);

            var iconBox = BuildHiddenIcon(appId, name);
            DockPanel.SetDock(iconBox, Dock.Left);
            dp.Children.Add(iconBox);

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
            sp.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
            if (!string.Equals(name, appId, StringComparison.OrdinalIgnoreCase))
                sp.Children.Add(new TextBlock { Text = appId, FontFamily = MonoFont, FontSize = 11, Foreground = B("Sub"), Opacity = 0.78, TextWrapping = TextWrapping.Wrap });
            dp.Children.Add(sp);

            row.Child = dp;
            stack.Children.Add(row);
        }

        foreach (var kv in skippedItems)
        {
            string appId = kv.Key;
            string skippedVer = kv.Value;
            string name = ResolveDisplayName(appId);
            var row = new Border { Style = (Style)FindResource("RowStatic"), Padding = new Thickness(14, 9, 14, 9), Opacity = 0.92 };
            var dp = new DockPanel();

            var restoreBtn = new Button
            {
                Content = "Вернуть",
                Style = (Style)FindResource("ActionNeutral"),
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(12, 0, 0, 0)
            };
            restoreBtn.Click += (_, _) =>
            {
                Apps.UnskipUpdateVersion(skippedMap, appId);
                _settings.Save();
                SetStatus($"«{name}» ({skippedVer}) возвращено в список обновлений");
                _ = BuildUpdatesCardAsync();
            };
            DockPanel.SetDock(restoreBtn, Dock.Right);
            dp.Children.Add(restoreBtn);

            var tag = new TextBlock
            {
                Text = $"пропущена {skippedVer}",
                FontFamily = MonoFont,
                FontSize = 12,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
            DockPanel.SetDock(tag, Dock.Right);
            dp.Children.Add(tag);

            var iconBox = BuildHiddenIcon(appId, name);
            DockPanel.SetDock(iconBox, Dock.Left);
            dp.Children.Add(iconBox);

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
            sp.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
            if (!string.Equals(name, appId, StringComparison.OrdinalIgnoreCase))
                sp.Children.Add(new TextBlock { Text = appId, FontFamily = MonoFont, FontSize = 11, Foreground = B("Sub"), Opacity = 0.78, TextWrapping = TextWrapping.Wrap });
            dp.Children.Add(sp);

            row.Child = dp;
            stack.Children.Add(row);
        }

        UpdateGroupDividers(stack);
        AppUpdList.Children.Add(surface);
    }
}
