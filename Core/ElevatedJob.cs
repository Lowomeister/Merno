// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Text.Json;

namespace Merno.Core;

/// <summary>Работа, которую неадминистративный UI передаёт повышенному helper-процессу.</summary>
public sealed class ElevatedJob
{
    public List<string> Apply { get; set; } = new();
    public List<string> Revert { get; set; } = new();
    public List<string> Clean { get; set; } = new();
    public bool RestorePoint { get; set; }
    public bool Report { get; set; }
    /// <summary>true/false — включить/выключить автозапуск Merno.</summary>
    public bool? AutostartOn { get; set; }
    /// <summary>Записи автозагрузки, которые нужно убрать (сверяются с новым списком в helper).</summary>
    public List<StartupRemoveCommand> RemoveStartup { get; set; } = new();
    /// <summary>Файл backup-*.json из папки данных Merno.</summary>
    public string? RollbackFile { get; set; }
    /// <summary>Названия программ из каталога Merno.</summary>
    public List<string> InstallApps { get; set; } = new();
    public List<string> UninstallApps { get; set; } = new();
    public bool InstallStore { get; set; }
    /// <summary>ID обновлений драйверов Windows (GUID).</summary>
    public List<string> InstallDrivers { get; set; } = new();
    /// <summary>Пакеты oemNN.inf для удаления.</summary>
    public List<string> RemoveDrivers { get; set; } = new();
    /// <summary>Установить ожидающие обновления Windows (без драйверов).</summary>
    public bool WindowsUpdates { get; set; }
    /// <summary>ID выбранных обновлений; пусто — все ожидающие.</summary>
    public List<string> WindowsUpdateIds { get; set; } = new();
    /// <summary>Найти и установить обновления драйверов из Windows Update (первый запуск).</summary>
    public bool InstallDriverUpdates { get; set; }
    /// <summary>Выключить звуковые устройства видеокарты, если остался другой звук.</summary>
    public bool MuteGpuSound { get; set; }
    /// <summary>Ключи «Название|Где» из контекстного меню для скрытия при переносе.</summary>
    public List<string> HideMenu { get; set; } = new();
    /// <summary>Включить/выключить звуковое устройство целиком.</summary>
    public List<SoundDeviceCommand> SoundDevices { get; set; } = new();
    /// <summary>Включить/выключить отдельный вход/выход устройства.</summary>
    public List<SoundPartCommand> SoundParts { get; set; } = new();
    /// <summary>Пункты меню, которые нужно скрыть/показать (ключ Название|Где).</summary>
    public List<string> HideMenuItems { get; set; } = new();
    public List<string> ShowMenuItems { get; set; } = new();
    public bool HideMenuJunk { get; set; }
    public bool? ClassicMenu { get; set; }
    public bool RestoreMenu { get; set; }
    public bool RestartExplorer { get; set; }
    /// <summary>repair, disks, netreset, safemode_on, safemode_off, restorepoint.</summary>
    public string? Tool { get; set; }
}

public sealed class SoundDeviceCommand
{
    public string? Instance { get; set; }
    public bool Enabled { get; set; }
}

public sealed class SoundPartCommand
{
    public string? Instance { get; set; }
    public string? Endpoint { get; set; }
    public bool Capture { get; set; }
    public bool Enabled { get; set; }
}

public sealed class StartupRemoveCommand
{
    public string? Kind { get; set; }
    public string? Hive { get; set; }
    public string? RunKey { get; set; }
    public string? Name { get; set; }
    public string? Command { get; set; }
    public string? TaskPath { get; set; }
}

public sealed class ElevatedResult
{
    public bool Ok { get; set; }
    public string? Message { get; set; }
    public int Applied { get; set; }
    public int Installed { get; set; }
    public int AppsInstalled { get; set; }
    public int DriversInstalled { get; set; }
    public int Removed { get; set; }
    public int StartupRemoved { get; set; }
    public int MenuChanged { get; set; }
    public bool Reboot { get; set; }
    public long Freed { get; set; }
    public string? Report { get; set; }
}

/// <summary>
/// Мини-helper для ARCH-01: запускается через UAC только на время изменения Windows.
/// Принимает только ID из каталога и файлы во временной папке; произвольные пути не выполняет.
/// </summary>
internal static class ElevatedJobRunner
{
    const string Arg = "--elevated-job";

    public static bool TryRun(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals(Arg, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        if (i + 2 >= args.Length) return true;
        string jobFile = args[i + 1], resultFile = args[i + 2];
        ElevatedResult result;
        try
        {
            if (!AllowedPath(jobFile) || !AllowedPath(resultFile) ||
                !SafeFs.IsLocalNoLinks(Path.GetDirectoryName(resultFile)!) ||
                (File.Exists(resultFile) && !SafeFs.IsLocalNoLinks(resultFile)))
                result = new() { Ok = false, Message = "Недопустимый путь задания." };
            else if (!Environment.IsPrivilegedProcess)
                result = new() { Ok = false, Message = "Задание требует прав администратора." };
            else
            {
                var job = JsonSerializer.Deserialize<ElevatedJob>(File.ReadAllText(jobFile)) ?? throw new InvalidDataException("Пустое задание.");
                job.Apply ??= new(); job.Revert ??= new(); job.Clean ??= new(); job.InstallApps ??= new(); job.UninstallApps ??= new(); job.InstallDrivers ??= new(); job.RemoveDrivers ??= new(); job.WindowsUpdateIds ??= new(); job.HideMenu ??= new(); job.SoundDevices ??= new(); job.SoundParts ??= new(); job.HideMenuItems ??= new(); job.ShowMenuItems ??= new(); job.RemoveStartup ??= new();
                result = Execute(job);
            }
        }
        catch (Exception ex) { result = new() { Ok = false, Message = ex.Message }; }
        try { File.WriteAllText(resultFile, JsonSerializer.Serialize(result)); } catch { }
        return true;
    }

    internal static bool AllowedPath(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            foreach (var root in new[]
            {
                Path.GetTempPath(),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp")
            })
            {
                string temp = Path.GetFullPath(root).TrimEnd('\\');
                if (full.StartsWith(temp + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        catch { return false; }
    }

    internal static ElevatedResult Execute(ElevatedJob job)
    {
        if (job == null) return new() { Ok = false, Message = "Пустое задание." };
        var result = new ElevatedResult { Ok = true };
        var errors = new List<string>();
        try
        {
            bool needsCtx = job.Apply.Count + job.Revert.Count + job.Clean.Count > 0 || job.Report || job.RestorePoint;
            Ctx? c = null;
            if (needsCtx)
            {
                c = new Ctx { S = SysInfo.Collect() };
                c.RefreshAppx();
            }
            if (job.RestorePoint && !Backup.CreateRestorePoint())
                return new() { Ok = false, Message = "Точка восстановления не создана. Изменения не применены." };

            if (job.AutostartOn is bool on)
            {
                try
                {
                    if (!(on ? Autostart.Enable() : Autostart.Disable())) errors.Add("Автозапуск: Windows не подтвердила изменение");
                }
                catch (Exception ex) { errors.Add("Автозапуск: " + ex.Message); }
            }

            if (job.RemoveStartup.Count > 0)
            {
                try
                {
                    var startupItems = Startup.List();
                    using var session = Backup.Session();
                    foreach (var cmd in job.RemoveStartup)
                    {
                        var it = startupItems.FirstOrDefault(x =>
                            string.Equals(x.Kind.ToString(), cmd.Kind, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(x.Name, cmd.Name, StringComparison.Ordinal) &&
                            string.Equals(x.Hive ?? "", cmd.Hive ?? "", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(x.RunKey ?? "", cmd.RunKey ?? "", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(x.TaskPath ?? "", cmd.TaskPath ?? "", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(x.Command ?? "", cmd.Command ?? "", StringComparison.Ordinal));
                        if (it == null) { errors.Add($"Автозагрузка: «{cmd.Name}» не найдена"); continue; }
                        if (!it.Removable) { errors.Add($"Автозагрузка: «{it.Title ?? it.Name}» защищена"); continue; }
                        if (Startup.Remove(it)) result.StartupRemoved++;
                        else errors.Add($"Автозагрузка: «{it.Title ?? it.Name}» — Windows не подтвердила удаление");
                    }
                    try { Backup.Save(); } catch (Exception ex) { errors.Add("Копия автозагрузки: " + ex.Message); }
                }
                catch (Exception ex) { errors.Add("Автозагрузка: " + ex.Message); }
            }

            if (!string.IsNullOrWhiteSpace(job.Tool))
            {
                try
                {
                    switch (job.Tool.ToLowerInvariant())
                    {
                        case "repair": Tools.Repair(); break;
                        case "disks": Tools.OptimizeDisks(); break;
                        case "netreset": Tools.NetReset(); break;
                        case "safemode_on": Tools.SafeMode(true); result.Reboot = true; break;
                        case "safemode_off": Tools.SafeMode(false); result.Reboot = true; break;
                        case "restorepoint":
                            if (!Backup.CreateRestorePoint()) errors.Add("Точка восстановления не создана");
                            break;
                        default: errors.Add("Неизвестный инструмент: " + job.Tool); break;
                    }
                }
                catch (Exception ex) { errors.Add("Инструмент: " + ex.Message); }
            }

            if (!string.IsNullOrWhiteSpace(job.RollbackFile))
            {
                string file = Path.GetFullPath(job.RollbackFile);
                string data = Path.GetFullPath(Log.DataDir).TrimEnd('\\');
                string name = Path.GetFileName(file);
                if (!file.StartsWith(data + "\\", StringComparison.OrdinalIgnoreCase) ||
                    !name.StartsWith("backup-", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    return new() { Ok = false, Message = "Файл отката не из папки данных Merno." };
                try { Backup.Rollback(file); }
                catch (Exception ex) { return new() { Ok = false, Message = "Откат не завершён: " + ex.Message }; }
            }

            if (job.InstallApps.Count > 0)
            {
                if (!Apps.WingetAvailable())
                {
                    var (wOk, wErr) = WingetSetup.Install(null);
                    if (wOk) { Apps.ResetWinget(); }
                    else errors.Add("Установщик программ: " + wErr);
                }
                var catalog = Apps.Load();
                foreach (var name in job.InstallApps.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var app = catalog.FirstOrDefault(a => string.Equals(a.name, name, StringComparison.OrdinalIgnoreCase) ||
                                                          string.Equals(a.winget, name, StringComparison.OrdinalIgnoreCase));
                    if (app == null) { errors.Add(name + ": нет в каталоге"); continue; }
                    try
                    {
                        var (ok, message) = Apps.Install(app);
                        if (ok) { result.Installed++; result.AppsInstalled++; } else errors.Add(app.name + ": " + message);
                    }
                    catch (Exception ex) { errors.Add(app.name + ": " + ex.Message); }
                }
            }
            if (job.InstallStore)
            {
                try { if (Apps.InstallStore()) { result.Installed++; result.AppsInstalled++; } else errors.Add("Microsoft Store не установился"); }
                catch (Exception ex) { errors.Add("Microsoft Store: " + ex.Message); }
            }
            if (job.UninstallApps.Count > 0)
            {
                var catalog = Apps.Load();
                var installed = Uninstall.List();
                foreach (var name in job.UninstallApps.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        var app = catalog.FirstOrDefault(a => string.Equals(a.name, name, StringComparison.OrdinalIgnoreCase));
                        if (app != null)
                        {
                            var (ok, message) = Apps.Uninstall(app);
                            if (ok) result.Removed++; else errors.Add(app.name + ": " + message);
                            continue;
                        }
                        var item = installed.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
                        if (item == null) { errors.Add(name + ": не найдена среди установленных"); continue; }
                        var (rok, rmessage) = Uninstall.Remove(item);
                        if (rok) result.Removed++; else errors.Add(item.Name + ": " + rmessage);
                    }
                    catch (Exception ex) { errors.Add(name + ": " + ex.Message); }
                }
            }
            foreach (var inf in job.RemoveDrivers.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var error = Drivers.Remove(new DriverInfo { Inf = inf, Device = inf });
                    if (error == null) result.Removed++; else errors.Add(inf + ": " + error);
                }
                catch (Exception ex) { errors.Add(inf + ": " + ex.Message); }
            }
            if (job.InstallDrivers.Count > 0)
            {
                try
                {
                    var (count, reboot, error) = Drivers.Install(job.InstallDrivers);
                    result.Installed += count;
                    result.DriversInstalled += count;
                    result.Reboot |= reboot;
                    if (error != null) errors.Add(error);
                }
                catch (Exception ex) { errors.Add("Драйверы: " + ex.Message); }
            }
            if (job.WindowsUpdates)
            {
                try
                {
                    var ids = job.WindowsUpdateIds.Where(x => System.Text.RegularExpressions.Regex.IsMatch(x ?? "", "^[0-9a-fA-F-]{36}$")).ToList();
                    var (count, reboot, error) = WinUpdate.InstallAll(null, ids.Count > 0 ? ids : null);
                    result.Installed += count;
                    result.Reboot |= reboot;
                    if (error != null) errors.Add("Обновления Windows: " + error);
                }
                catch (Exception ex) { errors.Add("Обновления Windows: " + ex.Message); }
            }
            if (job.InstallDriverUpdates)
            {
                try
                {
                    var (ups, err) = Drivers.FindUpdates();
                    if (err != null) errors.Add("Драйверы из «Обновлений Windows»: " + err);
                    else if (ups.Count > 0)
                    {
                        var (count, reboot, error) = Drivers.Install(ups.Select(u => u.Id));
                        result.Installed += count;
                        result.DriversInstalled += count;
                        result.Reboot |= reboot;
                        if (error != null) errors.Add("Драйверы из «Обновлений Windows»: " + error);
                    }
                }
                catch (Exception ex) { errors.Add("Драйверы из «Обновлений Windows»: " + ex.Message); }
            }
            if (job.MuteGpuSound)
            {
                try
                {
                    var sounds = Sound.List();
                    if (sounds.Any(d => !d.Video && !d.Disabled && d.Present))
                        foreach (var d in Sound.VideoDevices(sounds).Where(d => !d.Disabled && d.Present)) Sound.SetEnabled(d, false);
                    else errors.Add("Звук видеокарты не выключен: другого звука в компьютере нет");
                }
                catch (Exception ex) { errors.Add("Звук видеокарты: " + ex.Message); }
            }
            if (job.SoundDevices.Count > 0 || job.SoundParts.Count > 0)
            {
                try
                {
                    var sound = Sound.List();
                    foreach (var cmd in job.SoundDevices)
                    {
                        var d = sound.FirstOrDefault(x => string.Equals(x.Instance, cmd.Instance, StringComparison.OrdinalIgnoreCase));
                        if (d == null) { errors.Add("Звук: устройство не найдено"); continue; }
                        var (ok, reboot, error) = Sound.SetEnabled(d, cmd.Enabled);
                        result.Reboot |= reboot;
                        if (!ok) errors.Add("Звук: " + error);
                    }
                    foreach (var cmd in job.SoundParts)
                    {
                        var d = Sound.List().FirstOrDefault(x => string.Equals(x.Instance, cmd.Instance, StringComparison.OrdinalIgnoreCase));
                        var e = d?.Endpoints.FirstOrDefault(x => string.Equals(x.Id, cmd.Endpoint, StringComparison.OrdinalIgnoreCase));
                        if (d == null || e == null) { errors.Add("Звук: вход/выход не найден"); continue; }
                        var (ok, error) = Sound.SetPart(d, e, cmd.Enabled);
                        if (!ok) errors.Add("Звук: " + error);
                    }
                }
                catch (Exception ex) { errors.Add("Звук: " + ex.Message); }
            }
            if (job.HideMenu.Count > 0 || job.HideMenuItems.Count > 0 || job.ShowMenuItems.Count > 0 ||
                job.HideMenuJunk || job.RestoreMenu || job.ClassicMenu.HasValue || job.RestartExplorer)
            {
                try
                {
                    var menuItems = ShellMenu.Scan();
                    int changed = 0;
                    void Apply(IEnumerable<string> keys, bool hide)
                    {
                        foreach (var key in keys.Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            var item = menuItems.FirstOrDefault(x => string.Equals(Transfer.MenuKey(x), key, StringComparison.OrdinalIgnoreCase));
                            if (item == null || item.Hidden == hide) continue;
                            ShellMenu.SetHidden(item, hide);
                            changed++;
                        }
                    }
                    Apply(job.HideMenu, true);
                    Apply(job.HideMenuItems, true);
                    Apply(job.ShowMenuItems, false);
                    if (job.HideMenuJunk)
                        foreach (var item in menuItems.Where(x => x.Junk && !x.Hidden).ToList())
                        {
                            ShellMenu.SetHidden(item, true);
                            changed++;
                        }
                    if (job.RestoreMenu) changed += ShellMenu.RestoreAll();
                    if (job.ClassicMenu is bool classic) { ShellMenu.SetClassic(classic); changed++; }
                    if (changed > 0 || job.RestartExplorer || job.ClassicMenu.HasValue || job.RestoreMenu) ShellMenu.RestartExplorer();
                    result.MenuChanged = changed;
                }
                catch (Exception ex) { errors.Add("Контекстное меню: " + ex.Message); }
            }

            var all = Catalog.All();
            var applied = new List<Tweak>();
            if (job.Apply.Count + job.Revert.Count > 0)
            {
                using var session = Backup.Session();
                foreach (var id in job.Apply.Distinct())
                {
                    var t = all.FirstOrDefault(x => x.Id == id);
                    if (t == null) { errors.Add(id + ": неизвестная настройка"); continue; }
                    try { if (!t.IsApplied(c)) { t.Apply(c!); applied.Add(t); } }
                    catch (Exception ex) { errors.Add(t.Name + ": " + ex.Message); }
                }
                foreach (var id in job.Revert.Distinct())
                {
                    var t = all.FirstOrDefault(x => x.Id == id);
                    if (t == null) { errors.Add(id + ": неизвестная настройка"); continue; }
                    var (ok, message) = Backup.RevertTweak(t, c!);
                    if (!ok) errors.Add(t.Name + ": " + message);
                }
                Backup.Save();
            }

            foreach (var id in job.Clean.Distinct())
            {
                var target = Cleaner.Targets().FirstOrDefault(x => x.Id == id);
                if (target == null) { errors.Add(id + ": неизвестный пункт очистки"); continue; }
                try { result.Freed += Cleaner.Clean(target); }
                catch (Exception ex) { errors.Add(target.Name + ": " + ex.Message); }
            }

            result.Applied = applied.Count;
            if (job.Report && c != null) result.Report = Report.Write(c.S!, applied, result.Freed);
            if (errors.Count > 0) result.Message = string.Join("; ", errors.Take(6));
            return result;
        }
        catch (Exception ex) { return new() { Ok = false, Message = ex.Message }; }
    }
}
