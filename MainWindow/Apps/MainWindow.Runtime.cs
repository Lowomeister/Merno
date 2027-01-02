// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
                    ? $"По запросу «{q}» компоненты не найдены. Проверь название компонента или имя DLL."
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

    private sealed record RuntimeUninstallRequest(AppItem App, Border Row);

    /// <summary>Удаление установленного компонента (после проверки актуальности и предупреждения) и обновление его строки.</summary>
    private Task RemoveRuntimeAsync(AppItem a, Border row)
    {
        var req = new RuntimeUninstallRequest(a, row);
        return SubmitOrExecuteSnapshotAsync(
            $"Удаление компонента {a.name}",
            "runtime:uninstall",
            req,
            new[] { CatalogAppTargetId(a) },
            RemoveRuntimeCoreAsync);
    }

    private async Task RemoveRuntimeCoreAsync(RuntimeUninstallRequest req)
    {
        await TaskQueue.ExecuteGuardedAsync(
            req,
            isApplicableAsync: r => Task.Run(() => Apps.Installed(new[] { r.App }, onDisk: false, forceAppxRefresh: true).Contains(r.App.name)),
            confirmAsync: r => Task.FromResult(MernoDialog(
                "Без этого компонента некоторые игры и программы могут перестать запускаться. Удалить?",
                $"Удалить {r.App.name}?", "Удалить", "Отмена", true, B("Warn"))),
            executeAsync: async r =>
            {
                (bool Ok, string? Message) res = (false, null);
                bool still = true;
                if (!await Busy($"Удаляю {r.App.name}…", () =>
                {
                    res = Apps.Uninstall(r.App);
                    still = Apps.Installed(new[] { r.App }, onDisk: false, forceAppxRefresh: true).Contains(r.App.name);
                })) return;

                if (!res.Ok) Warn(string.IsNullOrEmpty(res.Message) ? "Не получилось удалить компонент. Попробуй ещё раз." : res.Message);
                if (!still)
                {
                    _runtimeInstalled.Remove(r.App.name);
                    UpdateSelBars();
                }

                if (r.Row.Parent is Panel host)
                {
                    int idx = host.Children.IndexOf(r.Row);
                    if (idx >= 0)
                    {
                        _runtimeRows.RemoveAll(x => x.App == r.App);
                        host.Children.RemoveAt(idx);
                        var newRow = BuildRuntimeRow(r.App, still);
                        host.Children.Insert(idx, newRow);
                        UpdateGroupDividers(host);
                    }
                    UpdateRuntimeAll();
                    UpdateRuntimeFilterCounts();
                    FilterRuntime();
                }
                else
                {
                    _runtimeBuilt = false;
                    await BuildRuntimeAsync();
                }

                if (res.Ok) SetStatus(still ? $"{r.App.name}: не удалено" : $"{r.App.name}: удалено");
                if (!still) await OfferLeftoverScanAsync(r.App.name, null, null);
            },
            isBlockedByWindowsAsync: () => Task.FromResult(BlockedByWinInstall("Удали компонент")),
            ensureProcessesClosedAsync: r => ConfirmCloseRunningAsync(r.App),
            onNotApplicableAsync: async r =>
            {
                _runtimeInstalled.Remove(r.App.name);
                UpdateSelBars();
                SetStatus($"Компонент «{r.App.name}» уже удалён", detectError: false);
                _runtimeBuilt = false;
                await BuildRuntimeAsync();
            });
    }

    private Task InstallRuntimeAllAsync()
    {
        var snapshot = _runtimeRows
            .Where(r => r.App.rec && r.MarkDone != null)
            .Select(r => r.App)
            .ToList();
        if (snapshot.Count == 0)
        {
            snapshot = _runtimeAll
                .Where(a => a.rec && !_runtimeInstalled.Contains(a.name) && AutoInstallable(a))
                .ToList();
        }
        if (snapshot.Count == 0)
        {
            UpdateRuntimeAll();
            return Task.CompletedTask;
        }
        return SubmitOrExecuteSnapshotAsync(
            "Установка компонентов",
            "runtime:install-all",
            snapshot,
            snapshot.Select(CatalogAppTargetId),
            InstallRuntimeBatchAsync);
    }

    private static QState MapRuntimeQueueState(Apps.RuntimeQueueVisualState state) => state switch
    {
        Apps.RuntimeQueueVisualState.Done => QState.Done,
        Apps.RuntimeQueueVisualState.Fail => QState.Fail,
        _ => QState.Wait
    };

    private async Task InstallRuntimeBatchAsync(List<AppItem> snapshot)
    {
        if (BlockedByWinInstall("Установи компоненты")) return;
        if (snapshot == null || snapshot.Count == 0) { UpdateRuntimeAll(); return; }

        SetOwn(BtnRuntimeAll, false);
        QueueStart("Установка компонентов", snapshot.Select(a => a.name), canCancelCurrent: true);
        var stop = QueueStopToken;

        Apps.RuntimeBatchInstallSummary summary;
        try
        {
            summary = await Apps.RunRuntimeBatchAsync(
                snapshot,
                isStillNeededAsync: app => Task.Run(() => !Apps.Installed(new[] { app }, onDisk: false, forceAppxRefresh: true).Contains(app.name)),
                canAutoInstall: app => _wingetOk && AutoInstallable(app),
                installOneAsync: async (index, app) =>
                {
                    if (stop.IsCancellationRequested) return (false, false, null);
                    (bool Ok, string? Message) r = (false, null);
                    bool cancelled = false;
                    bool ran = await Busy($"Устанавливаю {app.name} ({index + 1} из {snapshot.Count})…", () =>
                    {
                        using var itemCts = BeginQueueItemToken();
                        try { r = Apps.Install(app, itemCts.Token); }
                        catch (OperationCanceledException) when (itemCts.IsCancellationRequested)
                        {
                            cancelled = true;
                            r = (false, Sh.Cancelled);
                        }
                        finally { EndQueueItemToken(); }
                    });
                    if (cancelled) QueueSet(index, QState.Cancelled, "Отменено");
                    return (ran && !cancelled, r.Ok, r.Message);
                },
                isStopRequested: () => stop.IsCancellationRequested,
                onItemVisualState: (index, visualState, note) =>
                {
                    if (note == Sh.Cancelled) QueueSet(index, QState.Cancelled, "Отменено");
                    else QueueSet(index, MapRuntimeQueueState(visualState), note);
                },
                onItemStarting: (index, _) => QueueSet(index, QState.Now),
                onItemInstalled: app =>
                {
                    var match = _runtimeRows.FirstOrDefault(x => x.App == app || string.Equals(x.App.name, app.name, StringComparison.OrdinalIgnoreCase));
                    match.MarkDone?.Invoke();
                    _runtimeRows.RemoveAll(x => x.App == app || string.Equals(x.App.name, app.name, StringComparison.OrdinalIgnoreCase));
                    _runtimeInstalled.Add(app.name);
                },
                stop: stop);
        }
        finally
        {
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            QueueFinish();
            SetOwn(BtnRuntimeAll, _wingetOk);
        }

        if (summary.InstalledCount > 0)
        {
            _runtimeBuilt = false;
            await BuildRuntimeAsync();
        }

        int missingAfter = Apps.CountMissingRecommended(_runtimeAll, _runtimeInstalled);
        if (summary.IsGreenSuccess && missingAfter <= 0)
        {
            RuntimeAllNote.Text = summary.NoteText;
            RuntimeAllNote.Foreground = B("Ok");
        }
        else if (!summary.IsGreenSuccess)
        {
            RuntimeAllNote.Text = summary.NoteText;
            RuntimeAllNote.Foreground = B(summary.NoteBrushKey);
        }
        else
        {
            UpdateRuntimeAll(missingAfter);
        }

        SetStatus(summary.StatusText, detectError: summary.IsErrorStatus);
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
