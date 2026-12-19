// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// Компоненты: Visual C++, .NET, DirectX, Java — поиск по компонентам и DLL, фильтр, диагностика ошибок игр, установка и удаление
public partial class MainWindow
{
    private bool _runtimeBuilt;
    private bool _runtimeToolbarWired;

    private readonly List<(AppItem App, Action? MarkDone)> _runtimeRows = new();
    private readonly List<(string Category, FrameworkElement Header, Border Surface, StackPanel Stack)> _runtimeGroups = new();
    private TextBlock? _runtimeEmptyNote;

    private void OnRuntimeLoaded(object sender, RoutedEventArgs e)
    {
        if (!_runtimeToolbarWired)
        {
            _runtimeToolbarWired = true;
            NarrowToolbar(RuntimeFilter, searchMin: 240);
        }
        if (RuntimeDllList.Children.Count == 0)
            BuildRuntimeDllCard();
    }

    private void OnRuntimeSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (RuntimeSearch == null || RuntimeSearchHint == null) return;
        FilterRuntime();
    }

    private void OnRuntimeSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && RuntimeSearch != null && RuntimeSearch.Text.Length > 0)
        {
            RuntimeSearch.Text = "";
            e.Handled = true;
        }
    }

    private void OnRuntimeFilterChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || RuntimeSearch == null || RuntimeList == null) return;
        FilterRuntime();
    }

    private async Task BuildRuntimeAsync()
    {
        int gen = ++_genRuntime;
        try
        {
            RuntimeList.Children.Clear();
            _runtimeRows.Clear();
            _runtimeGroups.Clear();
            _runtimeEmptyNote = null;
            SetOwn(BtnRuntimeAll, false);   // до конца проверки список пуст — иначе «всё установлено» по ошибке
            RuntimeList.Children.Add(new TextBlock { Text = "Проверяю, что уже установлено…", Foreground = B("Sub") });
            if (RuntimeDllList.Children.Count == 0)
                BuildRuntimeDllCard();

            var apps = Apps.Load().Where(a => a.tab == "runtime" && (_ctx.S == null || Apps.Fits(a, _ctx.S))).ToList();
            HashSet<string> installed = new();
            bool wg = false;
            WingetSetup.State wgState = WingetSetup.State.Missing;
            await Task.Run(() => { wgState = WingetSetup.Check(); wg = wgState == WingetSetup.State.Ok; installed = Apps.Installed(apps); });
            if (gen != _genRuntime) return;

            _wingetOk = wg;
            _runtimeAll = apps;
            _runtimeInstalled = installed;
            _runtimeSel.IntersectWith(apps.Select(a => a.name));
            BuildRuntimeSelBar();

            SetOwn(BtnRuntimeAll, _wingetOk);
            RenderRuntimeList();
            UpdateSelBars();
            UpdateRuntimeAll();
            UpdateRuntimeFilterCounts();
            BuildRuntimeDllCard();
            _runtimeBuilt = true;
        }
        catch (Exception ex)
        {
            Log.Warn("Компоненты: " + ex.Message);
            Log.Skip(ex.ToString());
            if (gen == _genRuntime) ShowError(RuntimeList, "Не получилось проверить компоненты.", BuildRuntimeAsync);
        }
    }

    private void RenderRuntimeList()
    {
        RuntimeList.Children.Clear();
        _runtimeRows.Clear();
        _runtimeGroups.Clear();
        if (!_wingetOk)
            RuntimeList.Children.Add(WingetBanner(WingetSetup.Check()));

        var cmp = StringComparer.CurrentCultureIgnoreCase;
        if (_runtimeSortMode == 0)
        {
            bool firstGroup = true;
            foreach (var grp in _runtimeAll.GroupBy(a => a.category))
            {
                string cat = grp.Key ?? "";
                var head = GroupHeader(cat, grp.Count(), grp.Count(a => _runtimeInstalled.Contains(a.name)), firstGroup);
                firstGroup = false;
                var surface = MakeGroupedFlowSurface(out var stack, _runtimeViewColumns);
                _runtimeGroups.Add((cat, head, surface, stack));
                RuntimeList.Children.Add(head);
                foreach (var a in grp)
                    stack.Children.Add(BuildRuntimeRow(a, _runtimeInstalled.Contains(a.name)));
                UpdateGroupDividers(stack);
                RuntimeList.Children.Add(surface);
            }
        }
        else
        {
            IEnumerable<AppItem> ordered = _runtimeSortMode == 1
                ? _runtimeAll.OrderBy(a => a.name, cmp)
                : _runtimeAll.OrderBy(a => _runtimeInstalled.Contains(a.name)).ThenBy(a => a.name, cmp);
            string title = _runtimeSortMode == 1 ? "Компоненты (А–Я)" : "Компоненты (сначала отсутствующие)";
            var head = GroupHeader(title, _runtimeAll.Count, _runtimeAll.Count(a => _runtimeInstalled.Contains(a.name)), first: true);
            var surface = MakeGroupedFlowSurface(out var stack, _runtimeViewColumns);
            _runtimeGroups.Add((title, head, surface, stack));
            RuntimeList.Children.Add(head);
            foreach (var a in ordered)
                stack.Children.Add(BuildRuntimeRow(a, _runtimeInstalled.Contains(a.name)));
            UpdateGroupDividers(stack);
            RuntimeList.Children.Add(surface);
        }

        _runtimeEmptyNote = new TextBlock
        {
            Style = (Style)FindResource("SubText"),
            Margin = new Thickness(4, 16, 4, 0),
            Visibility = Visibility.Collapsed,
        };
        RuntimeList.Children.Add(_runtimeEmptyNote);
        FilterRuntime();
    }

    private RuntimeFilterMode CurrentRuntimeFilterMode() =>
        RuntimeFilterInstalled?.IsChecked == true ? RuntimeFilterMode.Installed :
        RuntimeFilterMissing?.IsChecked == true ? RuntimeFilterMode.Missing :
        RuntimeFilterMode.All;

    private void UpdateRuntimeFilterCounts()
    {
        if (RuntimeFilterAll == null || RuntimeFilterInstalled == null || RuntimeFilterMissing == null) return;
        int total = _runtimeAll.Count;
        int inst = _runtimeAll.Count(a => _runtimeInstalled.Contains(a.name));
        int miss = total - inst;
        RuntimeFilterAll.Content = total > 0 ? $"Все · {total}" : "Все";
        RuntimeFilterInstalled.Content = total > 0 ? $"Установленные · {inst}" : "Установленные";
        RuntimeFilterMissing.Content = total > 0 ? $"Отсутствуют · {miss}" : "Отсутствуют";
    }

    /// <summary>Поиск по названию/описанию/DLL и фильтр «Все / Установленные / Отсутствуют».</summary>
    private void FilterRuntime()
    {
        if (RuntimeSearch == null || RuntimeSearchHint == null) return;
        RuntimeSearchHint.Visibility = RuntimeSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_runtimeAll.Count == 0) return;

        string q = RuntimeSearch.Text.Trim();
        var mode = CurrentRuntimeFilterMode();
        int visibleCount = 0;

        foreach (var (_, head, surface, stack) in _runtimeGroups)
        {
            int groupVis = 0;
            foreach (UIElement child in stack.Children)
            {
                if (child is not Border row || row.Tag is not AppItem app) continue;
                bool isInst = _runtimeInstalled.Contains(app.name);
                bool vis = DllDiagnostics.MatchesFilter(app, isInst, mode, q);
                row.Visibility = vis ? Visibility.Visible : Visibility.Collapsed;
                if (vis) { visibleCount++; groupVis++; }
            }
            bool showGroup = groupVis > 0;
            head.Visibility = showGroup ? Visibility.Visible : Visibility.Collapsed;
            surface.Visibility = showGroup ? Visibility.Visible : Visibility.Collapsed;
            if (showGroup) UpdateGroupDividers(stack);
        }

        if (_runtimeEmptyNote != null)
        {
            if (visibleCount == 0)
            {
                _runtimeEmptyNote.Text = q.Length > 0
                    ? $"По запросу «{q}» компоненты не найдены. Проверьте название компонента или имя DLL."
                    : mode == RuntimeFilterMode.Missing
                        ? "Все компоненты из списка уже установлены."
                        : mode == RuntimeFilterMode.Installed
                            ? "Установленных компонентов из этого списка пока нет."
                            : "Компоненты не найдены.";
                _runtimeEmptyNote.Visibility = Visibility.Visible;
            }
            else
            {
                _runtimeEmptyNote.Visibility = Visibility.Collapsed;
            }
        }
    }

    /// <summary>Горизонтальная 4-чиповая полоса «Диагностика ошибок игр (DLL)» под строкой поиска: статус и действие в 1 клик.</summary>
    private void BuildRuntimeDllCard()
    {
        if (RuntimeDllList == null) return;
        RuntimeDllList.Children.Clear();

        var hints = DllDiagnostics.CommonErrors();
        for (int i = 0; i < hints.Count; i++)
        {
            var hint = hints[i];
            AppItem? target = _runtimeAll.FirstOrDefault(a =>
                string.Equals(a.name, hint.TargetAppName, StringComparison.OrdinalIgnoreCase))
                ?? DllDiagnostics.ResolveRuntime(hint.ExampleQuery, _runtimeAll);

            bool hasCatalog = target != null;
            bool isInst = hasCatalog && _runtimeInstalled.Contains(target!.name);
            bool canAuto = hasCatalog && !isInst && _wingetOk && !string.IsNullOrEmpty(target!.winget);

            var chip = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, i < hints.Count - 1 ? 8 : 0, 0),
                Cursor = hasCatalog ? Cursors.Hand : null,
                ToolTip = hasCatalog
                    ? $"{hint.ErrorLabel} — {target!.name} ({(isInst ? "установлен" : "отсутствует")}). Нажмите, чтобы перейти к компоненту."
                    : $"{hint.ErrorLabel} — {hint.TargetAppName}"
            };
            chip.MouseEnter += (_, _) => chip.Background = B("CardHover");
            chip.MouseLeave += (_, _) => chip.Background = B("Panel");

            var stack = new StackPanel();
            var top = new DockPanel();
            var dot = new TextBlock
            {
                Text = "●",
                FontSize = 11,
                Foreground = hasCatalog ? B(isInst ? "Ok" : "Warn") : B("Sub"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            DockPanel.SetDock(dot, Dock.Right);
            top.Children.Add(dot);

            top.Children.Add(new TextBlock
            {
                Text = hint.ExampleQuery,
                FontFamily = MonoFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(top);

            var bottom = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
            Button? instBtn = null;
            if (canAuto)
            {
                var capturedTarget = target!;
                instBtn = new Button
                {
                    Content = "Поставить",
                    Style = (Style)FindResource("Link"),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Padding = new Thickness(0),
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = $"Установить {capturedTarget.name}"
                };
                instBtn.Click += (_, e) =>
                {
                    e.Handled = true;
                    Fire(() => InstallRuntimeFromHintAsync(capturedTarget, instBtn), "Компоненты");
                };
                DockPanel.SetDock(instBtn, Dock.Right);
                bottom.Children.Add(instBtn);
            }
            bottom.Children.Add(new TextBlock
            {
                Text = hasCatalog ? target!.name : hint.TargetAppName,
                FontSize = 12,
                Foreground = B("Sub"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(bottom);

            if (hasCatalog)
            {
                var capturedTarget = target!;
                chip.MouseLeftButtonUp += (_, e) =>
                {
                    if (instBtn != null && e.OriginalSource is DependencyObject d && IsInside(d, instBtn)) return;
                    ShowRuntimeItem(capturedTarget);
                };
            }

            chip.Child = stack;
            RuntimeDllList.Children.Add(chip);
        }
    }

    /// <summary>Строка компонента в табличном контейнере с приоритетом полного названия.</summary>
    private Border BuildRuntimeRow(AppItem a, bool isInst)
    {
        var row = AppRow(a, isInst, "Сайт", _runtimeRows, removable: true,
            selectableSet: _runtimeSel, register: cb => _runtimeChecks[a.name] = cb, grouped: true);
        row.Tag = a;
        PolishRuntimeRow(row, a);
        return row;
    }

    private static void PolishRuntimeRow(Border row, AppItem a)
    {
        row.Padding = new Thickness(14, 9, 14, 9);
        row.MinHeight = 46;
        if (row.Child is not DockPanel dp) return;
        foreach (UIElement child in dp.Children)
        {
            if (child is CheckBox cb)
            {
                cb.Margin = new Thickness(0, 0, 10, 0);
            }
            else if (child is Border icon && DockPanel.GetDock(icon) == Dock.Left)
            {
                icon.Width = 24;
                icon.Height = 24;
                icon.CornerRadius = new CornerRadius(6);
                icon.Margin = new Thickness(0, 0, 12, 0);
            }
            else if (child is StackPanel btns && DockPanel.GetDock(btns) == Dock.Right)
            {
                btns.Margin = new Thickness(10, 0, 0, 0);
                foreach (UIElement b in btns.Children)
                {
                    if (b is Button btn)
                    {
                        if (btn.Content as string == "\uE712")
                            btn.Padding = new Thickness(7, 4, 7, 4);
                    }
                }
            }
            else if (child is StackPanel sp)
            {
                foreach (UIElement el in sp.Children)
                {
                    if (el is TitleLine tl)
                    {
                        tl.MinTitle = 220;
                        if (tl.Children.Count > 0 && tl.Children[0] is TextBlock title)
                        {
                            title.FontSize = 14;
                            title.ToolTip = a.name;
                        }
                    }
                }
            }
        }
    }

    private Border? FindRuntimeRow(AppItem target)
    {
        foreach (var (_, _, _, stack) in _runtimeGroups)
        {
            foreach (UIElement child in stack.Children)
            {
                if (child is Border row && row.Tag is AppItem a &&
                    string.Equals(a.name, target.name, StringComparison.OrdinalIgnoreCase))
                    return row;
            }
        }
        return null;
    }

    /// <summary>Сбрасывает фильтр при необходимости, прокручивает к нужному компоненту и подсвечивает его строку.</summary>
    private void ShowRuntimeItem(AppItem target)
    {
        var row = FindRuntimeRow(target);
        if (row == null) return;

        if (row.Visibility != Visibility.Visible)
        {
            if (RuntimeSearch != null && RuntimeSearch.Text.Length > 0)
                RuntimeSearch.Text = "";
            if (RuntimeFilterAll != null && RuntimeFilterAll.IsChecked != true)
                RuntimeFilterAll.IsChecked = true;
            FilterRuntime();
        }

        RuntimeList.UpdateLayout();
        Highlight(row);
    }

    private async Task InstallRuntimeFromHintAsync(AppItem target, Button triggerBtn)
    {
        if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }
        if (BlockedByWinInstall("Установите компонент")) return;
        if (_runtimeInstalled.Contains(target.name))
        {
            UpdateRuntimeFilterCounts();
            FilterRuntime();
            BuildRuntimeDllCard();
            ShowRuntimeItem(target);
            return;
        }

        if (!App.IsAdmin)
        {
            triggerBtn.IsEnabled = false;
            triggerBtn.Content = "Устанавливаю…";
            var jr = await RunElevatedJobAsync(new ElevatedJob { InstallApps = new() { target.name } }, $"Устанавливаю {target.name}…");
            if (jr == null)
            {
                triggerBtn.IsEnabled = true;
                triggerBtn.Content = "Установить";
                return;
            }
            if (jr.Installed > 0)
            {
                _runtimeInstalled.Add(target.name);
                _runtimeBuilt = false;
                await BuildRuntimeAsync();
                SetStatus($"{target.name} установлен");
                ShowRuntimeItem(target);
            }
            else
            {
                triggerBtn.IsEnabled = true;
                triggerBtn.Content = "Установить";
                Info(string.IsNullOrEmpty(jr.Message) ? "Не получилось установить компонент." : jr.Message);
            }
            return;
        }

        triggerBtn.IsEnabled = false;
        triggerBtn.Content = "Устанавливаю…";
        (bool Ok, string? Message) r = (false, "");
        QueueStart("Установка", new[] { target.name }, card: false);
        QueueSet(0, QState.Now);
        bool ran = await Busy($"Устанавливаю {target.name}…", () => r = Apps.Install(target));
        if (ran) QueueSet(0, r.Ok ? QState.Done : QState.Fail, r.Ok ? null : r.Message);
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        QueueFinish();

        if (!ran)
        {
            triggerBtn.IsEnabled = true;
            triggerBtn.Content = "Установить";
            return;
        }

        if (r.Ok)
        {
            _runtimeInstalled.Add(target.name);
            _runtimeBuilt = false;
            await BuildRuntimeAsync();
            SetStatus($"{target.name} установлен");
            ShowRuntimeItem(target);
        }
        else
        {
            triggerBtn.IsEnabled = true;
            triggerBtn.Content = "Установить";
            Info(string.IsNullOrEmpty(r.Message) ? "Не получилось установить компонент." : r.Message);
        }
    }

    /// <summary>Удаление установленного компонента (после предупреждения) и обновление его строки.</summary>
    private async Task RemoveRuntimeAsync(AppItem a, Border row)
    {
        if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }
        if (BlockedByWinInstall("Удалите компонент")) return;
        if (!MernoDialog("Без этого компонента игры и программы могут перестать запускаться. Удалить?", $"Удалить {a.name}?", "Удалить", "Отмена", true, B("Warn"))) return;
        if (!await ConfirmCloseRunningAsync(a)) return;
        (bool Ok, string? Message) r = (false, null);
        bool still = true;
        if (!App.IsAdmin)
        {
            var jr = await RunElevatedJobAsync(Uninstall.BuildUninstallJob(new[] { a.name }), $"Удаляю {a.name} с правами администратора…", returnOnPartialFailure: true);
            if (jr == null) return;
            r = (jr.Ok && jr.Removed > 0, jr.Message);
            await Task.Run(() => { still = Apps.Installed(new[] { a }, onDisk: false).Contains(a.name); });
        }
        else if (!await Busy($"Удаляю {a.name}…", () => { r = Apps.Uninstall(a); still = Apps.Installed(new[] { a }, onDisk: false).Contains(a.name); })) return;
        if (!r.Ok) Warn(string.IsNullOrEmpty(r.Message) ? "Не получилось удалить компонент. Попробуйте ещё раз." : r.Message);
        // обновляем только эту строку
        if (!still)
        {
            _runtimeInstalled.Remove(a.name);
            UpdateSelBars();
        }
        if (row.Parent is not Panel host) return;
        int idx = host.Children.IndexOf(row);
        if (idx < 0) return;
        _runtimeRows.RemoveAll(x => x.App == a);
        host.Children.RemoveAt(idx);
        var newRow = BuildRuntimeRow(a, still);
        host.Children.Insert(idx, newRow);
        UpdateGroupDividers(host);
        UpdateRuntimeAll();
        UpdateRuntimeFilterCounts();
        FilterRuntime();
        BuildRuntimeDllCard();
        if (r.Ok) SetStatus(still ? $"{a.name} не удалён" : $"{a.name} удалён");
    }

    private async Task InstallRuntimeAllAsync()
    {
        if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }
        if (BlockedByWinInstall("Установите компоненты")) return;
        var todo = _runtimeRows.Where(r => r.App.rec && r.MarkDone != null).ToList();
        if (todo.Count == 0) { UpdateRuntimeAll(); return; }
        if (!App.IsAdmin)
        {
            var jr = await RunElevatedJobAsync(new ElevatedJob { InstallApps = todo.Select(t => t.App.name).ToList() }, "Устанавливаю компоненты с правами администратора…");
            if (jr == null) return;
            _runtimeBuilt = false;
            await BuildRuntimeAsync();
            if (!string.IsNullOrEmpty(jr.Message)) Warn(jr.Message);
            else SetStatus($"Установлено компонентов: {jr.Installed}");
            return;
        }
        SetOwn(BtnRuntimeAll, false);
        var failed = new List<string>();
        int i = 0, okCount = 0;
        QueueStart("Установка компонентов", todo.Select(t => t.App.name));
        foreach (var (app, done) in todo)
        {
            i++;
            if (_qStop) break;
            (bool Ok, string? Message) r = (false, "");
            QueueSet(i - 1, QState.Now);
            if (!await Busy($"Устанавливаю {app.name} ({i} из {todo.Count})…", () => r = Apps.Install(app))) { failed.Add(app.name); QueueSet(i - 1, QState.Fail); continue; }
            QueueSet(i - 1, r.Ok ? QState.Done : QState.Fail, r.Ok ? null : r.Message);
            if (r.Ok) { okCount++; done?.Invoke(); _runtimeRows.RemoveAll(x => x.App == app); _runtimeInstalled.Add(app.name); } else failed.Add(app.name);
        }
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        QueueFinish();
        SetOwn(BtnRuntimeAll, _wingetOk);
        if (okCount > 0)
        {
            _runtimeBuilt = false;
            await BuildRuntimeAsync();
        }
        RuntimeAllNote.Text = failed.Count == 0 ? "Готово: всё нужное установлено." : "Не установилось: " + string.Join(", ", failed) + ". Нажмите «Сайт» и скачайте вручную.";
        SetStatus(failed.Count == 0 ? "Компоненты установлены" : "Часть компонентов не установилась");
    }

    private void UpdateRuntimeAll() => UpdateRuntimeAll(Apps.CountMissingRecommended(_runtimeAll, _runtimeInstalled));

    /// <summary>Карточка «Всё нужное разом»: сколько не хватает и кнопка; если всё стоит — кнопка гаснет и меняет надпись.</summary>
    private void UpdateRuntimeAll(int need)
    {
        var summary = Apps.SummarizeRuntimeCount(need, _wingetOk);
        RuntimeAllNote.Text = summary.NoteText;
        RuntimeAllNote.Foreground = B(need <= 0 ? "Ok" : _wingetOk ? "Sub" : "Warn");
        BtnRuntimeAll.Content = summary.ButtonText;
        BtnRuntimeAll.Style = summary.ButtonEnabled ? (Style)FindResource("Primary") : (Style)FindResource(typeof(Button));
        SetOwn(BtnRuntimeAll, summary.ButtonEnabled);
    }
}
