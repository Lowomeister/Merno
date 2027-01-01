// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Text.Json;

namespace Merno.Core;

/// <summary>Файл переноса настроек на другой компьютер (.merno).</summary>
public class TransferData
{
    public int version { get; set; } = 1;
    public string app { get; set; } = "Merno";
    public string appVersion { get; set; } = App.Version;
    public DateTime date { get; set; } = DateTime.Now;
    public List<string> appliedTweaks { get; set; } = new();
    public List<string> installedCatalogApps { get; set; } = new();
    /// <summary>Скрытые пункты контекстного меню: «Название|Где».</summary>
    public List<string> hiddenContextMenu { get; set; } = new();
}

internal sealed record TransferPlan(List<Tweak> Tweaks, List<AppItem> Programs, List<MenuItemInfo> Menu)
{
    internal IEnumerable<string> Actions =>
        Tweaks.Select(t => $"Применить — {t.Name}")
            .Concat(Programs.Select(a => $"Установить — {a.name}"))
            .Concat(Menu.Select(i => $"Скрыть — {i.Name} ({i.Where})"));
}

public static class Transfer
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, AllowDuplicateProperties = false, PropertyNameCaseInsensitive = true };
    public const string Filter = "Перенос Merno (*.merno)|*.merno|Все файлы (*.*)|*.*";

    public static string MenuKey(MenuItemInfo it) => (it.Name ?? "") + "|" + (it.Where ?? "");

    /// <summary>Собирает текущее состояние. Долго (реестр, winget-каталог, меню) — вызывать не из UI-потока.</summary>
    public static TransferData Collect(Ctx c, IEnumerable<Tweak> tweaks)
    {
        var d = new TransferData();
        // рискованные и необратимые настройки (удаление приложений, отключение защиты) на другой ПК не переносим
        foreach (var t in tweaks.Where(t => t.Risk < 2 && t.CanRevert && t.Confirm == null))
            try { if (t.Applicable(c.S) && t.IsApplied(c)) d.appliedTweaks.Add(t.Id); }
            catch (Exception ex) { Log.Warn($"Перенос, проверка {t.Id}: {ex.GetType().Name}"); }
        try
        {
            var apps = Apps.Load().Where(a => a.tab == null && !Apps.IsYandex(a.name)).ToList();
            var inst = Apps.Installed(apps);
            d.installedCatalogApps.AddRange(apps.Where(a => inst.Contains(a.name)).Select(a => a.name));
        }
        catch (Exception ex) { Log.Warn("Перенос: список программ не собран: " + ex.GetType().Name); throw; }
        try { d.hiddenContextMenu.AddRange(ShellMenu.Scan().Where(i => i.Hidden).Select(MenuKey).Distinct()); }
        catch (Exception ex) { Log.Warn("Перенос: меню не сохранено: " + ex.GetType().Name); throw; }
        return d;
    }

    public static void Save(string file, TransferData d) =>
        File.WriteAllText(file, JsonSerializer.Serialize(d, JsonOptions));

    public static TransferData Load(string file) => Parse(File.ReadAllText(file));

    internal static TransferData Parse(string json)
    {
        var d = JsonSerializer.Deserialize<TransferData>(json, JsonOptions);
        if (d == null || d.app != "Merno" || d.version != 1)
            throw new InvalidDataException("Неизвестный формат переноса Merno");
        d.appliedTweaks ??= new();
        d.installedCatalogApps ??= new();
        d.hiddenContextMenu ??= new();
        d.appliedTweaks.RemoveAll(string.IsNullOrWhiteSpace);
        d.installedCatalogApps.RemoveAll(string.IsNullOrWhiteSpace);
        d.hiddenContextMenu.RemoveAll(string.IsNullOrWhiteSpace);
        return d;
    }

    internal static TransferPlan Plan(TransferData data, Ctx context, IEnumerable<Tweak> catalog,
        IEnumerable<AppItem> programs, Func<IEnumerable<AppItem>, HashSet<string>> installed,
        Func<IEnumerable<MenuItemInfo>> scanMenu)
    {
        var ids = data.appliedTweaks.ToHashSet(StringComparer.Ordinal);
        var tweaks = catalog.Where(t => ids.Contains(t.Id) && t.Risk < 2 && t.CanRevert && t.Confirm == null
            && t.Applicable(context.S) && !t.IsApplied(context)).ToList();
        var names = data.installedCatalogApps.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var apps = programs.Where(a => a.tab == null && names.Contains(a.name) && !string.IsNullOrWhiteSpace(a.winget)
            && !Apps.IsYandex(a.name) && !Apps.IsYandex(a.winget) && Apps.Fits(a, context.S!))
            .DistinctBy(a => a.winget, StringComparer.OrdinalIgnoreCase).ToList();
        if (apps.Count > 0)
        {
            var existing = installed(apps);
            apps.RemoveAll(a => existing.Contains(a.name));
        }
        var keys = data.hiddenContextMenu.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var menu = keys.Count == 0 ? new List<MenuItemInfo>()
            : scanMenu().Where(i => !i.Hidden && keys.Contains(MenuKey(i))).ToList();
        return new(tweaks, apps, menu);
    }

    internal static (List<Tweak> Tweaks, int SkippedRiskyOrIrreversible) SelectImportTweaks(
        TransferData data,
        IEnumerable<Tweak> catalogTweaks,
        SysInfo? sysInfo)
    {
        var ids = (data.appliedTweaks ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
        var all = catalogTweaks.ToList();
        var tweaks = all.Where(t => ids.Contains(t.Id) && t.Risk < 2 && t.CanRevert && t.Confirm == null && t.Applicable(sysInfo)).ToList();
        int skipped = all.Count(t => ids.Contains(t.Id) && (t.Risk >= 2 || !t.CanRevert || t.Confirm != null));
        return (tweaks, skipped);
    }

    internal static TransferRunResult RunImport(
        IReadOnlyList<Tweak> tweaks,
        IReadOnlyList<AppItem> apps,
        IReadOnlySet<string> menuKeys,
        TransferRunOps ops,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tweaks);
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(menuKeys);
        ArgumentNullException.ThrowIfNull(ops);

        int qTw = tweaks.Count > 0 ? 0 : -1;
        int qApps = tweaks.Count > 0 ? 1 : 0;
        int qMenu = menuKeys.Count > 0 ? qApps + apps.Count : -1;

        int plannedActions = tweaks.Count + apps.Count + (menuKeys.Count > 0 ? 1 : 0);
        int tweaksApplied = 0, tweaksSkipped = 0, tweaksFailed = 0;
        var appsInstalled = new List<string>();
        var appsSkipped = new List<string>();
        var appsFailed = new List<string>();
        int menuHidden = 0, menuFailed = 0;
        bool menuRan = false;
        bool noWinget = false;
        bool stopped = false;

        ops.LogHead("Перенос с другого компьютера");

        if (tweaks.Count > 0)
        {
            if (ct.IsCancellationRequested)
            {
                stopped = true;
            }
            else
            {
                ops.OnQueue?.Invoke(qTw, FirstRunQueueState.Now, "");
                bool tweaksStopped = false;
                using (ops.BeginBackupSession())
                {
                    try
                    {
                        foreach (var t in tweaks)
                        {
                            if (ct.IsCancellationRequested)
                            {
                                stopped = true;
                                tweaksStopped = true;
                                break;
                            }
                            ops.OnStep?.Invoke(t.Name);
                            try
                            {
                                if (ops.IsTweakApplied(t))
                                {
                                    tweaksSkipped++;
                                }
                                else
                                {
                                    ops.ApplyTweak(t);
                                    ops.LogOk(t.Name);
                                    tweaksApplied++;
                                }
                            }
                            catch (Exception ex)
                            {
                                tweaksFailed++;
                                ops.LogWarn($"{t.Id}: {ex.GetType().Name}");
                            }
                        }
                    }
                    finally
                    {
                        ops.SaveBackup();
                        ops.RefreshAppx();
                    }
                }

                if (tweaksStopped)
                {
                    string detail = FirstRunResult.FormatStoppedSummary(tweaksApplied, tweaks.Count);
                    ops.OnQueue?.Invoke(qTw, FirstRunQueueState.Stopped, detail);
                }
                else
                {
                    ops.OnQueue?.Invoke(qTw, tweaksFailed == 0 ? FirstRunQueueState.Done : FirstRunQueueState.Fail, "");
                }
            }
        }

        if (!stopped && apps.Count > 0)
        {
            if (ct.IsCancellationRequested)
            {
                stopped = true;
            }
            else
            {
                noWinget = !ops.WingetAvailable();
                var inst = noWinget ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : ops.InstalledApps(apps);
                for (int ai = 0; ai < apps.Count; ai++)
                {
                    if (ct.IsCancellationRequested)
                    {
                        stopped = true;
                        break;
                    }
                    var a = apps[ai];
                    ops.OnStep?.Invoke("Устанавливаю " + a.name);
                    ops.OnQueue?.Invoke(qApps + ai, FirstRunQueueState.Now, "");
                    if (noWinget)
                    {
                        appsFailed.Add(a.name);
                        ops.OnQueue?.Invoke(qApps + ai, FirstRunQueueState.Fail, "Нет установщика программ");
                        continue;
                    }
                    if (inst.Contains(a.name))
                    {
                        appsSkipped.Add(a.name);
                        ops.OnQueue?.Invoke(qApps + ai, FirstRunQueueState.Done, "уже стоит");
                        continue;
                    }
                    try
                    {
                        var (ok, m) = ops.InstallApp(a);
                        (ok ? appsInstalled : appsFailed).Add(a.name);
                        ops.OnQueue?.Invoke(qApps + ai, ok ? FirstRunQueueState.Done : FirstRunQueueState.Fail, ok ? "" : (m ?? ""));
                    }
                    catch (Exception ex)
                    {
                        appsFailed.Add(a.name);
                        ops.LogWarn($"{a.name}: {ex.GetType().Name}");
                        ops.OnQueue?.Invoke(qApps + ai, FirstRunQueueState.Fail, ops.FormatError(ex, "Не получилось установить"));
                    }
                }
            }
        }

        if (!stopped && menuKeys.Count > 0)
        {
            if (ct.IsCancellationRequested)
            {
                stopped = true;
            }
            else
            {
                ops.OnStep?.Invoke("Скрываю отмеченные пункты меню…");
                ops.OnQueue?.Invoke(qMenu, FirstRunQueueState.Now, "");
                bool menuStopped = false;
                try
                {
                    foreach (var it in ops.ScanMenu().Where(i => !i.Hidden && menuKeys.Contains(MenuKey(i))))
                    {
                        if (ct.IsCancellationRequested)
                        {
                            stopped = true;
                            menuStopped = true;
                            break;
                        }
                        try
                        {
                            var (ok, _) = ops.SetMenuHidden(it, true);
                            if (ok) menuHidden++; else menuFailed++;
                        }
                        catch (Exception ex)
                        {
                            menuFailed++;
                            ops.LogWarn($"Меню «{it.Name}»: {ex.GetType().Name}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    menuFailed++;
                    ops.LogWarn("Контекстное меню: " + ex.GetType().Name);
                }
                finally
                {
                    if (menuHidden > 0) ops.RestartExplorer();
                }

                if (menuStopped)
                {
                    ops.OnQueue?.Invoke(qMenu, FirstRunQueueState.Stopped, "Остановлено");
                }
                else
                {
                    menuRan = true;
                    ops.OnQueue?.Invoke(qMenu, menuFailed == 0 ? FirstRunQueueState.Done : FirstRunQueueState.Fail, "");
                }
            }
        }

        int completedActions =
            tweaksApplied
            + appsInstalled.Count
            + (menuRan && menuFailed == 0 ? 1 : 0);

        bool needsReboot = tweaksApplied > 0;
        string summaryMessage = stopped
            ? FirstRunResult.FormatStoppedSummary(completedActions, plannedActions)
            : (tweaksFailed > 0 || appsFailed.Count > 0 || menuFailed > 0)
                ? "Перенос завершён с замечаниями"
                : "Перенос завершён";

        ops.LogHead(stopped ? summaryMessage : "Готово");

        return new TransferRunResult(
            tweaksApplied,
            tweaksSkipped,
            tweaksFailed,
            appsInstalled,
            appsSkipped,
            appsFailed,
            menuHidden,
            menuFailed,
            noWinget,
            stopped,
            completedActions,
            plannedActions,
            needsReboot,
            summaryMessage);
    }
}

internal sealed class TransferRunOps
{
    private sealed class NoOpDisposable : IDisposable
    {
        public static readonly NoOpDisposable Instance = new();
        public void Dispose() { }
    }

    public Func<IDisposable> BeginBackupSession { get; set; } = () => NoOpDisposable.Instance;
    public Action SaveBackup { get; set; } = () => { };
    public Action RefreshAppx { get; set; } = () => { };
    public Func<Tweak, bool> IsTweakApplied { get; set; } = _ => false;
    public Action<Tweak> ApplyTweak { get; set; } = _ => { };
    public Func<bool> WingetAvailable { get; set; } = () => true;
    public Func<IEnumerable<AppItem>, HashSet<string>> InstalledApps { get; set; } = _ => new(StringComparer.OrdinalIgnoreCase);
    public Func<AppItem, (bool Ok, string? Message)> InstallApp { get; set; } = _ => (true, null);
    public Func<IReadOnlyList<MenuItemInfo>> ScanMenu { get; set; } = () => Array.Empty<MenuItemInfo>();
    public Func<MenuItemInfo, bool, (bool Ok, string? Error)> SetMenuHidden { get; set; } = (_, _) => (true, null);
    public Action RestartExplorer { get; set; } = () => { };
    public Action<string>? OnStep { get; set; }
    public Action<int, FirstRunQueueState, string>? OnQueue { get; set; }
    public Action<string> LogHead { get; set; } = _ => { };
    public Action<string> LogOk { get; set; } = _ => { };
    public Action<string> LogWarn { get; set; } = _ => { };
    public Func<Exception, string, string> FormatError { get; set; } = (ex, fallback) => string.IsNullOrWhiteSpace(ex.Message) ? fallback : ex.Message;
}

internal sealed record TransferRunResult(
    int TweaksApplied,
    int TweaksSkipped,
    int TweaksFailed,
    IReadOnlyList<string> AppsInstalled,
    IReadOnlyList<string> AppsSkipped,
    IReadOnlyList<string> AppsFailed,
    int MenuHidden,
    int MenuFailed,
    bool NoWinget,
    bool Stopped,
    int CompletedActions,
    int PlannedActions,
    bool NeedsReboot,
    string SummaryMessage);
