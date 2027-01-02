// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;

namespace Merno.Core;

public enum FirstRunStageState { Wait, Now, Done, Fail, Stopped }

public enum FirstRunQueueState { Now, Done, Fail, Wait, Stopped, Cancelled }

public sealed class FirstRunQueueLayout
{
    public IReadOnlyList<string> Items { get; }
    public int Rp { get; }
    public int Opt { get; }
    public int Look { get; }
    public int RtStart { get; }
    public int AppsStart { get; }
    public int Drv { get; }
    public int Snd { get; }
    public int Wu { get; }

    public FirstRunQueueLayout(
        IReadOnlyList<string> items,
        int rp,
        int opt,
        int look,
        int rtStart,
        int appsStart,
        int drv,
        int snd,
        int wu)
    {
        Items = items;
        Rp = rp;
        Opt = opt;
        Look = look;
        RtStart = rtStart;
        AppsStart = appsStart;
        Drv = drv;
        Snd = snd;
        Wu = wu;
    }
}

public sealed class FirstRunOps
{
    private sealed class NoOpDisposable : IDisposable
    {
        public static readonly NoOpDisposable Instance = new();
        public void Dispose() { }
    }

    public Func<bool> CreateRestorePoint { get; set; } = () => true;
    public Func<IDisposable> BeginBackupSession { get; set; } = () => NoOpDisposable.Instance;
    public Action SaveBackup { get; set; } = () => { };

    public Func<Tweak, bool> IsTweakApplied { get; set; } = _ => false;
    public Action<Tweak> ApplyTweak { get; set; } = _ => { };
    public Action InvalidateAppx { get; set; } = () => { };
    public Action<bool> RefreshAppx { get; set; } = _ => { };

    public Func<bool> WingetAvailable { get; set; } = () => true;
    public Func<(bool Ok, string? Error)> InstallWinget { get; set; } = () => (true, null);
    public Action ResetWinget { get; set; } = () => { };
    public Func<AppItem, (bool Ok, string? Message)> InstallApp { get; set; } = _ => (true, null);

    public Func<(IReadOnlyList<DriverUpdate> List, string? Error)> FindDriverUpdates { get; set; } =
        () => (Array.Empty<DriverUpdate>(), null);
    public Func<IEnumerable<string>, (int Installed, bool Reboot, string? Error)> InstallDrivers { get; set; } =
        _ => (0, false, null);

    public Func<IReadOnlyList<SoundDevice>> ListSoundDevices { get; set; } = () => Array.Empty<SoundDevice>();
    public Func<SoundDevice, bool, (bool Ok, bool Reboot, string? Error)> SetSoundEnabled { get; set; } =
        (_, _) => (true, false, null);

    public Func<Action<WinProgress>?, (int Installed, bool Reboot, string? Error)> InstallWindowsUpdates { get; set; } =
        _ => (0, false, null);

    public Func<Exception, string, string> FormatError { get; set; } =
        (ex, fallback) => string.IsNullOrWhiteSpace(ex.Message) ? fallback : ex.Message;
    public Action<string> LogHead { get; set; } = _ => { };
    public Action<string> LogWarn { get; set; } = _ => { };

    public static FirstRunOps CreateDefault(Ctx ctx, Func<Exception, string, string> formatError, CancellationToken stop = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(formatError);

        return new FirstRunOps
        {
            CreateRestorePoint = Backup.CreateRestorePoint,
            BeginBackupSession = Backup.Session,
            SaveBackup = Backup.Save,
            IsTweakApplied = t => t.IsApplied(ctx),
            ApplyTweak = t => t.Apply(ctx),
            InvalidateAppx = ctx.InvalidateAppxCache,
            RefreshAppx = force => ctx.RefreshAppx(force: force),
            WingetAvailable = Apps.WingetAvailable,
            InstallWinget = () => WingetSetup.Install(null, stop),
            ResetWinget = Apps.ResetWinget,
            InstallApp = a => Apps.Install(a, stop),
            FindDriverUpdates = () =>
            {
                var (list, err) = Drivers.FindUpdates();
                return (list, err);
            },
            InstallDrivers = ids => Drivers.Install(ids, stop),
            ListSoundDevices = () => Sound.List(),
            SetSoundEnabled = Sound.SetEnabled,
            InstallWindowsUpdates = progress => WinUpdate.InstallAll(progress, stop: stop),
            FormatError = formatError,
            LogHead = Log.Head,
            LogWarn = Log.Warn
        };
    }
}

public sealed class FirstRunCallbacks
{
    public Action<string, FirstRunStageState, string>? OnStage { get; set; }
    public Action<int, FirstRunQueueState, string>? OnQueue { get; set; }
}

public sealed class FirstRunResult
{
    public IReadOnlyList<string> DoneLines { get; }
    public IReadOnlyList<string> Errors { get; }
    public bool AppliedTweaks { get; }
    public bool NeedsReboot { get; }

    public bool RestorePointCreated { get; }
    public int OptOk { get; }
    public int LookOk { get; }
    public int RuntimesOk { get; }
    public int RuntimesFailed { get; }
    public int AppsOk { get; }
    public int AppsFailed { get; }
    public int DriversInstalled { get; }
    public bool GpuSoundMuted { get; }
    public int WindowsUpdatesInstalled { get; }
    public bool NoWinget { get; }
    public bool Stopped { get; init; }
    public int CompletedActions { get; }
    public int PlannedActions { get; }
    public int OptSkipped { get; }
    public int LookSkipped { get; }
    public string SummaryMessage { get; }

    public FirstRunResult(
        IReadOnlyList<string> doneLines,
        IReadOnlyList<string> errors,
        bool appliedTweaks,
        bool needsReboot,
        bool restorePointCreated,
        int optOk,
        int lookOk,
        int runtimesOk,
        int runtimesFailed,
        int appsOk,
        int appsFailed,
        int driversInstalled,
        bool gpuSoundMuted,
        int windowsUpdatesInstalled,
        bool noWinget)
        : this(
            doneLines,
            errors,
            appliedTweaks,
            needsReboot,
            restorePointCreated,
            optOk,
            lookOk,
            runtimesOk,
            runtimesFailed,
            appsOk,
            appsFailed,
            driversInstalled,
            gpuSoundMuted,
            windowsUpdatesInstalled,
            noWinget,
            stopped: false,
            completedActions: 0,
            plannedActions: 0,
            optSkipped: 0,
            lookSkipped: 0,
            summaryMessage: null)
    {
    }

    public FirstRunResult(
        IReadOnlyList<string> doneLines,
        IReadOnlyList<string> errors,
        bool appliedTweaks,
        bool needsReboot,
        bool restorePointCreated,
        int optOk,
        int lookOk,
        int runtimesOk,
        int runtimesFailed,
        int appsOk,
        int appsFailed,
        int driversInstalled,
        bool gpuSoundMuted,
        int windowsUpdatesInstalled,
        bool noWinget,
        bool stopped,
        int completedActions,
        int plannedActions,
        int optSkipped = 0,
        int lookSkipped = 0,
        string? summaryMessage = null)
    {
        DoneLines = doneLines;
        Errors = errors;
        AppliedTweaks = appliedTweaks;
        NeedsReboot = needsReboot;
        RestorePointCreated = restorePointCreated;
        OptOk = optOk;
        LookOk = lookOk;
        RuntimesOk = runtimesOk;
        RuntimesFailed = runtimesFailed;
        AppsOk = appsOk;
        AppsFailed = appsFailed;
        DriversInstalled = driversInstalled;
        GpuSoundMuted = gpuSoundMuted;
        WindowsUpdatesInstalled = windowsUpdatesInstalled;
        NoWinget = noWinget;
        Stopped = stopped;
        CompletedActions = completedActions;
        PlannedActions = plannedActions;
        OptSkipped = optSkipped;
        LookSkipped = lookSkipped;
        SummaryMessage = summaryMessage ?? (stopped
            ? FormatStoppedSummary(completedActions, plannedActions)
            : errors.Count > 0 ? "Настройка завершена с замечаниями" : "Настройка завершена");
    }

    public static string FormatStoppedSummary(int completedActions, int plannedActions) =>
        $"Остановлено, выполнено {completedActions} из {plannedActions}";
}

/// <summary>
/// Pure, WPF-free execution engine for the First-Run wizard (elevated in-process mode).
/// </summary>
public static class FirstRunRunner
{
    public static bool NeedsAppxRefresh(IEnumerable<Tweak> tweaks) =>
        tweaks.Any(t => t.Id is "widgets" or "xbox_bar");

    public static FirstRunQueueLayout BuildQueueLayout(FirstRunPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var items = new List<string>();
        int rp = plan.WillCreateRestorePoint ? items.Count : -1;
        if (plan.WillCreateRestorePoint) items.Add("Точка восстановления");

        int opt = plan.ModeTweaks.Count > 0 ? items.Count : -1;
        items.AddRange(plan.ModeTweaks.Select(t => t.Name));

        int look = plan.LookTweaks.Count + plan.DebloatTweaks.Count > 0 ? items.Count : -1;
        items.AddRange(plan.LookTweaks.Select(t => t.Name));
        items.AddRange(plan.DebloatTweaks.Select(t => "Удаление: " + t.Name));

        int rtStart = items.Count;
        items.AddRange(plan.Runtimes.Select(r => "Установка компонента: " + r.name));

        int appsStart = items.Count;
        items.AddRange(plan.Apps.Select(a => "Установка: " + a.name));

        int drv = plan.InstallDrivers ? items.Count : -1;
        if (plan.InstallDrivers) items.Add("Поиск и установка доступных драйверов из Windows Update");

        int snd = plan.MuteGpuSound ? items.Count : -1;
        if (plan.MuteGpuSound) items.Add("Отключение звука HDMI/DisplayPort");

        int wu = plan.InstallWindowsUpdates ? items.Count : -1;
        if (plan.InstallWindowsUpdates) items.Add("Поиск и установка обновлений Windows");

        return new FirstRunQueueLayout(items, rp, opt, look, rtStart, appsStart, drv, snd, wu);
    }

    public static (bool Ok, bool Reboot, string? Error, string StageDetail) DisableGpuSoundCore(
        IReadOnlyList<SoundDevice> all,
        Func<SoundDevice, (bool Ok, bool Reboot, string? Error)> setEnabled)
    {
        if (!all.Any(d => !d.Video && !d.Disabled && d.Present && (d.Endpoints.Count == 0 || d.Endpoints.Any(Sound.IsActiveEndpoint))))
            return (false, false, "Звук видеокарты не выключен: другого звука в компьютере нет", "Пропущено: нет другого звука");

        var videoDevices = Sound.VideoDevices(all.ToList());
        var targets = videoDevices.Where(d => !d.Disabled && d.Present).ToList();
        if (targets.Count == 0)
        {
            if (videoDevices.Any(d => d.Present && d.Disabled))
                return (true, false, null, "Звук видеокарты уже отключён");
            return (false, false, "Звуковое устройство видеокарты не найдено", "Устройство не найдено");
        }

        bool anyReboot = false;
        var failures = new List<string>();
        foreach (var d in targets)
        {
            var (ok, reboot, error) = setEnabled(d);
            anyReboot |= reboot;
            if (!ok)
                failures.Add(string.IsNullOrWhiteSpace(error) ? $"{d.Name}: не удалось отключить" : $"{d.Name}: {error}");
        }

        if (failures.Count > 0)
            return (false, anyReboot, string.Join("; ", failures), "Не удалось отключить звук видеокарты");

        string detail = anyReboot ? "Звук видеокарты отключён (нужна перезагрузка)" : "Звук видеокарты отключён";
        return (true, anyReboot, null, detail);
    }

    private static string FormatTweaksStageDetail(string prefix, int applied, int skipped, int total)
    {
        if (skipped == 0) return $"{prefix}: {applied} из {total}";
        if (applied == 0) return $"Уже применено: {skipped} из {total}";
        return $"{prefix}: {applied} из {total} (уже применено: {skipped})";
    }

    private static string FormatTweaksDoneLine(string stageName, string actionLabel, int applied, int skipped, int total)
    {
        if (skipped == 0) return $"{stageName}: {actionLabel} {applied} из {total}";
        if (applied == 0) return $"{stageName}: без новых изменений (уже применено: {skipped})";
        return $"{stageName}: {actionLabel} {applied} из {total} (уже применено: {skipped})";
    }

    public static FirstRunResult Run(
        FirstRunPlan plan,
        FirstRunOps ops,
        FirstRunCallbacks? callbacks = null,
        FirstRunQueueLayout? queueLayout = null,
        CancellationToken stop = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(ops);

        var q = queueLayout ?? BuildQueueLayout(plan);

        void SetStage(string id, FirstRunStageState state, string detail = "") =>
            callbacks?.OnStage?.Invoke(id, state, detail);

        int completed = 0;
        int? activeItem = null;
        void SetQueue(int index, FirstRunQueueState state, string note = "")
        {
            if (index < 0 || index >= q.Items.Count) return;
            activeItem = state == FirstRunQueueState.Now ? index : null;
            if (state is FirstRunQueueState.Done or FirstRunQueueState.Fail)
                completed = Math.Max(completed, index + 1);
            callbacks?.OnQueue?.Invoke(index, state, note);
        }

        bool rpOk = false;
        int optOk = 0, optSkipped = 0, optFailed = 0;
        int lookOk = 0, lookSkipped = 0, lookFailed = 0;
        int drvOk = 0, wuOk = 0;
        bool drvReboot = false, sndOk = false, sndReboot = false, wuReboot = false;
        bool optRan = false, lookRan = false, rtRan = false, appsRan = false;
        bool drvRan = false, sndRan = false, wuRan = false;
        bool stopped = false;
        var rtOk = new List<string>();
        var rtFail = new List<string>();
        var appOk = new List<string>();
        var appFail = new List<string>();
        var tFail = new List<string>();
        string? drvErr = null, sndErr = null, wuErr = null;
        bool noWinget = false;

        ops.LogHead("Мастер настройки");

        try
        {
            // 1. Restore point
            if (plan.WillCreateRestorePoint)
            {
                if (stop.IsCancellationRequested)
                {
                    stopped = true;
                }
                else
                {
                    SetStage("rp", FirstRunStageState.Now, "Создаю точку восстановления системы…");
                    SetQueue(q.Rp, FirstRunQueueState.Now);
                    rpOk = ops.CreateRestorePoint();
                    SetQueue(q.Rp, rpOk ? FirstRunQueueState.Done : FirstRunQueueState.Fail);
                    if (!rpOk)
                    {
                        SetStage("rp", FirstRunStageState.Fail, "Точка восстановления не создана");
                        throw new IOException("Точка восстановления не создана. Настройка остановлена; проверь защиту системы или сними эту галочку.");
                    }
                    SetStage("rp", FirstRunStageState.Done, "Точка восстановления создана");
                }
            }

            // 2. Optimization + 3. Look and debloat (single backup session; always saves rollback data in finally)
            if (!stopped && (plan.ModeTweaks.Count > 0 || plan.LookTweaks.Count + plan.DebloatTweaks.Count > 0))
            {
                if (stop.IsCancellationRequested)
                {
                    stopped = true;
                }
                else
                {
                    var newlyAppliedTweaks = new List<Tweak>();
                    using (ops.BeginBackupSession())
                    {
                        try
                        {
                            if (plan.ModeTweaks.Count > 0)
                            {
                                if (stop.IsCancellationRequested)
                                {
                                    stopped = true;
                                }
                                else
                                {
                                    optRan = true;
                                    bool optStopped = false;
                                    for (int i = 0; i < plan.ModeTweaks.Count; i++)
                                    {
                                        if (stop.IsCancellationRequested)
                                        {
                                            stopped = true;
                                            optStopped = true;
                                            break;
                                        }
                                        var t = plan.ModeTweaks[i];
                                        SetStage("opt", FirstRunStageState.Now, $"{t.Name} ({i + 1} из {plan.ModeTweaks.Count})…");
                                        SetQueue(q.Opt + i, FirstRunQueueState.Now);
                                        try
                                        {
                                            bool alreadyApplied = ops.IsTweakApplied(t);
                                            if (stop.IsCancellationRequested)
                                            {
                                                stopped = true;
                                                optStopped = true;
                                                break;
                                            }
                                            if (alreadyApplied)
                                            {
                                                optSkipped++;
                                                SetQueue(q.Opt + i, FirstRunQueueState.Done, "Уже применено");
                                            }
                                            else
                                            {
                                                ops.ApplyTweak(t);
                                                optOk++;
                                                newlyAppliedTweaks.Add(t);
                                                SetQueue(q.Opt + i, FirstRunQueueState.Done);
                                            }
                                        }
                                        catch (OperationCanceledException) when (stop.IsCancellationRequested)
                                        {
                                            stopped = true;
                                            optStopped = true;
                                            break;
                                        }
                                        catch (Exception ex)
                                        {
                                            optFailed++;
                                            string reason = ops.FormatError(ex, "не получилось");
                                            tFail.Add($"{t.Name}: {reason}");
                                            ops.LogWarn($"{t.Id}: {ex.GetType().Name}");
                                            SetQueue(q.Opt + i, FirstRunQueueState.Fail, reason);
                                        }
                                    }

                                    if (optStopped)
                                    {
                                        string detail = FirstRunResult.FormatStoppedSummary(optOk, plan.ModeTweaks.Count);
                                        SetStage("opt", FirstRunStageState.Stopped, detail);
                                    }
                                    else
                                    {
                                        bool okAll = optFailed == 0;
                                        string detail = FormatTweaksStageDetail("Применено настроек", optOk, optSkipped, plan.ModeTweaks.Count);
                                        SetStage("opt", okAll ? FirstRunStageState.Done : FirstRunStageState.Fail, detail);
                                    }
                                }
                            }

                            if (!stopped && plan.LookTweaks.Count + plan.DebloatTweaks.Count > 0)
                            {
                                if (stop.IsCancellationRequested)
                                {
                                    stopped = true;
                                }
                                else
                                {
                                    lookRan = true;
                                    var subList = plan.LookTweaks.Concat(plan.DebloatTweaks).ToList();
                                    bool lookStopped = false;
                                    for (int i = 0; i < subList.Count; i++)
                                    {
                                        if (stop.IsCancellationRequested)
                                        {
                                            stopped = true;
                                            lookStopped = true;
                                            break;
                                        }
                                        var t = subList[i];
                                        SetStage("look", FirstRunStageState.Now, $"{t.Name} ({i + 1} из {subList.Count})…");
                                        SetQueue(q.Look + i, FirstRunQueueState.Now);
                                        try
                                        {
                                            bool alreadyApplied = ops.IsTweakApplied(t);
                                            if (stop.IsCancellationRequested)
                                            {
                                                stopped = true;
                                                lookStopped = true;
                                                break;
                                            }
                                            if (alreadyApplied)
                                            {
                                                lookSkipped++;
                                                SetQueue(q.Look + i, FirstRunQueueState.Done, "Уже применено");
                                            }
                                            else
                                            {
                                                ops.ApplyTweak(t);
                                                lookOk++;
                                                newlyAppliedTweaks.Add(t);
                                                SetQueue(q.Look + i, FirstRunQueueState.Done);
                                            }
                                        }
                                        catch (OperationCanceledException) when (stop.IsCancellationRequested)
                                        {
                                            stopped = true;
                                            lookStopped = true;
                                            break;
                                        }
                                        catch (Exception ex)
                                        {
                                            lookFailed++;
                                            string reason = ops.FormatError(ex, "не получилось");
                                            tFail.Add($"{t.Name}: {reason}");
                                            ops.LogWarn($"{t.Id}: {ex.GetType().Name}");
                                            SetQueue(q.Look + i, FirstRunQueueState.Fail, reason);
                                        }
                                    }

                                    if (lookStopped)
                                    {
                                        string detail = FirstRunResult.FormatStoppedSummary(lookOk, subList.Count);
                                        SetStage("look", FirstRunStageState.Stopped, detail);
                                    }
                                    else
                                    {
                                        bool okAll = lookFailed == 0;
                                        string detail = FormatTweaksStageDetail("Выполнено", lookOk, lookSkipped, subList.Count);
                                        SetStage("look", okAll ? FirstRunStageState.Done : FirstRunStageState.Fail, detail);
                                    }
                                }
                            }
                        }
                        finally
                        {
                            // После остановки не запускаем новый опрос PowerShell. При следующем
                            // обращении к сведениям о пакетах нельзя использовать прежний снимок.
                            try { ops.SaveBackup(); }
                            finally
                            {
                                if (stop.IsCancellationRequested || NeedsAppxRefresh(newlyAppliedTweaks))
                                    ops.InvalidateAppx();
                            }
                        }
                    }

                    if (!stopped && !stop.IsCancellationRequested)
                        ops.RefreshAppx(newlyAppliedTweaks.Count > 0 && NeedsAppxRefresh(newlyAppliedTweaks));
                    else if (stop.IsCancellationRequested)
                        stopped = true;
                }
            }

            // Prepare winget once for runtimes and apps
            if (!stopped && plan.Runtimes.Count + plan.Apps.Count > 0)
            {
                if (stop.IsCancellationRequested)
                {
                    stopped = true;
                }
                else
                {
                    noWinget = !ops.WingetAvailable();
                    if (noWinget)
                    {
                        if (stop.IsCancellationRequested)
                        {
                            stopped = true;
                        }
                        else
                        {
                            string stId = plan.Runtimes.Count > 0 ? "rt" : "apps";
                            SetStage(stId, FirstRunStageState.Now, "Готовлю установщик программ…");
                            var (wOk, wErr) = ops.InstallWinget();
                            if (stop.IsCancellationRequested)
                            {
                                stopped = true;
                            }
                            else if (wOk)
                            {
                                ops.ResetWinget();
                                if (stop.IsCancellationRequested)
                                    stopped = true;
                                else
                                    noWinget = !ops.WingetAvailable();
                            }
                            else
                            {
                                ops.LogWarn("Установщик программ: " + wErr);
                            }
                        }
                    }
                }
            }

            // 4. Base runtimes
            if (!stopped && plan.Runtimes.Count > 0)
            {
                if (stop.IsCancellationRequested)
                {
                    stopped = true;
                }
                else
                {
                    rtRan = true;
                    bool rtStopped = false;
                    for (int ri = 0; ri < plan.Runtimes.Count; ri++)
                    {
                        if (stop.IsCancellationRequested)
                        {
                            stopped = true;
                            rtStopped = true;
                            break;
                        }
                        var r = plan.Runtimes[ri];
                        SetStage("rt", FirstRunStageState.Now, $"Устанавливаю {r.name} ({ri + 1} из {plan.Runtimes.Count})…");
                        SetQueue(q.RtStart + ri, FirstRunQueueState.Now);
                        if (noWinget)
                        {
                            rtFail.Add(r.name);
                            SetQueue(q.RtStart + ri, FirstRunQueueState.Fail, "Нет установщика программ");
                        }
                        else
                        {
                            try
                            {
                                var (ok, msg) = ops.InstallApp(r);
                                (ok ? rtOk : rtFail).Add(r.name);
                                SetQueue(q.RtStart + ri, ok ? FirstRunQueueState.Done : FirstRunQueueState.Fail, ok ? "" : (msg ?? ""));
                            }
                            catch (OperationCanceledException) when (stop.IsCancellationRequested)
                            {
                                stopped = true;
                                rtStopped = true;
                                break;
                            }
                            catch (Exception ex)
                            {
                                rtFail.Add(r.name);
                                ops.LogWarn($"Установка компонента: {ex.GetType().Name}");
                                SetQueue(q.RtStart + ri, FirstRunQueueState.Fail, ops.FormatError(ex, "Не получилось"));
                            }
                        }
                    }

                    if (rtStopped)
                        SetStage("rt", FirstRunStageState.Stopped, $"Остановлено, установлено {rtOk.Count} из {plan.Runtimes.Count}");
                    else
                        SetStage("rt", rtFail.Count == 0 ? FirstRunStageState.Done : FirstRunStageState.Fail, $"Установлено компонентов: {rtOk.Count} из {plan.Runtimes.Count}");
                }
            }

            // 5. Apps
            if (!stopped && plan.Apps.Count > 0)
            {
                if (stop.IsCancellationRequested)
                {
                    stopped = true;
                }
                else
                {
                    appsRan = true;
                    bool appsStopped = false;
                    for (int ai = 0; ai < plan.Apps.Count; ai++)
                    {
                        if (stop.IsCancellationRequested)
                        {
                            stopped = true;
                            appsStopped = true;
                            break;
                        }
                        var a = plan.Apps[ai];
                        SetStage("apps", FirstRunStageState.Now, $"Устанавливаю {a.name} ({ai + 1} из {plan.Apps.Count})…");
                        SetQueue(q.AppsStart + ai, FirstRunQueueState.Now);
                        if (noWinget)
                        {
                            appFail.Add(a.name);
                            SetQueue(q.AppsStart + ai, FirstRunQueueState.Fail, "Нет установщика программ");
                        }
                        else
                        {
                            try
                            {
                                var (ok, msg) = ops.InstallApp(a);
                                (ok ? appOk : appFail).Add(a.name);
                                SetQueue(q.AppsStart + ai, ok ? FirstRunQueueState.Done : FirstRunQueueState.Fail, ok ? "" : (msg ?? ""));
                            }
                            catch (OperationCanceledException) when (stop.IsCancellationRequested)
                            {
                                stopped = true;
                                appsStopped = true;
                                break;
                            }
                            catch (Exception ex)
                            {
                                appFail.Add(a.name);
                                ops.LogWarn($"Установка программы: {ex.GetType().Name}");
                                SetQueue(q.AppsStart + ai, FirstRunQueueState.Fail, ops.FormatError(ex, "Не получилось"));
                            }
                        }
                    }

                    if (appsStopped)
                        SetStage("apps", FirstRunStageState.Stopped, $"Остановлено, установлено {appOk.Count} из {plan.Apps.Count}");
                    else
                        SetStage("apps", appFail.Count == 0 ? FirstRunStageState.Done : FirstRunStageState.Fail, $"Установлено программ: {appOk.Count} из {plan.Apps.Count}");
                }
            }

            // 6. Drivers from Windows Update
            if (!stopped && plan.InstallDrivers)
            {
                if (stop.IsCancellationRequested)
                {
                    stopped = true;
                }
                else
                {
                    SetStage("drv", FirstRunStageState.Now, "Ищу драйверы в «Обновлениях Windows»…");
                    SetQueue(q.Drv, FirstRunQueueState.Now);
                    var (ups, err) = ops.FindDriverUpdates();
                    if (err != null)
                    {
                        drvRan = true;
                        drvErr = err;
                        ops.LogWarn("Драйверы из WU: " + err);
                        SetQueue(q.Drv, FirstRunQueueState.Fail, drvErr);
                        SetStage("drv", FirstRunStageState.Fail, "Не удалось проверить драйверы");
                    }
                    else if (ups.Count > 0 && stop.IsCancellationRequested)
                    {
                        stopped = true;
                        SetStage("drv", FirstRunStageState.Stopped, "Остановлено до установки драйверов");
                    }
                    else
                    {
                        if (ups.Count > 0)
                        {
                            SetStage("drv", FirstRunStageState.Now, $"Ставлю драйверы ({ups.Count})…");
                            var r = ops.InstallDrivers(ups.Select(u => u.Id));
                            drvOk = r.Installed;
                            drvReboot = r.Reboot;
                            drvErr = r.Error;
                        }
                        drvRan = true;
                        SetQueue(q.Drv, drvErr == null ? FirstRunQueueState.Done : FirstRunQueueState.Fail, drvErr ?? "");
                        SetStage("drv", drvErr == null ? FirstRunStageState.Done : FirstRunStageState.Fail,
                            drvErr != null ? "Не удалось проверить драйверы" : drvOk > 0 ? $"Установлено драйверов: {drvOk}" : "Новых драйверов нет");
                    }
                }
            }

            // 7. GPU HDMI/DP audio (strictly after drivers)
            if (!stopped && plan.MuteGpuSound)
            {
                if (stop.IsCancellationRequested)
                {
                    stopped = true;
                }
                else
                {
                    sndRan = true;
                    SetStage("snd", FirstRunStageState.Now, "Отключаю HDMI/DisplayPort аудио видеокарты…");
                    SetQueue(q.Snd, FirstRunQueueState.Now);
                    try
                    {
                        var all = ops.ListSoundDevices();
                        stop.ThrowIfCancellationRequested();
                        var gpuRes = DisableGpuSoundCore(all, d =>
                        {
                            stop.ThrowIfCancellationRequested();
                            var res = ops.SetSoundEnabled(d, false);
                            sndReboot |= res.Reboot;
                            return res;
                        });
                        sndOk = gpuRes.Ok;
                        sndReboot = gpuRes.Reboot;
                        sndErr = gpuRes.Error;
                        if (sndOk)
                        {
                            SetStage("snd", FirstRunStageState.Done, gpuRes.StageDetail);
                            SetQueue(q.Snd, FirstRunQueueState.Done);
                        }
                        else
                        {
                            if (!string.IsNullOrEmpty(sndErr)) ops.LogWarn("Звук видеокарты: " + sndErr);
                            SetStage("snd", FirstRunStageState.Fail, gpuRes.StageDetail);
                            SetQueue(q.Snd, FirstRunQueueState.Fail, sndErr ?? "");
                        }
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested)
                    {
                        stopped = true;
                        sndRan = false;
                        SetStage("snd", FirstRunStageState.Stopped, "Остановлено");
                    }
                    catch (Exception ex)
                    {
                        sndOk = false;
                        sndErr = ops.FormatError(ex, "Не удалось отключить звук видеокарты");
                        ops.LogWarn("Звук видеокарты: " + ex.GetType().Name);
                        SetStage("snd", FirstRunStageState.Fail, "Не удалось отключить звук видеокарты");
                        SetQueue(q.Snd, FirstRunQueueState.Fail, sndErr);
                    }
                }
            }

            // 8. Windows updates (last stage)
            if (!stopped && plan.InstallWindowsUpdates)
            {
                if (stop.IsCancellationRequested)
                {
                    stopped = true;
                }
                else
                {
                    SetStage("wu", FirstRunStageState.Now, "Ищу обновления Windows…");
                    SetQueue(q.Wu, FirstRunQueueState.Now);
                    var (count, reboot, error) = ops.InstallWindowsUpdates(p =>
                    {
                        string txt = p.Stage switch
                        {
                            WinStage.Failed => $"Обновление {p.Index} из {p.Total} не установлено. {p.Note}",
                            WinStage.Done => $"Обновление {p.Index} из {p.Total} установлено",
                            WinStage.Searching => "Ищу обновления Windows…",
                            WinStage.Downloading => p.Total > 0 ? $"Скачиваю обновление {p.Index} из {p.Total}…" : "Скачиваю обновления Windows…",
                            WinStage.Installing => p.Total > 0 ? $"Устанавливаю обновление {p.Index} из {p.Total}…" : "Устанавливаю обновления Windows…",
                            _ => "Завершаю обновления Windows…"
                        };
                        if (!string.IsNullOrWhiteSpace(p.Title)) txt += " " + p.Title;
                        SetStage("wu", FirstRunStageState.Now, txt);
                    });
                    wuOk = count;
                    wuReboot = reboot;
                    wuErr = error;
                    wuRan = true;
                    SetQueue(q.Wu, wuErr == null ? FirstRunQueueState.Done : FirstRunQueueState.Fail, wuErr ?? "");
                    SetStage("wu", wuErr == null ? FirstRunStageState.Done : FirstRunStageState.Fail,
                        wuErr != null ? "Не удалось поставить обновления" : wuOk > 0 ? $"Установлено обновлений: {wuOk}" : "Новых обновлений Windows нет");
                }
            }
        }
        catch (OperationCanceledException ex) when (stop.IsCancellationRequested)
        {
            // Сохраняем подтверждённые установки, но прерванный этап целиком не засчитываем.
            var updates = ex as UpdateStoppedException;
            if (activeItem == q.Drv)
            {
                drvOk = updates?.Installed ?? 0;
                drvReboot = updates?.Reboot ?? false;
                SetStage("drv", FirstRunStageState.Stopped, "Остановлено");
            }
            else if (activeItem == q.Wu)
            {
                wuOk = updates?.Installed ?? 0;
                wuReboot = updates?.Reboot ?? false;
                SetStage("wu", FirstRunStageState.Stopped, "Остановлено");
            }
            stopped = true;
        }

        if (stopped)
        {
            for (int i = completed; i < q.Items.Count; i++)
                SetQueue(i, FirstRunQueueState.Cancelled, "Остановлено");
        }

        int plannedActions = plan.TotalActionCount;
        int completedActions =
            (rpOk ? 1 : 0)
            + optOk
            + lookOk
            + rtOk.Count
            + appOk.Count
            + (drvRan && drvErr == null ? 1 : 0)
            + (sndRan && sndOk ? 1 : 0)
            + (wuRan && wuErr == null ? 1 : 0);

        // Build summary
        var doneLines = new List<string>();
        var errors = new List<string>();

        if (plan.WillCreateRestorePoint && rpOk) doneLines.Add("Точка восстановления создана");
        if (optRan && plan.ModeTweaks.Count > 0)
            doneLines.Add(FormatTweaksDoneLine("Оптимизация", "применено настроек", optOk, optSkipped, plan.ModeTweaks.Count));
        if (lookRan && plan.LookTweaks.Count + plan.DebloatTweaks.Count > 0)
            doneLines.Add(FormatTweaksDoneLine("Внешний вид и встроенные приложения", "выполнено", lookOk, lookSkipped, plan.LookTweaks.Count + plan.DebloatTweaks.Count));
        if (rtRan && plan.Runtimes.Count > 0)
            doneLines.Add($"Базовые компоненты: установлено {rtOk.Count} из {plan.Runtimes.Count}");
        if (appsRan && plan.Apps.Count > 0)
            doneLines.Add($"Программы: установлено {appOk.Count} из {plan.Apps.Count}");
        if (drvRan && plan.InstallDrivers && drvErr == null)
            doneLines.Add(drvOk > 0 ? $"Драйверы из Windows Update: установлено {drvOk}" : "Драйверы из Windows Update: новых нет");
        if (stopped && drvOk > 0 && !drvRan)
            doneLines.Add($"До остановки установлено драйверов: {drvOk}");
        if (sndRan && plan.MuteGpuSound && sndOk)
            doneLines.Add(sndReboot ? "Звук видеокарты отключён (нужна перезагрузка)" : "Звук видеокарты отключён");
        if (wuRan && plan.InstallWindowsUpdates && wuErr == null)
            doneLines.Add(wuOk > 0 ? $"Обновления Windows: установлено {wuOk}" : "Обновления Windows: новых нет");
        if (stopped && wuOk > 0 && !wuRan)
            doneLines.Add($"До остановки установлено обновлений Windows: {wuOk}");

        if (tFail.Count > 0) errors.AddRange(tFail);
        if (noWinget && rtFail.Count + appFail.Count > 0)
            errors.Add("Не удалось настроить установщик программ. Установи «Установщик приложения» из Microsoft Store.");
        else
        {
            if (rtFail.Count > 0) errors.Add("Компоненты не встали: " + string.Join(", ", rtFail));
            if (appFail.Count > 0) errors.Add("Программы не встали: " + string.Join(", ", appFail));
        }
        if (drvErr != null) errors.Add("Драйверы: " + drvErr);
        if (sndErr != null) errors.Add(sndErr.StartsWith("Звук видеокарты", StringComparison.OrdinalIgnoreCase) ? sndErr : "Звук видеокарты: " + sndErr);
        if (wuErr != null) errors.Add("Обновления Windows: " + wuErr);

        string summaryMessage = stopped
            ? FirstRunResult.FormatStoppedSummary(completedActions, plannedActions)
            : errors.Count > 0
                ? "Настройка завершена с замечаниями"
                : "Настройка завершена";

        ops.LogHead(stopped ? summaryMessage : "Готово");

        bool appliedTweaks = optOk > 0 || lookOk > 0;
        bool needsReboot = optOk > 0 || lookOk > 0 || drvReboot || sndReboot || wuReboot;

        return new FirstRunResult(
            doneLines,
            errors,
            appliedTweaks,
            needsReboot,
            rpOk,
            optOk,
            lookOk,
            rtOk.Count,
            rtFail.Count,
            appOk.Count,
            appFail.Count,
            drvOk,
            sndOk,
            wuOk,
            noWinget,
            stopped,
            completedActions,
            plannedActions,
            optSkipped,
            lookSkipped,
            summaryMessage);
    }
}
