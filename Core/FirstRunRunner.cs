// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;

namespace Merno.Core;

public enum FirstRunStageState { Wait, Now, Done, Fail }

public enum FirstRunQueueState { Now, Done, Fail }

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

    public static FirstRunOps CreateDefault(Ctx ctx, Func<Exception, string, string> formatError)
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
            RefreshAppx = force => ctx.RefreshAppx(force: force),
            WingetAvailable = Apps.WingetAvailable,
            InstallWinget = () => WingetSetup.Install(null),
            ResetWinget = Apps.ResetWinget,
            InstallApp = a => Apps.Install(a),
            FindDriverUpdates = () =>
            {
                var (list, err) = Drivers.FindUpdates();
                return (list, err);
            },
            InstallDrivers = Drivers.Install,
            ListSoundDevices = () => Sound.List(),
            SetSoundEnabled = Sound.SetEnabled,
            InstallWindowsUpdates = progress => WinUpdate.InstallAll(progress),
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
    }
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
        if (plan.ModeTweaks.Count > 0) items.Add($"Оптимизация ({plan.ModeTweaks.Count})");

        int look = plan.LookTweaks.Count + plan.DebloatTweaks.Count > 0 ? items.Count : -1;
        if (plan.LookTweaks.Count + plan.DebloatTweaks.Count > 0) items.Add("Внешний вид и очистка");

        int rtStart = items.Count;
        items.AddRange(plan.Runtimes.Select(r => r.name));

        int appsStart = items.Count;
        items.AddRange(plan.Apps.Select(a => a.name));

        int drv = plan.InstallDrivers ? items.Count : -1;
        if (plan.InstallDrivers) items.Add("Драйверы из Windows Update");

        int snd = plan.MuteGpuSound ? items.Count : -1;
        if (plan.MuteGpuSound) items.Add("Звук видеокарты");

        int wu = plan.InstallWindowsUpdates ? items.Count : -1;
        if (plan.InstallWindowsUpdates) items.Add("Обновления Windows");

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

    public static FirstRunResult Run(
        FirstRunPlan plan,
        FirstRunOps ops,
        FirstRunCallbacks? callbacks = null,
        FirstRunQueueLayout? queueLayout = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(ops);

        var q = queueLayout ?? BuildQueueLayout(plan);

        void SetStage(string id, FirstRunStageState state, string detail = "") =>
            callbacks?.OnStage?.Invoke(id, state, detail);

        void SetQueue(int index, FirstRunQueueState state, string note = "") =>
            callbacks?.OnQueue?.Invoke(index, state, note);

        bool rpOk = false;
        int optOk = 0, lookOk = 0, drvOk = 0, wuOk = 0;
        bool drvReboot = false, sndOk = false, sndReboot = false, wuReboot = false;
        var rtOk = new List<string>();
        var rtFail = new List<string>();
        var appOk = new List<string>();
        var appFail = new List<string>();
        var tFail = new List<string>();
        string? drvErr = null, sndErr = null, wuErr = null;
        bool noWinget = false;

        ops.LogHead("Мастер настройки");

        // 1. Точка восстановления
        if (plan.WillCreateRestorePoint)
        {
            SetStage("rp", FirstRunStageState.Now, "Создаю точку восстановления системы…");
            SetQueue(q.Rp, FirstRunQueueState.Now);
            rpOk = ops.CreateRestorePoint();
            SetQueue(q.Rp, rpOk ? FirstRunQueueState.Done : FirstRunQueueState.Fail);
            if (!rpOk)
            {
                SetStage("rp", FirstRunStageState.Fail, "Точка восстановления не создана");
                throw new IOException("Точка восстановления не создана. Настройка остановлена; проверьте защиту системы или снимите эту галочку.");
            }
            SetStage("rp", FirstRunStageState.Done, "Точка восстановления создана");
        }

        // 2. Оптимизация + 3. Вид и лишнее (одна backup-сессия)
        if (plan.ModeTweaks.Count > 0 || plan.LookTweaks.Count + plan.DebloatTweaks.Count > 0)
        {
            using (ops.BeginBackupSession())
            {
                if (plan.ModeTweaks.Count > 0)
                {
                    SetQueue(q.Opt, FirstRunQueueState.Now);
                    int i = 0;
                    foreach (var t in plan.ModeTweaks)
                    {
                        i++;
                        SetStage("opt", FirstRunStageState.Now, $"{t.Name} ({i} из {plan.ModeTweaks.Count})…");
                        try
                        {
                            if (!ops.IsTweakApplied(t)) ops.ApplyTweak(t);
                            optOk++;
                        }
                        catch (Exception ex)
                        {
                            tFail.Add($"{t.Name}: {ops.FormatError(ex, "не получилось")}");
                            ops.LogWarn($"{t.Name}: {ex.Message}");
                        }
                    }
                    bool okAll = optOk == plan.ModeTweaks.Count;
                    SetStage("opt", okAll ? FirstRunStageState.Done : FirstRunStageState.Fail, $"Применено настроек: {optOk} из {plan.ModeTweaks.Count}");
                    SetQueue(q.Opt, okAll ? FirstRunQueueState.Done : FirstRunQueueState.Fail);
                }

                if (plan.LookTweaks.Count + plan.DebloatTweaks.Count > 0)
                {
                    SetQueue(q.Look, FirstRunQueueState.Now);
                    var subList = plan.LookTweaks.Concat(plan.DebloatTweaks).ToList();
                    int i = 0;
                    foreach (var t in subList)
                    {
                        i++;
                        SetStage("look", FirstRunStageState.Now, $"{t.Name} ({i} из {subList.Count})…");
                        try
                        {
                            if (!ops.IsTweakApplied(t)) ops.ApplyTweak(t);
                            lookOk++;
                        }
                        catch (Exception ex)
                        {
                            tFail.Add($"{t.Name}: {ops.FormatError(ex, "не получилось")}");
                            ops.LogWarn($"{t.Name}: {ex.Message}");
                        }
                    }
                    bool okAll = lookOk == subList.Count;
                    SetStage("look", okAll ? FirstRunStageState.Done : FirstRunStageState.Fail, $"Выполнено: {lookOk} из {subList.Count}");
                    SetQueue(q.Look, okAll ? FirstRunQueueState.Done : FirstRunQueueState.Fail);
                }

                ops.SaveBackup();
                ops.RefreshAppx(NeedsAppxRefresh(plan.AllTweaks));
            }
        }

        // Подготовка winget один раз для компонентов и программ
        if (plan.Runtimes.Count + plan.Apps.Count > 0)
        {
            noWinget = !ops.WingetAvailable();
            if (noWinget)
            {
                string stId = plan.Runtimes.Count > 0 ? "rt" : "apps";
                SetStage(stId, FirstRunStageState.Now, "Готовлю установщик программ…");
                var (wOk, wErr) = ops.InstallWinget();
                if (wOk)
                {
                    ops.ResetWinget();
                    noWinget = !ops.WingetAvailable();
                }
                else
                {
                    ops.LogWarn("Установщик программ: " + wErr);
                }
            }
        }

        // 4. Базовые компоненты
        if (plan.Runtimes.Count > 0)
        {
            for (int ri = 0; ri < plan.Runtimes.Count; ri++)
            {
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
                    catch (Exception ex)
                    {
                        rtFail.Add(r.name);
                        ops.LogWarn($"{r.name}: {ex.Message}");
                        SetQueue(q.RtStart + ri, FirstRunQueueState.Fail, ops.FormatError(ex, "Не получилось"));
                    }
                }
            }
            SetStage("rt", rtFail.Count == 0 ? FirstRunStageState.Done : FirstRunStageState.Fail, $"Установлено компонентов: {rtOk.Count} из {plan.Runtimes.Count}");
        }

        // 5. Программы
        if (plan.Apps.Count > 0)
        {
            for (int ai = 0; ai < plan.Apps.Count; ai++)
            {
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
                    catch (Exception ex)
                    {
                        appFail.Add(a.name);
                        ops.LogWarn($"{a.name}: {ex.Message}");
                        SetQueue(q.AppsStart + ai, FirstRunQueueState.Fail, ops.FormatError(ex, "Не получилось"));
                    }
                }
            }
            SetStage("apps", appFail.Count == 0 ? FirstRunStageState.Done : FirstRunStageState.Fail, $"Установлено программ: {appOk.Count} из {plan.Apps.Count}");
        }

        // 6. Драйверы из Windows Update
        if (plan.InstallDrivers)
        {
            SetStage("drv", FirstRunStageState.Now, "Ищу драйверы в «Обновлениях Windows»…");
            SetQueue(q.Drv, FirstRunQueueState.Now);
            var (ups, err) = ops.FindDriverUpdates();
            if (err != null)
            {
                drvErr = err;
                ops.LogWarn("Драйверы из WU: " + err);
            }
            else if (ups.Count > 0)
            {
                SetStage("drv", FirstRunStageState.Now, $"Ставлю драйверы ({ups.Count})…");
                var r = ops.InstallDrivers(ups.Select(u => u.Id));
                drvOk = r.Installed;
                drvReboot = r.Reboot;
                drvErr = r.Error;
            }
            SetQueue(q.Drv, drvErr == null ? FirstRunQueueState.Done : FirstRunQueueState.Fail, drvErr ?? "");
            SetStage("drv", drvErr == null ? FirstRunStageState.Done : FirstRunStageState.Fail,
                drvErr != null ? "Не удалось проверить драйверы" : drvOk > 0 ? $"Установлено драйверов: {drvOk}" : "Новых драйверов нет");
        }

        // 7. Звук видеокарты (строго после драйверов)
        if (plan.MuteGpuSound)
        {
            SetStage("snd", FirstRunStageState.Now, "Отключаю HDMI/DisplayPort аудио видеокарты…");
            SetQueue(q.Snd, FirstRunQueueState.Now);
            try
            {
                var all = ops.ListSoundDevices();
                var gpuRes = DisableGpuSoundCore(all, d => ops.SetSoundEnabled(d, false));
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
            catch (Exception ex)
            {
                sndOk = false;
                sndErr = ops.FormatError(ex, "Не удалось отключить звук видеокарты");
                ops.LogWarn("Звук видеокарты: " + ex.Message);
                SetStage("snd", FirstRunStageState.Fail, "Не удалось отключить звук видеокарты");
                SetQueue(q.Snd, FirstRunQueueState.Fail, sndErr);
            }
        }

        // 8. Обновления Windows (последним этапом)
        if (plan.InstallWindowsUpdates)
        {
            SetStage("wu", FirstRunStageState.Now, "Ищу обновления Windows…");
            SetQueue(q.Wu, FirstRunQueueState.Now);
            var (count, reboot, error) = ops.InstallWindowsUpdates(p =>
            {
                string txt = p.Stage switch
                {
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
            SetQueue(q.Wu, wuErr == null ? FirstRunQueueState.Done : FirstRunQueueState.Fail, wuErr ?? "");
            SetStage("wu", wuErr == null ? FirstRunStageState.Done : FirstRunStageState.Fail,
                wuErr != null ? "Не удалось поставить обновления" : wuOk > 0 ? $"Установлено обновлений: {wuOk}" : "Новых обновлений Windows нет");
        }

        ops.LogHead("Готово");

        // Формируем итог
        var doneLines = new List<string>();
        var errors = new List<string>();

        if (plan.WillCreateRestorePoint && rpOk) doneLines.Add("Точка восстановления создана");
        if (plan.ModeTweaks.Count > 0) doneLines.Add($"Оптимизация: применено настроек {optOk} из {plan.ModeTweaks.Count}");
        if (plan.LookTweaks.Count + plan.DebloatTweaks.Count > 0) doneLines.Add($"Внешний вид и очистка: выполнено {lookOk} из {plan.LookTweaks.Count + plan.DebloatTweaks.Count}");
        if (plan.Runtimes.Count > 0) doneLines.Add($"Базовые компоненты: установлено {rtOk.Count} из {plan.Runtimes.Count}");
        if (plan.Apps.Count > 0) doneLines.Add($"Программы: установлено {appOk.Count} из {plan.Apps.Count}");
        if (plan.InstallDrivers && drvErr == null) doneLines.Add(drvOk > 0 ? $"Драйверы из Windows Update: установлено {drvOk}" : "Драйверы из Windows Update: новых нет");
        if (plan.MuteGpuSound && sndOk) doneLines.Add(sndReboot ? "Звук видеокарты отключён (нужна перезагрузка)" : "Звук видеокарты отключён");
        if (plan.InstallWindowsUpdates && wuErr == null) doneLines.Add(wuOk > 0 ? $"Обновления Windows: установлено {wuOk}" : "Обновления Windows: новых нет");

        if (tFail.Count > 0) errors.AddRange(tFail);
        if (noWinget && plan.Runtimes.Count + plan.Apps.Count > 0)
            errors.Add("Не удалось настроить установщик программ. Установите «Установщик приложения» из Microsoft Store.");
        else
        {
            if (rtFail.Count > 0) errors.Add("Компоненты не встали: " + string.Join(", ", rtFail));
            if (appFail.Count > 0) errors.Add("Программы не встали: " + string.Join(", ", appFail));
        }
        if (drvErr != null) errors.Add("Драйверы: " + drvErr);
        if (sndErr != null) errors.Add(sndErr.StartsWith("Звук видеокарты", StringComparison.OrdinalIgnoreCase) ? sndErr : "Звук видеокарты: " + sndErr);
        if (wuErr != null) errors.Add("Обновления Windows: " + wuErr);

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
            noWinget);
    }
}
