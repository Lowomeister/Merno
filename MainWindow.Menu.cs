// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Merno.Core;
using Merno.UI;
using Run = System.Windows.Documents.Run;

namespace Merno;

// «Контекстное меню» (для опытных): пункты меню правой кнопки, «Убрать лишнее», предпросмотр меню, вид как в Windows 10.
public partial class MainWindow
{
    private List<MenuItemInfo> _menuItems = new();
    private readonly List<(MenuItemInfo It, Border Row)> _menuRows = new();
    private readonly List<(FrameworkElement Head, Border Surface, StackPanel Stack, TextBlock Count, TextBlock Jump, List<MenuItemInfo> Items)> _menuGroups = new();
    /// <summary>Изменили пункт-обработчик — Проводник покажет это только после перезапуска.</summary>
    private bool _menuNeedsRestart, _menuClassicGuard, _menuBatchGuard, _menuPreviewShowHidden;
    private bool? _menuWorkbenchStacked;
    private readonly HashSet<MenuItemInfo> _menuSel = new();
    private readonly List<(MenuItemInfo It, CheckBox Cb)> _menuChecks = new();
    private readonly Dictionary<MenuItemInfo, CheckBox> _menuCheckMap = new();
    private TextBlock? _menuEmpty;

    private void InitMenu()
    {
        PageMenu.SideHidden = true;
        MenuWorkbenchGrid.SizeChanged += (_, e) => ApplyMenuWorkbenchLayout(e.NewSize.Width);
        PageMenu.ModeChanged += _ => ApplyMenuWorkbenchLayout(MenuWorkbenchGrid.ActualWidth);

        BtnMenuApply.Click += (_, _) => Fire(ApplyMenuAsync, "Контекстное меню");
        BtnMenuSelNone.Click += (_, _) =>
        {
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
        BtnMenuReset.Click += (_, _) => Fire(async () =>
        {
            if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }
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
            SetStatus(n == 0 ? "Меню и так в исходном виде" : $"Готово. Возвращено пунктов: {n}");
        }, "Контекстное меню");
        BtnMenuExplorer.Click += (_, _) => Fire(async () =>
        {
            if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }
            if (await Busy("Перезапускаю Проводник…", ShellMenu.RestartExplorer, adminRequired: false)) { _menuNeedsRestart = false; UpdateMenuSummary(); SetStatus("Готово"); }
        }, "Проводник");
        MenuSearch.TextChanged += (_, _) => FilterMenu();
        foreach (var rb in new[] { MenuFilterAll, MenuFilterShown, MenuFilterHidden }) rb.Checked += (_, _) => FilterMenu();
        foreach (var rb in new[] { MenuScopeAll, MenuScopeFiles, MenuScopeFolders, MenuScopeDesktop, MenuScopeDrives })
            rb.Checked += (_, _) => OnMenuScopeChanged();
        BtnMenuPreviewHidden.Click += (_, _) => { _menuPreviewShowHidden = !_menuPreviewShowHidden; UpdateMenuPreview(); };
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
        MenuPreviewScroll.ScrollToTop();
        UpdateMenuSummary();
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
            UpdateMenuPreview();
        }
        if (_busy) { Revert(); SetStatus("Подождите, Merno ещё занят"); return; }
        // Сразу переключаем предпросмотр между Windows 11 и Windows 10, не дожидаясь перезапуска Проводника
        UpdateMenuPreview();
        try
        {
            if (!await Busy(on ? "Включаю меню правой кнопки как в Windows 10…" : "Включаю меню Windows 11…", () => { ShellMenu.SetClassic(on); ShellMenu.RestartExplorer(); }, adminRequired: false))
            { Revert(); return; }
            _menuNeedsRestart = false;
            UpdateMenuSummary();
            SetStatus(on ? "Меню правой кнопки как в Windows 10 включено" : "Меню Windows 11 включено");
        }
        catch (Exception ex) { Log.Warn("Вид меню: " + ex.Message); }
    }

    private async Task BuildMenuAsync()
    {
        int gen = ++_genMenu;
        try
        {
            MenuList.Children.Clear(); _menuRows.Clear(); _menuGroups.Clear(); MenuJump.Children.Clear();
            _menuSel.Clear(); _menuChecks.Clear(); _menuCheckMap.Clear(); _menuEmpty = null;
            MenuList.Children.Add(new TextBlock { Text = "Читаю пункты меню…", Foreground = B("Sub"), Margin = new Thickness(4, 4, 0, 0) });
            MenuJunkCount.Text = "…";
            MenuPreviewSub.Text = "Загружаю предпросмотр…";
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
            void Group(string title, string jumpTitle, IEnumerable<MenuItemInfo> group)
            {
                var g = group.OrderBy(i => i.Where).ThenBy(i => i.Name).ToList();
                if (g.Count == 0) return;
                var (head, cnt) = ListHeader(title, first); first = false;
                MenuList.Children.Add(head);
                var jump = SideJump(jumpTitle, head, out var jr);
                MenuJump.Children.Add(jump);
                head.Tag = jump;
                var surface = MakeGroupedSurface(out var stack);
                _menuGroups.Add((head, surface, stack, cnt, jr, g));
                foreach (var it in g)
                {
                    var r = MenuRow(it);
                    stack.Children.Add(r);
                    _menuRows.Add((it, r));
                }
                UpdateGroupDividers(stack);
                MenuList.Children.Add(surface);
            }
            Group("Пункты Windows", "Пункты Windows", items.Where(i => i.System));
            Group("Пункты ваших программ", "Пункты программ", items.Where(i => !i.System));
            _menuEmpty = new TextBlock { Style = (Style)FindResource("SubText"), Margin = new Thickness(4, 4, 0, 0), Visibility = Visibility.Collapsed };
            FlowColumns.SetFull(_menuEmpty, true);
            MenuList.Children.Add(_menuEmpty);
            if (items.Count == 0)
            {
                _menuEmpty.Text = "Пункты не найдены.";
                _menuEmpty.Visibility = Visibility.Visible;
            }
            UpdateMenuSummary();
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

    /// <summary>Сводка справа, счётчики вкладок областей, групп, «Разделов», фильтра и предпросмотр меню Windows.</summary>
    private void UpdateMenuSummary()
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
            BtnMenuJunk.Content = $"Убрать лишнее ({junk})";
        }
        else
        {
            MenuJunkLabel.Visibility = Visibility.Collapsed;
            MenuJunkCount.Text = "Лишнего уже нет"; MenuJunkCount.FontSize = 18; MenuJunkCount.Foreground = B("Ok");
            BtnMenuJunk.Style = (Style)FindResource("Outline");
            BtnMenuJunk.Content = "Лишнего нет";
        }
        BtnMenuJunk.Padding = new Thickness(14, 9, 14, 9);
        SetOwn(BtnMenuJunk, junk > 0);
        var restart = _menuNeedsRestart ? Visibility.Visible : Visibility.Collapsed;
        MenuRestartNote.Visibility = restart; BtnMenuExplorer.Visibility = restart;
        foreach (var (_, _, _, cnt, jr, g) in _menuGroups)
        {
            var sg = scope == MenuScope.All ? g : g.Where(i => MenuPreviewBuilder.MatchesScope(i, scope)).ToList();
            int shown = sg.Count(i => !i.Hidden), sel = sg.Count(i => _menuSel.Contains(i));
            cnt.Inlines.Clear();
            cnt.Inlines.Add(new Run($"{shown} ИЗ {sg.Count}"));
            if (sel > 0) cnt.Inlines.Add(new Run($"  ·  ОТМЕЧЕНО {sel}") { Foreground = B("Accent") });
            jr.Text = $"{shown}/{sg.Count}";
            jr.Foreground = sel > 0 ? B("Accent") : B("Sub");
        }
        MenuFilterAll.Content = $"Все · {scopedItems.Count}";
        MenuFilterShown.Content = $"Включены · {scopedItems.Count(i => !i.Hidden)}";
        MenuFilterHidden.Content = $"Выключены · {scopedItems.Count(i => i.Hidden)}";
        // «Отмеченные»: кнопки появляются вместе с первой галочкой и только нужные
        // _menuSel — пункты, где галочку изменили, но ещё не применили
        int toShow = _menuSel.Count(i => i.Hidden), toHide = _menuSel.Count(i => !i.Hidden), n = _menuSel.Count;
        MenuSelCount.Text = n == 0 ? "Галочка — пункт в меню. Измените нужное и примените."
            : string.Join(" · ", new[] { toShow > 0 ? $"вернуть: {toShow}" : null, toHide > 0 ? $"убрать: {toHide}" : null }.Where(x => x != null));
        BtnMenuApply.Content = n > 0 ? $"Применить ({n})" : "Применить";
        SetOwn(BtnMenuApply, n > 0);
        BtnMenuSelNone.Visibility = _menuSel.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        UpdateMenuPreview();
    }

    /// <summary>Обновляет визуальный предпросмотр контекстного меню Windows (сцена + всплывающее меню).</summary>
    private void UpdateMenuPreview()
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
        MenuPreviewChromeBtns.Visibility = model.Scene.IsDesktop ? Visibility.Collapsed : Visibility.Visible;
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
        MenuPreviewWin11Bar.Visibility = model.ShowWin11QuickBar ? Visibility.Visible : Visibility.Collapsed;
        MenuPreviewWin11Footer.Visibility = model.ShowWin11MoreOptions ? Visibility.Visible : Visibility.Collapsed;

        MenuPreviewList.Children.Clear();

        bool hasLiveEntries = model.Entries.Any(e => e.Kind == MenuPreviewEntryKind.Item);
        bool insertedEmpty = false;
        var rowStyle = (Style)PageMenu.FindResource(model.IsClassicMode ? "MenuPreviewRowBtnClassic" : "MenuPreviewRowBtn");

        foreach (var entry in model.Entries)
        {
            if (entry.Kind == MenuPreviewEntryKind.Separator)
            {
                if (!hasLiveEntries && !insertedEmpty)
                {
                    insertedEmpty = true;
                    MenuPreviewList.Children.Add(PreviewSeparator());
                    MenuPreviewList.Children.Add(new TextBlock
                    {
                        Text = model.TotalMatchingCount == 0 ? "Дополнительных пунктов нет" : "Все пункты скрыты",
                        Foreground = B("Sub"),
                        Opacity = 0.7,
                        FontSize = 11.5,
                        Margin = new Thickness(10, 4, 10, 4)
                    });
                }
                MenuPreviewList.Children.Add(PreviewSeparator());
                continue;
            }

            if (entry.Kind == MenuPreviewEntryKind.BuiltIn)
            {
                MenuPreviewList.Children.Add(BuildBuiltInPreviewRow(entry, model.IsClassicMode));
                continue;
            }

            MenuPreviewList.Children.Add(BuildInteractivePreviewRow(entry, rowStyle));
        }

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
            TextTrimming = TextTrimming.CharacterEllipsis,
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

    private Button BuildInteractivePreviewRow(MenuPreviewEntry entry, Style rowStyle)
    {
        var dp = new DockPanel();

        var (iconBrush, iconOpacity) = entry.State switch
        {
            MenuPreviewItemState.PendingHide => (B("Sub"), 0.45),
            MenuPreviewItemState.PendingShow => (B("Accent"), 1.0),
            MenuPreviewItemState.Hidden => (B("Sub"), 0.5),
            _ => (B("Text"), 0.84)
        };

        var ic = PreviewIconSlot(entry.Icon, iconBrush, iconOpacity);
        DockPanel.SetDock(ic, Dock.Left);
        dp.Children.Add(ic);

        FrameworkElement? rightAdornment = entry.State switch
        {
            MenuPreviewItemState.PendingHide => new TextBlock
            {
                Text = "уберётся",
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

        if (rightAdornment != null)
        {
            DockPanel.SetDock(rightAdornment, Dock.Right);
            dp.Children.Add(rightAdornment);
        }

        var label = new TextBlock
        {
            Text = entry.Label,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        switch (entry.State)
        {
            case MenuPreviewItemState.PendingHide:
                label.Foreground = B("Sub");
                label.Opacity = 0.45;
                label.TextDecorations = TextDecorations.Strikethrough;
                break;
            case MenuPreviewItemState.PendingShow:
                label.Foreground = B("Text");
                label.FontWeight = FontWeights.SemiBold;
                break;
            case MenuPreviewItemState.Hidden:
                label.Foreground = B("Sub");
                label.Opacity = 0.5;
                break;
            default:
                label.Foreground = B("Text");
                break;
        }
        dp.Children.Add(label);

        var tipParts = new List<string> { entry.Label };
        if (!string.IsNullOrWhiteSpace(entry.Source?.Where)) tipParts.Add($"Где: {entry.Source.Where}");
        if (entry.IsJunk) tipParts.Add("Помечено как «Лишнее»");
        tipParts.Add(entry.State switch
        {
            MenuPreviewItemState.PendingHide => "Отмечено к скрытию. Нажмите, чтобы оставить в меню.",
            MenuPreviewItemState.PendingShow => "Отмечено к возврату. Нажмите, чтобы снова скрыть.",
            MenuPreviewItemState.Hidden => "Сейчас скрыт. Нажмите, чтобы вернуть в меню.",
            _ => "Нажмите, чтобы убрать из меню."
        });

        var btn = new Button
        {
            Style = rowStyle,
            Content = dp,
            Background = entry.State == MenuPreviewItemState.PendingShow ? B("AccentSoft") : Brushes.Transparent,
            ToolTip = string.Join("\n", tipParts)
        };
        btn.Click += (_, _) =>
        {
            if (entry.Source != null && _menuCheckMap.TryGetValue(entry.Source, out var cb))
            {
                cb.IsChecked = !(cb.IsChecked == true);
            }
        };
        return btn;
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
            Child = new TextBlock { Text = "Лишнее", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = warn }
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
        foreach (var (head, surface, stack, _, _, g) in _menuGroups)
        {
            bool any = _menuRows.Any(x => g.Contains(x.It) && x.Row.Visibility == Visibility.Visible);
            head.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            surface.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            if (any) UpdateGroupDividers(stack);
            if (head.Tag is FrameworkElement jump) jump.Visibility = head.Visibility;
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
        if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }
        var todo = _menuItems.Where(i => i.Junk && !i.Hidden).ToList();
        if (todo.Count == 0) { SetStatus("Лишнего уже нет"); return; }
        if (!Ask($"Скрыть бесполезные пункты меню ({todo.Count})?\n\n" + string.Join("\n", todo.Select(i => "• " + i.Name)) +
                 "\n\nОткрытые папки закроются. Любой пункт можно вернуть.",
                 "Merno", MessageBoxImage.Question, "Скрыть")) return;
        if (!App.IsAdmin)
        {
            var jr = await RunElevatedJobAsync(new ElevatedJob { HideMenuJunk = true }, "Убираю лишние пункты меню с правами администратора…");
            if (jr == null) return;
            await BuildMenuAsync();
            SetStatus(!string.IsNullOrEmpty(jr.Message) ? jr.Message : $"Скрыто пунктов: {jr.MenuChanged}");
            return;
        }
        int fail = 0;
        string? firstErr = null;
        if (!await Busy("Убираю лишние пункты меню…", () =>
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
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        UIElement left = it.Junk && !it.Hidden
            ? new TitleLine(title, TagChip("Лишнее", "Warn"))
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
            if ((cb.IsChecked == true) == it.Hidden) _menuSel.Add(it); else _menuSel.Remove(it);
            UpdateMenuSummary();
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
        if (it.Junk) tipParts.Add("Помечено как лишний пункт.");

        return CompactSelRow(cb, left, icon: null, rightMeta: scopeLabel, more: null, minHeight: 42, rowTip: string.Join("\n", tipParts));
    }

    /// <summary>«Применить»: вернуть отмеченные пункты, убрать снятые.</summary>
    private async Task ApplyMenuAsync()
    {
        if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }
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
        if (!await QueueRun("Контекстное меню", "Применяю изменения меню…", todo, it => (it.Hidden ? "Вернуть: " : "Убрать: ") + it.Name, it =>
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
        SetStatus(fail > 0 ? $"Готово {todo.Count - fail} из {todo.Count}" : restart ? "Готово. Чтобы увидеть изменения, перезапустите Проводник" : "Готово");
    }
}
