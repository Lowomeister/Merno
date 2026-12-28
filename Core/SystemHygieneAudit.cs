// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Merno.Core;

public enum StartupBrokenKind
{
    RegistryRun,
    RegistryRunOnce,
    ScheduledTask
}

public sealed class BrokenStartupFinding
{
    public string Id { get; set; } = "";
    public StartupBrokenKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Detail { get; set; } = "";
    public string? Hive { get; set; }
    public string? RegistryPath { get; set; }
    public string? ValueName { get; set; }
    public string? TaskPath { get; set; }
    public string RawCommand { get; set; } = "";
    public string MissingTarget { get; set; } = "";
    public bool RequiresAdmin { get; set; }
}

public sealed class BrokenServiceFinding
{
    public string Id { get; set; } = "";
    public string ServiceName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    public string RawImagePath { get; set; } = "";
    public ServiceStartupType StartupType { get; set; }
    public string Description { get; set; } = "";
    public string Detail { get; set; } = "";
    public bool RequiresAdmin { get; set; }
}

public sealed class PathDuplicateFinding
{
    public string Id { get; set; } = "";
    public string Hive { get; set; } = "";
    public string RegistryPath { get; set; } = "";
    public string RawEntry { get; set; } = "";
    public string NormalizedKey { get; set; } = "";
    public bool IsCrossHiveShadow { get; set; }
    public int DuplicateCount { get; set; }
    public string Description { get; set; } = "";
    public string Detail { get; set; } = "";
    public bool RequiresAdmin { get; set; }
}

public sealed class BrokenDevEnvFinding
{
    public string Id { get; set; } = "";
    public string Hive { get; set; } = "";
    public string RegistryPath { get; set; } = "";
    public string VarName { get; set; } = "";
    public string RawValue { get; set; } = "";
    public string ExpandedPath { get; set; } = "";
    public bool ReferencedInPath { get; set; }
    public string Description { get; set; } = "";
    public string Detail { get; set; } = "";
    public bool RequiresAdmin { get; set; }
}

/// <summary>
/// Read-only diagnostics and backup-backed fixes for broken startup entries/tasks,
/// broken third-party services, PATH duplicates, and broken developer environment variables.
/// </summary>
public static class SystemHygieneAudit
{
    internal const string HkcuRunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string HklmRunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string HklmRun32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    internal const string HkcuRunOncePath = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    internal const string HklmRunOncePath = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    internal const string HklmRunOnce32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce";
    internal const string HkcuEnvPath = "Environment";
    internal const string HklmEnvPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    internal static readonly string[] DevEnvVarNames =
    {
        "JAVA_HOME",
        "CUDA_PATH",
        "ANDROID_HOME",
        "ANDROID_SDK_ROOT",
        "NVM_HOME",
        "NVM_SYMLINK",
        "PYTHONHOME",
        "GOROOT",
        "GOPATH",
        "CARGO_HOME",
        "RUSTUP_HOME",
        "DOTNET_ROOT",
        "GRADLE_HOME",
        "MAVEN_HOME",
        "VCPKG_ROOT",
        "PNPM_HOME"
    };

    private static readonly Regex ProtectedStartupRegex = new(
        @"SecurityHealth|RtkAud|Realtek|igfx|\bIntel(?!li)|NvBackend|\bAMD|Radeon|Synaptics|\bETD|\bElan(?!ce)|Waves|Dolby|Nahimic|MSI_|\bASUS|Armoury|Lenovo|Vanguard|vgtray|FACEIT|BattlEye|EasyAntiCheat|Defender",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string WinDirPrefix = NormalizeDirPrefix(Environment.GetFolderPath(Environment.SpecialFolder.Windows));

    private const uint InvalidFileAttributes = 0xFFFFFFFF;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;

    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private static readonly IntPtr HWND_BROADCAST = new(0xffff);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string lpFileName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out UIntPtr lpdwResult);

    internal enum FileProbeResult
    {
        Exists,
        NotFound,
        AccessDenied,
        OtherError
    }

    internal static FileProbeResult ProbeFileExistence(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return FileProbeResult.OtherError;
        uint attrs = GetFileAttributesW(path);
        if (attrs != InvalidFileAttributes) return FileProbeResult.Exists;
        int err = Marshal.GetLastWin32Error();
        return err switch
        {
            ErrorFileNotFound or ErrorPathNotFound => FileProbeResult.NotFound,
            ErrorAccessDenied => FileProbeResult.AccessDenied,
            _ => FileProbeResult.OtherError
        };
    }

    // -------------------------------------------------------------------------
    // 1. Broken startup entries (Run / RunOnce) & Task Scheduler broken tasks
    // -------------------------------------------------------------------------

    /// <summary>
    /// Scans HKCU/HKLM Run and RunOnce entries (skipping RunOnce when a reboot is pending)
    /// and non-Microsoft enabled Task Scheduler Exec tasks whose targets no longer exist.
    /// </summary>
    public static List<BrokenStartupFinding> ScanBrokenStartupAndTasks(
        ISet<char> fixedDrives,
        IReadOnlyDictionary<string, string> envMap,
        bool rebootPending,
        CancellationToken ct = default)
    {
        var findings = new List<BrokenStartupFinding>();
        bool isAdmin = Environment.IsPrivilegedProcess;
        var searchDirs = StartupInspector.DefaultSearchDirectories()
            .Where(d => IsOnFixedDrive(d, fixedDrives))
            .ToList();

        Func<string, string?> envLookup = key => envMap.TryGetValue(key, out string? v) ? v : null;
        Func<string, bool> existsProbe = path => StartupTargetExistsOrIndeterminate(path, fixedDrives, ProbeFileExistence);

        var targets = new List<(string Hive, string Path, StartupBrokenKind Kind, string ScopeLabel, bool NeedsAdmin)>
        {
            ("HKCU", HkcuRunPath, StartupBrokenKind.RegistryRun, "Автозагрузка текущего пользователя (Run)", false),
            ("HKLM", HklmRunPath, StartupBrokenKind.RegistryRun, "Автозагрузка всех пользователей (HKLM Run)", !isAdmin),
            ("HKLM", HklmRun32Path, StartupBrokenKind.RegistryRun, "Автозагрузка 32-разрядных программ (WOW6432Node Run)", !isAdmin)
        };

        if (!rebootPending)
        {
            targets.Add(("HKCU", HkcuRunOncePath, StartupBrokenKind.RegistryRunOnce, "Однократный запуск пользователя (RunOnce)", false));
            targets.Add(("HKLM", HklmRunOncePath, StartupBrokenKind.RegistryRunOnce, "Однократный запуск системы (HKLM RunOnce)", !isAdmin));
            targets.Add(("HKLM", HklmRunOnce32Path, StartupBrokenKind.RegistryRunOnce, "Однократный запуск 32-разрядных программ (WOW6432Node RunOnce)", !isAdmin));
        }

        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var root = Reg.Root(target.Hive);
                using var key = root.OpenSubKey(target.Path);
                if (key == null) continue;

                foreach (string valueName in key.GetValueNames())
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(valueName)) continue;

                    object? rawObj = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (rawObj is not string rawCmd || string.IsNullOrWhiteSpace(rawCmd)) continue;

                    if (IsBrokenStartupCommand(
                            valueName,
                            rawCmd,
                            StartKind.Registry,
                            fixedDrives,
                            envLookup,
                            existsProbe,
                            searchDirs,
                            out string missingTarget))
                    {
                        string displayTitle = Startup.NameFromKey(valueName) ?? valueName;
                        string idPrefix = target.Kind == StartupBrokenKind.RegistryRunOnce ? "broken-runonce" : "broken-run";
                        findings.Add(new BrokenStartupFinding
                        {
                            Id = $"{idPrefix}-{target.Hive.ToLowerInvariant()}-{findings.Count + 1}-{SanitizeId(valueName)}",
                            Kind = target.Kind,
                            Title = $"Удалить нерабочий автозапуск «{displayTitle}»",
                            Description = $"{target.ScopeLabel}: файл не найден ({missingTarget}).",
                            Detail = $"Ветвь: {target.Hive}\\{target.Path}\\{valueName}\nКоманда: {rawCmd}\nОтсутствующий файл: {missingTarget}",
                            Hive = target.Hive,
                            RegistryPath = target.Path,
                            ValueName = valueName,
                            RawCommand = rawCmd,
                            MissingTarget = missingTarget,
                            RequiresAdmin = target.NeedsAdmin
                        });
                    }
                }
            }
            catch { }
        }

        ScanBrokenScheduledTasks(findings, fixedDrives, envLookup, existsProbe, searchDirs, isAdmin, ct);

        return findings;
    }

    internal static bool IsBrokenStartupCommand(
        string entryName,
        string? rawCommand,
        StartKind kind,
        ISet<char> fixedDrives,
        Func<string, string?> envLookup,
        Func<string, bool> existsProbe,
        IReadOnlyList<string>? searchDirs,
        out string missingTarget)
    {
        missingTarget = "";
        if (string.IsNullOrWhiteSpace(rawCommand)) return false;
        if (IsProtectedStartup(entryName, rawCommand)) return false;

        string? token = StartupInspector.ParseCommandExecutable(rawCommand, envLookup);
        if (token == null || StartupInspector.HasUnexpandedEnvVar(token)) return false;

        bool isHostWrapper = StartupInspector.IsHostWrapper(token);
        if (!isHostWrapper && IsProtectedMicrosoftPath(token)) return false;
        if (Path.IsPathFullyQualified(token) && !IsOnFixedDrive(token, fixedDrives)) return false;

        if (!Path.IsPathFullyQualified(token) && !token.Contains('\\') && !token.Contains('/') &&
            !isHostWrapper && HasExistingAppPath(token, envLookup, existsProbe))
            return false;

        var item = new StartupItem
        {
            Name = entryName,
            Command = rawCommand,
            Kind = kind
        };

        if (StartupInspector.IsMicrosoftEntry(item)) return false;

        if (!StartupInspector.IsMissingTarget(item, existsProbe, envLookup, searchDirs))
            return false;

        string? hostTarget = isHostWrapper
            ? StartupInspector.ExtractStrictHostTarget(rawCommand, envLookup)
            : null;
        if (isHostWrapper && string.IsNullOrWhiteSpace(hostTarget)) return false;

        string? candidate = hostTarget ?? StartupInspector.ResolveExecutablePath(rawCommand, existsProbe, envLookup, searchDirs) ?? token;

        if (string.IsNullOrWhiteSpace(candidate)) return false;
        if (IsProtectedMicrosoftPath(candidate)) return false;
        if (Path.IsPathFullyQualified(candidate) && !IsOnFixedDrive(candidate, fixedDrives)) return false;

        missingTarget = candidate;
        return true;
    }

    private static bool HasExistingAppPath(string bareToken, Func<string, string?> envLookup, Func<string, bool> existsProbe)
    {
        string fileName = Path.HasExtension(bareToken) ? bareToken : bareToken + ".exe";
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + fileName);
                if (key?.GetValue(null) is not string raw || string.IsNullOrWhiteSpace(raw)) continue;
                string? parsed = StartupInspector.ParseCommandExecutable(raw, envLookup);
                if (string.IsNullOrWhiteSpace(parsed) || StartupInspector.HasUnexpandedEnvVar(parsed)) continue;
                if (Path.IsPathFullyQualified(parsed) && existsProbe(parsed))
                    return true;
            }
            catch { }
        }
        return false;
    }

    private static void ScanBrokenScheduledTasks(
        List<BrokenStartupFinding> findings,
        ISet<char> fixedDrives,
        Func<string, string?> envLookup,
        Func<string, bool> existsProbe,
        IReadOnlyList<string> searchDirs,
        bool isAdmin,
        CancellationToken ct)
    {
        object? svcObj = null;
        object? rootObj = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null) return;
            svcObj = Activator.CreateInstance(type);
            if (svcObj == null) return;
            dynamic svc = svcObj;
            svc.Connect();
            rootObj = svc.GetFolder("\\");
            if (rootObj != null)
                WalkBrokenTaskFolderCom(rootObj, findings, fixedDrives, envLookup, existsProbe, searchDirs, isAdmin, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        finally
        {
            if (rootObj != null) try { Marshal.ReleaseComObject(rootObj); } catch { }
            if (svcObj != null) try { Marshal.ReleaseComObject(svcObj); } catch { }
        }
    }

    private static void WalkBrokenTaskFolderCom(
        object folderObj,
        List<BrokenStartupFinding> findings,
        ISet<char> fixedDrives,
        Func<string, string?> envLookup,
        Func<string, bool> existsProbe,
        IReadOnlyList<string> searchDirs,
        bool isAdmin,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        dynamic folder = folderObj;
        string folderPath = "";
        try { folderPath = (string?)folder.Path ?? ""; } catch { }
        if (folderPath.Equals(@"\Microsoft", StringComparison.OrdinalIgnoreCase) ||
            folderPath.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
            return;

        object? tasksObj = null;
        try
        {
            tasksObj = folder.GetTasks(1); // TASK_ENUM_HIDDEN
            dynamic tasks = tasksObj;
            int count = (int)tasks.Count;
            for (int i = 1; i <= count; i++)
            {
                ct.ThrowIfCancellationRequested();
                object? taskObj = null;
                object? defObj = null;
                object? actionsObj = null;
                try
                {
                    taskObj = tasks[i];
                    if (taskObj == null) continue;
                    dynamic task = taskObj;

                    string name = ((string?)task.Name ?? "").Trim();
                    string path = ((string?)task.Path ?? "").Trim();
                    if (name.Length == 0 || path.Length == 0) continue;
                    if (name.Equals("Merno", StringComparison.OrdinalIgnoreCase)) continue;
                    if (path.Length >= 260 || path.IndexOfAny(new[] { '"', '\r', '\n' }) >= 0) continue;

                    int state = (int)task.State; // 1 = TASK_STATE_DISABLED
                    bool enabled = state != 1;
                    try { enabled = enabled && (bool)task.Enabled; } catch { }
                    if (!enabled) continue;

                    defObj = task.Definition;
                    if (defObj == null) continue;
                    actionsObj = ((dynamic)defObj).Actions;
                    if (actionsObj == null) continue;

                    dynamic actions = actionsObj;
                    int actCount = (int)actions.Count;
                    if (actCount <= 0) continue;

                    bool hasExecAction = false;
                    bool hasNonExecAction = false;
                    bool allExecBroken = true;
                    string firstRawCommand = "";
                    string firstMissingTarget = "";

                    for (int ai = 1; ai <= actCount; ai++)
                    {
                        object? actObj = null;
                        try
                        {
                            actObj = actions[ai];
                            if (actObj == null) continue;
                            dynamic act = actObj;
                            if ((int)act.Type != 0) // TASK_ACTION_EXEC = 0
                            {
                                hasNonExecAction = true;
                                break;
                            }

                            hasExecAction = true;
                            string actPath = ((string?)act.Path ?? "").Trim();
                            string actArgs = "";
                            try { actArgs = ((string?)act.Arguments ?? "").Trim(); } catch { }
                            string cmd = string.IsNullOrEmpty(actArgs) ? actPath : $"{actPath} {actArgs}";

                            if (IsBrokenStartupCommand(
                                    name,
                                    cmd,
                                    StartKind.Task,
                                    fixedDrives,
                                    envLookup,
                                    existsProbe,
                                    searchDirs,
                                    out string missingTarget))
                            {
                                if (firstRawCommand.Length == 0)
                                {
                                    firstRawCommand = cmd;
                                    firstMissingTarget = missingTarget;
                                }
                            }
                            else
                            {
                                allExecBroken = false;
                                break;
                            }
                        }
                        finally
                        {
                            if (actObj != null) try { Marshal.ReleaseComObject(actObj); } catch { }
                        }
                    }

                    if (hasExecAction && !hasNonExecAction && allExecBroken && firstMissingTarget.Length > 0)
                    {
                        string displayTitle = Startup.NameFromKey(name) ?? name;
                        findings.Add(new BrokenStartupFinding
                        {
                            Id = $"broken-task-{findings.Count + 1}-{SanitizeId(name)}",
                            Kind = StartupBrokenKind.ScheduledTask,
                            Title = $"Отключить нерабочую задачу «{displayTitle}»",
                            Description = $"Планировщик заданий: файл не найден ({firstMissingTarget}).",
                            Detail = $"Задача: {path}\nКоманда: {firstRawCommand}\nОтсутствующий файл: {firstMissingTarget}\nДействие: задача будет отключена (можно вернуть через «Откат изменений»).",
                            TaskPath = path,
                            RawCommand = firstRawCommand,
                            MissingTarget = firstMissingTarget,
                            RequiresAdmin = !isAdmin
                        });
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
                finally
                {
                    if (actionsObj != null) try { Marshal.ReleaseComObject(actionsObj); } catch { }
                    if (defObj != null) try { Marshal.ReleaseComObject(defObj); } catch { }
                    if (taskObj != null) try { Marshal.ReleaseComObject(taskObj); } catch { }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        finally
        {
            if (tasksObj != null) try { Marshal.ReleaseComObject(tasksObj); } catch { }
        }

        object? subsObj = null;
        try
        {
            subsObj = folder.GetFolders(0);
            dynamic subs = subsObj;
            int sCount = (int)subs.Count;
            for (int i = 1; i <= sCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                object? subObj = null;
                try
                {
                    subObj = subs[i];
                    if (subObj != null)
                        WalkBrokenTaskFolderCom(subObj, findings, fixedDrives, envLookup, existsProbe, searchDirs, isAdmin, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch { }
                finally
                {
                    if (subObj != null) try { Marshal.ReleaseComObject(subObj); } catch { }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        finally
        {
            if (subsObj != null) try { Marshal.ReleaseComObject(subsObj); } catch { }
        }
    }

    /// <summary>
    /// Removes a broken Run/RunOnce registry value with backup recording,
    /// or disables a broken Task Scheduler task with rollback support.
    /// </summary>
    public static (bool Ok, string Message) ApplyBrokenStartupOrTask(BrokenStartupFinding finding)
    {
        if (finding == null)
            return (false, "Не переданы данные нерабочей записи автозагрузки.");

        if (finding.Kind == StartupBrokenKind.ScheduledTask)
        {
            if (string.IsNullOrWhiteSpace(finding.TaskPath))
                return (false, "Не указан путь задачи планировщика.");
            if (!Environment.IsPrivilegedProcess)
                return (false, "Для отключения задачи планировщика нужны права администратора.");

            string taskPath = finding.TaskPath.Trim();
            string shortName = Path.GetFileName(taskPath.TrimEnd('\\'));
            if (string.IsNullOrWhiteSpace(shortName)) shortName = taskPath;

            try
            {
                using var session = Backup.Session();
                if (Backup.Current != null)
                    Backup.Current.Title = $"Умный аудит: отключение нерабочей задачи {shortName}";

                var item = new StartupItem
                {
                    Name = shortName,
                    Title = finding.Title,
                    Kind = StartKind.Task,
                    TaskPath = taskPath,
                    Enabled = true
                };

                bool ok = Startup.SetEnabled(item, false);
                if (!ok)
                    return (false, $"Не удалось отключить задачу планировщика «{taskPath}».");

                Backup.Save();
                return (true, $"Отключена нерабочая задача планировщика «{taskPath}».");
            }
            catch (Exception ex)
            {
                Log.Warn($"Умный аудит, задача {taskPath}: {ex.Message}");
                return (false, $"Ошибка при отключении задачи «{taskPath}»: {ex.Message}");
            }
        }

        string hive = (finding.Hive ?? "").Trim().ToUpperInvariant();
        string regPath = (finding.RegistryPath ?? "").Trim();
        string valueName = finding.ValueName ?? "";

        if (!IsAllowedStartupRegistryTarget(hive, regPath) || string.IsNullOrWhiteSpace(valueName))
            return (false, "Недопустимый путь реестра для удаления записи автозагрузки.");

        if (hive == "HKLM" && !Environment.IsPrivilegedProcess)
            return (false, "Для удаления записи автозагрузки всех пользователей нужны права администратора.");

        try
        {
            using var session = Backup.Session();
            if (Backup.Current != null)
                Backup.Current.Title = $"Умный аудит: удаление нерабочего автозапуска {valueName}";

            using var root = Reg.Root(hive);
            using var k = root.OpenSubKey(regPath, writable: true);
            if (k == null || k.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) == null)
                return (true, $"Запись автозагрузки «{valueName}» уже отсутствует.");

            Backup.Record(hive, regPath, valueName, k);
            k.DeleteValue(valueName, false);
            Backup.Save();

            if (Reg.Has(hive, regPath, valueName))
                return (false, $"Не удалось удалить запись автозагрузки «{valueName}».");

            Log.Ok($"Умный аудит: удалена нерабочая запись автозапуска {hive}\\{regPath}\\{valueName}");
            return (true, $"Удалена нерабочая запись автозагрузки «{valueName}».");
        }
        catch (Exception ex)
        {
            Log.Warn($"Умный аудит, автозапуск {hive}\\{regPath}\\{valueName}: {ex.Message}");
            return (false, $"Не удалось удалить запись автозагрузки «{valueName}»: {ex.Message}");
        }
    }

    // -------------------------------------------------------------------------
    // 2. Broken third-party services (ImagePath points to missing file)
    // -------------------------------------------------------------------------

    /// <summary>Scans stopped, non-disabled third-party Win32 services whose executable is missing on disk.</summary>
    public static List<BrokenServiceFinding> ScanBrokenThirdPartyServices(
        ISet<char> fixedDrives,
        CancellationToken ct = default)
    {
        var findings = new List<BrokenServiceFinding>();
        bool isAdmin = Environment.IsPrivilegedProcess;

        List<ServiceEntry> services;
        try { services = ServiceManager.Scan(); }
        catch { return findings; }

        foreach (var entry in services)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsBrokenThirdPartyServiceCandidate(entry, fixedDrives, ProbeFileExistence))
                continue;

            string display = string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.Name : entry.DisplayName;
            findings.Add(new BrokenServiceFinding
            {
                Id = $"broken-svc-{SanitizeId(entry.Name)}",
                ServiceName = entry.Name,
                DisplayName = display,
                ExecutablePath = entry.ExecutablePath,
                RawImagePath = entry.BinaryPath,
                StartupType = entry.StartupType,
                Description = $"Сторонняя служба ({ServiceManager.FormatStartupType(entry.StartupType)}): файл не найден.",
                Detail = $"Служба: {entry.Name} ({display})\nТип запуска: {ServiceManager.FormatStartupType(entry.StartupType)}\nПуть в реестре: {entry.BinaryPath}\nОтсутствующий файл: {entry.ExecutablePath}\nДействие: тип запуска будет переведён в «Отключена» (можно вернуть через «Откат изменений»).",
                RequiresAdmin = !isAdmin
            });
        }

        return findings;
    }

    internal static bool IsBrokenThirdPartyServiceCandidate(
        ServiceEntry? entry,
        ISet<char> fixedDrives,
        Func<string, FileProbeResult> probeFile)
    {
        if (entry == null) return false;
        if (entry.Origin != ServiceOrigin.ThirdParty) return false;
        if (!entry.CanControl) return false;
        if (ServiceManager.IsDisableNotRecommended(entry.Name)) return false;
        if (entry.State != ServiceRunState.Stopped) return false;
        if (entry.StartupType is ServiceStartupType.Disabled or ServiceStartupType.Boot or ServiceStartupType.System or ServiceStartupType.Unknown)
            return false;

        string exe = (entry.ExecutablePath ?? "").Trim();
        if (exe.Length == 0 || exe.Contains('%')) return false;
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;

        string fileName = Path.GetFileName(exe);
        if (fileName.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase)) return false;

        if (IsProtectedMicrosoftPath(exe)) return false;
        if (!IsOnFixedDrive(exe, fixedDrives)) return false;

        // Flag missing ONLY on ERROR_FILE_NOT_FOUND (2) or ERROR_PATH_NOT_FOUND (3); skip ERROR_ACCESS_DENIED (5).
        return probeFile(exe) == FileProbeResult.NotFound;
    }

    /// <summary>Disables a broken service via ServiceManager (recording Start/DelayedAutostart in Backup).</summary>
    public static (bool Ok, string Message) DisableBrokenService(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
            return (false, "Не указано имя службы.");
        if (!Environment.IsPrivilegedProcess)
            return (false, "Для отключения службы нужны права администратора.");

        var (ok, err) = ServiceManager.SetStartupType(serviceName, ServiceStartupType.Disabled);
        return ok
            ? (true, $"Служба «{serviceName}» переведена в режим «Отключена».")
            : (false, err ?? $"Не удалось отключить службу «{serviceName}».");
    }

    // -------------------------------------------------------------------------
    // 3. PATH duplicates
    // -------------------------------------------------------------------------

    /// <summary>Scans User and System PATH values for within-hive duplicates and cross-hive shadows.</summary>
    public static List<PathDuplicateFinding> ScanPathDuplicates(
        IReadOnlyDictionary<string, string> envMap,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string? userPathRaw = Reg.Get("HKCU", HkcuEnvPath, "Path") as string;
        ct.ThrowIfCancellationRequested();
        string? machinePathRaw = Reg.Get("HKLM", HklmEnvPath, "Path") as string;
        return FindDuplicatePathEntries(userPathRaw, machinePathRaw, envMap, Environment.IsPrivilegedProcess);
    }

    internal static List<PathDuplicateFinding> FindDuplicatePathEntries(
        string? userPathRaw,
        string? machinePathRaw,
        IReadOnlyDictionary<string, string> envMap,
        bool isAdmin)
    {
        var findings = new List<PathDuplicateFinding>();

        var machineParts = SplitPathValue(machinePathRaw);
        var userParts = SplitPathValue(userPathRaw);

        var machineGroups = GroupPathEntries(machineParts, envMap);
        var userGroups = GroupPathEntries(userParts, envMap);
        var machineKeys = new HashSet<string>(machineGroups.Select(g => g.NormalizedKey), StringComparer.OrdinalIgnoreCase);

        // 1. User PATH: cross-hive shadow entries (already present in System PATH) and within-hive duplicates.
        int userIdx = 0;
        foreach (var group in userGroups)
        {
            userIdx++;
            if (machineKeys.Contains(group.NormalizedKey))
            {
                string preferred = PickPreferredEntry(group.Entries);
                findings.Add(new PathDuplicateFinding
                {
                    Id = $"path-dup-hkcu-shadow-{userIdx}",
                    Hive = "HKCU",
                    RegistryPath = HkcuEnvPath,
                    RawEntry = preferred,
                    NormalizedKey = group.NormalizedKey,
                    IsCrossHiveShadow = true,
                    DuplicateCount = group.Entries.Count,
                    Description = $"Дублирует System PATH: {preferred}",
                    Detail = $"Ветвь: HKCU\\{HkcuEnvPath}\\Path\nЗапись уже присутствует в System PATH ({group.NormalizedKey}).\nКопий в User PATH для удаления: {group.Entries.Count}.",
                    RequiresAdmin = false
                });
            }
            else if (group.Entries.Count > 1)
            {
                int extra = group.Entries.Count - 1;
                string preferred = PickPreferredEntry(group.Entries);
                findings.Add(new PathDuplicateFinding
                {
                    Id = $"path-dup-hkcu-{userIdx}",
                    Hive = "HKCU",
                    RegistryPath = HkcuEnvPath,
                    RawEntry = preferred,
                    NormalizedKey = group.NormalizedKey,
                    IsCrossHiveShadow = false,
                    DuplicateCount = extra,
                    Description = $"Повторяется в User PATH ({group.Entries.Count}x): {preferred}",
                    Detail = $"Ветвь: HKCU\\{HkcuEnvPath}\\Path\nСохранится одна запись: {preferred}\nЛишних повторов к удалению: {extra}.",
                    RequiresAdmin = false
                });
            }
        }

        // 2. System PATH: within-hive duplicates.
        int machineIdx = 0;
        foreach (var group in machineGroups)
        {
            machineIdx++;
            if (group.Entries.Count <= 1) continue;

            int extra = group.Entries.Count - 1;
            string preferred = PickPreferredEntry(group.Entries);
            findings.Add(new PathDuplicateFinding
            {
                Id = $"path-dup-hklm-{machineIdx}",
                Hive = "HKLM",
                RegistryPath = HklmEnvPath,
                RawEntry = preferred,
                NormalizedKey = group.NormalizedKey,
                IsCrossHiveShadow = false,
                DuplicateCount = extra,
                Description = $"Повторяется в System PATH ({group.Entries.Count}x): {preferred}",
                Detail = $"Ветвь: HKLM\\{HklmEnvPath}\\Path\nСохранится одна запись: {preferred}\nЛишних повторов к удалению: {extra}.",
                RequiresAdmin = !isAdmin
            });
        }

        return findings;
    }

    /// <summary>
    /// Deduplicates a semicolon-delimited PATH string:
    /// - For keys in <paramref name="crossHiveKeysToDrop"/>, removes all occurrences.
    /// - For keys in <paramref name="normalizedKeysToDedupe"/>, keeps a single entry at the first occurrence's
    ///   position (preferring a %VAR% form when colliding with an expanded literal path) and removes extra copies.
    /// - All other entries remain untouched in their original order.
    /// </summary>
    internal static string DeduplicatePathValue(
        string rawPathValue,
        IReadOnlyCollection<string> normalizedKeysToDedupe,
        IReadOnlyCollection<string>? crossHiveKeysToDrop,
        IReadOnlyDictionary<string, string> envMap,
        out int removedCount)
    {
        removedCount = 0;
        if (string.IsNullOrEmpty(rawPathValue)) return "";

        var dedupeSet = new HashSet<string>(normalizedKeysToDedupe ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var dropSet = new HashSet<string>(crossHiveKeysToDrop ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        var parts = SplitPathValue(rawPathValue);
        if (parts.Count == 0) return "";

        var normalizedKeys = parts.Select(p => NormalizePathKey(p, envMap)).ToList();

        // For each key to deduplicate, pick the preferred raw representation (%VAR% wins over literal path).
        var preferredByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < parts.Count; i++)
        {
            string key = normalizedKeys[i];
            if (!dedupeSet.Contains(key) || dropSet.Contains(key)) continue;

            if (!preferredByKey.TryGetValue(key, out string? existing))
            {
                preferredByKey[key] = parts[i];
            }
            else if (!existing.Contains('%') && parts[i].Contains('%'))
            {
                preferredByKey[key] = parts[i];
            }
        }

        var kept = new List<string>(parts.Count);
        var emittedDedupeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < parts.Count; i++)
        {
            string key = normalizedKeys[i];
            if (dropSet.Contains(key))
            {
                removedCount++;
                continue;
            }

            if (dedupeSet.Contains(key))
            {
                if (emittedDedupeKeys.Add(key))
                {
                    kept.Add(preferredByKey[key]);
                }
                else
                {
                    removedCount++;
                }
                continue;
            }

            kept.Add(parts[i]);
        }

        return string.Join(";", kept);
    }

    internal static string NormalizePathKey(string rawEntry, IReadOnlyDictionary<string, string> envMap)
    {
        string trimmed = (rawEntry ?? "").Trim().Trim('"').Trim();
        if (trimmed.Length == 0) return "";

        string expanded = SmartAudit.ExpandEnvSoft(trimmed, envMap).Trim().Trim('"').Trim();
        expanded = expanded.Replace('/', '\\');

        if (!expanded.Contains('%') && IsLocalDriveSyntax(expanded))
        {
            try { expanded = Path.GetFullPath(expanded); }
            catch { }
        }

        if (expanded.Length > 3)
            expanded = expanded.TrimEnd('\\');
        else if (expanded.Length == 2 && char.IsAsciiLetter(expanded[0]) && expanded[1] == ':')
            expanded += "\\";

        return expanded.ToLowerInvariant();
    }

    // -------------------------------------------------------------------------
    // 4. Broken developer environment variables
    // -------------------------------------------------------------------------

    /// <summary>Scans allowlisted developer environment variables in HKCU and HKLM pointing to missing directories.</summary>
    public static List<BrokenDevEnvFinding> ScanBrokenDevEnvVars(
        ISet<char> fixedDrives,
        IReadOnlyDictionary<string, string> envMap,
        CancellationToken ct = default)
    {
        var findings = new List<BrokenDevEnvFinding>();
        bool isAdmin = Environment.IsPrivilegedProcess;

        string userPathRaw = Reg.Get("HKCU", HkcuEnvPath, "Path") as string ?? "";
        string machinePathRaw = Reg.Get("HKLM", HklmEnvPath, "Path") as string ?? "";
        string combinedPath = userPathRaw + ";" + machinePathRaw;

        var scopes = new[]
        {
            (Hive: "HKCU", Path: HkcuEnvPath),
            (Hive: "HKLM", Path: HklmEnvPath)
        };

        foreach (var scope in scopes)
        {
            ct.ThrowIfCancellationRequested();
            var rawVars = ReadAllowedRawEnvVars(scope.Hive, scope.Path);
            var scopeFindings = FindBrokenDevEnvVars(
                scope.Hive,
                scope.Path,
                rawVars,
                combinedPath,
                fixedDrives,
                envMap,
                isAdmin,
                path => SafeFs.IsLocal(path) && (Directory.Exists(path) || File.Exists(path)));
            findings.AddRange(scopeFindings);
        }

        return findings;
    }

    internal static List<BrokenDevEnvFinding> FindBrokenDevEnvVars(
        string hive,
        string registryPath,
        IReadOnlyDictionary<string, string> rawHiveVars,
        string? combinedRawPath,
        ISet<char> fixedDrives,
        IReadOnlyDictionary<string, string> envMap,
        bool isAdmin,
        Func<string, bool> targetExists)
    {
        var findings = new List<BrokenDevEnvFinding>();
        if (rawHiveVars == null || rawHiveVars.Count == 0) return findings;

        bool needsAdmin = string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase) && !isAdmin;
        string pathBlob = combinedRawPath ?? "";

        foreach (string varName in DevEnvVarNames)
        {
            if (!Backup.IsAllowedDevEnvVarName(varName)) continue;
            if (!rawHiveVars.TryGetValue(varName, out string? rawValue) || string.IsNullOrWhiteSpace(rawValue))
                continue;

            string trimmed = rawValue.Trim();
            if (trimmed.Contains(';')) continue; // Skip multi-path values.

            string expanded = SmartAudit.ExpandEnvSoft(trimmed.Trim('"'), envMap).Trim().Trim('"');
            if (expanded.Length == 0 || expanded.Contains('%')) continue;
            if (!IsOnFixedDrive(expanded, fixedDrives)) continue;

            bool exists;
            try { exists = targetExists(expanded); }
            catch { continue; }
            if (exists) continue;

            bool referencedInPath = pathBlob.Contains($"%{varName}%", StringComparison.OrdinalIgnoreCase);
            string scopeLabel = string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase) ? "System" : "User";
            string refNote = referencedInPath
                ? $"\nВнимание: переменная %{varName}% упоминается в PATH."
                : "";

            findings.Add(new BrokenDevEnvFinding
            {
                Id = $"broken-env-{hive.ToLowerInvariant()}-{varName.ToLowerInvariant()}",
                Hive = hive,
                RegistryPath = registryPath,
                VarName = varName,
                RawValue = rawValue,
                ExpandedPath = expanded,
                ReferencedInPath = referencedInPath,
                Description = $"{scopeLabel}: {varName} указывает на отсутствующую папку ({expanded}).",
                Detail = $"Ветвь: {hive}\\{registryPath}\\{varName}\nТекущее значение: {rawValue}\nРаскрытый путь не найден: {expanded}{refNote}",
                RequiresAdmin = needsAdmin
            });
        }

        return findings;
    }

    /// <summary>Deletes an allowlisted broken developer environment variable with Backup recording and WM_SETTINGCHANGE broadcast.</summary>
    public static (bool Ok, string Message) DeleteDevEnvVar(string hive, string registryPath, string varName)
    {
        string normHive = (hive ?? "").Trim().ToUpperInvariant();
        string normPath = (registryPath ?? "").Trim();
        string normVar = (varName ?? "").Trim();

        bool validTarget =
            (normHive == "HKCU" && string.Equals(normPath, HkcuEnvPath, StringComparison.OrdinalIgnoreCase)) ||
            (normHive == "HKLM" && string.Equals(normPath, HklmEnvPath, StringComparison.OrdinalIgnoreCase));

        if (!validTarget || !Backup.IsAllowedDevEnvVarName(normVar))
            return (false, $"Переменная «{normVar}» не входит в разрешённый список для безопасного удаления.");

        if (normHive == "HKLM" && !Environment.IsPrivilegedProcess)
            return (false, "Для удаления системной переменной среды нужны права администратора.");

        try
        {
            using var session = Backup.Session();
            if (Backup.Current != null)
                Backup.Current.Title = $"Умный аудит: удаление нерабочей переменной {normVar}";

            using var root = Reg.Root(normHive);
            using var k = root.OpenSubKey(normPath, writable: true);
            if (k == null || k.GetValue(normVar, null, RegistryValueOptions.DoNotExpandEnvironmentNames) == null)
                return (true, $"Переменная среды «{normVar}» уже отсутствует.");

            Backup.Record(normHive, normPath, normVar, k);
            k.DeleteValue(normVar, false);
            Backup.Save();

            if (Reg.Has(normHive, normPath, normVar))
                return (false, $"Не удалось удалить переменную среды «{normVar}».");

            BroadcastEnvironmentChange();
            Log.Ok($"Умный аудит: удалена нерабочая переменная среды {normHive}\\{normPath}\\{normVar}");
            return (true, $"Удалена нерабочая переменная среды «{normVar}» ({normHive}).");
        }
        catch (Exception ex)
        {
            Log.Warn($"Умный аудит, переменная {normHive}\\{normPath}\\{normVar}: {ex.Message}");
            return (false, $"Не удалось удалить переменную «{normVar}»: {ex.Message}");
        }
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static Dictionary<string, string> ReadAllowedRawEnvVars(string hive, string regPath)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Reg.Root(hive);
            using var key = root.OpenSubKey(regPath);
            if (key == null) return map;

            foreach (string varName in DevEnvVarNames)
            {
                if (key.GetValue(varName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string val &&
                    !string.IsNullOrWhiteSpace(val))
                {
                    map[varName] = val;
                }
            }
        }
        catch { }
        return map;
    }

    private static bool StartupTargetExistsOrIndeterminate(
        string path,
        ISet<char> fixedDrives,
        Func<string, FileProbeResult> probeFile)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        if (!SafeFs.IsLocal(path)) return true;
        if (!IsOnFixedDrive(path, fixedDrives)) return true;

        var probe = probeFile(path);
        return probe != FileProbeResult.NotFound;
    }

    private static bool IsProtectedStartup(string name, string command) =>
        ProtectedStartupRegex.IsMatch(name + " " + command);

    internal static bool IsProtectedMicrosoftPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string norm = path.Trim().Trim('"').Replace('/', '\\');

        if (!string.IsNullOrEmpty(WinDirPrefix) &&
            norm.StartsWith(WinDirPrefix, StringComparison.OrdinalIgnoreCase))
            return true;

        return norm.Contains(@"\Windows\System32\", StringComparison.OrdinalIgnoreCase)
            || norm.Contains(@"\Windows\SysWOW64\", StringComparison.OrdinalIgnoreCase)
            || norm.Contains(@"\Windows\SystemApps\", StringComparison.OrdinalIgnoreCase)
            || norm.Contains(@"\Program Files\WindowsApps\", StringComparison.OrdinalIgnoreCase)
            || norm.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)
            || norm.Contains(@"\Windows Defender\", StringComparison.OrdinalIgnoreCase)
            || norm.Contains(@"\Program Files\Microsoft", StringComparison.OrdinalIgnoreCase)
            || norm.Contains(@"\Program Files (x86)\Microsoft", StringComparison.OrdinalIgnoreCase)
            || norm.Contains(@"\ProgramData\Microsoft\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAllowedStartupRegistryTarget(string hive, string regPath)
    {
        if (hive == "HKCU")
        {
            return string.Equals(regPath, HkcuRunPath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(regPath, HkcuRunOncePath, StringComparison.OrdinalIgnoreCase);
        }

        if (hive == "HKLM")
        {
            return string.Equals(regPath, HklmRunPath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(regPath, HklmRun32Path, StringComparison.OrdinalIgnoreCase)
                || string.Equals(regPath, HklmRunOncePath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(regPath, HklmRunOnce32Path, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool IsLocalDriveSyntax(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/');

    private static bool IsOnFixedDrive(string? path, ISet<char> fixedDrives)
    {
        if (string.IsNullOrWhiteSpace(path) || fixedDrives == null || fixedDrives.Count == 0) return false;
        string trimmed = path.Trim().Trim('"');
        if (!IsLocalDriveSyntax(trimmed)) return false;
        return fixedDrives.Contains(char.ToUpperInvariant(trimmed[0]));
    }

    private static List<string> SplitPathValue(string? rawPath) =>
        string.IsNullOrWhiteSpace(rawPath)
            ? new List<string>()
            : rawPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static List<(string NormalizedKey, List<string> Entries)> GroupPathEntries(
        List<string> parts,
        IReadOnlyDictionary<string, string> envMap)
    {
        var order = new List<string>();
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (string part in parts)
        {
            string key = NormalizePathKey(part, envMap);
            if (key.Length == 0) continue;

            if (!map.TryGetValue(key, out var list))
            {
                list = new List<string>();
                map[key] = list;
                order.Add(key);
            }
            list.Add(part);
        }

        return order.Select(k => (k, map[k])).ToList();
    }

    private static string PickPreferredEntry(List<string> entries)
    {
        foreach (string e in entries)
        {
            if (e.Contains('%'))
                return e;
        }
        return entries[0];
    }

    private static string SanitizeId(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "item";
        var chars = raw.Trim().ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-')
            .ToArray();
        string s = Regex.Replace(new string(chars), @"-{2,}", "-").Trim('-');
        if (s.Length > 40) s = s[..40].TrimEnd('-');
        return s.Length == 0 ? "item" : s;
    }

    private static string NormalizeDirPrefix(string dir) =>
        string.IsNullOrEmpty(dir) ? "" : (dir.EndsWith('\\') ? dir : dir + "\\");

    private static void BroadcastEnvironmentChange()
    {
        try
        {
            _ = SendMessageTimeoutW(
                HWND_BROADCAST,
                WM_SETTINGCHANGE,
                UIntPtr.Zero,
                "Environment",
                SMTO_ABORTIFHUNG,
                2000,
                out _);
        }
        catch { }
    }
}
