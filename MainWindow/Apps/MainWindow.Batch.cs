// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// Выбор нескольких программ, компонентов и драйверов: отметить галочками и установить или удалить разом.
public partial class MainWindow
{
    private List<AppItem> _appsAll = new();
    private HashSet<string> _appsInstalled = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CheckBox> _appChecks = new(StringComparer.OrdinalIgnoreCase);

    private List<AppItem> _runtimeAll = new();
    private HashSet<string> _runtimeInstalled = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CheckBox> _runtimeChecks = new(StringComparer.OrdinalIgnoreCase);

    private HashSet<string>? _appSelField;
    private HashSet<string> _appSel => _appSelField ??= new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _runtimeSelField;
    private HashSet<string> _runtimeSel => _runtimeSelField ??= new(StringComparer.OrdinalIgnoreCase);

    private TextBlock? _appsSelCount, _runtimeSelCount;
    private Button? _appsSelInstall, _appsSelRemove, _runtimeSelInstall, _runtimeSelRemove;

    /// <summary>Секция «Отмеченные» в боковой панели: подсказка, счётчик, «Установить» / «Удалить», «Отметить все» / «Снять».</summary>
    private (TextBlock Count, Button Install, Button Remove) BuildSelCard(Panel host, string hint, Func<Task> install, Func<Task> remove,
                                                                           Dictionary<string, CheckBox> checks, HashSet<string> sel, string what)
    {
        host.Children.Clear();
        checks.Clear();
        host.Children.Add(new TextBlock { Text = "ОТМЕЧЕННЫЕ", Style = (Style)FindResource("RailSecTitle"), Margin = new Thickness(0, 0, 0, 6) });
        var count = new TextBlock { Style = (Style)FindResource("SubText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0), Text = Typo.Nbsp(hint) };
        host.Children.Add(count);
        var actions = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        var inst = new Button { Content = "Установить отмеченные", Style = (Style)FindResource("ActionInstall"), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 8) };
        inst.Click += (_, _) => Fire(install, "Установка " + what);
        var rm = new Button { Content = "Удалить отмеченные", Style = (Style)FindResource("ActionRemove"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 8) };
        rm.Click += (_, _) => Fire(remove, "Удаление " + what);
        actions.Children.Add(inst); actions.Children.Add(rm);
        var two = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        var all = new Button { Content = "Отметить все", Style = (Style)FindResource("ActionNeutral"), Margin = new Thickness(0, 0, 4, 0) };
        all.Click += (_, _) => SetAllSelected(checks, sel, true);
        var none = new Button { Content = "Снять все", Style = (Style)FindResource("ActionNeutral"), Margin = new Thickness(4, 0, 0, 0) };
        none.Click += (_, _) => SetAllSelected(checks, sel, false);
        two.Children.Add(all); two.Children.Add(none);
        actions.Children.Add(two);
        host.Children.Add(actions);
        inst.Tag = actions;   // блок кнопок показываем вместе с первой галочкой, без пустого отступа когда ничего не отмечено
        return (count, inst, rm);
    }

    private string _appsSelHint = "Чтобы установить или удалить несколько программ разом, отметь их галочками.";
    private string _runtimeSelHint = "Чтобы установить или удалить несколько компонентов разом, отметь их галочками.";

    private void BuildAppsSelBar()
    {
        (_appsSelCount, _appsSelInstall, _appsSelRemove) = BuildSelCard(AppsSelBar, _appsSelHint, () => BatchAppsAsync(true), () => BatchAppsAsync(false), _appChecks, _appSel, "программ");
        UpdateSelBars();
    }

    // «Программы» → «Удалить»: галочки у программ, которые можно удалить; выбор хранится по ключу и переживает перерисовку
    private readonly Dictionary<string, CheckBox> _unChecks = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _unSelField;
    private HashSet<string> _unSel => _unSelField ??= new(StringComparer.OrdinalIgnoreCase);
    private TextBlock? _unSelCount;
    private Button? _unSelInstall, _unSelRemove;
    private const string UnSelHint = "Чтобы удалить несколько программ разом, отметь их галочками.";

    internal sealed class BatchUninstallTestBridge
    {
        public Func<bool>? IsBlockedByWindows { get; init; }
        public Func<IReadOnlyList<InstalledApp>>? GetLiveInstalledApps { get; init; }
        public Func<IReadOnlyList<InstalledApp>, bool>? Confirm { get; init; }
        public Func<IReadOnlyList<InstalledApp>, Task<bool>>? ConfirmCloseProcessesAsync { get; init; }
        public Func<InstalledApp, Task<(bool Ok, string? Error)>>? RemoveAppAsync { get; init; }
        public Action<string>? OnInfo { get; init; }
    }

    private BatchUninstallTestBridge? _batchUninstallTestBridge;

    internal HashSet<string> UnSelForTest => _unSel;
    internal BatchUninstallTestBridge? BatchUninstallTestBridgeForTest
    {
        get => _batchUninstallTestBridge;
        set => _batchUninstallTestBridge = value;
    }
    internal static string UnKeyForTest(InstalledApp a) => UnKey(a);
    internal Task BatchUninstallForTestAsync() => BatchUninstallAsync();

    private static string UnKey(InstalledApp a) => (a.Name ?? "") + "|" + (a.AppxName ?? a.UninstallCmd ?? "");

    private void BuildUnSelBar()
    {
        (_unSelCount, _unSelInstall, _unSelRemove) = BuildSelCard(UnSelBar, UnSelHint, () => Task.CompletedTask, BatchUninstallAsync, _unChecks, _unSel, "программ");
        UpdateUnSelBar();
    }

    private void UpdateUnSelBar()
    {
        if (UnViewBuiltin?.IsChecked == true) { UpdateBuiltinSelBar(); return; }
        if (_unSelCount != null)
        {
            _unSelCount.Text = _unSel.Count == 0 ? UnSelHint : $"Отмечено: {_unSel.Count}";
            if (_unSelRemove != null) _unSelRemove.Content = _unSel.Count > 0 ? $"Удалить отмеченные ({_unSel.Count})" : "Удалить отмеченные";
            ShowSelButtons(_unSelInstall, _unSelRemove, _unSel.Count > 0, false, _unSel.Count > 0);
        }
        if (UnSelDock != null)
        {
            UnSelDock.Visibility = _unSel.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UnDockCount.Text = $"Отмечено: {_unSel.Count}";
            BtnUnDockRemove.Content = $"Удалить ({_unSel.Count})";
            SetOwn(BtnUnDockRemove, _unSel.Count > 0);
        }
    }

    private async Task BatchUninstallAsync()
    {
        if (UnViewBuiltin?.IsChecked == true) { await BatchUninstallBuiltinAsync(); return; }
        await RequestBatchUninstallAsync(_unSel.ToArray());
    }

    private Task RequestBatchUninstallAsync(string[] selectedKeys)
    {
        var snapshot = (selectedKeys ?? Array.Empty<string>())
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (snapshot.Length == 0)
        {
            if (_batchUninstallTestBridge?.OnInfo != null)
                _batchUninstallTestBridge.OnInfo("Среди отмеченных нет программ, которые можно удалить.");
            else
                Info("Среди отмеченных нет программ, которые можно удалить.");
            return Task.CompletedTask;
        }

        return SubmitOrExecuteSnapshotAsync(
            $"Массовое удаление программ ({snapshot.Length})",
            "batch:uninstall",
            snapshot,
            snapshot,
            ExecuteBatchUninstallAsync);
    }

    private async Task ExecuteBatchUninstallAsync(string[] selectedKeys)
    {
        var keySet = new HashSet<string>(selectedKeys, StringComparer.OrdinalIgnoreCase);
        if (keySet.Count == 0)
        {
            if (_batchUninstallTestBridge?.OnInfo != null)
                _batchUninstallTestBridge.OnInfo("Среди отмеченных нет программ, которые можно удалить.");
            else
                Info("Среди отмеченных нет программ, которые можно удалить.");
            return;
        }

        if (_batchUninstallTestBridge != null)
        {
            var bridge = _batchUninstallTestBridge;
            if (bridge.IsBlockedByWindows?.Invoke() == true) return;
            var liveApps = bridge.GetLiveInstalledApps?.Invoke() ?? Array.Empty<InstalledApp>();
            var todoTest = liveApps.Where(a => !a.System && keySet.Contains(UnKey(a))).ToList();
            if (todoTest.Count == 0)
            {
                bridge.OnInfo?.Invoke("Среди отмеченных нет программ, которые можно удалить.");
                return;
            }
            if (bridge.Confirm != null && !bridge.Confirm(todoTest)) return;
            if (bridge.ConfirmCloseProcessesAsync != null && !await bridge.ConfirmCloseProcessesAsync(todoTest)) return;
            if (bridge.RemoveAppAsync != null)
            {
                foreach (var a in todoTest)
                    await bridge.RemoveAppAsync(a);
            }
            foreach (var k in keySet) _unSel.Remove(k);
            return;
        }

        if (BlockedByWinInstall("Удали программы")) return;
        var todo = _unApps.Where(a => !a.System && keySet.Contains(UnKey(a))).ToList();
        // Edge, OneDrive и приложения Windows из списка — своим способом и с предупреждением; остальное — как обычно
        var builtin = todo.Select(BuiltinFor).OfType<BuiltinApp>().Distinct().ToList();
        if (builtin.Count > 0)
        {
            todo = todo.Where(a => BuiltinFor(a) == null).ToList();
            await RemoveBuiltinAsync(builtin);
            if (todo.Count == 0)
            {
                var remainingKeys = _unApps.Select(UnKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var k in keySet)
                    if (!remainingKeys.Contains(k)) _unSel.Remove(k);
                UpdateUnSelBar();
                return;
            }
            if (BlockedByWinInstall("Удали программы")) return;
        }
        if (todo.Count == 0) { Info("Среди отмеченных нет программ, которые можно удалить."); return; }
        bool anyWin = todo.Any(a => a.AppxName != null), anyExe = todo.Any(a => a.AppxName == null);
        string note = "\n\n" + (anyExe ? "Где возможно, Merno удалит обычные программы без лишних окон. Если установщик запросит подтверждение, его окно откроется по очереди. Запущенные программы могут закрыться, несохранённые данные пропадут." : "")
                    + (anyExe && anyWin ? " " : "") + (anyWin ? "Многие приложения Windows позже можно вернуть из Microsoft Store." : "");
        if (!Ask($"Удалить {todo.Count} {Plural(todo.Count, "программу", "программы", "программ")}?" + note + BatchTargets(todo.Select(a => a.Name)), "Merno", MessageBoxImage.Warning, "Удалить")) return;
        if (!await ConfirmCloseProcessesAsync(todo.SelectMany(Uninstall.RunningFor), "отмеченные программы")) return;

        var failed = new List<string>();
        var failReasons = new List<string>();
        var stopped = new List<string>();
        int i = 0;
        QueueStart("Удаление", todo.Select(a => string.IsNullOrEmpty(a.Name) ? "Без названия" : a.Name));
        var stop = QueueStopToken;
        foreach (var a in todo)
        {
            if (stop.IsCancellationRequested)
            {
                for (int j = i; j < todo.Count; j++)
                    stopped.Add(string.IsNullOrEmpty(todo[j].Name) ? "Без названия" : todo[j].Name);
                break;
            }
            i++;
            string n = string.IsNullOrEmpty(a.Name) ? "Без названия" : a.Name;
            (bool Ok, string? Error) r = (false, null);
            QueueSet(i - 1, QState.Now);
            if (!await Busy($"Удаляю {n} ({i} из {todo.Count})…", () => r = Uninstall.Remove(a))) { QueueFinish(); return; }
            QueueSet(i - 1, r.Ok ? QState.Done : QState.Fail, r.Error);
            if (!r.Ok)
            {
                failed.Add(n);
                if (!string.IsNullOrWhiteSpace(r.Error)) failReasons.Add($"{n}: {r.Error}");
                Log.Warn($"Удаление «{n}»: {r.Error}");
            }
        }
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        QueueFinish();
        foreach (var k in keySet) _unSel.Remove(k);
        InvalidateProgramCaches();
        await BuildUninstallAsync();
        if (failed.Count > 0)
            Warn(failReasons.Count > 0 ? string.Join("\n", failReasons.Take(4)) : "Не получилось удалить: " + string.Join(", ", failed) + ".");
        SetStatus(FormatBatchStatus($"Удалено программ: {todo.Count}", todo.Count, failed, stopped));
        var removedTargets = todo.Where(a => a.AppxName == null && !failed.Contains(a.Name) && !stopped.Contains(a.Name))
                                 .Select(a => (a.Name, (string?)a.Publisher, (string?)a.Dir));
        await OfferBatchLeftoverScanAsync(removedTargets);
    }

    private void BuildRuntimeSelBar()
    {
        (_runtimeSelCount, _runtimeSelInstall, _runtimeSelRemove) = BuildSelCard(RuntimeSelBar, _runtimeSelHint, () => BatchRuntimeAsync(true), () => BatchRuntimeAsync(false), _runtimeChecks, _runtimeSel, "компонентов");
        UpdateSelBars();
    }
    private static void SetAllSelected(Dictionary<string, CheckBox> checks, HashSet<string> sel, bool on)
    {
        foreach (var (name, cb) in checks)
        {
            // «Отметить все» — только то, что видно (поиск мог скрыть строки); «Снять все» — всё
            if (on && !cb.IsVisible) continue;
            if (on) sel.Add(name); else sel.Remove(name);
            cb.IsChecked = on;
        }
    }

    /// <summary>Merno умеет ставить программу сама: через winget или особым установщиком (Spotify).</summary>
    private static bool AutoInstallable(AppItem a) => a != null && (!string.IsNullOrWhiteSpace(a.winget) || a.loader == "spotify");

    /// <summary>Обновляет счётчик отмеченного, доступность кнопок и плавающие доки внизу страниц.</summary>
    private void UpdateSelBars()
    {
        bool appAnyMissing = _appsAll.Any(a => _appSel.Contains(a.name) && !_appsInstalled.Contains(a.name) && AutoInstallable(a));
        bool appAnyInstalled = _appsAll.Any(a => _appSel.Contains(a.name) && _appsInstalled.Contains(a.name));
        if (_appsSelCount != null)
        {
            _appsSelCount.Text = _appSel.Count == 0 ? _appsSelHint : $"Отмечено: {_appSel.Count}";
            ShowSelButtons(_appsSelInstall, _appsSelRemove, _appSel.Count > 0, appAnyMissing, appAnyInstalled);
        }
        if (AppsSelDock != null)
        {
            AppsSelDock.Visibility = _appSel.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AppsDockCount.Text = $"Отмечено: {_appSel.Count}";
            int toInstall = _appsAll.Count(a => _appSel.Contains(a.name) && !_appsInstalled.Contains(a.name) && AutoInstallable(a));
            int toRemove = _appsAll.Count(a => _appSel.Contains(a.name) && _appsInstalled.Contains(a.name));
            BtnAppsDockInstall.Visibility = toInstall > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnAppsDockInstall.Content = $"Установить ({toInstall})";
            BtnAppsDockRemove.Visibility = toRemove > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnAppsDockRemove.Content = $"Удалить ({toRemove})";
        }

        bool rtAnyMissing = _runtimeAll.Any(a => _runtimeSel.Contains(a.name) && !_runtimeInstalled.Contains(a.name) && AutoInstallable(a));
        bool rtAnyInstalled = _runtimeAll.Any(a => _runtimeSel.Contains(a.name) && _runtimeInstalled.Contains(a.name));
        if (_runtimeSelCount != null)
        {
            _runtimeSelCount.Text = _runtimeSel.Count == 0 ? _runtimeSelHint : $"Отмечено: {_runtimeSel.Count}";
            ShowSelButtons(_runtimeSelInstall, _runtimeSelRemove, _runtimeSel.Count > 0, rtAnyMissing, rtAnyInstalled);
        }
        if (RuntimeSelDock != null)
        {
            RuntimeSelDock.Visibility = _runtimeSel.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            RuntimeDockCount.Text = $"Отмечено: {_runtimeSel.Count}";
            int toInstall = _runtimeAll.Count(a => _runtimeSel.Contains(a.name) && !_runtimeInstalled.Contains(a.name) && AutoInstallable(a));
            int toRemove = _runtimeAll.Count(a => _runtimeSel.Contains(a.name) && _runtimeInstalled.Contains(a.name));
            BtnRuntimeDockInstall.Visibility = toInstall > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnRuntimeDockInstall.Content = $"Установить ({toInstall})";
            BtnRuntimeDockRemove.Visibility = toRemove > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnRuntimeDockRemove.Content = $"Удалить ({toRemove})";
        }
    }

    private void OnAppsDockClearClick(object sender, RoutedEventArgs e)
    {
        SetAllSelected(_appChecks, _appSel, false);
        _appSel.Clear();
        UpdateSelBars();
    }
    private void OnAppsDockInstallClick(object sender, RoutedEventArgs e) => Fire(() => BatchAppsAsync(true), "Установка программ");
    private void OnAppsDockRemoveClick(object sender, RoutedEventArgs e) => Fire(() => BatchAppsAsync(false), "Удаление программ");

    private void OnRuntimeDockClearClick(object sender, RoutedEventArgs e)
    {
        SetAllSelected(_runtimeChecks, _runtimeSel, false);
        _runtimeSel.Clear();
        UpdateSelBars();
    }
    private void OnRuntimeDockInstallClick(object sender, RoutedEventArgs e) => Fire(() => BatchRuntimeAsync(true), "Установка компонентов");
    private void OnRuntimeDockRemoveClick(object sender, RoutedEventArgs e) => Fire(() => BatchRuntimeAsync(false), "Удаление компонентов");

    private void OnUnDockClearClick(object sender, RoutedEventArgs e)
    {
        if (UnViewBuiltin?.IsChecked == true) { ClearBuiltinSelection(); return; }
        SetAllSelected(_unChecks, _unSel, false);
        _unSel.Clear();
        UpdateUnSelBar();
    }
    private void OnUnDockRemoveClick(object sender, RoutedEventArgs e) => Fire(BatchUninstallAsync, "Удаление программ");

    private void OnStoreDockClearClick(object sender, RoutedEventArgs e)
    {
        SetAllSelected(_storeGrp.Checks, _storeGrp.Sel, false);
        _storeGrp.Sel.Clear();
        UpdateGroupBar(_storeGrp);
    }
    private void OnStoreDockInstallClick(object sender, RoutedEventArgs e) => Fire(() => BatchGroupAsync(_storeGrp, true), "Установка приложений");
    private void OnStoreDockRemoveClick(object sender, RoutedEventArgs e) => Fire(() => BatchGroupAsync(_storeGrp, false), "Удаление приложений");

    private void OnSelChanged(string name, HashSet<string> set, bool on)
    {
        if (on) set.Add(name); else set.Remove(name);
        UpdateSelBars();
        if (set == _storeGrp.Sel) UpdateGroupBar(_storeGrp);
        if (set == _drvGrp.Sel) UpdateGroupBar(_drvGrp);
    }

    private sealed record BatchSelectionRequest(bool Install, string[] SelectedNames);

    private Task BatchAppsAsync(bool install) => RequestBatchAppsAsync(install, _appSel.ToArray());

    private Task RequestBatchAppsAsync(bool install, string[] selectedNames)
    {
        var snapshot = (selectedNames ?? Array.Empty<string>())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (snapshot.Length == 0)
        {
            Info(install ? "Среди отмеченных нет программ для автоматической установки. Нажми «Сайт», чтобы скачать их вручную."
                         : "Среди отмеченных нет установленных программ.");
            return Task.CompletedTask;
        }

        if (install)
            return RequestBatchAppsInstallAsync(snapshot);

        return SubmitOrExecuteSnapshotAsync(
            $"Массовое удаление программ ({snapshot.Length})",
            "batch:apps:remove",
            new BatchSelectionRequest(false, snapshot),
            snapshot,
            ExecuteBatchAppsAsync);
    }

    private async Task RequestBatchAppsInstallAsync(string[] selectedNames)
    {
        var nameSet = new HashSet<string>(selectedNames, StringComparer.OrdinalIgnoreCase);
        if (nameSet.Count == 0)
        {
            Info("Среди отмеченных нет программ для автоматической установки. Нажми «Сайт», чтобы скачать их вручную.");
            return;
        }
        if (BlockedByWinInstall("Установи программы")) return;
        var todo = _appsAll
            .Where(a => nameSet.Contains(a.name) && !_appsInstalled.Contains(a.name) && AutoInstallable(a))
            .ToList();
        if (todo.Count == 0)
        {
            Info("Среди отмеченных нет программ для автоматической установки. Нажми «Сайт», чтобы скачать их вручную.");
            return;
        }

        await EnqueueCatalogAppInstallsAsync(todo, askBatchConfirm: true);
    }

    private async Task ExecuteBatchAppsAsync(BatchSelectionRequest request)
    {
        bool install = request.Install;
        var nameSet = new HashSet<string>(request.SelectedNames, StringComparer.OrdinalIgnoreCase);
        if (nameSet.Count == 0)
        {
            Info(install ? "Среди отмеченных нет программ для автоматической установки. Нажми «Сайт», чтобы скачать их вручную."
                         : "Среди отмеченных нет установленных программ.");
            return;
        }
        if (BlockedByWinInstall(install ? "Установи программы" : "Удали программы")) return;
        var picked = _appsAll.Where(a => nameSet.Contains(a.name)).ToList();
        var todo = install ? picked.Where(a => !_appsInstalled.Contains(a.name) && AutoInstallable(a)).ToList()
                           : picked.Where(a => _appsInstalled.Contains(a.name)).ToList();
        if (todo.Count == 0)
        {
            Info(install ? "Среди отмеченных нет программ для автоматической установки. Нажми «Сайт», чтобы скачать их вручную."
                         : "Среди отмеченных нет установленных программ.");
            return;
        }
        string what = install ? $"Установить отмеченные программы ({todo.Count})?" : $"Удалить отмеченные программы ({todo.Count})?";
        string note = install
            ? "\n\nУстановка может занять несколько минут. Установятся только отмеченные программы."
            : "\n\nУдаление нельзя отменить через Merno: программы придётся ставить заново. Где возможно, Merno удалит их без лишних окон; если установщик запросит подтверждение, откроется его окно. Запущенные программы могут закрыться, несохранённые данные пропадут.";
        if (!Ask(what + note + BatchTargets(todo.Select(a => a.name)), "Merno", install ? MessageBoxImage.Question : MessageBoxImage.Warning, install ? "Установить" : "Удалить")) return;

        if (!install && !await ConfirmCloseProcessesAsync(todo.SelectMany(Uninstall.RunningFor), "отмеченные программы")) return;

        var failed = new List<string>();
        var incomplete = new List<string>();
        QueueStart(install ? "Установка" : "Удаление", todo.Select(a => a.name), install ? RetryInstallAsync : null, card: true, canCancelCurrent: install);
        var stop = QueueStopToken;
        bool ran = await Busy(install ? $"Устанавливаю отмеченные программы ({todo.Count})…" : $"Удаляю отмеченные программы ({todo.Count})…", () =>
        {
            for (int i = 0; i < todo.Count; i++)
            {
                if (stop.IsCancellationRequested)
                {
                    for (int j = i; j < todo.Count; j++) incomplete.Add(todo[j].name);
                    break;
                }
                var a = todo[i];
                QueueSet(i, QState.Now);
                using var itemCts = install ? BeginQueueItemToken() : null;
                try
                {
                    var r = Apps.InstallOrUninstall(a, install, itemCts?.Token ?? CancellationToken.None);
                    if (!r.Ok) failed.Add(a.name);
                    QueueSet(i, r.Ok ? QState.Done : QState.Fail, r.Ok ? null : r.Message);
                }
                catch (OperationCanceledException) when (install && (itemCts?.IsCancellationRequested == true || stop.IsCancellationRequested))
                {
                    incomplete.Add(a.name);
                    QueueSet(i, QState.Cancelled, "Отменено");
                    if (stop.IsCancellationRequested)
                    {
                        for (int j = i + 1; j < todo.Count; j++) incomplete.Add(todo[j].name);
                        break;
                    }
                }
                catch (Exception ex) { failed.Add(a.name); Log.Warn($"{a.name}: {ex.Message}"); QueueSet(i, QState.Fail, ForPerson(ex)); }
                finally { if (install) EndQueueItemToken(); }
            }
        });
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);   // дождаться последних QueueSet
        QueueFinish();
        if (!ran) return;

        foreach (var n in nameSet) _appSel.Remove(n);
        _appsBuilt = false;
        await BuildAppsAsync();
        SetStatus(FormatBatchStatus(install ? "Отмеченные программы установлены" : "Отмеченные программы удалены", todo.Count, failed, incomplete));
    }

    /// <summary>«Повторить для неудавшихся» из карточки «Установка»: ставим их заново тем же путём.</summary>
    private Task RetryInstallAsync(List<string> names) => RequestBatchAppsAsync(true, names.ToArray());

    private Task BatchRuntimeAsync(bool install) => RequestBatchRuntimeAsync(install, _runtimeSel.ToArray());

    private Task RequestBatchRuntimeAsync(bool install, string[] selectedNames)
    {
        var snapshot = (selectedNames ?? Array.Empty<string>())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (snapshot.Length == 0)
        {
            Info(install ? "Все отмеченные компоненты уже установлены." : "Среди отмеченных нет установленных компонентов.");
            return Task.CompletedTask;
        }

        return SubmitOrExecuteSnapshotAsync(
            install ? $"Установка компонентов ({snapshot.Length})" : $"Удаление компонентов ({snapshot.Length})",
            install ? "batch:runtime:install" : "batch:runtime:remove",
            new BatchSelectionRequest(install, snapshot),
            snapshot,
            ExecuteBatchRuntimeAsync);
    }

    private async Task ExecuteBatchRuntimeAsync(BatchSelectionRequest request)
    {
        bool install = request.Install;
        var nameSet = new HashSet<string>(request.SelectedNames, StringComparer.OrdinalIgnoreCase);
        if (nameSet.Count == 0)
        {
            Info(install ? "Все отмеченные компоненты уже установлены." : "Среди отмеченных нет установленных компонентов.");
            return;
        }
        if (BlockedByWinInstall(install ? "Установи компоненты" : "Удали компоненты")) return;
        var picked = _runtimeAll.Where(a => nameSet.Contains(a.name)).ToList();
        var todo = install ? picked.Where(a => !_runtimeInstalled.Contains(a.name) && AutoInstallable(a)).ToList()
                           : picked.Where(a => _runtimeInstalled.Contains(a.name)).ToList();
        if (todo.Count == 0)
        {
            Info(install ? "Все отмеченные компоненты уже установлены." : "Среди отмеченных нет установленных компонентов.");
            return;
        }
        string what = install ? $"Установить отмеченные компоненты ({todo.Count})?" : $"Удалить отмеченные компоненты ({todo.Count})?";
        string note = install ? "\n\nУстановка может занять несколько минут."
            : "\n\nБез этих компонентов некоторые игры и программы могут перестать запускаться.";
        if (!Ask(what + note + BatchTargets(todo.Select(a => a.name)), "Merno", install ? MessageBoxImage.Question : MessageBoxImage.Warning, install ? "Установить" : "Удалить")) return;

        if (!install && !await ConfirmCloseProcessesAsync(todo.SelectMany(Uninstall.RunningFor), "отмеченные компоненты")) return;

        var failed = new List<string>();
        var incomplete = new List<string>();
        if (!await QueueRun(install ? "Установка компонентов" : "Удаление компонентов",
                            install ? $"Устанавливаю отмеченные компоненты ({todo.Count})…" : $"Удаляю отмеченные компоненты ({todo.Count})…",
                            todo, a => a.name, (a, ct) =>
                            {
                                var r = Apps.InstallOrUninstall(a, install, ct);
                                return (r.Ok, r.Message);
                            }, canCancelCurrent: install, failed, incomplete)) return;

        foreach (var n in nameSet) _runtimeSel.Remove(n);
        _runtimeBuilt = false;
        await BuildRuntimeAsync();
        SetStatus(FormatBatchStatus(install ? "Отмеченные компоненты установлены" : "Отмеченные компоненты удалены", todo.Count, failed, incomplete));
    }

    // ---------- общий выбор для других списков программ ----------
    // «Приложения Windows» (вернуть/удалить несколько) и «Драйверы» → «Программы производителей» (поставить несколько разом)

    private sealed class AppSelGroup
    {
        public List<AppItem> All = new();
        public HashSet<string> Installed = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, CheckBox> Checks = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Sel = new(StringComparer.OrdinalIgnoreCase);
        public TextBlock? Count;
        public Button? Inst, Rm;
        public string Hint = "", What = "", InstallLabel = "Установить отмеченные";
        public Func<Task>? Rebuild;
    }

    private readonly AppSelGroup _storeGrp = new() { Hint = "Чтобы вернуть или удалить несколько приложений разом, отметь их галочками.", What = "приложений", InstallLabel = "Вернуть отмеченные" };
    private readonly AppSelGroup _drvGrp = new() { Hint = "Чтобы установить несколько программ разом, отметь их галочками.", What = "программ" };

    /// <summary>Карточка «Отмеченные» для группы; host — пустая панель в боковой колонке.</summary>
    private void BuildGroupCard(Panel host, AppSelGroup g)
    {
        (g.Count, g.Inst, g.Rm) = BuildSelCard(host, g.Hint, () => BatchGroupAsync(g, true), () => BatchGroupAsync(g, false), g.Checks, g.Sel, g.What);
        g.Inst.Content = g.InstallLabel;
        UpdateGroupBar(g);
    }

    private void UpdateGroupBar(AppSelGroup g)
    {
        bool anyMissing = g.All.Any(a => g.Sel.Contains(a.name) && !g.Installed.Contains(a.name) && AutoInstallable(a));
        bool anyInstalled = g.All.Any(a => g.Sel.Contains(a.name) && g.Installed.Contains(a.name));
        if (g.Count != null)
        {
            g.Count.Text = g.Sel.Count == 0 ? g.Hint : $"Отмечено: {g.Sel.Count}";
            ShowSelButtons(g.Inst, g.Rm, g.Sel.Count > 0, anyMissing, anyInstalled);
        }
        if (g == _storeGrp && StoreSelDock != null)
        {
            StoreSelDock.Visibility = g.Sel.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            StoreDockCount.Text = $"Отмечено: {g.Sel.Count}";
            int toInstall = g.All.Count(a => g.Sel.Contains(a.name) && !g.Installed.Contains(a.name) && AutoInstallable(a));
            int toRemove = g.All.Count(a => g.Sel.Contains(a.name) && g.Installed.Contains(a.name));
            BtnStoreDockInstall.Visibility = toInstall > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnStoreDockInstall.Content = $"Вернуть ({toInstall})";
            BtnStoreDockRemove.Visibility = toRemove > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnStoreDockRemove.Content = $"Удалить ({toRemove})";
        }
        if (g == _drvGrp && DrvSelDock != null)
        {
            bool showDock = g.Sel.Count > 0
                && DrvTabDrv?.IsChecked == true
                && !(DrvViewOem?.IsChecked == true && DrvViewTabs?.Visibility == Visibility.Visible);
            DrvSelDock.Visibility = showDock ? Visibility.Visible : Visibility.Collapsed;
            DrvDockCount.Text = $"Отмечено: {g.Sel.Count}";
            int toInstall = g.All.Count(a => g.Sel.Contains(a.name) && !g.Installed.Contains(a.name) && AutoInstallable(a));
            int toRemove = g.All.Count(a => g.Sel.Contains(a.name) && g.Installed.Contains(a.name));
            BtnDrvDockInstall.Visibility = toInstall > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnDrvDockInstall.Content = $"Установить ({toInstall})";
            BtnDrvDockRemove.Visibility = toRemove > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnDrvDockRemove.Content = $"Удалить ({toRemove})";
        }
    }

    private void OnDrvDockClearClick(object sender, RoutedEventArgs e) => SetAllSelected(_drvGrp.Checks, _drvGrp.Sel, false);
    private void OnDrvDockInstallClick(object sender, RoutedEventArgs e) => Fire(() => BatchGroupAsync(_drvGrp, true), "Установка программ");
    private void OnDrvDockRemoveClick(object sender, RoutedEventArgs e) => Fire(() => BatchGroupAsync(_drvGrp, false), "Удаление программ");

    private sealed record BatchGroupRequest(AppSelGroup Group, bool Install, string[] SelectedNames);

    private Task BatchGroupAsync(AppSelGroup g, bool install) => RequestBatchGroupAsync(g, install, g.Sel.ToArray());

    private Task RequestBatchGroupAsync(AppSelGroup g, bool install, string[] selectedNames)
    {
        var snapshot = (selectedNames ?? Array.Empty<string>())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (snapshot.Length == 0)
        {
            Info(install ? "Среди отмеченных нет пунктов для автоматической установки. Нажми «Сайт» или «В Microsoft Store»." : "Среди отмеченных нет установленного.");
            return Task.CompletedTask;
        }

        return SubmitOrExecuteSnapshotAsync(
            install ? $"Установка отмеченного ({snapshot.Length})" : $"Удаление отмеченного ({snapshot.Length})",
            $"batch:group:{g.What}:{(install ? "install" : "remove")}",
            new BatchGroupRequest(g, install, snapshot),
            snapshot,
            ExecuteBatchGroupAsync);
    }

    private async Task ExecuteBatchGroupAsync(BatchGroupRequest request)
    {
        var g = request.Group;
        bool install = request.Install;
        var nameSet = new HashSet<string>(request.SelectedNames, StringComparer.OrdinalIgnoreCase);
        if (nameSet.Count == 0)
        {
            Info(install ? "Среди отмеченных нет пунктов для автоматической установки. Нажми «Сайт» или «В Microsoft Store»." : "Среди отмеченных нет установленного.");
            return;
        }
        if (BlockedByWinInstall(install ? "Установи отмеченное" : "Удали отмеченное")) return;
        var picked = g.All.Where(a => nameSet.Contains(a.name)).ToList();
        var todo = install ? picked.Where(a => !g.Installed.Contains(a.name) && AutoInstallable(a)).ToList()
                           : picked.Where(a => g.Installed.Contains(a.name)).ToList();
        if (todo.Count == 0)
        {
            Info(install ? "Среди отмеченных нет пунктов для автоматической установки. Нажми «Сайт» или «В Microsoft Store»." : "Среди отмеченных нет установленного.");
            return;
        }
        if (!Ask((install ? $"{g.InstallLabel.Replace(" отмеченные", "")} отмеченные ({todo.Count})?\n\nЭто может занять несколько минут."
                          : $"Удалить отмеченные ({todo.Count})?\n\nУдаление нельзя отменить через Merno. Запущенные программы могут закрыться, несохранённые данные пропадут.") + BatchTargets(todo.Select(a => a.name)),
                 "Merno", install ? MessageBoxImage.Question : MessageBoxImage.Warning, install ? g.InstallLabel.Replace(" отмеченные", "") : "Удалить")) return;
        if (!install && !await ConfirmCloseProcessesAsync(todo.SelectMany(Uninstall.RunningFor), "отмеченные программы")) return;
        var failed = new List<string>();
        var incomplete = new List<string>();
        if (!await QueueRun(install ? "Установка" : "Удаление",
                            install ? $"Устанавливаю отмеченные ({todo.Count})…" : $"Удаляю отмеченные ({todo.Count})…",
                            todo, a => a.name, (a, ct) =>
                            {
                                var r = Apps.InstallOrUninstall(a, install, ct);
                                return (r.Ok, r.Message);
                            }, canCancelCurrent: install, failed, incomplete)) return;
        foreach (var n in nameSet) g.Sel.Remove(n);
        if (g.Rebuild != null) await g.Rebuild();
        SetStatus(FormatBatchStatus(install ? $"Установлено: {todo.Count}" : $"Удалено: {todo.Count}", todo.Count, failed, incomplete));
        if (!install)
            await OfferBatchLeftoverScanAsync(todo.Where(a => !failed.Contains(a.name) && !incomplete.Contains(a.name)).Select(a => (a.name, (string?)null, (string?)null)));
    }

    private static string BatchTargets(IEnumerable<string?> names) =>
        "\n\n" + string.Join("\n", names.Select(name => "• " + (string.IsNullOrWhiteSpace(name) ? "Без названия" : name.ReplaceLineEndings(" "))));

    internal static string FormatBatchStatus(string successMessage, int total, IReadOnlyList<string> failed, IReadOnlyList<string> incomplete)
    {
        if (failed.Count == 0 && incomplete.Count == 0) return successMessage;
        if (failed.Count > 0 && incomplete.Count > 0)
            return "Не получилось: " + string.Join(", ", failed) + ". Остановлено: " + string.Join(", ", incomplete);
        if (failed.Count > 0)
            return "Не получилось: " + string.Join(", ", failed);
        int done = Math.Max(0, total - failed.Count - incomplete.Count);
        return $"Остановлено (выполнено {done} из {total}): " + string.Join(", ", incomplete);
    }

    internal static void DisposeProcesses(IEnumerable<Process?>? processes)
    {
        if (processes == null) return;
        var seen = new HashSet<Process>(ReferenceEqualityComparer.Instance);
        foreach (var p in processes)
        {
            if (p == null || !seen.Add(p)) continue;
            try { p.Dispose(); } catch { }
        }
    }

    /// <summary>Перед удалением предлагает закрыть запущенную программу — иначе удаление может пройти впустую.</summary>
    private async Task<bool> ConfirmCloseProcessesAsync(IEnumerable<Process> processes, string what)
    {
        var list = new List<Process>();
        try
        {
            if (processes != null)
                foreach (var p in processes)
                    if (p != null) list.Add(p);
            if (list.Count == 0) return true;
            var names = string.Join(", ", list.Select(p => { try { return p.ProcessName; } catch { return "программа"; } })
                                              .Distinct(StringComparer.CurrentCultureIgnoreCase));
            if (!MernoDialog($"Сейчас запущено: {names}.\n\nЕсли не закрыть, {what} могут не удалиться. Merno закроет их сам, несохранённые данные в них могут пропасть. Закрыть и продолжить?",
                    "Программа запущена", "Закрыть и продолжить", "Отмена", true, B("Warn"))) return false;
            // ожидание закрытия (до 10 с на программу) не на потоке окна, иначе Merno подвисает
            bool closed = false;
            if (!await Busy("Закрываю программы…", () => { closed = Uninstall.CloseAll(list); Thread.Sleep(700); })) return false;
            if (!closed)
            {
                Warn($"Не получилось закрыть: {names}. Возможно, программа запущена от администратора. Закрой её вручную и повтори удаление.");
                return false;
            }
            return true;
        }
        finally
        {
            DisposeProcesses(list);
        }
    }

    private Task<bool> ConfirmCloseRunningAsync(AppItem a) => ConfirmCloseProcessesAsync(Uninstall.RunningFor(a), a.name);

    /// <summary>Пока ничего не отмечено — в секции только подсказка; кнопки появляются вместе с первой галочкой и только нужные.</summary>
    private static void ShowSelButtons(Button? inst, Button? rm, bool any, bool canInstall, bool canRemove)
    {
        if (inst == null || rm == null) return;
        inst.Visibility = any && canInstall ? Visibility.Visible : Visibility.Collapsed;
        rm.Visibility = any && canRemove ? Visibility.Visible : Visibility.Collapsed;
        if (inst.Tag is UIElement actions) actions.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }
}
