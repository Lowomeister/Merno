// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Merno.Core;
using Merno.UI;
using Run = System.Windows.Documents.Run;

namespace Merno;

// «Контекстное меню» (для опытных): пункты меню правой кнопки, «Убрать лишнее», предпросмотр меню, вид как в Windows 10.
public partial class MainWindow
{
    private List<MenuItemInfo> _menuItems = new();
    private readonly List<(MenuItemInfo It, Border Row)> _menuRows = new();
    private readonly List<(FrameworkElement Head, Border Surface, StackPanel Stack, TextBlock Count, List<MenuItemInfo> Items)> _menuGroups = new();
    /// <summary>Изменили пункт-обработчик — Проводник покажет это только после перезапуска.</summary>
    private bool _menuNeedsRestart, _menuClassicGuard, _menuBatchGuard, _menuPreviewShowHidden;
    private bool? _menuWorkbenchStacked;
    private readonly HashSet<MenuItemInfo> _menuSel = new();
    private readonly List<(MenuItemInfo It, CheckBox Cb)> _menuChecks = new();
    private readonly Dictionary<MenuItemInfo, CheckBox> _menuCheckMap = new();
    private TextBlock? _menuEmpty;

    private enum MenuPreviewRefreshReason { Reset, Diff, ScopeChanged, ModeChanged }

    private sealed class MenuPreviewRowHandle
    {
        public required MenuItemInfo Item { get; init; }
        public required Border Container { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required Button Button { get; init; }
        public required TextBlock Icon { get; init; }
        public required TextBlock Label { get; init; }
        public required ContentControl RightSlot { get; init; }
        public required MenuPreviewEntry Entry { get; set; }
        public bool IsVisible { get; set; }
        public int AnimGen { get; set; }
        public DispatcherTimer? PhaseTimer { get; set; }

        public void CancelTimer()
        {
            PhaseTimer?.Stop();
            PhaseTimer = null;
        }
    }

    private bool _menuPreviewAfter = true;
    private bool _menuPreviewPhaseGuard;
    private bool _menuPreviewDemoRunning;
    private bool _menuPreviewSimulateClean;
    private DispatcherTimer? _menuPreviewDemoTimer;
    private MenuScope? _menuPreviewMountedScope;
    private bool? _menuPreviewMountedClassic;
    private bool _menuPreviewMountedShowHidden;
    private int _menuBarAnimGen, _menuFooterAnimGen;
    private readonly Dictionary<MenuItemInfo, MenuPreviewRowHandle> _menuPreviewRowHandles = new();
    private Border? _menuPreviewTopLiveSeparator;
    private TextBlock? _menuPreviewEmptyLabel;

    private bool MenuPreviewCanAnimate => _settings.SmoothAnimations;

    private void InitMenu()
    {
        PageMenu.SideHidden = true;
        MenuWorkbenchGrid.SizeChanged += (_, e) => ApplyMenuWorkbenchLayout(e.NewSize.Width);
        PageMenu.ModeChanged += _ => ApplyMenuWorkbenchLayout(MenuWorkbenchGrid.ActualWidth);
        PageMenu.IsVisibleChanged += (_, _) =>
        {
            if (!PageMenu.IsVisible)
            {
                StopMenuPreviewDemo(restoreView: false);
                CancelAllMenuPreviewRowTimers();
            }
            else
            {
                ApplyMenuWorkbenchLayout(MenuWorkbenchGrid.ActualWidth);
            }
        };
        Closed += (_, _) =>
        {
            StopMenuPreviewDemo(restoreView: false);
            CancelAllMenuPreviewRowTimers();
        };

        BtnMenuApply.Click += (_, _) => Fire(ApplyMenuAsync, "Контекстное меню");
        BtnMenuSelNone.Click += (_, _) =>
        {
            StopMenuPreviewDemo(restoreView: false);
            _menuPreviewSimulateClean = false;
            SetMenuPreviewPhaseFlag(after: true);
            _menuBatchGuard = true;
            try
            {
                foreach (var (it, cb) in _menuChecks.ToList()) cb.IsChecked = !it.Hidden;
                _menuSel.Clear();
            }
            finally { _menuBatchGuard = false; }
            UpdateMenuSummary();
        };
        SetOwn(BtnMenuApply, false);
        BtnMenuJunk.Click += (_, _) => Fire(MenuJunkAsync, "Контекстное меню");
        BtnMenuReset.Click += (_, _) => EnqueueOrRun("Сброс контекстного меню", async () =>
        {
            if (!Ask("Вернуть все скрытые пункты? Открытые папки закроются.", "Merno", MessageBoxImage.Question, "Вернуть все пункты")) return;
            if (!App.IsAdmin)
            {
                var jr = await RunElevatedJobAsync(new ElevatedJob { RestoreMenu = true }, "Возвращаю пункты меню с правами администратора…");
                if (jr == null) return;
                _menuNeedsRestart = false;
                await BuildMenuAsync();
                SetStatus(!string.IsNullOrEmpty(jr.Message) ? jr.Message : $"Готово. Возвращено пунктов: {jr.MenuChanged}");
                return;
            }
            int n = 0;
            if (!await Busy("Возвращаю пункты меню…", () => { n = ShellMenu.RestoreAll(); ShellMenu.RestartExplorer(); })) return;
            _menuNeedsRestart = false;
            await BuildMenuAsync();
            SetStatus(n == 0 ? "Скрытых Merno пунктов нет" : $"Готово. Возвращено пунктов: {n}");
        }, "menu:reset");
        BtnMenuExplorer.Click += (_, _) => EnqueueOrRun("Перезапуск Проводника", async () =>
        {
            if (await Busy("Перезапускаю Проводник…", ShellMenu.RestartExplorer, adminRequired: false)) { _menuNeedsRestart = false; UpdateMenuSummary(); SetStatus("Проводник перезапущен"); }
        }, "explorer:restart");
        MenuSearch.TextChanged += (_, _) => FilterMenu();
        foreach (var rb in new[] { MenuFilterAll, MenuFilterShown, MenuFilterHidden }) rb.Checked += (_, _) => FilterMenu();
        foreach (var rb in new[] { MenuScopeAll, MenuScopeFiles, MenuScopeFolders, MenuScopeDesktop, MenuScopeDrives })
            rb.Checked += (_, _) => OnMenuScopeChanged();
        BtnMenuPreviewHidden.Click += (_, _) =>
        {
            StopMenuPreviewDemo(restoreView: false);
            _menuPreviewSimulateClean = false;
            SetMenuPreviewPhaseFlag(after: true);
            _menuPreviewShowHidden = !_menuPreviewShowHidden;
            UpdateMenuPreview(MenuPreviewRefreshReason.Reset);
        };
        MenuPreviewBtnBefore.Checked += (_, _) =>
        {
            if (_menuPreviewPhaseGuard) return;
            StopMenuPreviewDemo(restoreView: false);
            if (!HasMenuPendingInCurrentScope()) _menuPreviewSimulateClean = true;
            SetMenuPreviewPhase(after: false, animate: true);
        };
        MenuPreviewBtnAfter.Checked += (_, _) =>
        {
            if (_menuPreviewPhaseGuard) return;
            StopMenuPreviewDemo(restoreView: false);
            SetMenuPreviewPhase(after: true, animate: true);
        };
        BtnMenuPreviewDemo.Click += (_, _) => ToggleMenuPreviewDemo();
        UpdateMenuDemoButtonVisual();

        NarrowToolbar(MenuFilter);
        // классическое меню Windows 10 — общая настройка, а не пункт меню; есть только в Windows 11
        MenuClassicCard.Visibility = Environment.OSVersion.Version.Build >= 22000 ? Visibility.Visible : Visibility.Collapsed;
        MenuClassic.Checked += (_, _) => SetClassic(true);
        MenuClassic.Unchecked += (_, _) => SetClassic(false);
    }

    /// <summary>Переключает рабочую зону страницы «Контекстное меню» между 2 колонками и стеком на узких окнах.</summary>
    private void ApplyMenuWorkbenchLayout(double width)
    {
        if (width <= 0) return;
        bool stacked = width < 860;
        if (_menuWorkbenchStacked != stacked)
        {
            _menuWorkbenchStacked = stacked;
            if (stacked)
            {
                MenuSplitColLeft.Width = new GridLength(1, GridUnitType.Star);
                MenuSplitColGap.Width = new GridLength(0);
                MenuSplitter.Visibility = Visibility.Collapsed;
                MenuSplitColRight.Width = new GridLength(0);
                MenuSplitColRight.MinWidth = 0;
                MenuSplitRowTop.Height = GridLength.Auto;
                MenuSplitRowGap.Height = new GridLength(16);
                MenuSplitRowBottom.Height = GridLength.Auto;
                Grid.SetRow(MenuInspectorCard, 2);
                Grid.SetColumn(MenuInspectorCard, 0);
                MenuListScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                MenuInspectorScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            }
            else
            {
                MenuSplitColLeft.Width = new GridLength(1.1, GridUnitType.Star);
                MenuSplitColGap.Width = new GridLength(18);
                MenuSplitter.Visibility = Visibility.Visible;
                MenuSplitColRight.Width = new GridLength(0.9, GridUnitType.Star);
                MenuSplitColRight.MinWidth = 400;
                MenuSplitRowTop.Height = new GridLength(1, GridUnitType.Star);
                MenuSplitRowGap.Height = new GridLength(0);
                MenuSplitRowBottom.Height = new GridLength(0);
                Grid.SetRow(MenuInspectorCard, 0);
                Grid.SetColumn(MenuInspectorCard, 2);
                MenuListScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                MenuInspectorScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
        }

        MenuWorkbenchScroll.VerticalScrollBarVisibility = stacked && PageMenu.Mode != ShellMode.Narrow
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;
    }

    private MenuScope CurrentMenuScope() =>
        MenuScopeFiles.IsChecked == true ? MenuScope.Files :
        MenuScopeFolders.IsChecked == true ? MenuScope.Folders :
        MenuScopeDesktop.IsChecked == true ? MenuScope.Desktop :
        MenuScopeDrives.IsChecked == true ? MenuScope.Drives :
        MenuScope.All;

    private void OnMenuScopeChanged()
    {
        if (MenuPreviewScroll == null || MenuPreviewList == null) return;
        StopMenuPreviewDemo(restoreView: false);
        _menuPreviewSimulateClean = false;
        SetMenuPreviewPhaseFlag(after: true);
        MenuPreviewScroll.ScrollToTop();
        UpdateMenuSummary(MenuPreviewRefreshReason.ScopeChanged);
        FilterMenu();
    }

    private bool IsClassicMenuPreview() =>
        Environment.OSVersion.Version.Build < 22000 || MenuClassic.IsChecked == true;

    private async void SetClassic(bool on)
    {
        if (_menuClassicGuard) return;
        void Revert()
        {
            _menuClassicGuard = true;
            MenuClassic.IsChecked = !on;
            _menuClassicGuard = false;
            UpdateMenuPreview(MenuPreviewRefreshReason.ModeChanged);
        }
        if (_busy || _externalJobActive)
        {
            UpdateMenuPreview(MenuPreviewRefreshReason.ModeChanged);
            EnqueueOrRun(
                on ? "Классическое меню (Windows 10)" : "Меню Windows 11",
                () => ApplyClassicMenuAsync(on, Revert),
                "menu:classic",
                onCancel: Revert);
            return;
        }
        await ApplyClassicMenuAsync(on, Revert);
    }

    private async Task ApplyClassicMenuAsync(bool on, Action revert)
    {
        // Сразу плавно переключаем предпросмотр между Windows 11 и Windows 10, не дожидаясь перезапуска Проводника
        UpdateMenuPreview(MenuPreviewRefreshReason.ModeChanged);
        try
        {
            if (!await Busy(on ? "Включаю меню правой кнопки как в Windows 10…" : "Включаю меню Windows 11…", () => { ShellMenu.SetClassic(on); ShellMenu.RestartExplorer(); }, adminRequired: false))
            { revert(); return; }
            _menuNeedsRestart = false;
            UpdateMenuSummary(MenuPreviewRefreshReason.Diff);
            SetStatus(on ? "Меню правой кнопки как в Windows 10 включено" : "Меню Windows 11 включено");
        }
        catch (Exception ex) { Log.Warn("Вид меню: " + ex.Message); }
    }

    private async Task BuildMenuAsync()
    {
        int gen = ++_genMenu;
        try
        {
            MenuList.Children.Clear(); _menuRows.Clear(); _menuGroups.Clear();
            _menuSel.Clear(); _menuChecks.Clear(); _menuCheckMap.Clear(); _menuEmpty = null;
            StopMenuPreviewDemo(restoreView: false);
            _menuPreviewSimulateClean = false;
            SetMenuPreviewPhaseFlag(after: true);
            CancelAllMenuPreviewRowTimers();
            _menuPreviewRowHandles.Clear();
            _menuPreviewMountedScope = null;
            _menuPreviewMountedClassic = null;
            MenuList.Children.Add(new TextBlock { Text = "Читаю пункты меню…", Foreground = B("Sub"), Margin = new Thickness(4, 4, 0, 0) });
            MenuJunkCount.Text = "…";
            MenuPreviewSub.Text = "Загружаю предпросмотр…";
            MenuPreviewFooterCaption.Text = "Загружаю предпросмотр…";
            MenuPreviewList.Children.Clear();
            BtnMenuPreviewHidden.Visibility = Visibility.Collapsed;
            List<MenuItemInfo> items = new();
            bool classic = false, win11 = Environment.OSVersion.Version.Build >= 22000;
            await Task.Run(() => { items = ShellMenu.Scan(); if (win11) classic = ShellMenu.ClassicEnabled(); });
            if (gen != _genMenu) return;
            MenuList.Children.Clear();
            _menuClassicGuard = true; MenuClassic.IsChecked = classic; _menuClassicGuard = false;
            _menuItems = items;
            bool first = true;
            void Group(string title, IEnumerable<MenuItemInfo> group)
            {
                var g = group.OrderBy(i => i.Where).ThenBy(i => i.Name).ToList();
                if (g.Count == 0) return;
                var (head, cnt) = ListHeader(title, first); first = false;
                MenuList.Children.Add(head);
                var surface = MakeGroupedSurface(out var stack);
                _menuGroups.Add((head, surface, stack, cnt, g));
                foreach (var it in g)
                {
                    var r = MenuRow(it);
                    stack.Children.Add(r);
                    _menuRows.Add((it, r));
                }
                UpdateGroupDividers(stack);
                MenuList.Children.Add(surface);
            }
            Group("Пункты Windows", items.Where(i => i.System));
            Group("Пункты ваших программ", items.Where(i => !i.System));
            _menuEmpty = new TextBlock { Style = (Style)FindResource("SubText"), Margin = new Thickness(4, 4, 0, 0), Visibility = Visibility.Collapsed };
            FlowColumns.SetFull(_menuEmpty, true);
            MenuList.Children.Add(_menuEmpty);
            if (items.Count == 0)
            {
                _menuEmpty.Text = "Пункты не найдены.";
                _menuEmpty.Visibility = Visibility.Visible;
            }
            UpdateMenuSummary(MenuPreviewRefreshReason.Reset);
            FilterMenu();
        }
        catch (Exception ex)
        {
            Log.Warn("Контекстное меню: " + ex.Message); Log.Skip(ex.ToString());
            if (gen == _genMenu)
            {
                _menuRows.Clear(); _menuGroups.Clear(); _menuChecks.Clear(); _menuCheckMap.Clear(); _menuEmpty = null;
                MenuPreviewSub.Text = "Не удалось загрузить предпросмотр.";
                MenuPreviewList.Children.Clear();
                BtnMenuPreviewHidden.Visibility = Visibility.Collapsed;
                ShowError(MenuList, "Не получилось загрузить пункты меню.", BuildMenuAsync);
            }
        }
    }

    /// <summary>Сводка справа, счётчики вкладок областей, групп, фильтра и предпросмотр меню Windows.</summary>
    private void UpdateMenuSummary(MenuPreviewRefreshReason previewReason = MenuPreviewRefreshReason.Diff)
    {
        var scope = CurrentMenuScope();
        var scopedItems = MenuPreviewBuilder.FilterByScope(_menuItems, scope);

        MenuScopeAll.Content = $"Все · {_menuItems.Count}";
        MenuScopeFiles.Content = $"Файлы · {MenuPreviewBuilder.FilterByScope(_menuItems, MenuScope.Files).Count}";
        MenuScopeFolders.Content = $"Папки · {MenuPreviewBuilder.FilterByScope(_menuItems, MenuScope.Folders).Count}";
        MenuScopeDesktop.Content = $"Рабочий стол · {MenuPreviewBuilder.FilterByScope(_menuItems, MenuScope.Desktop).Count}";
        MenuScopeDrives.Content = $"Диски · {MenuPreviewBuilder.FilterByScope(_menuItems, MenuScope.Drives).Count}";

        int junk = _menuItems.Count(i => i.Junk && !i.Hidden);
        if (junk > 0)
        {
            MenuJunkLabel.Visibility = Visibility.Visible;
            MenuJunkCount.Text = junk.ToString(); MenuJunkCount.FontSize = 24; MenuJunkCount.Foreground = B("Text");
            BtnMenuJunk.Style = (Style)FindResource("Outline");   // залитая на странице одна — «Применить»
            BtnMenuJunk.Content = $"Скрыть отмеченные ({junk})";
        }
        else
        {
            MenuJunkLabel.Visibility = Visibility.Collapsed;
            MenuJunkCount.Text = "Отмеченных нет"; MenuJunkCount.FontSize = 18; MenuJunkCount.Foreground = B("Ok");
            BtnMenuJunk.Style = (Style)FindResource("Outline");
            BtnMenuJunk.Content = "Отмеченных нет";
        }
        BtnMenuJunk.Padding = new Thickness(14, 9, 14, 9);
        SetOwn(BtnMenuJunk, junk > 0);
        var restart = _menuNeedsRestart ? Visibility.Visible : Visibility.Collapsed;
        MenuRestartNote.Visibility = restart; BtnMenuExplorer.Visibility = restart;
        foreach (var (_, _, _, cnt, g) in _menuGroups)
        {
            var sg = scope == MenuScope.All ? g : g.Where(i => MenuPreviewBuilder.MatchesScope(i, scope)).ToList();
            int shown = sg.Count(i => !i.Hidden), sel = sg.Count(i => _menuSel.Contains(i));
            cnt.Inlines.Clear();
            cnt.Inlines.Add(new Run($"{shown} ИЗ {sg.Count}"));
            if (sel > 0) cnt.Inlines.Add(new Run($"  ·  ОТМЕЧЕНО {sel}") { Foreground = B("Accent") });
        }
        MenuFilterAll.Content = $"Все · {scopedItems.Count}";
        MenuFilterShown.Content = $"Включены · {scopedItems.Count(i => !i.Hidden)}";
        MenuFilterHidden.Content = $"Выключены · {scopedItems.Count(i => i.Hidden)}";
        // «Отмеченные»: кнопки появляются вместе с первой галочкой и только нужные
        // _menuSel — пункты, где галочку изменили, но ещё не применили
        int toShow = _menuSel.Count(i => i.Hidden), toHide = _menuSel.Count(i => !i.Hidden), n = _menuSel.Count;
        MenuSelCount.Text = n == 0 ? "Галочка — пункт в меню. Измените нужное и примените."
            : string.Join(" · ", new[] { toShow > 0 ? $"вернуть: {toShow}" : null, toHide > 0 ? $"скрыть: {toHide}" : null }.Where(x => x != null));
        BtnMenuApply.Content = n > 0 ? $"Применить ({n})" : "Применить";
        SetOwn(BtnMenuApply, n > 0);
        BtnMenuSelNone.Visibility = _menuSel.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        UpdateMenuPreview(previewReason);
    }

    private void AnimMenuDouble(
        IAnimatable target,
        DependencyProperty property,
        double to,
        bool animate,
        int ms = 200,
        double? from = null,
        EventHandler? completed = null)
    {
        if (!animate || !MenuPreviewCanAnimate)
        {
            target.BeginAnimation(property, null);
            ((DependencyObject)target).SetValue(property, to);
            completed?.Invoke(target, EventArgs.Empty);
            return;
        }

        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = PreviewEase
        };
        if (from.HasValue) anim.From = from.Value;
        if (completed != null) anim.Completed += completed;
        target.BeginAnimation(property, anim, HandoffBehavior.SnapshotAndReplace);
    }

    private void CancelAllMenuPreviewRowTimers()
    {
        foreach (var h in _menuPreviewRowHandles.Values)
        {
            h.AnimGen++;
            h.CancelTimer();
        }
    }

    private bool HasMenuPendingInCurrentScope()
    {
        if (_menuSel.Count == 0) return false;
        var previewScope = MenuPreviewBuilder.ResolvePreviewScope(CurrentMenuScope());
        return _menuSel.Any(i => MenuPreviewBuilder.MatchesScope(i, previewScope));
    }

    private void SetMenuPreviewPhaseFlag(bool after)
    {
        _menuPreviewAfter = after;
        _menuPreviewPhaseGuard = true;
        try
        {
            if (MenuPreviewBtnBefore != null) MenuPreviewBtnBefore.IsChecked = !after;
            if (MenuPreviewBtnAfter != null) MenuPreviewBtnAfter.IsChecked = after;
        }
        finally
        {
            _menuPreviewPhaseGuard = false;
        }
    }

    private void SetMenuPreviewPhase(bool after, bool animate)
    {
        SetMenuPreviewPhaseFlag(after);
        UpdateMenuPreview(animate ? MenuPreviewRefreshReason.Diff : MenuPreviewRefreshReason.Reset);
    }

    private void ToggleMenuPreviewDemo()
    {
        if (_menuPreviewDemoRunning)
        {
            StopMenuPreviewDemo(restoreView: true);
            return;
        }
        if (_menuItems.Count == 0) return;

        _menuPreviewDemoRunning = true;
        bool wasShowingClean = _menuPreviewAfter && (_menuPreviewSimulateClean || HasMenuPendingInCurrentScope());
        _menuPreviewSimulateClean = true;
        UpdateMenuDemoButtonVisual();

        // Если на экране уже захламлённое меню, сразу показываем сжатие в «После»; если уже чистое — откатываем в «До»
        SetMenuPreviewPhase(after: !wasShowingClean, animate: true);

        if (_menuPreviewDemoTimer == null)
        {
            _menuPreviewDemoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
            _menuPreviewDemoTimer.Tick += (_, _) =>
            {
                if (!_menuPreviewDemoRunning || !PageMenu.IsVisible || _menuItems.Count == 0)
                {
                    StopMenuPreviewDemo(restoreView: false);
                    return;
                }
                SetMenuPreviewPhase(!_menuPreviewAfter, animate: true);
            };
        }
        _menuPreviewDemoTimer.Stop();
        _menuPreviewDemoTimer.Start();
    }

    private void StopMenuPreviewDemo(bool restoreView)
    {
        _menuPreviewDemoTimer?.Stop();
        if (!_menuPreviewDemoRunning) return;
        _menuPreviewDemoRunning = false;
        UpdateMenuDemoButtonVisual();
        if (restoreView)
        {
            _menuPreviewSimulateClean = false;
            SetMenuPreviewPhase(after: true, animate: true);
        }
    }

    private void UpdateMenuDemoButtonVisual()
    {
        if (BtnMenuPreviewDemo == null) return;
        BtnMenuPreviewDemo.Content = _menuPreviewDemoRunning ? "■ Стоп" : "▶ Демо";
        BtnMenuPreviewDemo.Style = (Style)FindResource(_menuPreviewDemoRunning ? "Outline" : "Ghost");
        BtnMenuPreviewDemo.MinHeight = 26;
        BtnMenuPreviewDemo.Padding = new Thickness(8, 0, 8, 0);
        BtnMenuPreviewDemo.FontSize = 11;
    }

    /// <summary>1. Плавное раскрытие меню при смене области + короткая вспышка «клика» на объекте сцены.</summary>
    private void PlayMenuScopeOpenAnimation(bool isDesktop)
    {
        if (!MenuPreviewCanAnimate)
        {
            AnimMenuDouble(MenuPopupScale, ScaleTransform.ScaleXProperty, 1.0, animate: false);
            AnimMenuDouble(MenuPopupScale, ScaleTransform.ScaleYProperty, 1.0, animate: false);
            AnimMenuDouble(MenuPopupTranslate, TranslateTransform.YProperty, 0.0, animate: false);
            AnimMenuDouble(MenuPreviewPopupHost, UIElement.OpacityProperty, 1.0, animate: false);
            AnimMenuDouble(MenuPreviewClickRipple, UIElement.OpacityProperty, 0.0, animate: false);
            AnimMenuDouble(MenuTargetClickFlash, UIElement.OpacityProperty, 0.0, animate: false);
            AnimMenuDouble(MenuTargetIconScale, ScaleTransform.ScaleXProperty, 1.0, animate: false);
            AnimMenuDouble(MenuTargetIconScale, ScaleTransform.ScaleYProperty, 1.0, animate: false);
            AnimMenuDouble(MenuCursorScale, ScaleTransform.ScaleXProperty, 1.0, animate: false);
            AnimMenuDouble(MenuCursorScale, ScaleTransform.ScaleYProperty, 1.0, animate: false);
            AnimMenuDouble(MenuDesktopIconsScale, ScaleTransform.ScaleXProperty, 1.0, animate: false);
            AnimMenuDouble(MenuDesktopIconsScale, ScaleTransform.ScaleYProperty, 1.0, animate: false);
            return;
        }

        // Раскрытие всплывающего меню: Scale 0.96 -> 1.0, TranslateY -6 -> 0, Opacity 0 -> 1 (~180 мс CubicEase Out)
        AnimMenuDouble(MenuPopupScale, ScaleTransform.ScaleXProperty, 1.0, animate: true, ms: 180, from: 0.96);
        AnimMenuDouble(MenuPopupScale, ScaleTransform.ScaleYProperty, 1.0, animate: true, ms: 180, from: 0.96);
        AnimMenuDouble(MenuPopupTranslate, TranslateTransform.YProperty, 0.0, animate: true, ms: 180, from: -6.0);
        AnimMenuDouble(MenuPreviewPopupHost, UIElement.OpacityProperty, 1.0, animate: true, ms: 180, from: 0.0);

        // Короткая вспышка «клика» у курсора и на иконке объекта сцены
        AnimMenuDouble(MenuClickRippleScale, ScaleTransform.ScaleXProperty, 1.35, animate: true, ms: 220, from: 0.55);
        AnimMenuDouble(MenuClickRippleScale, ScaleTransform.ScaleYProperty, 1.35, animate: true, ms: 220, from: 0.55);
        AnimMenuDouble(MenuPreviewClickRipple, UIElement.OpacityProperty, 0.0, animate: true, ms: 220, from: 0.82);
        AnimMenuDouble(MenuCursorScale, ScaleTransform.ScaleXProperty, 1.0, animate: true, ms: 150, from: 0.86);
        AnimMenuDouble(MenuCursorScale, ScaleTransform.ScaleYProperty, 1.0, animate: true, ms: 150, from: 0.86);

        if (isDesktop)
        {
            AnimMenuDouble(MenuDesktopIconsScale, ScaleTransform.ScaleXProperty, 1.0, animate: true, ms: 180, from: 0.97);
            AnimMenuDouble(MenuDesktopIconsScale, ScaleTransform.ScaleYProperty, 1.0, animate: true, ms: 180, from: 0.97);
        }
        else
        {
            AnimMenuDouble(MenuTargetClickFlash, UIElement.OpacityProperty, 0.0, animate: true, ms: 220, from: 0.34);
            AnimMenuDouble(MenuTargetIconScale, ScaleTransform.ScaleXProperty, 1.0, animate: true, ms: 190, from: 1.18);
            AnimMenuDouble(MenuTargetIconScale, ScaleTransform.ScaleYProperty, 1.0, animate: true, ms: 190, from: 1.18);
        }
    }

    /// <summary>2. Плавный морфинг панели быстрых иконок и строки «Показать дополнительные параметры» (Win 11 ↔ Win 10).</summary>
    private void AnimateWin11Chrome(bool showQuickBar, bool showFooter, bool animate)
    {
        AnimateCollapsibleSection(MenuPreviewWin11Bar, MenuWin11BarScale, showQuickBar, animate, ref _menuBarAnimGen);
        AnimateCollapsibleSection(MenuPreviewWin11Footer, MenuWin11FooterScale, showFooter, animate, ref _menuFooterAnimGen);
    }

    private void AnimateCollapsibleSection(
        FrameworkElement section,
        ScaleTransform scale,
        bool show,
        bool animate,
        ref int animGen)
    {
        int myGen = ++animGen;
        bool useAnim = animate && MenuPreviewCanAnimate;

        if (!useAnim)
        {
            section.BeginAnimation(UIElement.OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            section.Opacity = show ? 1.0 : 0.0;
            scale.ScaleY = show ? 1.0 : 0.0;
            section.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        if (show)
        {
            if (section.Visibility != Visibility.Visible)
            {
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                section.BeginAnimation(UIElement.OpacityProperty, null);
                scale.ScaleY = 0.0;
                section.Opacity = 0.0;
                section.Visibility = Visibility.Visible;
            }
            AnimMenuDouble(scale, ScaleTransform.ScaleYProperty, 1.0, animate: true, ms: 210);
            AnimMenuDouble(section, UIElement.OpacityProperty, 1.0, animate: true, ms: 190);
        }
        else
        {
            if (section.Visibility == Visibility.Collapsed)
            {
                scale.ScaleY = 0.0;
                section.Opacity = 0.0;
                return;
            }
            // Захватываем актуальный номер поколения через замыкание с проверкой по текущему значению
            // (через Tag секции, т.к. ref-параметр нельзя захватывать в лямбде)
            section.Tag = myGen;
            AnimMenuDouble(section, UIElement.OpacityProperty, 0.0, animate: true, ms: 160);
            AnimMenuDouble(scale, ScaleTransform.ScaleYProperty, 0.0, animate: true, ms: 210, completed: (_, _) =>
            {
                if (section.Tag is int tagGen && tagGen == myGen)
                {
                    section.Visibility = Visibility.Collapsed;
                }
            });
        }
    }

    /// <summary>Обновляет визуальный предпросмотр контекстного меню Windows (сцена + всплывающее меню).</summary>
    private void UpdateMenuPreview(MenuPreviewRefreshReason reason = MenuPreviewRefreshReason.Diff)
    {
        var model = MenuPreviewBuilder.Build(_menuItems, CurrentMenuScope(), _menuSel, _menuPreviewShowHidden, isClassic: IsClassicMenuPreview());
        MenuPreviewSub.Text = MenuPreviewBuilder.FormatSummary(model);
        MenuPreviewModeText.Text = model.IsClassicMode ? "Win 10" : "Win 11";
        MenuPreviewModePill.ToolTip = model.IsClassicMode
            ? "Классическое меню как в Windows 10"
            : "Современное меню Windows 11";

        // Обновляем мини-сцену Windows за всплывающим меню
        MenuPreviewBreadcrumb.Text = model.Scene.Breadcrumb;
        MenuPreviewStageGlyph.Text = model.Scene.StageGlyph;
        MenuPreviewTargetTile.Visibility = model.Scene.IsDesktop ? Visibility.Collapsed : Visibility.Visible;
        MenuPreviewDesktopIcons.Visibility = model.Scene.IsDesktop ? Visibility.Visible : Visibility.Collapsed;
        MenuPreviewTargetIcon.Text = model.Scene.TargetGlyph;
        MenuPreviewTargetName.Text = model.Scene.TargetName;
        MenuPreviewTargetMeta.Text = model.Scene.TargetMeta;
        MenuPreviewTargetMeta.Visibility = string.IsNullOrEmpty(model.Scene.TargetMeta) ? Visibility.Collapsed : Visibility.Visible;

        // Переключаем визуальную форму всплывающего меню (Windows 11 ↔ Windows 10 Classic)
        var corner = new CornerRadius(model.IsClassicMode ? 2 : 8);
        MenuPreviewPopup.CornerRadius = corner;
        MenuPreviewPopupShadow.CornerRadius = corner;

        bool animateChrome = reason == MenuPreviewRefreshReason.ModeChanged;
        AnimateWin11Chrome(model.ShowWin11QuickBar, model.ShowWin11MoreOptions, animate: animateChrome);

        bool hasPendingInScope = model.PendingHideCount > 0 || model.PendingShowCount > 0;
        bool simulateClean = _menuPreviewSimulateClean || _menuPreviewDemoRunning;
        bool needRebuild = reason != MenuPreviewRefreshReason.Diff
            || _menuPreviewMountedScope != model.Scope
            || _menuPreviewMountedClassic != model.IsClassicMode
            || _menuPreviewMountedShowHidden != _menuPreviewShowHidden
            || _menuPreviewRowHandles.Count != model.TotalMatchingCount;

        int visibleItemCount;
        if (needRebuild)
        {
            visibleItemCount = MountMenuPreviewEntries(model, _menuPreviewAfter, simulateClean, hasPendingInScope);
            _menuPreviewMountedScope = model.Scope;
            _menuPreviewMountedClassic = model.IsClassicMode;
            _menuPreviewMountedShowHidden = _menuPreviewShowHidden;

            if (reason == MenuPreviewRefreshReason.ScopeChanged)
            {
                PlayMenuScopeOpenAnimation(model.Scene.IsDesktop);
            }
        }
        else
        {
            visibleItemCount = DiffMenuPreviewRows(model, _menuPreviewAfter, simulateClean, hasPendingInScope, animate: true);
        }

        UpdateMenuPreviewFooter(model, _menuPreviewAfter, simulateClean, visibleItemCount);

        MenuPreviewHint.Visibility = model.TotalMatchingCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (model.AlreadyHiddenCount > 0)
        {
            BtnMenuPreviewHidden.Visibility = Visibility.Visible;
            BtnMenuPreviewHidden.Content = _menuPreviewShowHidden
                ? "Скрыть выключенные"
                : $"Показать скрытые ({model.AlreadyHiddenCount})";
        }
        else
        {
            BtnMenuPreviewHidden.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateMenuPreviewFooter(MenuPreviewModel model, bool showAfter, bool simulateClean, int visibleCount)
    {
        MenuPreviewFooterBadgeText.Text = showAfter ? "ПОСЛЕ" : "ДО";
        MenuPreviewFooterBadgeText.Foreground = showAfter ? B("Accent") : B("Sub");
        MenuPreviewFooterBadge.Background = showAfter ? B("AccentSoft") : B("Panel");
        MenuPreviewFooterBadge.BorderBrush = showAfter ? TintBrush("Accent", 0x80) : B("Line");
        MenuPreviewFooterCaption.Text = MenuPreviewBuilder.FormatPhaseCaption(model, showAfter, simulateClean, visibleCount);
    }

    private int MountMenuPreviewEntries(MenuPreviewModel model, bool showAfter, bool simulateClean, bool hasPendingInScope)
    {
        CancelAllMenuPreviewRowTimers();
        _menuPreviewRowHandles.Clear();
        MenuPreviewList.Children.Clear();
        _menuPreviewTopLiveSeparator = null;
        _menuPreviewEmptyLabel = null;

        // Строим полный набор строк области (включая скрытые), чтобы при клике/До-После/Демо плавно схлопывать и раскрывать без пересборки
        var fullModel = MenuPreviewBuilder.Build(_menuItems, model.Scope, _menuSel, showAlreadyHidden: true, isClassic: model.IsClassicMode);
        var rowStyle = (Style)PageMenu.FindResource(model.IsClassicMode ? "MenuPreviewRowBtnClassic" : "MenuPreviewRowBtn");

        int visibleCount = 0;
        bool addedLiveSection = false;
        int emptyInsertIndex = -1;

        foreach (var entry in fullModel.Entries)
        {
            if (entry.Kind == MenuPreviewEntryKind.Separator)
            {
                var sep = PreviewSeparator();
                if (!addedLiveSection && fullModel.TotalMatchingCount > 0)
                {
                    _menuPreviewTopLiveSeparator = sep;
                }
                else if (!addedLiveSection && fullModel.TotalMatchingCount == 0 && emptyInsertIndex < 0)
                {
                    MenuPreviewList.Children.Add(PreviewSeparator());
                    emptyInsertIndex = MenuPreviewList.Children.Count;
                }
                MenuPreviewList.Children.Add(sep);
                continue;
            }

            if (entry.Kind == MenuPreviewEntryKind.BuiltIn)
            {
                MenuPreviewList.Children.Add(BuildBuiltInPreviewRow(entry, model.IsClassicMode));
                continue;
            }

            if (entry.Source == null) continue;
            addedLiveSection = true;

            bool vis = MenuPreviewBuilder.IsItemVisibleInPhase(
                entry.Source, entry.State, showAfter, simulateClean, hasPendingInScope, _menuPreviewShowHidden);
            var displayState = showAfter ? entry.State : MenuPreviewItemState.Visible;

            var handle = BuildInteractivePreviewRowHandle(entry, displayState, rowStyle, vis);
            _menuPreviewRowHandles[entry.Source] = handle;
            MenuPreviewList.Children.Add(handle.Container);
            emptyInsertIndex = MenuPreviewList.Children.Count;
            if (vis) visibleCount++;
        }

        _menuPreviewEmptyLabel = new TextBlock
        {
            Text = model.TotalMatchingCount == 0 ? "Дополнительных пунктов нет" : "Все пункты скрыты",
            Foreground = B("Sub"),
            Opacity = 0.7,
            FontSize = 11.5,
            Margin = new Thickness(10, 4, 10, 4),
            Visibility = visibleCount == 0 ? Visibility.Visible : Visibility.Collapsed
        };

        if (emptyInsertIndex >= 0 && emptyInsertIndex <= MenuPreviewList.Children.Count)
            MenuPreviewList.Children.Insert(emptyInsertIndex, _menuPreviewEmptyLabel);
        else
            MenuPreviewList.Children.Add(_menuPreviewEmptyLabel);

        return visibleCount;
    }

    private int DiffMenuPreviewRows(MenuPreviewModel model, bool showAfter, bool simulateClean, bool hasPendingInScope, bool animate)
    {
        int visibleCount = 0;

        foreach (var (item, handle) in _menuPreviewRowHandles)
        {
            var realState = MenuPreviewBuilder.GetItemState(item, _menuSel);
            bool targetVisible = MenuPreviewBuilder.IsItemVisibleInPhase(
                item, realState, showAfter, simulateClean, hasPendingInScope, _menuPreviewShowHidden);
            var displayState = showAfter ? realState : MenuPreviewItemState.Visible;
            handle.Entry = handle.Entry with { State = realState };

            if (handle.IsVisible && !targetVisible)
            {
                AnimateRowCollapse(handle, animate);
            }
            else if (!handle.IsVisible && targetVisible)
            {
                AnimateRowExpand(handle, displayState, animate);
            }
            else if (handle.IsVisible && targetVisible)
            {
                ApplyPreviewRowVisual(handle, displayState);
            }

            if (targetVisible) visibleCount++;
        }

        if (_menuPreviewEmptyLabel != null)
        {
            _menuPreviewEmptyLabel.Text = model.TotalMatchingCount == 0 ? "Дополнительных пунктов нет" : "Все пункты скрыты";
            _menuPreviewEmptyLabel.Visibility = visibleCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        return visibleCount;
    }

    /// <summary>3. Схлопывание пункта: краткая подсветка и перечёркивание → плавное сжатие LayoutTransform.ScaleY + Opacity (~200 мс).</summary>
    private void AnimateRowCollapse(MenuPreviewRowHandle handle, bool animate)
    {
        handle.CancelTimer();
        int myGen = ++handle.AnimGen;
        handle.IsVisible = false;

        if (!animate || !MenuPreviewCanAnimate)
        {
            handle.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            handle.Container.BeginAnimation(UIElement.OpacityProperty, null);
            handle.Scale.ScaleY = 0.0;
            handle.Container.Opacity = 0.0;
            handle.Container.Visibility = Visibility.Collapsed;
            handle.Button.Background = Brushes.Transparent;
            return;
        }

        // Фаза 1: кратко подсвечиваем и перечёркиваем пункт перед схлопыванием
        ApplyPreviewRowVisual(handle, MenuPreviewItemState.PendingHide);
        handle.Button.Background = TintBrush("Bad", 0x28);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        handle.PhaseTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (handle.PhaseTimer == timer) handle.PhaseTimer = null;
            if (handle.AnimGen != myGen || handle.IsVisible) return;

            // Фаза 2: плавное схлопывание по высоте + затухание (~200 мс), соседи плавно подъезжают
            AnimMenuDouble(handle.Container, UIElement.OpacityProperty, 0.0, animate: true, ms: 180);
            AnimMenuDouble(handle.Scale, ScaleTransform.ScaleYProperty, 0.0, animate: true, ms: 200, completed: (_, _) =>
            {
                if (handle.AnimGen == myGen && !handle.IsVisible)
                {
                    handle.Container.Visibility = Visibility.Collapsed;
                    handle.Button.Background = Brushes.Transparent;
                }
            });
        };
        timer.Start();
    }

    /// <summary>Плавный возврат/раскрытие пункта (LayoutTransform.ScaleY 0 → 1 + Opacity 0 → 1, ~200 мс).</summary>
    private void AnimateRowExpand(MenuPreviewRowHandle handle, MenuPreviewItemState displayState, bool animate)
    {
        handle.CancelTimer();
        int myGen = ++handle.AnimGen;
        handle.IsVisible = true;
        ApplyPreviewRowVisual(handle, displayState);

        if (!animate || !MenuPreviewCanAnimate)
        {
            handle.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            handle.Container.BeginAnimation(UIElement.OpacityProperty, null);
            handle.Scale.ScaleY = 1.0;
            handle.Container.Opacity = 1.0;
            handle.Container.Visibility = Visibility.Visible;
            return;
        }

        if (handle.Container.Visibility != Visibility.Visible)
        {
            handle.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            handle.Container.BeginAnimation(UIElement.OpacityProperty, null);
            handle.Scale.ScaleY = 0.0;
            handle.Container.Opacity = 0.0;
            handle.Container.Visibility = Visibility.Visible;
        }

        // Лёгкая акцентная подсветка возвращаемой строки
        if (displayState != MenuPreviewItemState.PendingShow)
        {
            handle.Button.Background = TintBrush("Accent", 0x24);
            var clearTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            handle.PhaseTimer = clearTimer;
            clearTimer.Tick += (_, _) =>
            {
                clearTimer.Stop();
                if (handle.PhaseTimer == clearTimer) handle.PhaseTimer = null;
                if (handle.AnimGen == myGen && handle.IsVisible)
                    handle.Button.Background = Brushes.Transparent;
            };
            clearTimer.Start();
        }

        AnimMenuDouble(handle.Scale, ScaleTransform.ScaleYProperty, 1.0, animate: true, ms: 200);
        AnimMenuDouble(handle.Container, UIElement.OpacityProperty, 1.0, animate: true, ms: 190);
    }

    private Border PreviewSeparator() =>
        new() { Height = 1, Background = B("Line"), Margin = new Thickness(6, 3, 6, 3) };

    private TextBlock PreviewIconSlot(MenuPreviewIconKind kind, Brush brush, double opacity) =>
        new()
        {
            Text = MenuPreviewBuilder.IconGlyph(kind),
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 12,
            Foreground = brush,
            Opacity = opacity,
            Width = 16,
            Height = 16,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 8, 0)
        };

    private TextBlock PreviewSubmenuChevron(double opacity = 0.58) =>
        new()
        {
            Text = "\uE76C",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 8.5,
            Foreground = B("Sub"),
            Opacity = opacity,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 1, 0, 0)
        };

    private Border BuildBuiltInPreviewRow(MenuPreviewEntry entry, bool isClassic)
    {
        var dp = new DockPanel();
        var ic = PreviewIconSlot(
            entry.Icon,
            entry.IsDefaultAction ? B("Text") : B("Sub"),
            entry.IsDefaultAction ? 0.92 : 0.8);
        DockPanel.SetDock(ic, Dock.Left);
        dp.Children.Add(ic);

        if (entry.HasSubmenu)
        {
            var chevron = PreviewSubmenuChevron();
            DockPanel.SetDock(chevron, Dock.Right);
            dp.Children.Add(chevron);
        }

        dp.Children.Add(new TextBlock
        {
            Text = entry.Label,
            FontSize = 12,
            FontWeight = entry.IsDefaultAction ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = entry.IsDefaultAction ? B("Text") : B("Sub"),
            Opacity = entry.IsDefaultAction ? 0.96 : 0.86,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        });
        return new Border
        {
            Child = dp,
            Padding = isClassic ? new Thickness(8, 3.5, 8, 3.5) : new Thickness(8, 4.5, 8, 4.5),
            Margin = new Thickness(0, isClassic ? 0 : 1, 0, isClassic ? 0 : 1),
            ToolTip = "Встроенный пункт Windows — скрыть нельзя"
        };
    }

    private MenuPreviewRowHandle BuildInteractivePreviewRowHandle(MenuPreviewEntry entry, MenuPreviewItemState displayState, Style rowStyle, bool initialVisible)
    {
        var dp = new DockPanel();
        var ic = PreviewIconSlot(entry.Icon, B("Text"), 0.84);
        DockPanel.SetDock(ic, Dock.Left);
        dp.Children.Add(ic);

        var rightSlot = new ContentControl
        {
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(rightSlot, Dock.Right);
        dp.Children.Add(rightSlot);

        var label = new TextBlock
        {
            Text = entry.Label,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        dp.Children.Add(label);

        var btn = new Button
        {
            Style = rowStyle,
            Content = dp
        };
        var item = entry.Source!;
        btn.Click += (_, _) =>
        {
            if (_menuCheckMap.TryGetValue(item, out var cb))
            {
                cb.IsChecked = !(cb.IsChecked == true);
            }
        };

        var scale = new ScaleTransform(1.0, initialVisible ? 1.0 : 0.0);
        var container = new Border
        {
            Child = btn,
            ClipToBounds = true,
            LayoutTransform = scale,
            Opacity = initialVisible ? 1.0 : 0.0,
            Visibility = initialVisible ? Visibility.Visible : Visibility.Collapsed
        };

        var handle = new MenuPreviewRowHandle
        {
            Item = item,
            Container = container,
            Scale = scale,
            Button = btn,
            Icon = ic,
            Label = label,
            RightSlot = rightSlot,
            Entry = entry,
            IsVisible = initialVisible
        };

        ApplyPreviewRowVisual(handle, displayState);
        return handle;
    }

    private void ApplyPreviewRowVisual(MenuPreviewRowHandle handle, MenuPreviewItemState state)
    {
        var entry = handle.Entry;
        var (iconBrush, iconOpacity) = state switch
        {
            MenuPreviewItemState.PendingHide => (B("Sub"), 0.45),
            MenuPreviewItemState.PendingShow => (B("Accent"), 1.0),
            MenuPreviewItemState.Hidden => (B("Sub"), 0.5),
            _ => (B("Text"), 0.84)
        };
        handle.Icon.Foreground = iconBrush;
        handle.Icon.Opacity = iconOpacity;

        handle.RightSlot.Content = state switch
        {
            MenuPreviewItemState.PendingHide => new TextBlock
            {
                Text = "скроется",
                FontSize = 10.5,
                Foreground = B("Bad"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            },
            MenuPreviewItemState.PendingShow => new TextBlock
            {
                Text = "вернётся",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Ok"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            },
            MenuPreviewItemState.Hidden => new TextBlock
            {
                Text = "скрыт",
                FontSize = 10.5,
                Foreground = B("Sub"),
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            },
            MenuPreviewItemState.Visible when entry.IsJunk => PreviewJunkChip(),
            MenuPreviewItemState.Visible when entry.HasSubmenu => PreviewSubmenuChevron(),
            _ => null
        };

        handle.Label.FontWeight = FontWeights.Normal;
        handle.Label.Opacity = 1.0;
        handle.Label.TextDecorations = null;
        switch (state)
        {
            case MenuPreviewItemState.PendingHide:
                handle.Label.Foreground = B("Sub");
                handle.Label.Opacity = 0.45;
                handle.Label.TextDecorations = TextDecorations.Strikethrough;
                break;
            case MenuPreviewItemState.PendingShow:
                handle.Label.Foreground = B("Text");
                handle.Label.FontWeight = FontWeights.SemiBold;
                break;
            case MenuPreviewItemState.Hidden:
                handle.Label.Foreground = B("Sub");
                handle.Label.Opacity = 0.5;
                break;
            default:
                handle.Label.Foreground = B("Text");
                break;
        }

        handle.Button.Background = state == MenuPreviewItemState.PendingShow ? B("AccentSoft") : Brushes.Transparent;

        var tipParts = new List<string> { entry.Label };
        if (!string.IsNullOrWhiteSpace(entry.Source?.Where)) tipParts.Add($"Где: {entry.Source.Where}");
        if (entry.IsJunk) tipParts.Add("Отмечено как часто не используемое");
        tipParts.Add(state switch
        {
            MenuPreviewItemState.PendingHide => "Отмечено к скрытию. Нажмите, чтобы оставить в меню.",
            MenuPreviewItemState.PendingShow => "Отмечено к возврату. Нажмите, чтобы снова скрыть.",
            MenuPreviewItemState.Hidden => "Сейчас скрыт. Нажмите, чтобы вернуть в меню.",
            _ => "Нажмите, чтобы убрать из меню."
        });
        handle.Button.ToolTip = string.Join("\n", tipParts);
    }

    private Border PreviewJunkChip()
    {
        var warn = (SolidColorBrush)B("Warn");
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x24, warn.Color.R, warn.Color.G, warn.Color.B)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "Отмечено", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = warn }
        };
    }

    /// <summary>Поиск по названию, месту и пояснению + фильтр по области и «Все / Включены / Выключены». Пустая группа прячется.</summary>
    private void FilterMenu()
    {
        MenuSearchHint.Visibility = MenuSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var q = MenuSearch.Text.Trim();
        var scope = CurrentMenuScope();
        int mode = MenuFilterShown.IsChecked == true ? 1 : MenuFilterHidden.IsChecked == true ? 2 : 0;
        bool Match(string? s) => !string.IsNullOrEmpty(s) && s.Contains(q, StringComparison.CurrentCultureIgnoreCase);
        int visibleRows = 0;
        foreach (var (it, row) in _menuRows)
        {
            bool vis = MenuPreviewBuilder.MatchesScope(it, scope);
            if (vis && q.Length > 0) vis = Match(it.Name) || Match(it.Where) || Match(it.Desc);
            if (mode == 1) vis &= !it.Hidden;
            if (mode == 2) vis &= it.Hidden;
            row.Visibility = vis ? Visibility.Visible : Visibility.Collapsed;
            if (vis) visibleRows++;
        }
        foreach (var (head, surface, stack, _, g) in _menuGroups)
        {
            bool any = _menuRows.Any(x => g.Contains(x.It) && x.Row.Visibility == Visibility.Visible);
            head.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            surface.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            if (any) UpdateGroupDividers(stack);
        }
        if (_menuEmpty != null && _menuItems.Count > 0)
        {
            _menuEmpty.Visibility = visibleRows == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (visibleRows == 0)
            {
                _menuEmpty.Text = q.Length > 0
                    ? "По запросу ничего не найдено."
                    : scope != MenuScope.All
                        ? $"В разделе «{MenuPreviewBuilder.ScopeLabel(scope)}» пунктов по фильтру нет."
                        : "Пунктов по выбранному фильтру нет.";
            }
        }
    }

    private async Task MenuJunkAsync()
    {
        if (_busy || _externalJobActive) { EnqueueOrRun("Скрыть отмеченные пункты меню", MenuJunkAsync, "menu:junk"); return; }
        var todo = _menuItems.Where(i => i.Junk && !i.Hidden).ToList();
        if (todo.Count == 0) { SetStatus("Отмеченных пунктов нет"); return; }
        if (!Ask($"Скрыть отмеченные пункты меню ({todo.Count})?\n\n" + string.Join("\n", todo.Select(i => "• " + i.Name)) +
                 "\n\nПроводник перезапустится, открытые окна папок закроются. Любой пункт можно вернуть.",
                 "Merno", MessageBoxImage.Question, "Скрыть пункты")) return;

        // Показываем живое перечёркивание и схлопывание убираемых лишних пунктов в предпросмотре
        StopMenuPreviewDemo(restoreView: false);
        bool animatedAnyJunk = false;
        foreach (var it in todo)
        {
            if (_menuPreviewRowHandles.TryGetValue(it, out var handle) && handle.IsVisible)
            {
                AnimateRowCollapse(handle, animate: true);
                animatedAnyJunk = true;
            }
        }
        if (animatedAnyJunk && MenuPreviewCanAnimate)
            await Task.Delay(340);
        if (!App.IsAdmin)
        {
            var jr = await RunElevatedJobAsync(new ElevatedJob { HideMenuJunk = true }, "Скрываю отмеченные пункты меню с правами администратора…");
            if (jr == null) return;
            await BuildMenuAsync();
            SetStatus(!string.IsNullOrEmpty(jr.Message) ? jr.Message : $"Скрыто пунктов: {jr.MenuChanged}");
            return;
        }
        int fail = 0;
        string? firstErr = null;
        if (!await Busy("Скрываю отмеченные пункты меню…", () =>
        {
            foreach (var it in todo)
            {
                try
                {
                    var (ok, err) = ShellMenu.SetHidden(it, true);
                    if (!ok) { fail++; firstErr ??= err; }
                }
                catch (Exception ex) { fail++; firstErr ??= ex.Message; Log.Warn($"«{it.Name}»: {ex.Message}"); }
            }
            if (fail < todo.Count) ShellMenu.RestartExplorer();
        })) return;
        _menuNeedsRestart = false;   // Проводник уже перезапущен
        await BuildMenuAsync();
        if (fail > 0)
        {
            SetStatus($"Скрыто {todo.Count - fail} из {todo.Count}");
            Warn(firstErr ?? $"Не удалось скрыть {fail} из {todo.Count} пунктов меню.", "Контекстное меню");
        }
        else SetStatus($"Скрыто пунктов: {todo.Count}");
    }

    /// <summary>Компактная 1-строчная строка пункта меню: [CheckBox] Название [Лишнее] | Область справа, описание в ToolTip.</summary>
    private Border MenuRow(MenuItemInfo it)
    {
        var title = new TextBlock
        {
            Text = it.Name,
            FontSize = 14,
            FontWeight = FontWeights.Medium,
            Foreground = B("Text"),
            TextWrapping = TextWrapping.Wrap
        };
        UIElement left = it.Junk && !it.Hidden
            ? new TitleLine(title, TagChip("Отмечено", "Warn", "Отмечено как часто не используемое"))
            : title;

        UIElement? scopeLabel = !string.IsNullOrWhiteSpace(it.Where)
            ? new TextBlock
            {
                Text = it.Where,
                FontSize = 12,
                Foreground = B("Sub"),
                Opacity = 0.85,
                VerticalAlignment = VerticalAlignment.Center
            }
            : null;

        // галочка = пункт есть в меню; изменение — кнопкой «Применить»
        var cb = new CheckBox { IsChecked = !it.Hidden };
        void Changed()
        {
            if (_menuBatchGuard) return;
            StopMenuPreviewDemo(restoreView: false);
            _menuPreviewSimulateClean = false;
            SetMenuPreviewPhaseFlag(after: true);
            if ((cb.IsChecked == true) == it.Hidden) _menuSel.Add(it); else _menuSel.Remove(it);
            UpdateMenuSummary(MenuPreviewRefreshReason.Diff);
        }
        cb.Checked += (_, _) => Changed();
        cb.Unchecked += (_, _) => Changed();
        _menuChecks.Add((it, cb));
        _menuCheckMap[it] = cb;

        var tipParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(it.Name)) tipParts.Add(it.Name);
        if (!string.IsNullOrWhiteSpace(it.Where)) tipParts.Add($"Где: {it.Where}");
        string? desc = !string.IsNullOrEmpty(it.Desc) ? it.Desc : it.System ? null : "Добавила сторонняя программа.";
        if (!string.IsNullOrWhiteSpace(desc)) tipParts.Add(Typo.Nbsp(desc)!);
        if (it.Junk) tipParts.Add("Отмечено как часто не используемое.");

        return CompactSelRow(cb, left, icon: null, rightMeta: scopeLabel, more: null, minHeight: 42, rowTip: string.Join("\n", tipParts));
    }

    /// <summary>«Применить»: вернуть отмеченные пункты, убрать снятые.</summary>
    private async Task ApplyMenuAsync()
    {
        if (_busy || _externalJobActive) { EnqueueOrRun("Применение изменений меню", ApplyMenuAsync, "menu:apply"); return; }
        var todo = _menuSel.ToList();
        if (todo.Count == 0) return;
        if (!App.IsAdmin)
        {
            var jr = await RunElevatedJobAsync(new ElevatedJob
            {
                HideMenuItems = todo.Where(i => !i.Hidden).Select(Transfer.MenuKey).ToList(),
                ShowMenuItems = todo.Where(i => i.Hidden).Select(Transfer.MenuKey).ToList()
            }, "Применяю изменения меню с правами администратора…");
            if (jr == null) return;
            _menuSel.Clear();
            await BuildMenuAsync();
            SetStatus(!string.IsNullOrEmpty(jr.Message) ? jr.Message : $"Меню изменено: {jr.MenuChanged}");
            return;
        }
        int fail = 0;
        if (!await QueueRun("Контекстное меню", "Применяю изменения меню…", todo, it => (it.Hidden ? "Вернуть: " : "Скрыть: ") + it.Name, it =>
        {
            try
            {
                var (ok, err) = ShellMenu.SetHidden(it, !it.Hidden);
                if (!ok) { Interlocked.Increment(ref fail); return (false, err ?? "Не получилось изменить"); }
                return (true, "");
            }
            catch (Exception ex) { Interlocked.Increment(ref fail); Log.Warn($"Меню «{it.Name}»: {ex.Message}"); return (false, ForPerson(ex, "Не получилось изменить")); }
        })) return;
        // пункты-обработчики Проводник покажет только после перезапуска
        if (todo.Any(i => i.Clsid != null)) _menuNeedsRestart = true;
        _menuSel.Clear();
        bool restart = _menuNeedsRestart;
        await BuildMenuAsync();
        _menuNeedsRestart = restart; UpdateMenuSummary();
        SetStatus(fail > 0 ? $"Изменено {todo.Count - fail} из {todo.Count}. Подробности в журнале." : restart ? $"Изменено: {todo.Count}. Чтобы увидеть изменения, перезапустите Проводник." : $"Изменено: {todo.Count}.");
    }
}
