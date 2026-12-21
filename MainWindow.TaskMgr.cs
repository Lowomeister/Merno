// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Merno.Core;

namespace Merno;

/// <summary>Лёгкая модель строки службы для виртуализированного списка PageTaskMgr.</summary>
public sealed class TaskMgrSvcRowVm
{
    public required ServiceEntry Entry { get; init; }
    public required string DisplayName { get; init; }
    public required string ServiceName { get; init; }
    public required string OriginLabel { get; init; }
    public required Brush OriginFg { get; init; }
    public required Brush OriginBg { get; init; }
    public required string AdviceLabel { get; init; }
    public required Brush AdviceFg { get; init; }
    public required Brush AdviceBg { get; init; }
    public required Brush AdviceBorder { get; init; }
    public required Visibility AdviceVisibility { get; init; }
    public required string StateLabel { get; init; }
    public required Brush StateBrush { get; init; }
    public required string StartupLabel { get; init; }
}

/// <summary>Лёгкая модель строки процесса для виртуализированного списка PageTaskMgr.</summary>
public sealed class TaskMgrProcRowVm
{
    public required ProcessEntry Entry { get; init; }
    public required string PrimaryTitle { get; init; }
    public required string SecondaryMeta { get; init; }
    public required string CpuText { get; init; }
    public required Brush CpuBrush { get; init; }
    public required string RamText { get; init; }
    public required string PidText { get; init; }
    public required Visibility SuspendedVisibility { get; init; }
    public required Visibility ProtectedVisibility { get; init; }
}

// «Процессы и службы» (для опытных): управление службами Windows/сторонних программ с рекомендациями и живой диспетчер процессов.
public partial class MainWindow
{
    private bool? _taskMgrWorkbenchStacked;
    private bool _taskMgrInitialized;
    private bool _taskMgrSvcLoaded;
    private bool _taskMgrSelGuard;
    private int _genTaskMgrSvc;

    private List<ServiceEntry> _svcAll = new();
    private string? _selectedSvcName;

    private readonly ProcessSampler _procSampler = new();
    private List<ProcessEntry> _procAll = new();
    private int? _selectedProcPid;
    private DispatcherTimer? _procTimer;
    private bool _procPaused;
    private bool _procRefreshing;

    private void InitTaskMgrPage()
    {
        if (_taskMgrInitialized) return;
        _taskMgrInitialized = true;

        PageTaskMgr.SideHidden = true;
        TaskMgrAdminBanner.Visibility = App.IsAdmin ? Visibility.Collapsed : Visibility.Visible;

        TaskMgrWorkbenchGrid.SizeChanged += (_, e) => ApplyTaskMgrWorkbenchLayout(e.NewSize.Width);
        PageTaskMgr.ModeChanged += _ => ApplyTaskMgrWorkbenchLayout(TaskMgrWorkbenchGrid.ActualWidth);

        TaskMgrSvcList.ItemTemplate = BuildTaskMgrSvcItemTemplate();
        TaskMgrProcList.ItemTemplate = BuildTaskMgrProcItemTemplate();

        BtnTaskMgrElevate.Click += (_, _) => ElevateFromTaskMgr();
        BtnTaskMgrRollback.Click += (_, _) => ShowPageByName("PageRollback");

        // Вкладки: Службы / Процессы
        TaskMgrTabServices.Checked += (_, _) => SwitchTaskMgrTab(processes: false);
        TaskMgrTabProcesses.Checked += (_, _) => SwitchTaskMgrTab(processes: true);

        // Панель служб
        BtnTaskMgrSvcRefresh.Click += (_, _) => Fire(RefreshServicesAsync, "Обновление служб");
        BtnTaskMgrDisableJunk.Click += (_, _) => Fire(DisableSafeJunkServicesAsync, "Отключение служб");
        TaskMgrSvcSearch.TextChanged += (_, _) => FilterServices();
        foreach (var rb in new[] { TaskMgrSvcOriginAll, TaskMgrSvcOriginWin, TaskMgrSvcOriginThird })
            rb.Checked += (_, _) => FilterServices();
        foreach (var rb in new[] { TaskMgrSvcFilterAll, TaskMgrSvcFilterJunk, TaskMgrSvcFilterOptional, TaskMgrSvcFilterRunning, TaskMgrSvcFilterDisabled })
            rb.Checked += (_, _) => FilterServices();
        NarrowToolbar(TaskMgrSvcOriginBox, searchMin: 300);

        TaskMgrSvcList.SelectionChanged += (_, _) =>
        {
            if (_taskMgrSelGuard) return;
            var vm = TaskMgrSvcList.SelectedItem as TaskMgrSvcRowVm;
            _selectedSvcName = vm?.Entry.Name;
            RenderServiceInspector(vm?.Entry);
        };

        // Действия инспектора служб
        BtnTaskMgrSvcOpenDir.Click += (_, _) => OpenSelectedServiceDir();
        BtnTaskMgrSvcAuto.Click += (_, _) => Fire(() => ChangeSelectedServiceStartupAsync(ServiceStartupType.Automatic), "Тип запуска службы");
        BtnTaskMgrSvcManual.Click += (_, _) => Fire(() => ChangeSelectedServiceStartupAsync(ServiceStartupType.Manual), "Тип запуска службы");
        BtnTaskMgrSvcDisable.Click += (_, _) => Fire(() => ChangeSelectedServiceStartupAsync(ServiceStartupType.Disabled), "Отключение службы");
        BtnTaskMgrSvcStart.Click += (_, _) => Fire(() => ControlSelectedServiceAsync("start"), "Запуск службы");
        BtnTaskMgrSvcStop.Click += (_, _) => Fire(() => ControlSelectedServiceAsync("stop"), "Остановка службы");
        BtnTaskMgrSvcRestart.Click += (_, _) => Fire(() => ControlSelectedServiceAsync("restart"), "Перезапуск службы");

        // Панель процессов
        BtnTaskMgrProcRefresh.Click += (_, _) => Fire(RefreshProcessesAsync, "Обновление процессов");
        BtnTaskMgrProcPause.Click += (_, _) => ToggleProcessTimerPause();
        TaskMgrProcSearch.TextChanged += (_, _) => FilterProcesses();
        foreach (var rb in new[] { TaskMgrProcSortCpu, TaskMgrProcSortRam, TaskMgrProcSortName })
            rb.Checked += (_, _) => FilterProcesses();
        foreach (var rb in new[] { TaskMgrProcOriginAll, TaskMgrProcOriginApps, TaskMgrProcOriginThird, TaskMgrProcOriginWin })
            rb.Checked += (_, _) => FilterProcesses();
        NarrowToolbar(TaskMgrProcOriginBox, searchMin: 300);

        TaskMgrProcList.SelectionChanged += (_, _) =>
        {
            if (_taskMgrSelGuard) return;
            var vm = TaskMgrProcList.SelectedItem as TaskMgrProcRowVm;
            _selectedProcPid = vm?.Entry.Pid;
            RenderProcessInspector(vm?.Entry);
        };

        // Действия инспектора процессов
        BtnTaskMgrProcOpenDir.Click += (_, _) => OpenSelectedProcessDir();
        BtnTaskMgrProcKill.Click += (_, _) => Fire(() => KillSelectedProcessAsync(entireTree: false), "Завершение процесса");
        BtnTaskMgrProcKillTree.Click += (_, _) => Fire(() => KillSelectedProcessAsync(entireTree: true), "Завершение дерева процессов");
        BtnTaskMgrProcSuspend.Click += (_, _) => Fire(ToggleSelectedProcessSuspendAsync, "Приостановка процесса");
        BtnTaskMgrPrioHigh.Click += (_, _) => Fire(() => SetSelectedProcessPriorityAsync(ProcessPriorityClass.High), "Приоритет процесса");
        BtnTaskMgrPrioAbove.Click += (_, _) => Fire(() => SetSelectedProcessPriorityAsync(ProcessPriorityClass.AboveNormal), "Приоритет процесса");
        BtnTaskMgrPrioNormal.Click += (_, _) => Fire(() => SetSelectedProcessPriorityAsync(ProcessPriorityClass.Normal), "Приоритет процесса");
        BtnTaskMgrPrioBelow.Click += (_, _) => Fire(() => SetSelectedProcessPriorityAsync(ProcessPriorityClass.BelowNormal), "Приоритет процесса");
        BtnTaskMgrPrioIdle.Click += (_, _) => Fire(() => SetSelectedProcessPriorityAsync(ProcessPriorityClass.Idle), "Приоритет процесса");

        // Жизненный цикл страницы и таймера живого обновления процессов
        PageTaskMgr.IsVisibleChanged += (_, _) =>
        {
            if (PageTaskMgr.IsVisible)
            {
                ApplyTaskMgrWorkbenchLayout(TaskMgrWorkbenchGrid.ActualWidth);
                TaskMgrAdminBanner.Visibility = App.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
                if (TaskMgrTabProcesses.IsChecked == true)
                {
                    Fire(RefreshProcessesAsync, "Процессы");
                    UpdateProcessTimerState();
                }
                else if (!_taskMgrSvcLoaded)
                {
                    Fire(RefreshServicesAsync, "Службы");
                }
            }
            else
            {
                StopProcessTimer();
            }
        };
        Closed += (_, _) => StopProcessTimer();

        SwitchTaskMgrTab(processes: false);
    }

    private void ElevateFromTaskMgr()
    {
        if (HasActiveTasks)
        {
            SetStatus("Сначала дождитесь завершения текущих задач");
            return;
        }
        if (Ask("Перезапустить Merno с правами администратора?",
                "Режим администратора", MessageBoxImage.Question, "Войти в режим администратора", "Отмена"))
            Elevation.RestartAsAdmin();
    }

    /// <summary>Переключает рабочую зону «Процессы и службы» между 2 колонками и стеком при ширине меньше 860 px.</summary>
    private void ApplyTaskMgrWorkbenchLayout(double width)
    {
        if (width <= 0) return;
        bool stacked = width < 860;
        if (_taskMgrWorkbenchStacked != stacked)
        {
            _taskMgrWorkbenchStacked = stacked;
            if (stacked)
            {
                TaskMgrColLeft.Width = new GridLength(1, GridUnitType.Star);
                TaskMgrColGap.Width = new GridLength(0);
                TaskMgrSplitter.Visibility = Visibility.Collapsed;
                TaskMgrColRight.Width = new GridLength(0);
                TaskMgrColRight.MinWidth = 0;
                TaskMgrRowTop.Height = GridLength.Auto;
                TaskMgrRowGap.Height = new GridLength(16);
                TaskMgrRowBottom.Height = GridLength.Auto;
                Grid.SetRow(TaskMgrInspectorCard, 2);
                Grid.SetColumn(TaskMgrInspectorCard, 0);
                TaskMgrSvcList.MaxHeight = 360;
                TaskMgrProcList.MaxHeight = 360;
                TaskMgrInspectorScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            }
            else
            {
                TaskMgrColLeft.Width = new GridLength(1.15, GridUnitType.Star);
                TaskMgrColGap.Width = new GridLength(18);
                TaskMgrSplitter.Visibility = Visibility.Visible;
                TaskMgrColRight.Width = new GridLength(0.85, GridUnitType.Star);
                TaskMgrColRight.MinWidth = 380;
                TaskMgrRowTop.Height = new GridLength(1, GridUnitType.Star);
                TaskMgrRowGap.Height = new GridLength(0);
                TaskMgrRowBottom.Height = new GridLength(0);
                Grid.SetRow(TaskMgrInspectorCard, 0);
                Grid.SetColumn(TaskMgrInspectorCard, 2);
                TaskMgrSvcList.MaxHeight = double.PositiveInfinity;
                TaskMgrProcList.MaxHeight = double.PositiveInfinity;
                TaskMgrInspectorScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
        }

        TaskMgrWorkbenchScroll.VerticalScrollBarVisibility = stacked && PageTaskMgr.Mode != ShellMode.Narrow
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;
    }

    private void SwitchTaskMgrTab(bool processes)
    {
        TaskMgrSvcToolbar.Visibility = processes ? Visibility.Collapsed : Visibility.Visible;
        TaskMgrProcToolbar.Visibility = processes ? Visibility.Visible : Visibility.Collapsed;
        TaskMgrSvcList.Visibility = processes ? Visibility.Collapsed : Visibility.Visible;
        TaskMgrProcList.Visibility = processes ? Visibility.Visible : Visibility.Collapsed;

        if (processes)
        {
            TaskMgrSvcInspector.Visibility = Visibility.Collapsed;
            RenderProcessInspector(FindSelectedProcess());
            if (PageTaskMgr.IsVisible)
            {
                Fire(RefreshProcessesAsync, "Процессы");
                UpdateProcessTimerState();
            }
        }
        else
        {
            StopProcessTimer();
            TaskMgrProcInspector.Visibility = Visibility.Collapsed;
            RenderServiceInspector(FindSelectedService());
            if (PageTaskMgr.IsVisible)
            {
                if (!_taskMgrSvcLoaded) Fire(RefreshServicesAsync, "Службы");
                else FilterServices();
            }
        }
    }

    // ==================== ВКЛАДКА «СЛУЖБЫ» ====================

    private async Task RefreshServicesAsync()
    {
        int gen = ++_genTaskMgrSvc;
        try
        {
            if (!_taskMgrSvcLoaded)
                TaskMgrListSummary.Text = "Загрузка списка служб Windows…";

            var scanned = await Task.Run(ServiceManager.Scan);
            if (gen != _genTaskMgrSvc) return;

            _svcAll = scanned;
            _taskMgrSvcLoaded = true;
            FilterServices();
        }
        catch (Exception ex)
        {
            Log.Warn("Службы Windows: " + ex.Message);
            Log.Skip(ex.ToString());
            if (gen == _genTaskMgrSvc && TaskMgrTabServices.IsChecked == true)
            {
                TaskMgrListSummary.Text = "Не удалось прочитать список служб.";
                TaskMgrEmptyNote.Text = "Не получилось загрузить службы Windows. Попробуйте нажать «Обновить».";
                TaskMgrEmptyNote.Visibility = Visibility.Visible;
            }
        }
    }

    private ServiceEntry? FindSelectedService() =>
        _selectedSvcName == null
            ? null
            : _svcAll.FirstOrDefault(s => string.Equals(s.Name, _selectedSvcName, StringComparison.OrdinalIgnoreCase));

    private void FilterServices()
    {
        TaskMgrSvcSearchHint.Visibility = TaskMgrSvcSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Счётчики в фильтрах происхождения
        int winCount = _svcAll.Count(s => s.Origin == ServiceOrigin.Windows);
        int thirdCount = _svcAll.Count(s => s.Origin == ServiceOrigin.ThirdParty);
        TaskMgrSvcOriginAll.Content = $"Все · {_svcAll.Count}";
        TaskMgrSvcOriginWin.Content = $"Windows · {winCount}";
        TaskMgrSvcOriginThird.Content = $"Сторонние · {thirdCount}";

        // База по происхождению для счётчиков советов/состояния
        IEnumerable<ServiceEntry> byOrigin = _svcAll;
        if (TaskMgrSvcOriginWin.IsChecked == true)
            byOrigin = byOrigin.Where(s => s.Origin == ServiceOrigin.Windows);
        else if (TaskMgrSvcOriginThird.IsChecked == true)
            byOrigin = byOrigin.Where(s => s.Origin == ServiceOrigin.ThirdParty);

        var originList = byOrigin.ToList();
        int junkCount = originList.Count(s => s.Advice == ServiceAdviceKind.SafeToDisable);
        int optCount = originList.Count(s => s.Advice == ServiceAdviceKind.Optional);
        int runCount = originList.Count(s => s.State == ServiceRunState.Running);
        int disCount = originList.Count(s => s.StartupType == ServiceStartupType.Disabled);

        TaskMgrSvcFilterAll.Content = $"Все · {originList.Count}";
        TaskMgrSvcFilterJunk.Content = $"Обычно можно отключить · {junkCount}";
        TaskMgrSvcFilterOptional.Content = $"По ситуации · {optCount}";
        TaskMgrSvcFilterRunning.Content = $"Запущенные · {runCount}";
        TaskMgrSvcFilterDisabled.Content = $"Отключённые · {disCount}";

        int activeSafeJunk = _svcAll.Count(IsActiveSafeJunk);
        BtnTaskMgrDisableJunk.Content = activeSafeJunk > 0
            ? $"Отключить обычно не нужные ({activeSafeJunk})"
            : "Подходящих служб нет";
        BtnTaskMgrDisableJunk.IsEnabled = activeSafeJunk > 0 && !_busy;

        // Применяем фильтр категории/состояния
        IEnumerable<ServiceEntry> filtered = originList;
        bool junkFilter = TaskMgrSvcFilterJunk.IsChecked == true;
        if (junkFilter)
            filtered = filtered.Where(s => s.Advice == ServiceAdviceKind.SafeToDisable);
        else if (TaskMgrSvcFilterOptional.IsChecked == true)
            filtered = filtered.Where(s => s.Advice == ServiceAdviceKind.Optional);
        else if (TaskMgrSvcFilterRunning.IsChecked == true)
            filtered = filtered.Where(s => s.State == ServiceRunState.Running);
        else if (TaskMgrSvcFilterDisabled.IsChecked == true)
            filtered = filtered.Where(s => s.StartupType == ServiceStartupType.Disabled);

        string q = TaskMgrSvcSearch.Text.Trim();
        if (q.Length > 0)
        {
            filtered = filtered.Where(s =>
                ContainsIgnoreCase(s.DisplayName, q) ||
                ContainsIgnoreCase(s.Name, q) ||
                ContainsIgnoreCase(s.Description, q) ||
                ContainsIgnoreCase(s.AdviceSummary, q) ||
                ContainsIgnoreCase(s.Publisher, q) ||
                ContainsIgnoreCase(s.BinaryPath, q));
        }

        List<ServiceEntry> ordered = junkFilter
            ? filtered
                .OrderByDescending(s => s.State == ServiceRunState.Running)
                .ThenByDescending(s => s.StartupType == ServiceStartupType.Automatic || s.StartupType == ServiceStartupType.AutomaticDelayed)
                .ThenBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList()
            : filtered
                .OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

        var vms = ordered.Select(BuildServiceRowVm).ToList();

        _taskMgrSelGuard = true;
        try
        {
            TaskMgrSvcList.ItemsSource = vms;
            TaskMgrSvcRowVm? keep = _selectedSvcName != null
                ? vms.FirstOrDefault(v => string.Equals(v.Entry.Name, _selectedSvcName, StringComparison.OrdinalIgnoreCase))
                : null;
            if (keep == null && vms.Count > 0)
            {
                keep = vms[0];
                _selectedSvcName = keep.Entry.Name;
            }
            TaskMgrSvcList.SelectedItem = keep;
        }
        finally
        {
            _taskMgrSelGuard = false;
        }

        if (TaskMgrTabServices.IsChecked == true)
        {
            int runningTotal = _svcAll.Count(s => s.State == ServiceRunState.Running);
            TaskMgrListSummary.Text = $"Показано {vms.Count} из {_svcAll.Count} служб · Запущено: {runningTotal}";
            TaskMgrEmptyNote.Text = q.Length > 0
                ? "По вашему запросу службы не найдены."
                : "Нет служб по выбранному фильтру.";
            TaskMgrEmptyNote.Visibility = vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RenderServiceInspector((TaskMgrSvcList.SelectedItem as TaskMgrSvcRowVm)?.Entry);
        }
    }

    private static bool IsActiveSafeJunk(ServiceEntry s) =>
        s.Advice == ServiceAdviceKind.SafeToDisable &&
        !ServiceManager.IsDisableNotRecommended(s.Name) &&
        s.CanControl &&
        (s.StartupType != ServiceStartupType.Disabled || s.State == ServiceRunState.Running);

    private TaskMgrSvcRowVm BuildServiceRowVm(ServiceEntry s)
    {
        bool isWin = s.Origin == ServiceOrigin.Windows;
        bool notRec = s.Advice == ServiceAdviceKind.Optional && ServiceManager.IsDisableNotRecommended(s.Name);
        var (advText, advTone, showAdv) = s.Advice switch
        {
            ServiceAdviceKind.SafeToDisable => ("Обычно можно отключить", "Ok", true),
            ServiceAdviceKind.Optional when notRec => ("Не рекомендуется", "Warn", true),
            ServiceAdviceKind.Optional => ("По ситуации", "Warn", true),
            ServiceAdviceKind.Critical => ("Защищена", "Bad", true),
            _ => ("", "Sub", false)
        };

        string stateTone = s.State switch
        {
            ServiceRunState.Running => "Ok",
            ServiceRunState.StartPending or ServiceRunState.StopPending or ServiceRunState.Paused => "Warn",
            _ => "Sub"
        };

        return new TaskMgrSvcRowVm
        {
            Entry = s,
            DisplayName = string.IsNullOrWhiteSpace(s.DisplayName) ? s.Name : s.DisplayName,
            ServiceName = s.Name,
            OriginLabel = isWin ? "Windows" : "Сторонняя",
            OriginFg = isWin ? B("Sub") : B("Accent"),
            OriginBg = isWin ? B("Surface2") : B("AccentSoft"),
            AdviceLabel = advText,
            AdviceFg = B(advTone),
            AdviceBg = TintBrush(advTone, 0x22),
            AdviceBorder = TintBrush(advTone, 0x66),
            AdviceVisibility = showAdv ? Visibility.Visible : Visibility.Collapsed,
            StateLabel = ServiceManager.FormatState(s.State),
            StateBrush = B(stateTone),
            StartupLabel = ServiceManager.FormatStartupType(s.StartupType)
        };
    }

    private void RenderServiceInspector(ServiceEntry? svc)
    {
        if (TaskMgrTabServices.IsChecked != true) return;

        if (svc == null)
        {
            TaskMgrSvcInspector.Visibility = Visibility.Collapsed;
            TaskMgrInspectorEmpty.Visibility = Visibility.Visible;
            return;
        }

        TaskMgrInspectorEmpty.Visibility = Visibility.Collapsed;
        TaskMgrSvcInspector.Visibility = Visibility.Visible;

        TaskMgrSvcTitle.Text = string.IsNullOrWhiteSpace(svc.DisplayName) ? svc.Name : svc.DisplayName;
        TaskMgrSvcName.Text = svc.Name;

        TaskMgrSvcBadges.Children.Clear();
        TaskMgrSvcBadges.Children.Add(TaskMgrBadge(
            svc.Origin == ServiceOrigin.Windows ? "Windows" : "Сторонняя",
            svc.Origin == ServiceOrigin.Windows ? "Sub" : "Accent"));

        string advTone = svc.Advice switch
        {
            ServiceAdviceKind.SafeToDisable => "Ok",
            ServiceAdviceKind.Optional => "Warn",
            ServiceAdviceKind.Critical => "Bad",
            _ => "Sub"
        };
        if (svc.Advice != ServiceAdviceKind.Unknown)
            TaskMgrSvcBadges.Children.Add(TaskMgrBadge(ServiceManager.FormatAdvice(svc), advTone));

        if (svc.State == ServiceRunState.Running && svc.ProcessId > 0)
            TaskMgrSvcBadges.Children.Add(TaskMgrBadge($"PID {svc.ProcessId}", "Sub", mono: true));

        if (!string.IsNullOrWhiteSpace(svc.SourceTag))
            TaskMgrSvcBadges.Children.Add(TaskMgrBadge(svc.SourceTag, "Sub"));

        TaskMgrSvcState.Text = $"Состояние: {ServiceManager.FormatState(svc.State)} · Запуск: {ServiceManager.FormatStartupType(svc.StartupType)}";
        TaskMgrSvcState.Foreground = svc.State == ServiceRunState.Running ? B("Ok") : B("Text");

        var descParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(svc.AdviceSummary)) descParts.Add(svc.AdviceSummary);
        if (!string.IsNullOrWhiteSpace(svc.Description) && !string.Equals(svc.Description, svc.AdviceSummary, StringComparison.OrdinalIgnoreCase))
            descParts.Add(svc.Description);
        TaskMgrSvcDesc.Text = descParts.Count > 0 ? string.Join("\n\n", descParts) : "Описание службы в системе не указано.";

        if (!string.IsNullOrWhiteSpace(svc.ImpactNote))
        {
            TaskMgrSvcImpact.Text = svc.ImpactNote;
            TaskMgrSvcImpactBox.Visibility = Visibility.Visible;
        }
        else
        {
            TaskMgrSvcImpactBox.Visibility = Visibility.Collapsed;
        }

        TaskMgrSvcPublisher.Text = string.IsNullOrWhiteSpace(svc.Publisher)
            ? "Издатель: не указан"
            : $"Издатель: {svc.Publisher}";
        string shownPath = !string.IsNullOrWhiteSpace(svc.ExecutablePath) ? svc.ExecutablePath : svc.BinaryPath;
        TaskMgrSvcPath.Text = string.IsNullOrWhiteSpace(shownPath) ? "Путь к файлу недоступен" : shownPath;
        BtnTaskMgrSvcOpenDir.Visibility = !string.IsNullOrWhiteSpace(svc.ExecutablePath) ? Visibility.Visible : Visibility.Collapsed;

        // Подсветка активного типа запуска
        bool isAuto = svc.StartupType is ServiceStartupType.Automatic or ServiceStartupType.AutomaticDelayed;
        SetTaskMgrHighlightButton(BtnTaskMgrSvcAuto, isAuto);
        SetTaskMgrHighlightButton(BtnTaskMgrSvcManual, svc.StartupType == ServiceStartupType.Manual);
        SetTaskMgrHighlightButton(BtnTaskMgrSvcDisable, svc.StartupType == ServiceStartupType.Disabled);

        bool canAct = App.IsAdmin && svc.CanControl && !_busy;
        BtnTaskMgrSvcAuto.IsEnabled = canAct && !isAuto;
        BtnTaskMgrSvcManual.IsEnabled = canAct && svc.StartupType != ServiceStartupType.Manual;
        BtnTaskMgrSvcDisable.IsEnabled = canAct && svc.StartupType != ServiceStartupType.Disabled;

        BtnTaskMgrSvcStart.IsEnabled = canAct && svc.State != ServiceRunState.Running && svc.StartupType != ServiceStartupType.Disabled;
        BtnTaskMgrSvcStop.IsEnabled = canAct && svc.State == ServiceRunState.Running;
        BtnTaskMgrSvcRestart.IsEnabled = canAct && svc.State == ServiceRunState.Running;

        if (!svc.CanControl)
        {
            TaskMgrSvcLockNote.Text = "Системная служба защищена от изменений, чтобы не нарушить работу Windows.";
            TaskMgrSvcLockNote.Visibility = Visibility.Visible;
        }
        else if (!App.IsAdmin)
        {
            TaskMgrSvcLockNote.Text = "Для управления службами запустите Merno в режиме администратора.";
            TaskMgrSvcLockNote.Visibility = Visibility.Visible;
        }
        else
        {
            TaskMgrSvcLockNote.Visibility = Visibility.Collapsed;
        }
    }

    private void OpenSelectedServiceDir()
    {
        var svc = FindSelectedService();
        if (svc == null || string.IsNullOrWhiteSpace(svc.ExecutablePath)) return;
        if (!ProcessManager.OpenFileLocation(svc.ExecutablePath))
            SetStatus("Не удалось открыть папку файла службы");
    }

    private async Task ChangeSelectedServiceStartupAsync(ServiceStartupType target)
    {
        if (_busy || _externalJobActive) { EnqueueOrRun("Изменение типа запуска службы", () => ChangeSelectedServiceStartupAsync(target), $"svc:startup:{target}"); return; }
        var svc = FindSelectedService();
        if (svc == null) return;
        if (!App.IsAdmin) { SetStatus("Для изменения служб нужен режим администратора"); return; }
        if (!svc.CanControl) { Warn("Критическую системную службу нельзя изменять.", "Службы Windows"); return; }

        if (target == ServiceStartupType.Disabled && svc.Advice != ServiceAdviceKind.SafeToDisable)
        {
            bool notRec = ServiceManager.IsDisableNotRecommended(svc.Name);
            string impact = !string.IsNullOrWhiteSpace(svc.ImpactNote)
                ? $"\n\nЧто может перестать работать:\n{svc.ImpactNote}"
                : "\n\nЕсли служба используется вашими устройствами или программами, их работа может нарушиться.";
            string title = notRec ? "Отключение не рекомендуется" : "Отключение службы";
            string okLabel = notRec ? "Всё равно отключить" : "Отключить";
            if (!Ask($"Отключить службу «{svc.DisplayName}» ({svc.Name})?{impact}\n\nИсходный тип запуска сохранится в «Откате изменений».",
                    title, MessageBoxImage.Warning, okLabel, "Отмена"))
                return;
        }

        (bool Ok, string? Error) res = (false, null);
        bool ran = await Busy($"Меняю тип запуска «{svc.DisplayName}»…", () =>
        {
            res = ServiceManager.SetStartupType(svc.Name, target);
        });
        if (!ran) return;

        await RefreshServicesAsync();
        if (res.Ok)
            SetStatus($"Служба «{svc.DisplayName}»: {ServiceManager.FormatStartupType(target)}");
        else
            Warn(res.Error ?? "Не удалось изменить тип запуска службы.", "Службы Windows");
    }

    private async Task ControlSelectedServiceAsync(string action)
    {
        if (_busy || _externalJobActive) { EnqueueOrRun($"Служба: {action}", () => ControlSelectedServiceAsync(action), $"svc:ctrl:{action}"); return; }
        var svc = FindSelectedService();
        if (svc == null) return;
        if (!App.IsAdmin) { SetStatus("Для управления службами нужен режим администратора"); return; }
        if (!svc.CanControl) { Warn("Критическую системную службу нельзя останавливать.", "Службы Windows"); return; }

        string verb = action switch
        {
            "start" => "Запускаю",
            "stop" => "Останавливаю",
            _ => "Перезапускаю"
        };

        (bool Ok, string? Error) res = (false, null);
        bool ran = await Busy($"{verb} службу «{svc.DisplayName}»…", () =>
        {
            res = action switch
            {
                "start" => ServiceManager.StartService(svc.Name),
                "stop" => ServiceManager.StopService(svc.Name),
                _ => ServiceManager.RestartService(svc.Name)
            };
        });
        if (!ran) return;

        await RefreshServicesAsync();
        if (res.Ok)
        {
            string done = action switch
            {
                "start" => "запущена",
                "stop" => "остановлена",
                _ => "перезапущена"
            };
            SetStatus($"Служба «{svc.DisplayName}» {done}");
        }
        else
        {
            Warn(res.Error ?? "Не удалось выполнить действие со службой.", "Службы Windows");
        }
    }

    private async Task DisableSafeJunkServicesAsync()
    {
        if (_busy || _externalJobActive) { EnqueueOrRun("Отключение лишних служб", DisableSafeJunkServicesAsync, "svc:disable-junk"); return; }
        if (!App.IsAdmin)
        {
            ElevateFromTaskMgr();
            return;
        }

        var targets = _svcAll.Where(IsActiveSafeJunk)
            .OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (targets.Count == 0)
        {
            SetStatus("Активных служб из категории «Обычно можно отключить» не найдено");
            return;
        }

        const int maxListed = 12;
        var lines = targets.Take(maxListed).Select(s => $"• {s.DisplayName} ({s.Name})").ToList();
        if (targets.Count > maxListed)
            lines.Add($"… и ещё {targets.Count - maxListed}");

        string prompt = $"Отключить службы из категории «Обычно можно отключить» ({targets.Count})?\n\n" +
                        string.Join("\n", lines) +
                        "\n\nСюда входят службы телеметрии и редкие компоненты, которыми обычно не пользуются на домашних ПК. Службы обновлений браузеров, родительского контроля и критичные компоненты программ сюда не включены.\n\nПрежние параметры запуска сохранятся в разделе «Откат изменений» — изменение можно вернуть.";
        if (!Ask(prompt, "Отключение служб", MessageBoxImage.Question, "Отключить службы", "Отмена"))
            return;

        (int Changed, int Failed, string? FirstError) result = (0, 0, null);
        bool ran = await Busy("Отключение служб…", () =>
        {
            result = ServiceManager.DisableSafeJunk(targets.Select(s => s.Name));
        });
        if (!ran) return;

        await RefreshServicesAsync();
        if (result.Failed > 0)
        {
            SetStatus($"Отключено служб: {result.Changed}, ошибок: {result.Failed}");
            Warn(result.FirstError ?? $"Не удалось отключить {result.Failed} из {targets.Count} служб.", "Службы Windows");
        }
        else
        {
            SetStatus($"Отключено служб: {result.Changed}");
        }
    }

    // ==================== ВКЛАДКА «ПРОЦЕССЫ» ====================

    private void UpdateProcessTimerState()
    {
        bool shouldRun = PageTaskMgr.IsVisible && TaskMgrTabProcesses.IsChecked == true && !_procPaused;
        if (!shouldRun)
        {
            StopProcessTimer();
            return;
        }

        if (_procTimer == null)
        {
            _procTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _procTimer.Tick += (_, _) =>
            {
                if (!PageTaskMgr.IsVisible || TaskMgrTabProcesses.IsChecked != true || _procPaused)
                {
                    StopProcessTimer();
                    return;
                }
                Fire(RefreshProcessesAsync, "Обновление процессов");
            };
        }
        if (!_procTimer.IsEnabled) _procTimer.Start();
    }

    private void StopProcessTimer() => _procTimer?.Stop();

    private void ToggleProcessTimerPause()
    {
        _procPaused = !_procPaused;
        BtnTaskMgrProcPause.Content = _procPaused ? "Продолжить" : "Пауза";
        UpdateProcessTimerState();
        SetStatus(_procPaused ? "Обновление списка процессов на паузе" : "Автообновление списка процессов возобновлено");
    }

    private async Task RefreshProcessesAsync()
    {
        if (_procRefreshing) return;
        _procRefreshing = true;
        try
        {
            var sampled = await Task.Run(_procSampler.Sample);
            _procAll = sampled;
            FilterProcesses();
        }
        catch (Exception ex)
        {
            Log.Warn("Процессы: " + ex.Message);
            Log.Skip(ex.ToString());
        }
        finally
        {
            _procRefreshing = false;
        }
    }

    private ProcessEntry? FindSelectedProcess() =>
        _selectedProcPid.HasValue
            ? _procAll.FirstOrDefault(p => p.Pid == _selectedProcPid.Value)
            : null;

    private void FilterProcesses()
    {
        TaskMgrProcSearchHint.Visibility = TaskMgrProcSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        IEnumerable<ProcessEntry> list = _procAll;
        if (TaskMgrProcOriginApps.IsChecked == true)
            list = list.Where(p => p.Origin == ProcessOrigin.App);
        else if (TaskMgrProcOriginThird.IsChecked == true)
            list = list.Where(p => p.Origin == ProcessOrigin.ThirdParty);
        else if (TaskMgrProcOriginWin.IsChecked == true)
            list = list.Where(p => p.Origin == ProcessOrigin.Windows);

        string q = TaskMgrProcSearch.Text.Trim();
        if (q.Length > 0)
        {
            list = list.Where(p =>
                ContainsIgnoreCase(p.Name, q) ||
                ContainsIgnoreCase(p.WindowTitle, q) ||
                ContainsIgnoreCase(p.Publisher, q) ||
                ContainsIgnoreCase(p.ExecutablePath, q) ||
                p.Pid.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal));
        }

        List<ProcessEntry> ordered;
        if (TaskMgrProcSortRam.IsChecked == true)
            ordered = list.OrderByDescending(p => p.MemoryBytes).ThenByDescending(p => p.CpuPercent).ToList();
        else if (TaskMgrProcSortName.IsChecked == true)
            ordered = list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Pid).ToList();
        else
            ordered = list.OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.MemoryBytes).ToList();

        var vms = ordered.Select(BuildProcessRowVm).ToList();

        _taskMgrSelGuard = true;
        try
        {
            TaskMgrProcList.ItemsSource = vms;
            TaskMgrProcRowVm? keep = _selectedProcPid.HasValue
                ? vms.FirstOrDefault(v => v.Entry.Pid == _selectedProcPid.Value)
                : null;
            if (keep == null && vms.Count > 0)
            {
                keep = vms[0];
                _selectedProcPid = keep.Entry.Pid;
            }
            else if (keep == null)
            {
                _selectedProcPid = null;
            }
            TaskMgrProcList.SelectedItem = keep;
        }
        finally
        {
            _taskMgrSelGuard = false;
        }

        if (TaskMgrTabProcesses.IsChecked == true)
        {
            long totalRam = 0;
            foreach (var p in ordered) totalRam += Math.Max(0, p.MemoryBytes);
            string pauseNote = _procPaused ? " · На паузе" : "";
            TaskMgrListSummary.Text = $"Показано {vms.Count} из {_procAll.Count} процессов · Память: {Sh.Size(totalRam)}{pauseNote}";
            TaskMgrEmptyNote.Text = q.Length > 0
                ? "По вашему запросу процессы не найдены."
                : "Нет процессов по выбранному фильтру.";
            TaskMgrEmptyNote.Visibility = vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RenderProcessInspector((TaskMgrProcList.SelectedItem as TaskMgrProcRowVm)?.Entry);
        }
    }

    private TaskMgrProcRowVm BuildProcessRowVm(ProcessEntry p)
    {
        string title = p.Origin == ProcessOrigin.App && !string.IsNullOrWhiteSpace(p.WindowTitle)
            ? $"{p.Name} — {p.WindowTitle}"
            : p.Name;

        string originText = p.Origin switch
        {
            ProcessOrigin.App => "Приложение",
            ProcessOrigin.ThirdParty => "Сторонний",
            _ => "Windows"
        };
        string secondary = !string.IsNullOrWhiteSpace(p.Publisher)
            ? $"{originText} · {p.Publisher}"
            : !string.IsNullOrWhiteSpace(p.Description)
                ? $"{originText} · {p.Description}"
                : originText;

        Brush cpuBrush = p.CpuPercent >= 25.0 ? B("Bad")
            : p.CpuPercent >= 8.0 ? B("Warn")
            : p.CpuPercent >= 0.5 ? B("Text")
            : B("Sub");

        return new TaskMgrProcRowVm
        {
            Entry = p,
            PrimaryTitle = title,
            SecondaryMeta = secondary,
            CpuText = p.CpuPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%",
            CpuBrush = cpuBrush,
            RamText = Sh.Size(Math.Max(0, p.MemoryBytes)),
            PidText = $"PID {p.Pid}",
            SuspendedVisibility = p.IsSuspended ? Visibility.Visible : Visibility.Collapsed,
            ProtectedVisibility = p.IsProtected ? Visibility.Visible : Visibility.Collapsed
        };
    }

    private void RenderProcessInspector(ProcessEntry? proc)
    {
        if (TaskMgrTabProcesses.IsChecked != true) return;

        if (proc == null)
        {
            TaskMgrProcInspector.Visibility = Visibility.Collapsed;
            TaskMgrInspectorEmpty.Visibility = Visibility.Visible;
            return;
        }

        TaskMgrInspectorEmpty.Visibility = Visibility.Collapsed;
        TaskMgrProcInspector.Visibility = Visibility.Visible;

        TaskMgrProcTitle.Text = !string.IsNullOrWhiteSpace(proc.WindowTitle)
            ? $"{proc.Name} — {proc.WindowTitle}"
            : proc.Name;
        TaskMgrProcMeta.Text = proc.ParentPid > 0
            ? $"PID {proc.Pid} · Родитель {proc.ParentPid}"
            : $"PID {proc.Pid}";

        TaskMgrProcBadges.Children.Clear();
        var (originLabel, originTone) = proc.Origin switch
        {
            ProcessOrigin.App => ("Приложение", "Accent"),
            ProcessOrigin.ThirdParty => ("Сторонний", "Sub"),
            _ => ("Windows", "Sub")
        };
        TaskMgrProcBadges.Children.Add(TaskMgrBadge(originLabel, originTone));
        if (proc.IsElevated) TaskMgrProcBadges.Children.Add(TaskMgrBadge("Администратор", "Warn"));
        if (proc.IsSuspended) TaskMgrProcBadges.Children.Add(TaskMgrBadge("Приостановлен", "Warn"));
        if (proc.IsProtected) TaskMgrProcBadges.Children.Add(TaskMgrBadge("Защищён", "Bad"));

        string cpuStr = proc.CpuPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        TaskMgrProcStats.Text =
            $"CPU: {cpuStr} · ОЗУ: {Sh.Size(Math.Max(0, proc.MemoryBytes))} · Потоков: {proc.ThreadCount} · Приоритет: {ProcessManager.FormatPriority(proc.Priority)}";

        var pubParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(proc.Publisher)) pubParts.Add($"Издатель: {proc.Publisher}");
        if (!string.IsNullOrWhiteSpace(proc.Description)) pubParts.Add(proc.Description);
        TaskMgrProcPublisher.Text = pubParts.Count > 0 ? string.Join(" · ", pubParts) : "Издатель: не указан";

        TaskMgrProcPath.Text = string.IsNullOrWhiteSpace(proc.ExecutablePath)
            ? "Путь к исполняемому файлу недоступен"
            : proc.ExecutablePath;
        BtnTaskMgrProcOpenDir.Visibility = !string.IsNullOrWhiteSpace(proc.ExecutablePath) ? Visibility.Visible : Visibility.Collapsed;

        BtnTaskMgrProcSuspend.Content = proc.IsSuspended ? "Возобновить" : "Приостановить";

        bool needsAdmin = !App.IsAdmin && proc.IsElevated;
        bool canControl = !proc.IsProtected && !needsAdmin && !_busy;

        BtnTaskMgrProcKill.IsEnabled = canControl;
        BtnTaskMgrProcKillTree.IsEnabled = canControl;
        BtnTaskMgrProcSuspend.IsEnabled = canControl;

        var prioMap = new (Button Btn, ProcessPriorityClass Prio)[]
        {
            (BtnTaskMgrPrioHigh, ProcessPriorityClass.High),
            (BtnTaskMgrPrioAbove, ProcessPriorityClass.AboveNormal),
            (BtnTaskMgrPrioNormal, ProcessPriorityClass.Normal),
            (BtnTaskMgrPrioBelow, ProcessPriorityClass.BelowNormal),
            (BtnTaskMgrPrioIdle, ProcessPriorityClass.Idle)
        };
        foreach (var (btn, prio) in prioMap)
        {
            bool active = proc.Priority == prio;
            SetTaskMgrHighlightButton(btn, active);
            btn.IsEnabled = canControl && !active;
        }

        if (proc.IsProtected)
        {
            TaskMgrProcLockNote.Text = "Системный или защищённый процесс — действия заблокированы, чтобы не нарушить работу Windows.";
            TaskMgrProcLockNote.Visibility = Visibility.Visible;
        }
        else if (needsAdmin)
        {
            TaskMgrProcLockNote.Text = "Процесс запущен от имени администратора. Для управления перезапустите Merno в режиме администратора.";
            TaskMgrProcLockNote.Visibility = Visibility.Visible;
        }
        else
        {
            TaskMgrProcLockNote.Visibility = Visibility.Collapsed;
        }
    }

    private void OpenSelectedProcessDir()
    {
        var proc = FindSelectedProcess();
        if (proc == null || string.IsNullOrWhiteSpace(proc.ExecutablePath)) return;
        if (!ProcessManager.OpenFileLocation(proc.ExecutablePath))
            SetStatus("Не удалось открыть папку файла процесса");
    }

    private async Task KillSelectedProcessAsync(bool entireTree)
    {
        var proc = FindSelectedProcess();
        if (proc == null) return;
        if (proc.IsProtected) { Warn("Защищённый процесс нельзя завершить.", "Процессы"); return; }

        string msg = entireTree
            ? $"Завершить процесс «{proc.Name}» (PID {proc.Pid}) и все его дочерние процессы?\n\nНесохранённые данные в этих программах будут потеряны."
            : $"Завершить процесс «{proc.Name}» (PID {proc.Pid})?\n\nНесохранённые данные в программе будут потеряны.";
        if (!Ask(msg, "Завершение процесса", MessageBoxImage.Warning, entireTree ? "Завершить дерево" : "Завершить", "Отмена"))
            return;

        var res = await Task.Run(() => ProcessManager.Kill(proc.Pid, entireTree));
        await RefreshProcessesAsync();
        if (res.Ok)
            SetStatus(entireTree ? $"Дерево процесса «{proc.Name}» завершено" : $"Процесс «{proc.Name}» завершён");
        else
            Warn(res.Error ?? "Не удалось завершить процесс.", "Процессы");
    }

    private async Task ToggleSelectedProcessSuspendAsync()
    {
        var proc = FindSelectedProcess();
        if (proc == null || proc.IsProtected) return;

        bool suspend = !proc.IsSuspended;
        var res = await Task.Run(() => ProcessManager.SetSuspended(proc.Pid, suspend));
        await RefreshProcessesAsync();
        if (res.Ok)
            SetStatus(suspend ? $"Процесс «{proc.Name}» приостановлен" : $"Процесс «{proc.Name}» возобновлён");
        else
            Warn(res.Error ?? "Не удалось изменить состояние процесса.", "Процессы");
    }

    private async Task SetSelectedProcessPriorityAsync(ProcessPriorityClass priority)
    {
        var proc = FindSelectedProcess();
        if (proc == null || proc.IsProtected) return;

        var res = await Task.Run(() => ProcessManager.SetPriority(proc.Pid, priority));
        await RefreshProcessesAsync();
        if (res.Ok)
            SetStatus($"Приоритет «{proc.Name}»: {ProcessManager.FormatPriority(priority)}");
        else
            Warn(res.Error ?? "Не удалось изменить приоритет процесса.", "Процессы");
    }

    // ==================== ВИЗУАЛЬНЫЕ ПОМОЩНИКИ И ШАБЛОНЫ ====================

    private void SetTaskMgrHighlightButton(Button btn, bool active)
    {
        btn.Style = (Style)FindResource(active ? "Outline" : "Secondary");
    }

    private Border TaskMgrBadge(string text, string brushKey, bool mono = false)
    {
        bool neutral = brushKey == "Sub";
        return new Border
        {
            Background = neutral ? B("Panel") : TintBrush(brushKey, 0x24),
            BorderBrush = neutral ? B("Line") : TintBrush(brushKey, 0x66),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 6, 6),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontFamily = mono ? MonoFont : (FontFamily)FindResource("UiFont"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B(brushKey)
            }
        };
    }

    private static bool ContainsIgnoreCase(string? source, string needle) =>
        !string.IsNullOrEmpty(source) && source.Contains(needle, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Программный DataTemplate строки службы для быстрого виртуализированного ListView.</summary>
    private DataTemplate BuildTaskMgrSvcItemTemplate()
    {
        var dp = new FrameworkElementFactory(typeof(DockPanel));
        dp.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 1, 2, 1));

        // Правый блок: происхождение + вердикт + состояние/запуск
        var right = new FrameworkElementFactory(typeof(StackPanel));
        right.SetValue(DockPanel.DockProperty, Dock.Right);
        right.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        right.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        right.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 0, 0));

        // Пилюля происхождения (Windows / Сторонняя)
        var originBorder = new FrameworkElementFactory(typeof(Border));
        originBorder.SetBinding(Border.BackgroundProperty, new Binding(nameof(TaskMgrSvcRowVm.OriginBg)));
        originBorder.SetValue(Border.BorderBrushProperty, B("Line"));
        originBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        originBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        originBorder.SetValue(Border.PaddingProperty, new Thickness(5, 1, 5, 1));
        originBorder.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
        originBorder.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var originTb = new FrameworkElementFactory(typeof(TextBlock));
        originTb.SetBinding(TextBlock.TextProperty, new Binding(nameof(TaskMgrSvcRowVm.OriginLabel)));
        originTb.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(TaskMgrSvcRowVm.OriginFg)));
        originTb.SetValue(TextBlock.FontSizeProperty, 10.5);
        originBorder.AppendChild(originTb);
        right.AppendChild(originBorder);

        // Пилюля статуса рекомендации (Обычно можно отключить / По ситуации / Не рекомендуется / Защищена)
        var advBorder = new FrameworkElementFactory(typeof(Border));
        advBorder.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(TaskMgrSvcRowVm.AdviceVisibility)));
        advBorder.SetBinding(Border.BackgroundProperty, new Binding(nameof(TaskMgrSvcRowVm.AdviceBg)));
        advBorder.SetBinding(Border.BorderBrushProperty, new Binding(nameof(TaskMgrSvcRowVm.AdviceBorder)));
        advBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        advBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        advBorder.SetValue(Border.PaddingProperty, new Thickness(6, 1, 6, 1));
        advBorder.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
        advBorder.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var advTb = new FrameworkElementFactory(typeof(TextBlock));
        advTb.SetBinding(TextBlock.TextProperty, new Binding(nameof(TaskMgrSvcRowVm.AdviceLabel)));
        advTb.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(TaskMgrSvcRowVm.AdviceFg)));
        advTb.SetValue(TextBlock.FontSizeProperty, 10.5);
        advTb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        advBorder.AppendChild(advTb);
        right.AppendChild(advBorder);

        // Состояние (точка + подпись + тип запуска)
        var stateStack = new FrameworkElementFactory(typeof(StackPanel));
        stateStack.SetValue(FrameworkElement.WidthProperty, 96.0);
        stateStack.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var stateRow = new FrameworkElementFactory(typeof(StackPanel));
        stateRow.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        stateRow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);

        var dot = new FrameworkElementFactory(typeof(Ellipse));
        dot.SetValue(FrameworkElement.WidthProperty, 6.0);
        dot.SetValue(FrameworkElement.HeightProperty, 6.0);
        dot.SetBinding(Shape.FillProperty, new Binding(nameof(TaskMgrSvcRowVm.StateBrush)));
        dot.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        dot.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 5, 0));
        stateRow.AppendChild(dot);

        var stateTb = new FrameworkElementFactory(typeof(TextBlock));
        stateTb.SetBinding(TextBlock.TextProperty, new Binding(nameof(TaskMgrSvcRowVm.StateLabel)));
        stateTb.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(TaskMgrSvcRowVm.StateBrush)));
        stateTb.SetValue(TextBlock.FontSizeProperty, 11.5);
        stateTb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        stateRow.AppendChild(stateTb);
        stateStack.AppendChild(stateRow);

        var startTb = new FrameworkElementFactory(typeof(TextBlock));
        startTb.SetBinding(TextBlock.TextProperty, new Binding(nameof(TaskMgrSvcRowVm.StartupLabel)));
        startTb.SetValue(TextBlock.ForegroundProperty, B("Sub"));
        startTb.SetValue(TextBlock.FontSizeProperty, 10.5);
        startTb.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        startTb.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 0));
        stateStack.AppendChild(startTb);
        right.AppendChild(stateStack);

        dp.AppendChild(right);

        // Левый блок: название службы + моноширинное имя
        var left = new FrameworkElementFactory(typeof(StackPanel));
        left.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var nameTb = new FrameworkElementFactory(typeof(TextBlock));
        nameTb.SetBinding(TextBlock.TextProperty, new Binding(nameof(TaskMgrSvcRowVm.DisplayName)));
        nameTb.SetValue(TextBlock.ForegroundProperty, B("Text"));
        nameTb.SetValue(TextBlock.FontSizeProperty, 13.0);
        nameTb.SetValue(TextBlock.FontWeightProperty, FontWeights.Medium);
        nameTb.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        left.AppendChild(nameTb);

        var idTb = new FrameworkElementFactory(typeof(TextBlock));
        idTb.SetBinding(TextBlock.TextProperty, new Binding(nameof(TaskMgrSvcRowVm.ServiceName)));
        idTb.SetValue(TextBlock.FontFamilyProperty, MonoFont);
        idTb.SetValue(TextBlock.ForegroundProperty, B("Sub"));
        idTb.SetValue(TextBlock.FontSizeProperty, 11.0);
        idTb.SetValue(UIElement.OpacityProperty, 0.8);
        idTb.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        idTb.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 0));
        left.AppendChild(idTb);

        dp.AppendChild(left);

        return new DataTemplate { VisualTree = dp };
    }

    /// <summary>Программный DataTemplate строки процесса для быстрого виртуализированного ListView.</summary>
    private DataTemplate BuildTaskMgrProcItemTemplate()
    {
        var dp = new FrameworkElementFactory(typeof(DockPanel));
        dp.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 1, 2, 1));

        // Правый блок: моноширинные колонки CPU %, ОЗУ, PID
        var right = new FrameworkElementFactory(typeof(StackPanel));
        right.SetValue(DockPanel.DockProperty, Dock.Right);
        right.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        right.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        right.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 0, 0));

        var cpuTb = new FrameworkElementFactory(typeof(TextBlock));
        cpuTb.SetBinding(TextBlock.TextProperty, new Binding(nameof(TaskMgrProcRowVm.CpuText)));
        cpuTb.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(TaskMgrProcRowVm.CpuBrush)));
        cpuTb.SetValue(TextBlock.FontFamilyProperty, MonoFont);
        cpuTb.SetValue(TextBlock.FontSizeProperty, 11.5);
        cpuTb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        cpuTb.SetValue(FrameworkElement.WidthProperty, 48.0);
        cpuTb.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
        right.AppendChild(cpuTb);

        var ramTb = new FrameworkElementFactory(typeof(TextBlock));
        ramTb.SetBinding(TextBlock.TextProperty, new Binding(nameof(TaskMgrProcRowVm.RamText)));
        ramTb.SetValue(TextBlock.ForegroundProperty, B("Text"));
        ramTb.SetValue(TextBlock.FontFamilyProperty, MonoFont);
        ramTb.SetValue(TextBlock.FontSizeProperty, 11.5);
        ramTb.SetValue(FrameworkElement.WidthProperty, 68.0);
        ramTb.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
        ramTb.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 0, 0));
        right.AppendChild(ramTb);

        var pidTb = new FrameworkElementFactory(typeof(TextBlock));
        pidTb.SetBinding(TextBlock.TextProperty, new Binding(nameof(TaskMgrProcRowVm.PidText)));
        pidTb.SetValue(TextBlock.ForegroundProperty, B("Sub"));
        pidTb.SetValue(TextBlock.FontFamilyProperty, MonoFont);
        pidTb.SetValue(TextBlock.FontSizeProperty, 11.0);
        pidTb.SetValue(UIElement.OpacityProperty, 0.78);
        pidTb.SetValue(FrameworkElement.WidthProperty, 64.0);
        pidTb.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
        pidTb.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 0, 0));
        right.AppendChild(pidTb);

        dp.AppendChild(right);

        // Левый блок: имя (+ заголовок окна / чип «Приостановлен») + происхождение и издатель
        var left = new FrameworkElementFactory(typeof(StackPanel));
        left.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var topLine = new FrameworkElementFactory(typeof(DockPanel));

        var suspChip = new FrameworkElementFactory(typeof(Border));
        suspChip.SetValue(DockPanel.DockProperty, Dock.Right);
        suspChip.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(TaskMgrProcRowVm.SuspendedVisibility)));
        suspChip.SetValue(Border.BackgroundProperty, TintBrush("Warn", 0x24));
        suspChip.SetValue(Border.BorderBrushProperty, TintBrush("Warn", 0x77));
        suspChip.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        suspChip.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        suspChip.SetValue(Border.PaddingProperty, new Thickness(5, 0.5, 5, 0.5));
        suspChip.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 0, 0));
        suspChip.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var suspTb = new FrameworkElementFactory(typeof(TextBlock));
        suspTb.SetValue(TextBlock.TextProperty, "Приостановлен");
        suspTb.SetValue(TextBlock.ForegroundProperty, B("Warn"));
        suspTb.SetValue(TextBlock.FontSizeProperty, 10.0);
        suspTb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        suspChip.AppendChild(suspTb);
        topLine.AppendChild(suspChip);

        var titleTb = new FrameworkElementFactory(typeof(TextBlock));
        titleTb.SetBinding(TextBlock.TextProperty, new Binding(nameof(TaskMgrProcRowVm.PrimaryTitle)));
        titleTb.SetValue(TextBlock.ForegroundProperty, B("Text"));
        titleTb.SetValue(TextBlock.FontSizeProperty, 13.0);
        titleTb.SetValue(TextBlock.FontWeightProperty, FontWeights.Medium);
        titleTb.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        topLine.AppendChild(titleTb);
        left.AppendChild(topLine);

        var subTb = new FrameworkElementFactory(typeof(TextBlock));
        subTb.SetBinding(TextBlock.TextProperty, new Binding(nameof(TaskMgrProcRowVm.SecondaryMeta)));
        subTb.SetValue(TextBlock.ForegroundProperty, B("Sub"));
        subTb.SetValue(TextBlock.FontSizeProperty, 11.0);
        subTb.SetValue(UIElement.OpacityProperty, 0.82);
        subTb.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        subTb.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 0));
        left.AppendChild(subTb);

        dp.AppendChild(left);

        return new DataTemplate { VisualTree = dp };
    }
}
