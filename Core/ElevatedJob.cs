// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Merno.Core;

/// <summary>Работа, которую неадминистративный UI передаёт повышенному helper-процессу.</summary>
public sealed class ElevatedJob
{
    public List<string> Apply { get; set; } = new();
    public List<string> Revert { get; set; } = new();
    public List<string> Clean { get; set; } = new();
    public bool RestorePoint { get; set; }
    public bool SkipRestorePoint { get; set; }
    public bool Report { get; set; }
    /// <summary>true/false — включить/выключить автозапуск Merno.</summary>
    public bool? AutostartOn { get; set; }
    /// <summary>Записи автозагрузки, которые нужно убрать (сверяются с новым списком в helper).</summary>
    public List<StartupRemoveCommand> RemoveStartup { get; set; } = new();
    /// <summary>Startup items to enable/disable (validated against a fresh Startup.List() in helper).</summary>
    public List<StartupToggleCommand> ToggleStartup { get; set; } = new();
    /// <summary>Файл backup-*.json из папки данных Merno.</summary>
    public string? RollbackFile { get; set; }
    /// <summary>Названия программ из каталога Merno.</summary>
    public List<string> InstallApps { get; set; } = new();
    /// <summary>ID пакетов winget, найденных через поиск (только проверенный формат Publisher.Package, без Яндекса).</summary>
    public List<string> InstallWingetIds { get; set; } = new();
    public List<string> UninstallApps { get; set; } = new();
    /// <summary>Перед удалением закрыть запущенные процессы удаляемых программ. Закрывает повышенный helper-процесс:
    /// без прав администратора часть процессов (запущенных от администратора) закрыть нельзя.</summary>
    public bool CloseAppsBeforeUninstall { get; set; }
    /// <summary>Appx package names (BuiltinApp.Pkgs) to remove via Uninstall.Remove after matching against Uninstall.List().</summary>
    public List<string> UninstallAppxPackages { get; set; } = new();
    public bool InstallStore { get; set; }
    /// <summary>ID обновлений драйверов Windows (GUID).</summary>
    public List<string> InstallDrivers { get; set; } = new();
    /// <summary>Пакеты oemNN.inf для удаления.</summary>
    public List<string> RemoveDrivers { get; set; } = new();
    /// <summary>oemNN.inf packages to export/backup into ExportDriversDir before deletion.</summary>
    public List<string> ExportDrivers { get; set; } = new();
    /// <summary>Validated local target folder for ExportDrivers (no symlinks, junctions, or traversal).</summary>
    public string? ExportDriversDir { get; set; }
    /// <summary>Установить ожидающие обновления Windows (без драйверов).</summary>
    public bool WindowsUpdates { get; set; }
    /// <summary>Selected update GUIDs; null means install all pending updates, non-null empty/invalid is an error.</summary>
    public List<string>? WindowsUpdateIds { get; set; }
    /// <summary>Validated Windows Update GUID to hide or unhide via WUA COM IUpdate.IsHidden.</summary>
    public WinUpdateHiddenCommand? SetWinUpdateHidden { get; set; }
    /// <summary>Validated KB identifier (e.g. KB5048667) to uninstall via wusa.exe /uninstall /kb:&lt;digits&gt; /quiet /norestart.</summary>
    public string? UninstallKb { get; set; }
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
    /// <summary>Bitmask of MemoryCleanAreas to clean via Windows Native API.</summary>
    public int? CleanMemoryMask { get; set; }
    /// <summary>Install or update winget (App Installer) as administrator.</summary>
    public bool InstallWinget { get; set; }
    /// <summary>Apply or clear Windows Delivery Optimization / winget download speed limit.</summary>
    public NetLimitCommand? NetLimit { get; set; }
    /// <summary>SID of the interactive user who initiated this elevated job (used to guard per-user operations).</summary>
    public string? InitiatorSid { get; set; }
    /// <summary>Profile directory path of the initiating user.</summary>
    public string? InitiatorProfile { get; set; }
    /// <summary>Winget packages to upgrade in elevated mode.</summary>
    public List<WingetUpgradeCommand> UpgradeApps { get; set; } = new();
    /// <summary>Validated orphan uninstall registry entries to remove (HKLM/HKCU standard Uninstall roots only).</summary>
    public List<OrphanUninstallCommand> RemoveOrphanUninstall { get; set; } = new();
    /// <summary>Validated forced-uninstall command executed inside the elevated helper process.</summary>
    public ForcedUninstallCommand? ForcedUninstall { get; set; }
}

public sealed class OrphanUninstallCommand
{
    public string? Hive { get; set; }
    public string? Path { get; set; }
    public string? Name { get; set; }
}

public sealed class WinUpdateHiddenCommand
{
    public string? UpdateId { get; set; }
    public bool Hidden { get; set; }
}

public sealed class WingetUpgradeCommand
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Source { get; set; }
}

public sealed class ElevatedItemResult
{
    public string Id { get; set; } = "";
    /// <summary>Done, Failed, or Skipped.</summary>
    public string Status { get; set; } = "Done";
    public string? Message { get; set; }
}

public sealed class ElevatedStageEvent
{
    public string StageId { get; set; } = "";
    /// <summary>Wait, Now, Done, or Fail.</summary>
    public string State { get; set; } = "Now";
    public int Current { get; set; }
    public int Total { get; set; }
    public string? Detail { get; set; }
}

public sealed class NetLimitCommand
{
    public int Mbps { get; set; }
    public bool WingetByMerno { get; set; }
    public bool NetLimitByMerno { get; set; }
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

public sealed class StartupToggleCommand
{
    public string? Kind { get; set; }
    public string? Hive { get; set; }
    public string? RunKey { get; set; }
    public string? Name { get; set; }
    public string? Command { get; set; }
    public string? TaskPath { get; set; }
    public bool Enabled { get; set; }
}

public sealed class ElevatedResult
{
    public bool Ok { get; set; }
    public bool RestorePointFailed { get; set; }
    public string? Message { get; set; }
    public int Applied { get; set; }
    public int Installed { get; set; }
    public int AppsInstalled { get; set; }
    public int DriversInstalled { get; set; }
    public int DriversExported { get; set; }
    public int Upgraded { get; set; }
    public int Removed { get; set; }
    public int PendingRebootDeletes { get; set; }
    public int StartupRemoved { get; set; }
    public int StartupChanged { get; set; }
    public int MenuChanged { get; set; }
    public bool Reboot { get; set; }
    public long Freed { get; set; }
    public string? Report { get; set; }
    public bool? NetLimitWingetByMerno { get; set; }
    public bool? NetLimitDoByMerno { get; set; }
    public bool WindowsUpdatesOk { get; set; }
    public int WindowsUpdatesInstalled { get; set; }
    public List<ElevatedItemResult> Items { get; set; } = new();
}

internal sealed class ElevatedPipeMessage
{
    public string? Kind { get; set; }
    public string? Message { get; set; }
    public int Level { get; set; }
    public ElevatedResult? Result { get; set; }
    public ElevatedStageEvent? Stage { get; set; }

    public static ElevatedPipeMessage Status(string message) => new() { Kind = "status", Message = message };
    public static ElevatedPipeMessage LogLine(string line, LogLevel level) => new() { Kind = "log", Message = line, Level = (int)level };
    public static ElevatedPipeMessage StageEvent(ElevatedStageEvent stage) => new() { Kind = "stage", Stage = stage };
    public static ElevatedPipeMessage Done(ElevatedResult result) => new() { Kind = "result", Result = result };
}

/// <summary>
/// Мини-helper для ARCH-01: запускается через UAC только на время изменения Windows.
/// Принимает только ID из каталога через именованный канал (или legacy-файл во временной папке); произвольные пути не выполняет.
/// </summary>
internal static class ElevatedJobRunner
{
    const string Arg = "--elevated-job";
    internal const string PipeArg = "--elevated-pipe";
    private static readonly Regex PipeNamePattern = new(@"^Merno\.Job\.[0-9a-f]{32}\z", RegexOptions.Compiled);

    internal static string NewPipeName() => "Merno.Job." + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    internal static bool IsValidPipeName(string? name) => !string.IsNullOrEmpty(name) && PipeNamePattern.IsMatch(name);

    public static bool TryRun(string[] args)
    {
        int pi = Array.FindIndex(args, a => a.Equals(PipeArg, StringComparison.OrdinalIgnoreCase));
        if (pi >= 0)
        {
            if (pi + 1 < args.Length)
            {
                try { ProcessEnvironment.Initialize(); }
                catch { return true; }
                RunPipe(args[pi + 1]);
            }
            return true;
        }
        int i = Array.FindIndex(args, a => a.Equals(Arg, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        if (i + 2 >= args.Length) return true;
        try { ProcessEnvironment.Initialize(); }
        catch { return true; }
        TryRunLegacyJobFile(args[i + 1], args[i + 2], Environment.IsPrivilegedProcess);
        return true;
    }

    /// <summary>
    /// Legacy file-based elevated job handler. Returns false without writing resultFile if either path is rejected.
    /// </summary>
    internal static bool TryRunLegacyJobFile(string jobFile, string resultFile, bool isPrivileged, Func<ElevatedJob, ElevatedResult>? executor = null)
    {
        // Validate both paths BEFORE any read/write; never overwrite a rejected resultFile.
        if (!AllowedPath(jobFile) || !AllowedPath(resultFile))
            return false;
        string? resultDir = Path.GetDirectoryName(resultFile);
        if (string.IsNullOrEmpty(resultDir) || !SafeFs.IsLocalNoLinks(resultDir) || !HasNoReparsePoints(resultDir))
            return false;

        ElevatedResult result;
        try
        {
            if (!isPrivileged)
                result = new() { Ok = false, Message = "Задание требует прав администратора." };
            else
            {
                var job = DeserializeJob(File.ReadAllText(jobFile));
                result = executor != null ? executor(job) : Execute(job);
            }
        }
        catch (Exception ex) { result = new() { Ok = false, Message = ex.Message }; }
        try { File.WriteAllText(resultFile, JsonSerializer.Serialize(result)); } catch { }
        return true;
    }

    internal static ElevatedJob DeserializeJob(string json)
    {
        var job = JsonSerializer.Deserialize<ElevatedJob>(json) ?? throw new InvalidDataException("Пустое задание.");
        job.Apply ??= new(); job.Revert ??= new(); job.Clean ??= new(); job.InstallApps ??= new(); job.InstallWingetIds ??= new(); job.UpgradeApps ??= new(); job.UninstallApps ??= new(); job.UninstallAppxPackages ??= new(); job.RemoveOrphanUninstall ??= new(); job.InstallDrivers ??= new(); job.RemoveDrivers ??= new(); job.ExportDrivers ??= new(); job.HideMenu ??= new(); job.SoundDevices ??= new(); job.SoundParts ??= new(); job.HideMenuItems ??= new(); job.ShowMenuItems ??= new(); job.RemoveStartup ??= new(); job.ToggleStartup ??= new();
        // Keep job.WindowsUpdateIds as null when omitted (null = all pending updates; empty/invalid list = error).
        return job;
    }

    private static void RunPipe(string pipeName)
    {
        if (!IsValidPipeName(pipeName)) return;
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            client.Connect(15_000);
            RunPipeSession(client, Environment.IsPrivilegedProcess, (j, onProg, onStage, ct) => Execute(j, onProg, onStage, ct));
        }
        catch { /* UI закроет канал и покажет ошибку */ }
    }

    internal static void RunPipeSession(Stream stream, bool isPrivileged, Func<ElevatedJob, Action<string>?, ElevatedResult> executor) =>
        RunPipeSession(stream, isPrivileged, (j, onProg, _, _) => executor(j, onProg));

    internal static void RunPipeSession(
        Stream stream,
        bool isPrivileged,
        Func<ElevatedJob, Action<string>?, Action<ElevatedStageEvent>?, CancellationToken, ElevatedResult> executor)
    {
        var utf8 = new UTF8Encoding(false);
        using var reader = new StreamReader(stream, utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        using var writer = new StreamWriter(stream, utf8, leaveOpen: true) { AutoFlush = true };
        var writeLock = new object();
        void Send(ElevatedPipeMessage msg)
        {
            lock (writeLock)
            {
                try { writer.WriteLine(JsonSerializer.Serialize(msg)); } catch { }
            }
        }

        ElevatedResult result;
        string? line = null;
        try { line = reader.ReadLine(); } catch { }

        if (!isPrivileged)
        {
            result = new() { Ok = false, Message = "Задание требует прав администратора." };
            Send(ElevatedPipeMessage.Done(result));
            return;
        }

        using var jobCts = new CancellationTokenSource();
        var cancelReaderTask = Task.Run(async () =>
        {
            try
            {
                while (!jobCts.IsCancellationRequested)
                {
                    string? ctrl = await reader.ReadLineAsync(jobCts.Token).ConfigureAwait(false);
                    if (ctrl == null) break;
                    if (ctrl.Contains("\"cancel\"", StringComparison.OrdinalIgnoreCase))
                    {
                        jobCts.Cancel();
                        break;
                    }
                }
            }
            catch { }
        });

        Action<string, LogLevel> logHandler = (logLine, level) => Send(ElevatedPipeMessage.LogLine(logLine, level));
        Log.Written += logHandler;
        try
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                result = new() { Ok = false, Message = "Пустое задание." };
            }
            else
            {
                var job = DeserializeJob(line);
                result = executor(
                    job,
                    status => { if (!string.IsNullOrWhiteSpace(status)) Send(ElevatedPipeMessage.Status(status)); },
                    stage => { if (stage != null) Send(ElevatedPipeMessage.StageEvent(stage)); },
                    jobCts.Token);
            }
        }
        catch (Exception ex) { result = new() { Ok = false, Message = ex.Message }; }
        finally
        {
            Log.Written -= logHandler;
            try { jobCts.Cancel(); } catch { }
        }
        Send(ElevatedPipeMessage.Done(result));
        try { cancelReaderTask.Wait(200); } catch { }
    }

    /// <summary>Rejects any reparse point (junction or symlink) on any existing component of path.</summary>
    internal static bool HasNoReparsePoints(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return false;
            string cur = root.TrimEnd('\\') + "\\";
            foreach (var part in full[root.Length..].Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                cur = Path.Combine(cur, part);
                if (File.Exists(cur) || Directory.Exists(cur))
                {
                    if ((File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0)
                        return false;
                }
            }
            return true;
        }
        catch { return false; }
    }

    internal static bool AllowedPath(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
            string full = Path.GetFullPath(path);
            if (!SafeFs.IsLocal(full) || !HasNoReparsePoints(full)) return false;
            if ((File.Exists(full) || Directory.Exists(full)) && !SafeFs.IsLocalNoLinks(full)) return false;
            string? dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && !SafeFs.IsLocalNoLinks(dir)) return false;
            foreach (var root in new[]
            {
                ProcessEnvironment.UserTemp,
                Path.GetTempPath(),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp")
            })
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                string temp = Path.GetFullPath(root).TrimEnd('\\');
                if (!Directory.Exists(temp) || !SafeFs.IsLocalNoLinks(temp) || !HasNoReparsePoints(temp)) continue;
                if (full.StartsWith(temp + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        catch { return false; }
    }

    internal static (bool Valid, List<string>? Ids, string? Error) ResolveWindowsUpdateIds(List<string>? requested)
    {
        if (requested == null) return (true, null, null);
        var valid = requested
            .Where(x => Regex.IsMatch(x ?? "", @"^[0-9a-fA-F-]{36}\z"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (valid.Count == 0)
            return (false, null, "Обновления Windows: не указаны корректные ID обновлений");
        return (true, valid, null);
    }

    internal static string DescribeJobTitle(ElevatedJob job)
    {
        if (job.UpgradeApps.Count > 0) return "Обновление программ";
        if (job.InstallApps.Count > 0 || job.InstallWingetIds.Count > 0) return "Установка программ";
        if (job.UninstallApps.Count > 0 || job.UninstallAppxPackages.Count > 0) return "Удаление программ";
        if (job.RemoveOrphanUninstall.Count > 0) return "Удаление осиротевших записей";
        if (job.ForcedUninstall != null) return "Принудительное удаление";
        if (job.Clean.Count > 0) return "Очистка диска";
        if (job.Apply.Count > 0 || job.Revert.Count > 0) return "Настройки Windows";
        if (job.ExportDrivers.Count > 0 && job.RemoveDrivers.Count == 0 && job.InstallDrivers.Count == 0) return "Резервная копия драйверов";
        if (job.InstallDrivers.Count > 0 || job.RemoveDrivers.Count > 0 || job.ExportDrivers.Count > 0 || job.InstallDriverUpdates) return "Драйверы";
        if (job.WindowsUpdates) return "Обновления Windows";
        if (job.SetWinUpdateHidden != null) return job.SetWinUpdateHidden.Hidden ? "Скрытие обновления Windows" : "Возврат обновления Windows";
        if (!string.IsNullOrWhiteSpace(job.UninstallKb)) return "Удаление обновления Windows";
        if (job.InstallWinget) return "Установка winget";
        if (job.InstallStore) return "Установка Microsoft Store";
        if (!string.IsNullOrWhiteSpace(job.RollbackFile)) return "Откат изменений";
        if (job.CleanMemoryMask.HasValue) return "Очистка ОЗУ";
        if (!string.IsNullOrWhiteSpace(job.Tool)) return "Обслуживание системы";
        return "Выполнение задачи";
    }

    internal static List<ActiveJobItem> BuildJobItems(ElevatedJob job)
    {
        var names = new List<string>();
        if (job.RestorePoint && !job.SkipRestorePoint)
            names.Add("Точка восстановления");

        if (job.UpgradeApps.Count > 0)
            names.AddRange(job.UpgradeApps.Select(u => string.IsNullOrWhiteSpace(u.Name) ? (u.Id ?? "").Trim() : u.Name.Trim())
                .Where(n => !string.IsNullOrWhiteSpace(n)));

        if (job.InstallApps.Count > 0 || job.InstallWingetIds.Count > 0)
        {
            names.AddRange(job.InstallApps.Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !string.IsNullOrWhiteSpace(n)));
            names.AddRange(job.InstallWingetIds.Select(id => (id ?? "").Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !string.IsNullOrWhiteSpace(n)));
        }

        if (job.UninstallApps.Count > 0 || job.UninstallAppxPackages.Count > 0)
        {
            names.AddRange(job.UninstallApps.Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !string.IsNullOrWhiteSpace(n)));
            names.AddRange(job.UninstallAppxPackages
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(Uninstall.NiceAppxName)
                .Distinct(StringComparer.OrdinalIgnoreCase));
        }

        if (job.RemoveOrphanUninstall.Count > 0)
        {
            names.AddRange(job.RemoveOrphanUninstall
                .Select(o => string.IsNullOrWhiteSpace(o.Name) ? (o.Path ?? "").Trim() : o.Name.Trim())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase));
        }

        if (job.ForcedUninstall != null)
        {
            names.Add(string.IsNullOrWhiteSpace(job.ForcedUninstall.AppName)
                ? "Принудительное удаление"
                : job.ForcedUninstall.AppName.Trim());
        }

        if (job.Apply.Count > 0 || job.Revert.Count > 0)
            names.AddRange(job.Apply.Distinct().Concat(job.Revert.Distinct()).Where(n => !string.IsNullOrWhiteSpace(n)));

        if (job.Clean.Count > 0)
            names.AddRange(job.Clean.Distinct().Where(n => !string.IsNullOrWhiteSpace(n)));

        if (job.InstallDrivers.Count > 0 || job.RemoveDrivers.Count > 0 || job.ExportDrivers.Count > 0)
            names.AddRange(job.InstallDrivers.Distinct(StringComparer.OrdinalIgnoreCase)
                .Concat(job.ExportDrivers.Distinct(StringComparer.OrdinalIgnoreCase))
                .Concat(job.RemoveDrivers.Distinct(StringComparer.OrdinalIgnoreCase))
                .Where(n => !string.IsNullOrWhiteSpace(n)));

        if (job.WindowsUpdates)
            names.Add("Обновления Windows");

        if (job.SetWinUpdateHidden != null)
            names.Add(job.SetWinUpdateHidden.Hidden ? "Скрытие обновления" : "Возврат обновления");

        if (!string.IsNullOrWhiteSpace(job.UninstallKb))
            names.Add(WinUpdate.NormalizeKbId(job.UninstallKb) ?? "Удаление обновления");

        if (job.InstallWinget)
            names.Add("Установка winget");

        if (job.InstallStore)
            names.Add("Microsoft Store");

        return names.Select(n => new ActiveJobItem { Name = n, State = "Wait" }).ToList();
    }

    private static int EstimateTotalSteps(ElevatedJob job)
    {
        int total = (job.RestorePoint && !job.SkipRestorePoint ? 1 : 0)
            + job.Apply.Count + job.Revert.Count + job.Clean.Count
            + job.InstallApps.Count + job.InstallWingetIds.Count + job.UpgradeApps.Count
            + job.UninstallApps.Count + job.UninstallAppxPackages.Count + job.RemoveOrphanUninstall.Count
            + (job.ForcedUninstall != null ? 1 : 0)
            + job.InstallDrivers.Count + job.RemoveDrivers.Count + job.ExportDrivers.Count
            + job.RemoveStartup.Count + job.ToggleStartup.Count
            + (job.WindowsUpdates ? 1 : 0)
            + (job.SetWinUpdateHidden != null ? 1 : 0)
            + (!string.IsNullOrWhiteSpace(job.UninstallKb) ? 1 : 0)
            + (job.InstallDriverUpdates ? 1 : 0)
            + (job.InstallWinget ? 1 : 0)
            + (job.InstallStore ? 1 : 0)
            + (!string.IsNullOrWhiteSpace(job.Tool) ? 1 : 0)
            + (!string.IsNullOrWhiteSpace(job.RollbackFile) ? 1 : 0)
            + (job.CleanMemoryMask.HasValue ? 1 : 0);
        return Math.Max(1, total);
    }

    internal static bool IsForeignInitiatorSid(string? initiatorSid, string? currentSid) =>
        !string.IsNullOrWhiteSpace(initiatorSid) &&
        !string.IsNullOrWhiteSpace(currentSid) &&
        !string.Equals(initiatorSid.Trim(), currentSid.Trim(), StringComparison.OrdinalIgnoreCase);

    internal static ElevatedResult Execute(
        ElevatedJob? job,
        Action<string>? onProgress = null,
        Action<ElevatedStageEvent>? onStage = null,
        CancellationToken ct = default)
    {
        if (job == null) return new() { Ok = false, Message = "Пустое задание." };
        var result = new ElevatedResult { Ok = true };
        var errors = new List<string>();
        string? currentSid = null;
        try { currentSid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value; } catch { }
        bool foreignSid = IsForeignInitiatorSid(job.InitiatorSid, currentSid);
        string jobId = Guid.NewGuid().ToString("N");
        var jobItems = BuildJobItems(job);
        var jobState = new ActiveJobInfo
        {
            JobId = jobId,
            HelperPid = Environment.ProcessId,
            Title = DescribeJobTitle(job),
            CurrentStep = "Запуск…",
            Done = 0,
            Total = jobItems.Count > 0 ? jobItems.Count : EstimateTotalSteps(job),
            StartedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
            Items = jobItems
        };
        ActiveJobState.Write(jobState);
        void SetItemNow(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            jobState.MarkItemNow(name);
            ActiveJobState.Write(jobState);
        }
        void RecordItem(string id, string status, string? message = null)
        {
            result.Items.Add(new ElevatedItemResult { Id = id, Status = status, Message = message });
            jobState.MarkItemResult(id, status, message);
            ActiveJobState.Write(jobState);
        }
        void ReportStage(string stageId, string state, int current = 0, int total = 0, string? detail = null) =>
            onStage?.Invoke(new ElevatedStageEvent { StageId = stageId, State = state, Current = current, Total = total, Detail = detail });
        void ReportProgress(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            jobState.UpdateStep(message);
            ActiveJobState.Write(jobState);
            onProgress?.Invoke(message);
        }
        Action<string> appProgress = ReportProgress;
        Apps.Progress += appProgress;
        try
        {
            bool needsSysInfo = job.Apply.Count + job.Revert.Count > 0 || job.Report;
            bool needsAppx = job.Apply.Concat(job.Revert).Any(id => id is "widgets" or "xbox_bar" or "debloat");
            bool needsDefender = job.Apply.Concat(job.Revert).Any(id => id == "defender_off");
            Ctx? c = null;
            if (needsSysInfo)
            {
                ReportProgress("Собираю сведения о системе…");
                c = new Ctx { S = SysInfo.Collect() };
                if (needsAppx) c.RefreshAppx();
                else if (needsDefender)
                {
                    var def = Ctx.QueryDefenderStatus();
                    c.DefenderDisabled = def.Ok && !def.RealTimeEnabled && !def.TamperProtected;
                }
            }
            if (job.RestorePoint && !job.SkipRestorePoint)
            {
                SetItemNow("Точка восстановления");
                ReportStage("rp", "Now", 0, 1, RestorePointPolicy.ProgressStepText);
                ReportProgress(RestorePointPolicy.ProgressStepText);
                if (!Backup.CreateRestorePoint())
                {
                    ReportStage("rp", "Fail", 1, 1, "Точка восстановления не создана");
                    return new() { Ok = false, RestorePointFailed = true, Message = "Точка восстановления не создана. Изменения не применены." };
                }
                RecordItem("Точка восстановления", "Done");
                ReportStage("rp", "Done", 1, 1, "Создана");
            }

            if (job.AutostartOn is bool on)
            {
                try
                {
                    if (!(on ? Autostart.Enable(job.InitiatorSid) : Autostart.Disable()))
                    {
                        result.Ok = false;
                        errors.Add("Автозапуск: Windows не подтвердила изменение");
                    }
                }
                catch (Exception ex)
                {
                    result.Ok = false;
                    errors.Add("Автозапуск: " + ex.Message);
                }
            }

            if (job.ToggleStartup.Count > 0)
            {
                try
                {
                    var startupItems = Startup.List();
                    using var session = Backup.Session();
                    foreach (var cmd in job.ToggleStartup)
                    {
                        var it = startupItems.FirstOrDefault(x =>
                            string.Equals(x.Kind.ToString(), cmd.Kind, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(x.Name, cmd.Name, StringComparison.Ordinal) &&
                            string.Equals(x.Hive ?? "", cmd.Hive ?? "", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(x.RunKey ?? "", cmd.RunKey ?? "", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(x.TaskPath ?? "", cmd.TaskPath ?? "", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(x.Command ?? "", cmd.Command ?? "", StringComparison.Ordinal));
                        if (foreignSid && (string.Equals(cmd.Hive, "HKCU", StringComparison.OrdinalIgnoreCase) ||
                                           string.Equals(cmd.Kind, "Folder", StringComparison.OrdinalIgnoreCase) ||
                                           string.Equals(cmd.Kind, "Store", StringComparison.OrdinalIgnoreCase)))
                        {
                            errors.Add($"Автозагрузка: «{cmd.Name}» пропущена (UAC под другой учётной записью)");
                            RecordItem(cmd.Name ?? "Автозагрузка", "Skipped", "Другая учётная запись администратора");
                            continue;
                        }
                        if (it == null) { errors.Add($"Автозагрузка: «{cmd.Name}» не найдена"); continue; }
                        if (Startup.SetEnabled(it, cmd.Enabled)) result.StartupChanged++;
                        else errors.Add($"Автозагрузка: «{it.Title ?? it.Name}» — Windows не подтвердила изменение");
                    }
                    try { Backup.Save(); } catch (Exception ex) { errors.Add("Копия автозагрузки: " + ex.Message); }
                }
                catch (Exception ex) { errors.Add("Автозагрузка: " + ex.Message); }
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
                        if (foreignSid && (string.Equals(cmd.Hive, "HKCU", StringComparison.OrdinalIgnoreCase) ||
                                           string.Equals(cmd.Kind, "Folder", StringComparison.OrdinalIgnoreCase) ||
                                           string.Equals(cmd.Kind, "Store", StringComparison.OrdinalIgnoreCase)))
                        {
                            errors.Add($"Автозагрузка: «{cmd.Name}» пропущена (UAC под другой учётной записью)");
                            RecordItem(cmd.Name ?? "Автозагрузка", "Skipped", "Другая учётная запись администратора");
                            continue;
                        }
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
                        case "repair":
                            var (repOk, repMsg) = Tools.Repair();
                            if (!repOk) errors.Add(repMsg);
                            break;
                        case "disks":
                            var (diskOk, diskMsg) = Tools.OptimizeDisks();
                            if (!diskOk) errors.Add(diskMsg);
                            break;
                        case "winsxs": Cleaner.CleanWinSxS(ReportProgress); break;
                        case "netreset": Tools.NetReset(); break;
                        case "safemode_on": Tools.SafeMode(true); result.Reboot = true; break;
                        case "safemode_off": Tools.SafeMode(false); result.Reboot = true; break;
                        case "safeboot_cleanup":
                            if (!SafeBoot.CleanupStored()) errors.Add("Не удалось убрать запись безопасного режима");
                            break;
                        case "restorepoint":
                            if (!Backup.CreateRestorePoint()) errors.Add("Точка восстановления не создана");
                            break;
                        default: errors.Add("Неизвестный инструмент: " + job.Tool); break;
                    }
                }
                catch (Exception ex) { errors.Add("Инструмент: " + ex.Message); }
            }

            if (job.InstallWinget)
            {
                try
                {
                    ReportProgress("Готовлю установку программ…");
                    var (ok, err) = WingetSetup.Install(ReportProgress);
                    if (!ok)
                    {
                        result.Ok = false;
                        errors.Add(err ?? "Не удалось включить установку программ.");
                    }
                }
                catch (Exception ex)
                {
                    result.Ok = false;
                    errors.Add("Установщик программ: " + ex.Message);
                }
            }

            if (job.NetLimit is { } nl)
            {
                try
                {
                    if (nl.Mbps < 0 || nl.Mbps > 1000)
                    {
                        result.Ok = false;
                        errors.Add("Ограничение скорости: недопустимое значение");
                    }
                    else
                    {
                        ReportProgress(nl.Mbps == 0 ? "Снимаю ограничение скорости…" : $"Ограничиваю скорость до {nl.Mbps} Мбит/с…");
                        var nr = Merno.Core.NetLimit.ApplySystem(nl.Mbps, nl.WingetByMerno, nl.NetLimitByMerno);
                        result.NetLimitWingetByMerno = nr.WingetByMerno;
                        result.NetLimitDoByMerno = nr.DoByMerno;
                        if (!nr.Ok)
                        {
                            result.Ok = false;
                            errors.Add("Не удалось применить ограничение скорости.");
                        }
                        else
                        {
                            try
                            {
                                string sysSettings = Path.Combine(Log.DataDir, "settings.json");
                                var s = AppSettings.LoadFrom(sysSettings, null);
                                s.DownloadLimitMbps = nl.Mbps;
                                s.WingetDoByMerno = nr.WingetByMerno;
                                s.NetLimitByMerno = nr.DoByMerno;
                                s.SaveTo(sysSettings);
                            }
                            catch (Exception ex) { Log.Warn("Настройки скорости не сохранены: " + ex.Message); }
                        }
                    }
                }
                catch (Exception ex)
                {
                    result.Ok = false;
                    errors.Add("Ограничение скорости: " + ex.Message);
                }
            }

            if (job.CleanMemoryMask is int ramMask)
            {
                try
                {
                    var areas = MemoryCleaner.SanitizeAreas(ramMask, fallbackToDefault: false);
                    if (areas == MemoryCleanAreas.None)
                    {
                        result.Ok = false;
                        errors.Add("Очистка ОЗУ: выберите хотя бы одну область памяти");
                    }
                    else
                    {
                        ReportProgress("Очищаю оперативную память…");
                        var mr = MemoryCleaner.Clean(areas);
                        result.Freed += mr.FreedBytes;
                        if (!mr.Ok)
                        {
                            result.Ok = false;
                            errors.Add("Очистка ОЗУ: " + (mr.Error ?? "не удалось очистить память"));
                        }
                        else if (!string.IsNullOrWhiteSpace(mr.Error))
                        {
                            errors.Add("Очистка ОЗУ: " + mr.Error);
                        }
                    }
                }
                catch (Exception ex)
                {
                    result.Ok = false;
                    errors.Add("Очистка ОЗУ: " + ex.Message);
                }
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

            if (job.UpgradeApps.Count > 0)
            {
                if (!Apps.WingetAvailable())
                {
                    ReportProgress("Настраиваю установщик программ…");
                    var (wOk, wErr) = WingetSetup.Install(ReportProgress);
                    if (wOk) Apps.ResetWinget();
                    else errors.Add("Установщик программ: " + wErr);
                }
                for (int ui = 0; ui < job.UpgradeApps.Count; ui++)
                {
                    if (ct.IsCancellationRequested)
                    {
                        RecordItem(job.UpgradeApps[ui].Name ?? job.UpgradeApps[ui].Id ?? "", "Skipped", "Остановлено пользователем");
                        continue;
                    }
                    var u = job.UpgradeApps[ui];
                    var id = (u.Id ?? "").Trim();
                    var name = string.IsNullOrWhiteSpace(u.Name) ? id : u.Name.Trim();
                    if (string.IsNullOrEmpty(id) || Apps.IsYandex(id) || Apps.IsYandex(name))
                    {
                        errors.Add(name + ": недопустимый пакет winget");
                        RecordItem(name, "Failed", "Недопустимый пакет winget");
                        continue;
                    }
                    SetItemNow(name);
                    ReportProgress($"Обновляю {name}…");
                    try
                    {
                        bool ok = Apps.Upgrade(new Apps.WingetUpdate(name, id, "", ""));
                        if (ok) { result.Upgraded++; RecordItem(name, "Done"); }
                        else { errors.Add(name + ": не удалось обновить"); RecordItem(name, "Failed", "Не удалось обновить"); }
                    }
                    catch (Exception ex) { errors.Add(name + ": " + ex.Message); RecordItem(name, "Failed", ex.Message); }
                }
            }

            if (job.InstallApps.Count > 0 || job.InstallWingetIds.Count > 0)
            {
                int totalInst = job.InstallApps.Distinct(StringComparer.OrdinalIgnoreCase).Count() + job.InstallWingetIds.Distinct(StringComparer.OrdinalIgnoreCase).Count();
                int doneInst = 0, failedInst = 0;
                ReportStage("apps", "Now", 0, totalInst, "Подготовка…");
                if (!Apps.WingetAvailable())
                {
                    ReportProgress("Настраиваю установщик программ…");
                    var (wOk, wErr) = WingetSetup.Install(ReportProgress);
                    if (wOk) { Apps.ResetWinget(); }
                    else errors.Add("Установщик программ: " + wErr);
                }
                var catalog = Apps.Load();
                foreach (var name in job.InstallApps.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (ct.IsCancellationRequested) { RecordItem(name, "Skipped", "Остановлено пользователем"); continue; }
                    var app = catalog.FirstOrDefault(a => string.Equals(a.name, name, StringComparison.OrdinalIgnoreCase) ||
                                                          string.Equals(a.winget, name, StringComparison.OrdinalIgnoreCase));
                    if (app == null) { failedInst++; errors.Add(name + ": нет в каталоге"); RecordItem(name, "Failed", "Нет в каталоге"); continue; }
                    SetItemNow(name);
                    ReportStage("apps", "Now", doneInst, totalInst, app.name);
                    ReportProgress("Устанавливаю " + app.name + "…");
                    try
                    {
                        var (ok, message) = Apps.Install(app);
                        if (ok) { result.Installed++; result.AppsInstalled++; RecordItem(app.name, "Done"); }
                        else { failedInst++; errors.Add(app.name + ": " + message); RecordItem(app.name, "Failed", message); }
                    }
                    catch (Exception ex) { failedInst++; errors.Add(app.name + ": " + ex.Message); RecordItem(app.name, "Failed", ex.Message); }
                    doneInst++;
                }
                foreach (var rawId in job.InstallWingetIds.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var id = (rawId ?? "").Trim();
                    if (ct.IsCancellationRequested) { RecordItem(id, "Skipped", "Остановлено пользователем"); continue; }
                    if (!id.Contains('.') || !Regex.IsMatch(id, @"^[A-Za-z0-9][A-Za-z0-9._-]{1,120}\z") || Apps.IsYandex(id))
                    {
                        failedInst++;
                        errors.Add(id + ": недопустимый пакет winget");
                        RecordItem(id, "Failed", "Недопустимый пакет winget");
                        continue;
                    }
                    var app = catalog.FirstOrDefault(a => string.Equals(a.winget, id, StringComparison.OrdinalIgnoreCase))
                              ?? new AppItem { name = id, winget = id };
                    SetItemNow(id);
                    ReportStage("apps", "Now", doneInst, totalInst, app.name);
                    ReportProgress("Устанавливаю " + app.name + "…");
                    try
                    {
                        var (ok, message) = Apps.Install(app);
                        if (ok) { result.Installed++; result.AppsInstalled++; RecordItem(id, "Done"); }
                        else { failedInst++; errors.Add(app.name + ": " + message); RecordItem(id, "Failed", message); }
                    }
                    catch (Exception ex) { failedInst++; errors.Add(app.name + ": " + ex.Message); RecordItem(id, "Failed", ex.Message); }
                    doneInst++;
                }
                ReportStage("apps", failedInst > 0 ? "Fail" : "Done", doneInst, totalInst, $"{result.AppsInstalled} из {totalInst}");
            }
            if (job.InstallStore)
            {
                try { if (Apps.InstallStore()) { result.Installed++; result.AppsInstalled++; } else errors.Add("Microsoft Store не установился"); }
                catch (Exception ex) { errors.Add("Microsoft Store: " + ex.Message); }
            }
            if (job.UninstallApps.Count > 0 || job.UninstallAppxPackages.Count > 0)
            {
                var catalog = job.UninstallApps.Count > 0 ? Apps.Load() : new List<AppItem>();
                var installed = Uninstall.List();
                bool closeRunningApps = job.CloseAppsBeforeUninstall;
                bool TryCloseInstalled(InstalledApp target)
                {
                    if (!closeRunningApps) return true;
                    ReportProgress("Закрываю " + target.Name + "…");
                    var (closed, closeError) = Uninstall.CloseRunning(target);
                    if (closed) return true;
                    errors.Add(target.Name + ": " + closeError);
                    RecordItem(target.Name, "Failed", closeError);
                    return false;
                }
                bool TryCloseCatalog(AppItem target)
                {
                    if (!closeRunningApps) return true;
                    ReportProgress("Закрываю " + target.name + "…");
                    var (closed, closeError) = Uninstall.CloseRunning(target);
                    if (closed) return true;
                    errors.Add(target.name + ": " + closeError);
                    RecordItem(target.name, "Failed", closeError);
                    return false;
                }
                foreach (var name in job.UninstallApps.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        // Сначала ищем именно установленную запись с таким DisplayName: пользователь мог нажать
                        // «Удалить» в списке установленных. Путь через каталог (winget + match) мог выбрать не тот
                        // вариант, а для каталога без match — вовсе отказаться удалять уже установленную программу.
                        var item = installed.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
                        if (item != null)
                        {
                            if (foreignSid && item.PerUser)
                            {
                                errors.Add(item.Name + ": пропущено (UAC под другой учётной записью)");
                                RecordItem(item.Name, "Skipped", "Другая учётная запись администратора");
                                continue;
                            }
                            if (!TryCloseInstalled(item)) continue;
                            SetItemNow(item.Name);
                            ReportProgress("Удаляю " + item.Name + "…");
                            var (rok, rmessage) = Uninstall.Remove(item);
                            if (rok) { result.Removed++; RecordItem(item.Name, "Done"); }
                            else { errors.Add(item.Name + ": " + rmessage); RecordItem(item.Name, "Failed", rmessage); }
                            continue;
                        }
                        var app = catalog.FirstOrDefault(a => string.Equals(a.name, name, StringComparison.OrdinalIgnoreCase));
                        if (app != null)
                        {
                            if (!TryCloseCatalog(app)) continue;
                            SetItemNow(app.name);
                            ReportProgress("Удаляю " + app.name + "…");
                            var (ok, message) = Apps.Uninstall(app);
                            if (ok) { result.Removed++; RecordItem(app.name, "Done"); }
                            else { errors.Add(app.name + ": " + message); RecordItem(app.name, "Failed", message); }
                            continue;
                        }
                        // Результат поиска winget не входит в каталог: его название — это шаблон match,
                        // по которому экран «Установить» и определял, что программа уже стоит («Zoom» → «Zoom Workplace»).
                        var byName = new AppItem { name = name, match = name };
                        var fuzzy = installed.Where(a => a.AppxName == null && !a.System && Apps.UninstallRegistryMatches(byName, a.Name, a.Version)).ToList();
                        if (fuzzy.Count == 0)
                        {
                            errors.Add(name + ": не найдена среди установленных");
                            RecordItem(name, "Failed", "Не найдена");
                            continue;
                        }
                        bool anyFailed = false;
                        string? lastError = null;
                        foreach (var found in fuzzy)
                        {
                            if (foreignSid && found.PerUser)
                            {
                                errors.Add(found.Name + ": пропущено (UAC под другой учётной записью)");
                                RecordItem(name, "Skipped", "Другая учётная запись администратора");
                                anyFailed = true; lastError = "Другая учётная запись администратора";
                                continue;
                            }
                            if (closeRunningApps)
                            {
                                ReportProgress("Закрываю " + found.Name + "…");
                                var (closed, closeError) = Uninstall.CloseRunning(found);
                                if (!closed)
                                {
                                    errors.Add(found.Name + ": " + closeError);
                                    anyFailed = true; lastError = closeError;
                                    continue;
                                }
                            }
                            ReportProgress("Удаляю " + found.Name + "…");
                            var (fok, fmessage) = Uninstall.Remove(found);
                            if (fok) result.Removed++;
                            else { errors.Add(found.Name + ": " + fmessage); anyFailed = true; lastError = fmessage; }
                        }
                        if (anyFailed) RecordItem(name, "Failed", lastError);
                        else RecordItem(name, "Done");
                    }
                    catch (Exception ex) { errors.Add(name + ": " + ex.Message); RecordItem(name, "Failed", ex.Message); }
                }
                foreach (var pkg in job.UninstallAppxPackages.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (foreignSid)
                    {
                        errors.Add(pkg + ": удаление приложений Store пропущено (UAC под другой учётной записью)");
                        RecordItem(pkg, "Skipped", "Другая учётная запись администратора");
                        continue;
                    }
                    try
                    {
                        var matches = installed.Where(a => a.AppxName != null && string.Equals(a.Pkg, pkg, StringComparison.OrdinalIgnoreCase)).ToList();
                        foreach (var item in matches)
                        {
                            ReportProgress("Удаляю " + item.Name + "…");
                            var (rok, rmessage) = Uninstall.Remove(item);
                            if (rok) { result.Removed++; RecordItem(item.Name, "Done"); }
                            else { errors.Add(item.Name + ": " + rmessage); RecordItem(item.Name, "Failed", rmessage); }
                        }
                    }
                    catch (Exception ex) { errors.Add(pkg + ": " + ex.Message); }
                }
            }
            if (job.RemoveOrphanUninstall.Count > 0)
            {
                foreach (var cmd in job.RemoveOrphanUninstall)
                {
                    string label = string.IsNullOrWhiteSpace(cmd.Name) ? (cmd.Path ?? "Запись реестра") : cmd.Name.Trim();
                    if (!Leftovers.IsAllowedUninstallKey(cmd.Hive, cmd.Path))
                    {
                        errors.Add($"{label}: недопустимый путь записи в реестре");
                        RecordItem(label, "Failed", "Недопустимый путь записи в реестре");
                        continue;
                    }
                    if (foreignSid && string.Equals(cmd.Hive, "HKCU", StringComparison.OrdinalIgnoreCase))
                    {
                        errors.Add($"{label}: пропущено (UAC под другой учётной записью)");
                        RecordItem(label, "Skipped", "Другая учётная запись администратора");
                        continue;
                    }
                    SetItemNow(label);
                    ReportProgress($"Убираю запись: {label}…");
                    try
                    {
                        var verified = Leftovers.TryReadOrphanEntry(cmd.Hive!, cmd.Path!);
                        if (verified == null)
                        {
                            errors.Add($"{label}: запись уже удалена или не является осиротевшей");
                            RecordItem(label, "Skipped", "Не является осиротевшей");
                            continue;
                        }
                        var (ok, err) = Leftovers.RemoveOrphanEntry(verified);
                        if (ok) { result.Removed++; RecordItem(label, "Done"); }
                        else { errors.Add($"{label}: {err}"); RecordItem(label, "Failed", err); }
                    }
                    catch (Exception ex) { errors.Add($"{label}: {ex.Message}"); RecordItem(label, "Failed", ex.Message); }
                }
            }
            if (job.ForcedUninstall != null)
            {
                string label = string.IsNullOrWhiteSpace(job.ForcedUninstall.AppName)
                    ? "Принудительное удаление"
                    : job.ForcedUninstall.AppName.Trim();
                SetItemNow(label);
                ReportProgress($"Принудительное удаление: {label}…");
                try
                {
                    var forced = Uninstall.ExecuteForcedUninstall(job.ForcedUninstall, ReportProgress, foreignSid);
                    result.Removed += forced.RemovedItems;
                    result.PendingRebootDeletes += forced.ScheduledForReboot;
                    result.Reboot |= forced.RebootRequired;
                    if (forced.Errors.Count > 0)
                    {
                        foreach (var fe in forced.Errors) errors.Add($"{label}: {fe}");
                        RecordItem(label, forced.RemovedItems > 0 || forced.ScheduledForReboot > 0 ? "Done" : "Failed", string.Join("; ", forced.Errors.Take(3)));
                    }
                    else
                    {
                        RecordItem(label, "Done", forced.RebootRequired ? Uninstall.RebootRequiredNotice : null);
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"{label}: {ex.Message}");
                    RecordItem(label, "Failed", ex.Message);
                }
            }
            bool skipDriverRemovalAfterExportError = false;
            if (job.ExportDrivers.Count > 0)
            {
                try
                {
                    ReportProgress("Сохраняю резервную копию драйверов…");
                    var (exported, exportError) = Drivers.ExportPackages(job.ExportDrivers, job.ExportDriversDir ?? "");
                    result.DriversExported = exported;
                    if (exportError != null)
                    {
                        errors.Add("Резервная копия драйверов: " + exportError);
                        if (job.RemoveDrivers.Count > 0)
                            skipDriverRemovalAfterExportError = true;
                    }
                }
                catch (Exception ex)
                {
                    errors.Add("Резервная копия драйверов: " + ex.Message);
                    if (job.RemoveDrivers.Count > 0)
                        skipDriverRemovalAfterExportError = true;
                }
            }
            if (skipDriverRemovalAfterExportError)
            {
                errors.Add("Удаление драйверов отменено, так как резервная копия не была создана.");
            }
            else
            {
                foreach (var inf in job.RemoveDrivers.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        var error = Drivers.Remove(new DriverInfo { Inf = inf, Device = inf });
                        if (error == null) result.Removed++; else errors.Add(inf + ": " + error);
                    }
                    catch (Exception ex) { errors.Add(inf + ": " + ex.Message); }
                }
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
            if (job.WindowsUpdates && !ct.IsCancellationRequested)
            {
                ReportStage("wu", "Now", 0, 1, "Ищу обновления Windows…");
                try
                {
                    var (validIds, ids, idError) = ResolveWindowsUpdateIds(job.WindowsUpdateIds);
                    if (!validIds)
                    {
                        errors.Add(idError!);
                        RecordItem("Обновления Windows", "Failed", idError);
                        ReportStage("wu", "Fail", 1, 1, idError);
                    }
                    else
                    {
                        ReportProgress("Устанавливаю обновления Windows…");
                    SetItemNow("Обновления Windows");
                        var (count, reboot, error) = WinUpdate.InstallAll(p =>
                        {
                            string stage = p.Stage switch
                            {
                                WinStage.Searching => "Ищу обновления Windows…",
                                WinStage.Downloading => p.Total > 0 ? $"Скачиваю обновление {p.Index}/{p.Total}…" : "Скачиваю обновления Windows…",
                                WinStage.Installing => p.Total > 0 ? $"Устанавливаю обновление {p.Index}/{p.Total}…" : "Устанавливаю обновления Windows…",
                                _ => "Обновления Windows завершены"
                            };
                            string detail = string.IsNullOrWhiteSpace(p.Title) ? stage : $"{stage} {p.Title}";
                            ReportStage("wu", "Now", p.Index, p.Total, detail);
                            ReportProgress(detail);
                        }, ids);
                        result.Installed += count;
                        result.WindowsUpdatesInstalled = count;
                        result.Reboot |= reboot;
                        if (error != null)
                        {
                            errors.Add("Обновления Windows: " + error);
                            RecordItem("Обновления Windows", "Failed", error);
                            ReportStage("wu", "Fail", 1, 1, error);
                        }
                        else
                        {
                            result.WindowsUpdatesOk = true;
                            RecordItem("Обновления Windows", "Done");
                            ReportStage("wu", "Done", 1, 1, count > 0 ? $"Установлено: {count}" : "Новых нет");
                        }
                    }
                }
                catch (Exception ex)
                {
                    errors.Add("Обновления Windows: " + ex.Message);
                    RecordItem("Обновления Windows", "Failed", ex.Message);
                    ReportStage("wu", "Fail", 1, 1, ex.Message);
                }
            }
            if (job.SetWinUpdateHidden is { } hideCmd && !ct.IsCancellationRequested)
            {
                string stepName = hideCmd.Hidden ? "Скрытие обновления" : "Возврат обновления";
                SetItemNow(stepName);
                try
                {
                    string? validId = WinUpdate.NormalizeUpdateId(hideCmd.UpdateId);
                    if (validId == null)
                    {
                        const string msg = "Некорректный идентификатор обновления Windows.";
                        errors.Add(msg);
                        RecordItem(stepName, "Failed", msg);
                    }
                    else
                    {
                        ReportProgress(hideCmd.Hidden ? "Скрываю обновление Windows…" : "Возвращаю обновление Windows…");
                        var (ok, err) = WinUpdate.SetUpdateHidden(validId, hideCmd.Hidden);
                        if (ok) RecordItem(stepName, "Done");
                        else
                        {
                            string msg = err ?? "Не удалось изменить состояние обновления Windows.";
                            errors.Add(msg);
                            RecordItem(stepName, "Failed", msg);
                        }
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(stepName + ": " + ex.Message);
                    RecordItem(stepName, "Failed", ex.Message);
                }
            }
            if (!string.IsNullOrWhiteSpace(job.UninstallKb) && !ct.IsCancellationRequested)
            {
                string? validKb = WinUpdate.NormalizeKbId(job.UninstallKb);
                string stepName = validKb ?? "Удаление обновления";
                SetItemNow(stepName);
                try
                {
                    if (validKb == null)
                    {
                        const string msg = "Некорректный идентификатор KB.";
                        errors.Add(msg);
                        RecordItem(stepName, "Failed", msg);
                    }
                    else
                    {
                        ReportProgress($"Удаляю обновление {validKb}…");
                        var (ok, reboot, err) = WinUpdate.UninstallKb(validKb);
                        result.Reboot |= reboot;
                        if (ok) RecordItem(stepName, "Done");
                        else
                        {
                            string msg = err ?? $"Не удалось удалить обновление {validKb}.";
                            errors.Add(msg);
                            RecordItem(stepName, "Failed", msg);
                        }
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(stepName + ": " + ex.Message);
                    RecordItem(stepName, "Failed", ex.Message);
                }
            }
            if (job.InstallDriverUpdates && !ct.IsCancellationRequested)
            {
                ReportStage("drv", "Now", 0, 1, "Ищу драйверы…");
                try
                {
                    var (ups, err) = Drivers.FindUpdates();
                    if (err != null) { errors.Add("Драйверы из «Обновлений Windows»: " + err); ReportStage("drv", "Fail", 1, 1, err); }
                    else if (ups.Count > 0)
                    {
                        ReportStage("drv", "Now", 0, ups.Count, $"Устанавливаю драйверы ({ups.Count})…");
                        var (count, reboot, error) = Drivers.Install(ups.Select(u => u.Id));
                        result.Installed += count;
                        result.DriversInstalled += count;
                        result.Reboot |= reboot;
                        if (error != null) { errors.Add("Драйверы из «Обновлений Windows»: " + error); ReportStage("drv", "Fail", count, ups.Count, error); }
                        else ReportStage("drv", "Done", count, ups.Count, $"Установлено: {count}");
                    }
                    else ReportStage("drv", "Done", 1, 1, "Новых нет");
                }
                catch (Exception ex) { errors.Add("Драйверы из «Обновлений Windows»: " + ex.Message); ReportStage("drv", "Fail", 1, 1, ex.Message); }
            }
            if (job.MuteGpuSound && !ct.IsCancellationRequested)
            {
                ReportStage("snd", "Now", 0, 1, "Отключаю звук видеокарты…");
                int sndErrBefore = errors.Count;
                try
                {
                    var sounds = Sound.List();
                    if (sounds.Any(d => !d.Video && !d.Disabled && d.Present))
                    {
                        foreach (var d in Sound.VideoDevices(sounds).Where(d => !d.Disabled && d.Present))
                        {
                            var (ok, reboot, error) = Sound.SetEnabled(d, false);
                            result.Reboot |= reboot;
                            if (!ok) errors.Add($"Звук видеокарты ({d.Name}): {error}");
                        }
                    }
                    else errors.Add("Звук видеокарты не выключен: другого звука в компьютере нет");
                }
                catch (Exception ex) { errors.Add("Звук видеокарты: " + ex.Message); }
                ReportStage("snd", errors.Count > sndErrBefore ? "Fail" : "Done", 1, 1);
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
                            var (mOk, mErr) = ShellMenu.SetHidden(item, hide);
                            if (mOk) changed++;
                            else errors.Add(mErr ?? $"Контекстное меню: не удалось изменить «{item.Name}»");
                        }
                    }
                    Apply(job.HideMenu, true);
                    Apply(job.HideMenuItems, true);
                    Apply(job.ShowMenuItems, false);
                    if (job.HideMenuJunk)
                        foreach (var item in menuItems.Where(x => x.Junk && !x.Hidden).ToList())
                        {
                            var (mOk, mErr) = ShellMenu.SetHidden(item, true);
                            if (mOk) changed++;
                            else errors.Add(mErr ?? $"Контекстное меню: не удалось скрыть «{item.Name}»");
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
                int totalTweaks = job.Apply.Distinct().Count() + job.Revert.Distinct().Count();
                int doneTweaks = 0, failedTweaks = 0;
                ReportStage("opt", "Now", 0, totalTweaks, "Применяю настройки…");
                using var session = Backup.Session();
                foreach (var id in job.Apply.Distinct())
                {
                    if (ct.IsCancellationRequested) { RecordItem(id, "Skipped", "Остановлено пользователем"); continue; }
                    var t = all.FirstOrDefault(x => x.Id == id);
                    if (t == null) { failedTweaks++; errors.Add(id + ": неизвестная настройка"); RecordItem(id, "Failed", "Неизвестная настройка"); continue; }
                    ReportStage("opt", "Now", doneTweaks, totalTweaks, t.Name);
                    SetItemNow(id);
                    ReportProgress("Применяю: " + t.Name + "…");
                    try
                    {
                        if (!t.IsApplied(c)) { t.Apply(c!); applied.Add(t); }
                        RecordItem(id, "Done");
                    }
                    catch (Exception ex) { failedTweaks++; errors.Add(t.Name + ": " + ex.Message); RecordItem(id, "Failed", ex.Message); }
                    doneTweaks++;
                }
                foreach (var id in job.Revert.Distinct())
                {
                    if (ct.IsCancellationRequested) { RecordItem(id, "Skipped", "Остановлено пользователем"); continue; }
                    var t = all.FirstOrDefault(x => x.Id == id);
                    if (t == null) { failedTweaks++; errors.Add(id + ": неизвестная настройка"); RecordItem(id, "Failed", "Неизвестная настройка"); continue; }
                    SetItemNow(id);
                    ReportProgress("Отменяю: " + t.Name + "…");
                    var (ok, message) = Backup.RevertTweak(t, c!);
                    if (ok) RecordItem(id, "Done");
                    else { failedTweaks++; errors.Add(t.Name + ": " + message); RecordItem(id, "Failed", message); }
                    doneTweaks++;
                }
                Backup.Save();
                ReportStage("opt", failedTweaks > 0 ? "Fail" : "Done", doneTweaks, totalTweaks);
                ReportStage("look", failedTweaks > 0 ? "Fail" : "Done", doneTweaks, totalTweaks);
            }

            foreach (var id in job.Clean.Distinct())
            {
                if (ct.IsCancellationRequested) { RecordItem(id, "Skipped", "Остановлено пользователем"); continue; }
                var target = Cleaner.Targets().FirstOrDefault(x => x.Id == id);
                if (target == null) { errors.Add(id + ": неизвестный пункт очистки"); RecordItem(id, "Failed", "Неизвестный пункт очистки"); continue; }
                if (foreignSid && !target.NeedsAdmin)
                {
                    const string msg = "Пропущено: UAC запущен под другой учётной записью администратора";
                    errors.Add($"{target.Name}: {msg}");
                    RecordItem(target.Name, "Skipped", msg);
                    continue;
                }
                SetItemNow(id);
                ReportProgress("Очищаю: " + target.Name + "…");
                try
                {
                    var outcome = Cleaner.CleanDetailed(target, ReportProgress);
                    result.Freed += outcome.Freed;
                    if (outcome.Failed)
                    {
                        errors.Add(target.Name + ": " + (outcome.Message ?? "ошибка очистки"));
                        RecordItem(target.Name, "Failed", outcome.Message);
                    }
                    else if (outcome.Skipped)
                    {
                        RecordItem(target.Name, "Skipped", outcome.Message);
                    }
                    else
                    {
                        RecordItem(target.Name, "Done", Sh.Size(outcome.Freed));
                    }
                }
                catch (Exception ex) { errors.Add(target.Name + ": " + ex.Message); RecordItem(target.Name, "Failed", ex.Message); }
            }

            result.Applied = applied.Count;
            if (job.Report && c != null) result.Report = Report.Write(c.S!, applied, result.Freed);
            if (ct.IsCancellationRequested)
            {
                errors.Add("Выполнение остановлено пользователем");
            }
            if (errors.Count > 0)
            {
                result.Ok = false;
                result.Message = string.Join("; ", errors.Take(6));
            }
            return result;
        }
        catch (Exception ex) { return new() { Ok = false, Message = ex.Message }; }
        finally
        {
            Apps.Progress -= appProgress;
            ActiveJobState.Clear(jobId);
        }
    }
}
