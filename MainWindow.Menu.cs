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
    private readonly List<(FrameworkElement Head, TextBlock Count, TextBlock Jump, List<MenuItemInfo> Items)> _menuGroups = new();
    /// <summary>Изменили пункт-обработчик — Проводник покажет это только после перезапуска.</summary>
    private bool _menuNeedsRestart, _menuClassicGuard, _menuBatchGuard, _menuPreviewShowHidden;
    private readonly HashSet<MenuItemInfo> _menuSel = new();
    private readonly List<(MenuItemInfo It, CheckBox Cb)> _menuChecks = new();
    private readonly Dictionary<MenuItemInfo, CheckBox> _menuCheckMap = new();
    private TextBlock? _menuEmpty;

    private void InitMenu()
    {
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

    private async void SetClassic(bool on)
    {
        if (_menuClassicGuard) return;
        void Revert() { _menuClassicGuard = true; MenuClassic.IsChecked = !on; _menuClassicGuard = false; }
        if (_busy) { Revert(); SetStatus("Подождите, Merno ещё занят"); return; }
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
                _menuGroups.Add((head, cnt, jr, g));
                foreach (var it in g)
                {
                    var r = MenuRow(it);
                    MenuList.Children.Add(r);
                    _menuRows.Add((it, r));
                }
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
            MenuJunkCount.Text = junk.ToString(); MenuJunkCount.FontSize = 28; MenuJunkCount.Foreground = B("Text");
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
        foreach (var (_, cnt, jr, g) in _menuGroups)
        {
            var sg = scope == MenuScope.All ? g : g.Where(i => MenuPreviewBuilder.MatchesScope(i, scope)).ToList();
            int shown = sg.Count(i => !i.Hidden), sel = sg.Count(i => _menuSel.Contains(i));
            cnt.Inlines.Clear();
            cnt.Inlines.Add(new Run($"включено {shown} из {sg.Count}"));
            if (sel > 0) cnt.Inlines.Add(new Run($"  ·  отмечено {sel}") { Foreground = B("Accent") });
            jr.Text = $"{shown}/{sg.Count}";
            jr.Foreground = sel > 0 ? B("Accent") : B("Sub");
        }
        MenuFilterAll.Content = $"Все · {scopedItems.Count}";
        MenuFilterShown.Content = $"Включены · {scopedItems.Count(i => !i.Hidden)}";
        MenuFilterHidden.Content = $"Выключены · {scopedItems.Count(i => i.Hidden)}";
        // «Отмеченные»: кнопки появляются вместе с первой галочкой и только нужные
        // _menuSel — пункты, где галочку изменили, но ещё не применили
        int toShow = _menuSel.Count(i => i.Hidden), toHide = _menuSel.Count(i => !i.Hidden), n = _menuSel.Count;
        MenuSelCount.Text = n == 0 ? "Галочка означает, что пункт есть в меню. Измените нужное и нажмите «Применить»."
            : string.Join(" · ", new[] { toShow > 0 ? $"вернуть: {toShow}" : null, toHide > 0 ? $"убрать: {toHide}" : null }.Where(x => x != null));
        BtnMenuApply.Content = n > 0 ? $"Применить ({n})" : "Применить";
        SetOwn(BtnMenuApply, n > 0);
        BtnMenuSelNone.Visibility = _menuSel.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        UpdateMenuPreview();
    }

    /// <summary>Обновляет интерактивный предпросмотр меню Windows в боковой панели.</summary>
    private void UpdateMenuPreview()
    {
        var model = MenuPreviewBuilder.Build(_menuItems, CurrentMenuScope(), _menuSel, _menuPreviewShowHidden);
        MenuPreviewSub.Text = MenuPreviewBuilder.FormatSummary(model);
        MenuPreviewList.Children.Clear();

        bool hasLiveEntries = model.Entries.Any(e => e.Kind == MenuPreviewEntryKind.Item);
        bool insertedEmpty = false;
        var rowStyle = (Style)PageMenu.FindResource("MenuPreviewRowBtn");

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
                        FontSize = 12,
                        Margin = new Thickness(10, 5, 10, 5)
                    });
                }
                MenuPreviewList.Children.Add(PreviewSeparator());
                continue;
            }

            if (entry.Kind == MenuPreviewEntryKind.BuiltIn)
            {
                MenuPreviewList.Children.Add(BuildBuiltInPreviewRow(entry));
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
        new() { Height = 1, Background = B("Line"), Margin = new Thickness(8, 4, 8, 4) };

    private Border BuildBuiltInPreviewRow(MenuPreviewEntry entry)
    {
        string glyph = entry.Label switch
        {
            "Открыть" => "\uE8E5",
            "Обновить" => "\uE72C",
            "Вид / Сортировка" => "\uE8CB",
            "Создать" => "\uE710",
            "Вырезать / Копировать" or "Копировать" => "\uE8C8",
            _ => "\uE713"
        };
        var dp = new DockPanel();
        var ic = new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 11.5,
            Foreground = B("Sub"),
            Opacity = 0.75,
            Width = 18,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 6, 0)
        };
        DockPanel.SetDock(ic, Dock.Left);
        dp.Children.Add(ic);
        dp.Children.Add(new TextBlock
        {
            Text = entry.Label,
            FontSize = 12.5,
            FontWeight = entry.IsDefaultAction ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = B("Sub"),
            Opacity = entry.IsDefaultAction ? 0.92 : 0.78,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        return new Border
        {
            Child = dp,
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(0, 1, 0, 1),
            ToolTip = "Встроенный пункт Windows — скрыть нельзя"
        };
    }

    private Button BuildInteractivePreviewRow(MenuPreviewEntry entry, Style rowStyle)
    {
        var dp = new DockPanel();

        var (glyph, glyphBrush, glyphOpacity) = entry.State switch
        {
            MenuPreviewItemState.PendingHide => ("\uE711", B("Bad"), 0.95),
            MenuPreviewItemState.PendingShow => ("\uE710", B("Ok"), 1.0),
            MenuPreviewItemState.Hidden => ("\uE711", B("Sub"), 0.55),
            _ => ("\uE73E", B("Accent"), 0.9)
        };

        var ic = new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 11.5,
            Foreground = glyphBrush,
            Opacity = glyphOpacity,
            Width = 18,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 6, 0)
        };
        DockPanel.SetDock(ic, Dock.Left);
        dp.Children.Add(ic);

        FrameworkElement? badge = entry.State switch
        {
            MenuPreviewItemState.PendingHide => new TextBlock
            {
                Text = "уберётся",
                FontSize = 11,
                Foreground = B("Bad"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            },
            MenuPreviewItemState.PendingShow => new TextBlock
            {
                Text = "вернётся",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Ok"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            },
            MenuPreviewItemState.Hidden => new TextBlock
            {
                Text = "скрыт",
                FontSize = 11,
                Foreground = B("Sub"),
                Opacity = 0.7,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            },
            MenuPreviewItemState.Visible when entry.IsJunk => PreviewJunkChip(),
            _ => null
        };

        if (badge != null)
        {
            DockPanel.SetDock(badge, Dock.Right);
            dp.Children.Add(badge);
        }

        var label = new TextBlock
        {
            Text = entry.Label,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        switch (entry.State)
        {
            case MenuPreviewItemState.PendingHide:
                label.Foreground = B("Sub");
                label.Opacity = 0.65;
                label.TextDecorations = TextDecorations.Strikethrough;
                break;
            case MenuPreviewItemState.PendingShow:
                label.Foreground = B("Text");
                label.FontWeight = FontWeights.SemiBold;
                break;
            case MenuPreviewItemState.Hidden:
                label.Foreground = B("Sub");
                label.Opacity = 0.55;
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
        foreach (var (head, _, _, g) in _menuGroups)
        {
            bool any = _menuRows.Any(x => g.Contains(x.It) && x.Row.Visibility == Visibility.Visible);
            head.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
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
        if (!await Busy("Убираю лишние пункты меню…", () =>
        {
            foreach (var it in todo) { try { ShellMenu.SetHidden(it, true); } catch (Exception ex) { fail++; Log.Warn($"«{it.Name}»: {ex.Message}"); } }
            ShellMenu.RestartExplorer();
        })) return;
        _menuNeedsRestart = false;   // Проводник уже перезапущен
        await BuildMenuAsync();
        SetStatus(fail == 0 ? $"Скрыто пунктов: {todo.Count}" : $"Скрыто {todo.Count - fail} из {todo.Count}");
    }

    /// <summary>Строка пункта — как в «Настройках Windows»: галочка выбора, значок, «Название [Лишнее]», ниже «Где · пояснение».
    /// Состояние показывает только галочка.</summary>
    private Border MenuRow(MenuItemInfo it)
    {
        // значок — по тому, где появляется пункт
        string w = it.Where ?? "";
        string glyph = !it.System ? ""
            : w.Contains("Картин", StringComparison.OrdinalIgnoreCase) ? ""
            : w.Contains("Папк", StringComparison.OrdinalIgnoreCase) ? ""
            : w.Contains("Рабоч", StringComparison.OrdinalIgnoreCase) ? ""
            : "";
        // название ужимается «…» раньше метки «Лишнее»
        var title = new TextBlock { Text = it.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextTrimming = TextTrimming.CharacterEllipsis };
        var line = it.Junk && !it.Hidden ? new TitleLine(title, TagChip("Лишнее", "Warn")) : new TitleLine(title);
        string? desc = !string.IsNullOrEmpty(it.Desc) ? it.Desc : it.System ? null : "добавила программа";
        string sub = string.Join(" · ", new[] { it.Where, desc }.Where(x => !string.IsNullOrEmpty(x)));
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
        return SelRow(QuickIcon(glyph), line, sub, cb);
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
            try { ShellMenu.SetHidden(it, !it.Hidden); return (true, ""); }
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
