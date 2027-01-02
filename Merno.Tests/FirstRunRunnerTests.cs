// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class FirstRunRunnerTests
{
    private sealed class TrackedScope : IDisposable
    {
        private readonly Action _onDispose;
        public bool Disposed { get; private set; }
        public TrackedScope(Action onDispose) => _onDispose = onDispose;
        public void Dispose()
        {
            if (Disposed) return;
            Disposed = true;
            _onDispose();
        }
    }

    private static Tweak MakeTweak(string id, string name = null, int risk = 0, bool canRevert = true, bool reboot = false) =>
        new()
        {
            Id = id,
            Name = name ?? id,
            Risk = risk,
            CanRevert = canRevert,
            Reboot = reboot
        };

    private static AppItem MakeApp(string name, string winget = null) =>
        new()
        {
            name = name,
            winget = winget ?? $"Test.{name}"
        };

    private static FirstRunPlan BuildFullPlan() =>
        FirstRunPlan.Build(
            modeTweaks: new[] { MakeTweak("telemetry", "Телеметрия", risk: 1) },
            lookTweaks: new[] { MakeTweak("file_ext", "Расширения файлов") },
            debloatTweaks: new[] { MakeTweak("widgets", "Виджеты", canRevert: false) },
            runtimes: new[] { MakeApp("VC++ 2015–2022") },
            apps: new[] { MakeApp("7-Zip"), MakeApp("VLC") },
            restorePointRequested: true,
            installDrivers: true,
            muteGpuSound: true,
            installWindowsUpdates: true);

    [Fact]
    public void Run_FullEightStageHappyPath_ExecutesInOrderAndBuildsExactResult()
    {
        var plan = BuildFullPlan();
        var layout = FirstRunRunner.BuildQueueLayout(plan);

        Assert.Equal(10, layout.Items.Count);
        Assert.Equal("Удаление: Виджеты", layout.Items[3]);
        Assert.Equal(0, layout.Rp);
        Assert.Equal(1, layout.Opt);
        Assert.Equal(2, layout.Look);
        Assert.Equal(4, layout.RtStart);
        Assert.Equal(5, layout.AppsStart);
        Assert.Equal(7, layout.Drv);
        Assert.Equal(8, layout.Snd);
        Assert.Equal(9, layout.Wu);

        var trace = new List<string>();
        var stageOrder = new List<string>();
        var finalStages = new Dictionary<string, (FirstRunStageState State, string Detail)>();
        var finalQueue = new Dictionary<int, (FirstRunQueueState State, string Note)>();
        bool? appxForce = null;
        bool scopeDisposed = false;

        var ops = new FirstRunOps
        {
            LogHead = h => trace.Add("head:" + h),
            CreateRestorePoint = () => { trace.Add("rp"); return true; },
            BeginBackupSession = () =>
            {
                trace.Add("backup:begin");
                return new TrackedScope(() =>
                {
                    scopeDisposed = true;
                    trace.Add("backup:dispose");
                });
            },
            IsTweakApplied = _ => false,
            ApplyTweak = t => trace.Add("tweak:" + t.Id),
            SaveBackup = () => trace.Add("backup:save"),
            RefreshAppx = force => { appxForce = force; trace.Add("appx:" + force); },
            WingetAvailable = () => { trace.Add("winget:check"); return true; },
            InstallApp = a => { trace.Add("app:" + a.name); return (true, null); },
            FindDriverUpdates = () =>
            {
                trace.Add("drv:find");
                return (new List<DriverUpdate> { new() { Id = "drv-1", Title = "Chipset" } }, null);
            },
            InstallDrivers = ids =>
            {
                trace.Add("drv:install:" + string.Join(",", ids));
                return (1, false, null);
            },
            ListSoundDevices = () =>
            {
                trace.Add("snd:list");
                return new List<SoundDevice>
                {
                    new() { Name = "Realtek Speakers", Video = false, Disabled = false, Present = true },
                    new() { Name = "NVIDIA HDMI", Video = true, Disabled = false, Present = true }
                };
            },
            SetSoundEnabled = (d, enable) =>
            {
                trace.Add($"snd:set:{d.Name}:{enable}");
                return (true, false, null);
            },
            InstallWindowsUpdates = report =>
            {
                trace.Add("wu:install");
                report?.Invoke(new WinProgress(WinStage.Downloading, 1, 2, "KB5001"));
                report?.Invoke(new WinProgress(WinStage.Installing, 2, 2, "KB5002"));
                return (2, true, null);
            }
        };

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, detail) =>
            {
                if (stageOrder.Count == 0 || stageOrder[^1] != id)
                    stageOrder.Add(id);
                finalStages[id] = (state, detail);
            },
            OnQueue = (idx, state, note) => finalQueue[idx] = (state, note)
        };

        var result = FirstRunRunner.Run(plan, ops, callbacks, layout);

        Assert.Equal(new[] { "rp", "opt", "look", "rt", "apps", "drv", "snd", "wu" }, stageOrder);
        Assert.All(finalStages.Values, s => Assert.Equal(FirstRunStageState.Done, s.State));
        Assert.Equal(10, finalQueue.Count);
        Assert.All(finalQueue.Values, q => Assert.Equal(FirstRunQueueState.Done, q.State));

        Assert.True(scopeDisposed);
        Assert.True(appxForce);
        Assert.True(trace.IndexOf("backup:begin") < trace.IndexOf("tweak:telemetry"));
        Assert.True(trace.IndexOf("tweak:widgets") < trace.IndexOf("backup:save"));
        Assert.True(trace.IndexOf("backup:save") < trace.IndexOf("backup:dispose"));
        Assert.True(trace.IndexOf("drv:install:drv-1") < trace.IndexOf("snd:list"));
        Assert.True(trace.IndexOf("snd:set:NVIDIA HDMI:False") < trace.IndexOf("wu:install"));

        Assert.Empty(result.Errors);
        Assert.True(result.AppliedTweaks);
        Assert.True(result.NeedsReboot);
        Assert.True(result.RestorePointCreated);
        Assert.Equal(1, result.OptOk);
        Assert.Equal(2, result.LookOk);
        Assert.Equal(1, result.RuntimesOk);
        Assert.Equal(0, result.RuntimesFailed);
        Assert.Equal(2, result.AppsOk);
        Assert.Equal(0, result.AppsFailed);
        Assert.Equal(1, result.DriversInstalled);
        Assert.True(result.GpuSoundMuted);
        Assert.Equal(2, result.WindowsUpdatesInstalled);
        Assert.False(result.NoWinget);

        Assert.Equal(new[]
        {
            "Точка восстановления создана",
            "Оптимизация: применено настроек 1 из 1",
            "Внешний вид и встроенные приложения: выполнено 2 из 2",
            "Базовые компоненты: установлено 1 из 1",
            "Программы: установлено 2 из 2",
            "Драйверы из Windows Update: установлено 1",
            "Звук видеокарты отключён",
            "Обновления Windows: установлено 2"
        }, result.DoneLines);
    }

    [Fact]
    public void Run_RestorePointFails_ThrowsIOExceptionAndDoesNotTouchLaterStages()
    {
        var plan = BuildFullPlan();
        bool backupStarted = false;
        bool tweakApplied = false;
        bool appInstalled = false;
        bool driversChecked = false;
        bool soundListed = false;
        bool wuCalled = false;

        FirstRunStageState? rpFinalStage = null;
        FirstRunQueueState? rpFinalQueue = null;

        var ops = new FirstRunOps
        {
            CreateRestorePoint = () => false,
            BeginBackupSession = () => { backupStarted = true; return new TrackedScope(() => { }); },
            ApplyTweak = _ => tweakApplied = true,
            InstallApp = _ => { appInstalled = true; return (true, null); },
            FindDriverUpdates = () => { driversChecked = true; return (Array.Empty<DriverUpdate>(), null); },
            ListSoundDevices = () => { soundListed = true; return Array.Empty<SoundDevice>(); },
            InstallWindowsUpdates = _ => { wuCalled = true; return (0, false, null); }
        };

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, _) => { if (id == "rp") rpFinalStage = state; },
            OnQueue = (idx, state, _) => { if (idx == 0) rpFinalQueue = state; }
        };

        var ex = Assert.Throws<IOException>(() => FirstRunRunner.Run(plan, ops, callbacks));

        Assert.Contains("Точка восстановления не создана", ex.Message);
        Assert.Equal(FirstRunStageState.Fail, rpFinalStage);
        Assert.Equal(FirstRunQueueState.Fail, rpFinalQueue);
        Assert.False(backupStarted);
        Assert.False(tweakApplied);
        Assert.False(appInstalled);
        Assert.False(driversChecked);
        Assert.False(soundListed);
        Assert.False(wuCalled);
    }

    [Fact]
    public void Run_PartialTweakAndAppFailures_ContinuesAndRecordsExactCountsAndErrors()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: new[]
            {
                MakeTweak("t_ok", "Твик ОК"),
                MakeTweak("t_fail", "Твик Ошибка")
            },
            lookTweaks: new[] { MakeTweak("already_applied", "Уже включён") },
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: new[] { MakeApp("VC++") },
            apps: new[] { MakeApp("7-Zip"), MakeApp("BrokenApp") },
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        var appliedIds = new List<string>();
        var finalStages = new Dictionary<string, FirstRunStageState>();

        var ops = new FirstRunOps
        {
            IsTweakApplied = t => t.Id == "already_applied",
            ApplyTweak = t =>
            {
                if (t.Id == "t_fail") throw new InvalidOperationException("access denied");
                appliedIds.Add(t.Id);
            },
            FormatError = (ex, _) => "ошибка: " + ex.Message,
            WingetAvailable = () => true,
            InstallApp = a => a.name == "BrokenApp"
                ? (false, "код возврата 1")
                : (true, null)
        };

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, _) => finalStages[id] = state
        };

        var result = FirstRunRunner.Run(plan, ops, callbacks);

        Assert.Equal(new[] { "t_ok" }, appliedIds);
        Assert.Equal(FirstRunStageState.Fail, finalStages["opt"]);
        Assert.Equal(FirstRunStageState.Done, finalStages["look"]);
        Assert.Equal(FirstRunStageState.Done, finalStages["rt"]);
        Assert.Equal(FirstRunStageState.Fail, finalStages["apps"]);

        Assert.Equal(1, result.OptOk);
        Assert.Equal(0, result.LookOk);
        Assert.Equal(1, result.LookSkipped);
        Assert.Equal(1, result.RuntimesOk);
        Assert.Equal(0, result.RuntimesFailed);
        Assert.Equal(1, result.AppsOk);
        Assert.Equal(1, result.AppsFailed);
        Assert.True(result.AppliedTweaks);
        Assert.True(result.NeedsReboot);

        Assert.Contains("Оптимизация: применено настроек 1 из 2", result.DoneLines);
        Assert.Contains("Внешний вид и встроенные приложения: без новых изменений (уже применено: 1)", result.DoneLines);
        Assert.Contains("Базовые компоненты: установлено 1 из 1", result.DoneLines);
        Assert.Contains("Программы: установлено 1 из 2", result.DoneLines);

        Assert.Contains("Твик Ошибка: ошибка: access denied", result.Errors);
        Assert.Contains("Программы не встали: BrokenApp", result.Errors);
    }

    [Fact]
    public void Run_WingetMissingAndInstallFails_SkipsInstallAppAndReportsStoreHint()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: Array.Empty<Tweak>(),
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: new[] { MakeApp("VC++") },
            apps: new[] { MakeApp("7-Zip"), MakeApp("VLC") },
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        bool installAppCalled = false;
        bool resetCalled = false;
        var queueEvents = new List<(int Index, FirstRunQueueState State, string Note)>();
        var finalStages = new Dictionary<string, FirstRunStageState>();

        var ops = new FirstRunOps
        {
            WingetAvailable = () => false,
            InstallWinget = () => (false, "network error"),
            ResetWinget = () => resetCalled = true,
            InstallApp = _ => { installAppCalled = true; return (true, null); }
        };

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, _) => finalStages[id] = state,
            OnQueue = (idx, state, note) => queueEvents.Add((idx, state, note))
        };

        var result = FirstRunRunner.Run(plan, ops, callbacks);

        Assert.False(installAppCalled);
        Assert.False(resetCalled);
        Assert.True(result.NoWinget);
        Assert.Equal(0, result.RuntimesOk);
        Assert.Equal(1, result.RuntimesFailed);
        Assert.Equal(0, result.AppsOk);
        Assert.Equal(2, result.AppsFailed);
        Assert.Equal(FirstRunStageState.Fail, finalStages["rt"]);
        Assert.Equal(FirstRunStageState.Fail, finalStages["apps"]);

        Assert.Contains(queueEvents, e => e.Index == 0 && e.State == FirstRunQueueState.Fail && e.Note == "Нет установщика программ");
        Assert.Contains(queueEvents, e => e.Index == 1 && e.State == FirstRunQueueState.Fail && e.Note == "Нет установщика программ");
        Assert.Contains(queueEvents, e => e.Index == 2 && e.State == FirstRunQueueState.Fail && e.Note == "Нет установщика программ");

        Assert.Single(result.Errors);
        Assert.Contains("Microsoft Store", result.Errors[0]);
    }

    [Fact]
    public void Run_WingetMissingAndInstallSucceeds_ResetsWingetAndInstallsPackages()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: Array.Empty<Tweak>(),
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: new[] { MakeApp("DirectX") },
            apps: new[] { MakeApp("Firefox") },
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: false,
            installWindowsUpdates: false);

        bool wingetReady = false;
        int resetCalls = 0;
        var installed = new List<string>();

        var ops = new FirstRunOps
        {
            WingetAvailable = () => wingetReady,
            InstallWinget = () =>
            {
                wingetReady = true;
                return (true, null);
            },
            ResetWinget = () => resetCalls++,
            InstallApp = a =>
            {
                installed.Add(a.name);
                return (true, null);
            }
        };

        var result = FirstRunRunner.Run(plan, ops);

        Assert.Equal(1, resetCalls);
        Assert.False(result.NoWinget);
        Assert.Equal(new[] { "DirectX", "Firefox" }, installed);
        Assert.Equal(1, result.RuntimesOk);
        Assert.Equal(1, result.AppsOk);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Run_GpuSoundDisableWithoutOtherActiveAudio_ReportsErrorWithoutThrowing()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: Array.Empty<Tweak>(),
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: true,
            installWindowsUpdates: false);

        bool setEnabledCalled = false;
        FirstRunStageState? sndStage = null;

        var ops = new FirstRunOps
        {
            ListSoundDevices = () => new List<SoundDevice>
            {
                new() { Name = "NVIDIA HDMI Audio", Video = true, Disabled = false, Present = true },
                new()
                {
                    Name = "Realtek Audio",
                    Video = false,
                    Disabled = false,
                    Present = true,
                    Endpoints = new() { new AudioEndpoint { Id = "ep1", Capture = false, State = 8 } }
                }
            },
            SetSoundEnabled = (_, _) => { setEnabledCalled = true; return (true, false, null); }
        };

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, _) => { if (id == "snd") sndStage = state; }
        };

        var result = FirstRunRunner.Run(plan, ops, callbacks);

        Assert.False(setEnabledCalled);
        Assert.False(result.GpuSoundMuted);
        Assert.Equal(FirstRunStageState.Fail, sndStage);
        Assert.Empty(result.DoneLines);
        Assert.Single(result.Errors);
        Assert.Equal("Звук видеокарты не выключен: другого звука в компьютере нет", result.Errors[0]);
    }

    [Fact]
    public void Run_DriverAndWindowsUpdateErrors_CapturedInErrorsWithoutCrashing()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: Array.Empty<Tweak>(),
            lookTweaks: Array.Empty<Tweak>(),
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: Array.Empty<AppItem>(),
            restorePointRequested: false,
            installDrivers: true,
            muteGpuSound: false,
            installWindowsUpdates: true);

        bool installDriversCalled = false;
        var finalStages = new Dictionary<string, FirstRunStageState>();

        var ops = new FirstRunOps
        {
            FindDriverUpdates = () => (Array.Empty<DriverUpdate>(), "Служба обновления недоступна"),
            InstallDrivers = _ => { installDriversCalled = true; return (0, false, null); },
            InstallWindowsUpdates = _ => (0, false, "Ошибка 0x8024001E")
        };

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, _) => finalStages[id] = state
        };

        var result = FirstRunRunner.Run(plan, ops, callbacks);

        Assert.False(installDriversCalled);
        Assert.Equal(FirstRunStageState.Fail, finalStages["drv"]);
        Assert.Equal(FirstRunStageState.Fail, finalStages["wu"]);
        Assert.Empty(result.DoneLines);
        Assert.Equal(2, result.Errors.Count);
        Assert.Equal("Драйверы: Служба обновления недоступна", result.Errors[0]);
        Assert.Equal("Обновления Windows: Ошибка 0x8024001E", result.Errors[1]);
        Assert.False(result.NeedsReboot);
    }

    [Fact]
    public void BuildQueueLayout_SubsetOfStages_AssignsMinusOneToInactiveStages()
    {
        var plan = FirstRunPlan.Build(
            modeTweaks: Array.Empty<Tweak>(),
            lookTweaks: new[] { MakeTweak("file_ext") },
            debloatTweaks: Array.Empty<Tweak>(),
            runtimes: Array.Empty<AppItem>(),
            apps: new[] { MakeApp("7-Zip") },
            restorePointRequested: false,
            installDrivers: false,
            muteGpuSound: true,
            installWindowsUpdates: false);

        var layout = FirstRunRunner.BuildQueueLayout(plan);

        Assert.Equal(new[] { "file_ext", "Установка: 7-Zip", "Отключение звука HDMI/DisplayPort" }, layout.Items);
        Assert.Equal(-1, layout.Rp);
        Assert.Equal(-1, layout.Opt);
        Assert.Equal(0, layout.Look);
        Assert.Equal(1, layout.RtStart);
        Assert.Equal(1, layout.AppsStart);
        Assert.Equal(-1, layout.Drv);
        Assert.Equal(2, layout.Snd);
        Assert.Equal(-1, layout.Wu);
    }

    [Fact]
    public void StopDuringTweak_FinishesBackupAndCancelsOnlyRemainingItems()
    {
        using var stop = new CancellationTokenSource();
        int applies = 0, saves = 0, disposals = 0, installs = 0;
        var states = new Dictionary<int, FirstRunQueueState>();
        var result = FirstRunRunner.Run(BuildFullPlan(), new FirstRunOps
        {
            BeginBackupSession = () => new TrackedScope(() => disposals++),
            SaveBackup = () => saves++,
            ApplyTweak = _ => { applies++; stop.Cancel(); },
            InstallApp = _ => { installs++; return (true, null); }
        }, new FirstRunCallbacks { OnQueue = (i, state, _) => states[i] = state }, stop: stop.Token);

        Assert.True(result.Stopped);
        Assert.Equal((1, 1, 1, 0), (applies, saves, disposals, installs));
        Assert.Equal(FirstRunQueueState.Done, states[1]);
        Assert.Equal(8, states.Values.Count(x => x == FirstRunQueueState.Cancelled));
        Assert.Empty(result.Errors);
        Assert.DoesNotContain(result.DoneLines, x => x.Contains("новых нет"));
    }

    [Theory]
    [InlineData("before")]
    [InlineData("probe")]
    [InlineData("app")]
    [InlineData("drivers")]
    public void StopAtBoundaries_DoesNotStartNextOperation(string when)
    {
        using var stop = new CancellationTokenSource();
        int changes = 0;
        if (when == "before") stop.Cancel();
        var result = FirstRunRunner.Run(BuildFullPlan(), new FirstRunOps
        {
            CreateRestorePoint = () => { changes++; return true; },
            IsTweakApplied = _ => { if (when == "probe") stop.Cancel(); return false; },
            ApplyTweak = _ => changes++,
            InstallApp = _ => { changes++; if (when == "app") stop.Cancel(); return (true, null); },
            FindDriverUpdates = () => { stop.Cancel(); return (new[] { new DriverUpdate { Id = "drv" } }, null); },
            InstallDrivers = _ => { changes++; return (1, false, null); },
            InstallWindowsUpdates = _ => { changes++; return (1, false, null); }
        }, stop: stop.Token);
        Assert.True(result.Stopped);
        Assert.Equal(when switch { "before" => 0, "probe" => 1, "app" => 5, _ => 7 }, changes);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void CancelUpdateStage_OnlyCountsCompletedActions(bool cancelDrivers, bool hasStopReport)
    {
        using var stop = new CancellationTokenSource();
        var plan = FirstRunPlan.Build([], [], [], [], [], false, true, false, true);
        var queue = new Dictionary<int, FirstRunQueueState>();
        var stages = new Dictionary<string, FirstRunStageState>();

        (int, bool, string) CancelInstall()
        {
            stop.Cancel();
            if (hasStopReport) UpdateStop.CheckResult("STOP:0:0", stop.Token);
            throw new OperationCanceledException(stop.Token);
        }

        var result = FirstRunRunner.Run(plan, new FirstRunOps
        {
            FindDriverUpdates = () => (new[] { new DriverUpdate { Id = "drv" } }, null),
            InstallDrivers = _ => cancelDrivers ? CancelInstall() : (1, true, null),
            InstallWindowsUpdates = _ => CancelInstall()
        }, new FirstRunCallbacks
        {
            OnStage = (id, state, _) => stages[id] = state,
            OnQueue = (index, state, _) => queue[index] = state
        }, stop: stop.Token);

        Assert.True(result.Stopped);
        Assert.Equal(cancelDrivers ? 0 : 1, result.CompletedActions);
        Assert.Equal(cancelDrivers ? 0 : 1, result.DriversInstalled);
        Assert.Equal(!cancelDrivers, result.NeedsReboot);
        Assert.Equal(0, result.WindowsUpdatesInstalled);
        Assert.Empty(result.Errors);
        Assert.DoesNotContain(result.DoneLines, line => line.Contains("новых нет"));
        Assert.Equal(cancelDrivers ? FirstRunQueueState.Cancelled : FirstRunQueueState.Done, queue[0]);
        Assert.Equal(FirstRunQueueState.Cancelled, queue[1]);
        Assert.Equal(FirstRunStageState.Stopped, stages[cancelDrivers ? "drv" : "wu"]);
        if (cancelDrivers) Assert.DoesNotContain("wu", stages.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StopBetweenUpdates_PreservesInstalledCountAndRestartFlag(bool drivers)
    {
        using var stop = new CancellationTokenSource();
        var plan = FirstRunPlan.Build([], [], [], [], [], false, drivers, false, !drivers);
        (int, bool, string) StopAfterFirst()
        {
            stop.Cancel();
            UpdateStop.CheckResult("TOTAL:3\r\nDONE:1|3\r\nSTOP:1:1\r\n", stop.Token);
            throw new InvalidOperationException("Unexpected continuation");
        }
        var ops = new FirstRunOps
        {
            FindDriverUpdates = () => (new[] { new DriverUpdate { Id = "drv" } }, null),
            InstallDrivers = _ => StopAfterFirst(),
            InstallWindowsUpdates = _ => StopAfterFirst()
        };
        var result = FirstRunRunner.Run(plan, ops, stop: stop.Token);
        Assert.True(result.Stopped);
        Assert.True(result.NeedsReboot);
        Assert.Equal(drivers ? 1 : 0, result.DriversInstalled);
        Assert.Equal(drivers ? 0 : 1, result.WindowsUpdatesInstalled);
        Assert.Equal(0, result.CompletedActions);
        Assert.Empty(result.Errors);
        Assert.Equal(drivers ? "До остановки установлено драйверов: 1" : "До остановки установлено обновлений Windows: 1",
            Assert.Single(result.DoneLines));
    }

    [Fact]
    public void StopSignalHonorsOnlyExplicitCancellation()
    {
        UpdateStop.CheckResult("STOP:1:1", CancellationToken.None);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        UpdateStop.CheckResult("RES:1:1", stop.Token);
        Assert.Throws<OperationCanceledException>(() => { using var signal = new UpdateStop(stop.Token); });
        Assert.Throws<OperationCanceledException>(() => Apps.Install(null, stop.Token));
    }

    [Fact]
    public void StopDuringLastTweakKeepsBackupWithoutStartingNewQueries()
    {
        using var stop = new CancellationTokenSource();
        var trace = new List<string>();
        var plan = FirstRunPlan.Build([], [], [MakeTweak("widgets")], [], [], false, false, false, false);
        var result = FirstRunRunner.Run(plan, new FirstRunOps
        {
            ApplyTweak = _ => stop.Cancel(),
            SaveBackup = () => trace.Add("backup"),
            InvalidateAppx = () => trace.Add("invalidate"),
            RefreshAppx = _ => trace.Add("refresh")
        }, stop: stop.Token);
        Assert.True(result.Stopped);
        Assert.Equal(1, result.LookOk);
        Assert.Equal(new[] { "backup", "invalidate" }, trace);
    }

    [Fact]
    public void StopDuringWingetSetupPreventsAllPackagesAndReadinessChecks()
    {
        using var stop = new CancellationTokenSource();
        var plan = FirstRunPlan.Build([], [], [], [MakeApp("Runtime")], [MakeApp("App")], false, false, false, false);
        int probes = 0;
        var result = FirstRunRunner.Run(plan, new FirstRunOps
        {
            WingetAvailable = () => { probes++; return false; },
            InstallWinget = () => { stop.Cancel(); return (true, null); },
            ResetWinget = () => Assert.Fail("Unexpected restart"),
            InstallApp = _ => throw new InvalidOperationException()
        }, stop: stop.Token);
        Assert.True(result.Stopped);
        Assert.Equal(1, probes);
        Assert.Empty(result.Errors);
        Assert.Equal(0, result.RuntimesOk + result.RuntimesFailed + result.AppsOk + result.AppsFailed);
    }
}
