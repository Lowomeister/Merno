// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Merno.Core;

public static partial class SmartAudit
{
    private static void ScanStartupFromDownloads(SmartAuditReport report, CancellationToken ct)
    {
        string downloadsDir = Path.Combine(CleanupPaths.Profile, "Downloads").TrimEnd('\\') + "\\";
        using var key = Registry.CurrentUser.OpenSubKey(HkcuRunPath);
        if (key == null) return;

        foreach (var valueName in key.GetValueNames())
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(valueName)) continue;
            if (key.GetValue(valueName) is not string rawCmd || string.IsNullOrWhiteSpace(rawCmd)) continue;

            string? exe = StartupInspector.ResolveExecutablePath(rawCmd)
                ?? StartupInspector.ParseCommandExecutable(rawCmd);
            if (string.IsNullOrWhiteSpace(exe)) continue;
            if (StartupInspector.IsHostWrapper(exe)) continue;
            if (!SafeFs.IsLocalNoLinks(exe)) continue;

            string fullExe;
            try { fullExe = Path.GetFullPath(exe); }
            catch { continue; }

            if (!fullExe.StartsWith(downloadsDir, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!File.Exists(fullExe))
                continue;

            string targetExe = SuggestToolDestination(fullExe);
            long size = 0;
            try { size = new FileInfo(fullExe).Length; } catch { }

            report.StartupDownloadsCount++;
            report.Items.Add(new SmartAuditItem
            {
                Id = $"startup-dl-{valueName}",
                Category = SmartAuditCategory.StartupFromDownloads,
                Risk = SmartAuditRisk.Medium,
                Title = $"Перенести автозапуск «{valueName}» из Загрузок",
                Description = $"Программа запускается из Downloads. Перенос в {Path.GetDirectoryName(targetExe)} защитит автозапуск при очистке Загрузок.",
                Detail = $"Текущий путь: {fullExe}\nКоманда: {rawCmd}\nНовый путь: {targetExe}",
                Bytes = size,
                RequiresAdmin = false,
                IsSelected = true,
                SourcePath = fullExe,
                TargetPath = targetExe,
                CanEditTarget = false,
                RegistryHive = "HKCU",
                RegistryPath = HkcuRunPath,
                RegistryName = valueName,
                OriginalCommand = rawCmd
            });
        }
    }

    private static void ScanDownloadsInstallers(SmartAuditReport report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in report.Items)
        {
            if (item.Category == SmartAuditCategory.LocalAiModels && item.TargetPaths != null)
            {
                foreach (var p in item.TargetPaths)
                {
                    string c = TryCanonicalPath(p);
                    if (!string.IsNullOrEmpty(c)) excluded.Add(c);
                }
            }
            else if (item.Category == SmartAuditCategory.StartupFromDownloads)
            {
                string c = TryCanonicalPath(item.SourcePath);
                if (!string.IsNullOrEmpty(c)) excluded.Add(c);
            }
        }

        List<DownloadsInstallerFinding> findings;
        try { findings = DevDiskAudit.ScanOldAndDuplicateDownloadsInstallers(excluded, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (установщики в Загрузках): " + ex.Message);
            return;
        }

        var rbLimitsByDrive = new Dictionary<char, (bool Disabled, long? MaxBytes)>();
        foreach (var f in findings)
        {
            if (f.FilePaths == null || f.FilePaths.Count == 0)
                continue;

            char letter = char.ToUpperInvariant(f.DriveLetter);
            if (!rbLimitsByDrive.TryGetValue(letter, out var rbLimit))
            {
                rbLimit = QueryRecycleBinLimits(letter);
                rbLimitsByDrive[letter] = rbLimit;
            }

            string? rbWarning = null;
            if (rbLimit.Disabled)
            {
                rbWarning = $"Корзина на диске {letter}: отключена — отправка в Корзину недоступна (удалите вручную).";
            }
            else if (rbLimit.MaxBytes.HasValue && rbLimit.MaxBytes.Value > 0 && f.Bytes > rbLimit.MaxBytes.Value)
            {
                rbWarning = $"Размер ({Sh.Size(f.Bytes)}) больше лимита Корзины ({Sh.Size(rbLimit.MaxBytes.Value)}) — Windows отклонит отправку в Корзину.";
            }

            bool singleFile = f.FilePaths.Count == 1;
            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.DownloadsInstallers,
                Risk = SmartAuditRisk.Low,
                Title = f.Title,
                Description = f.Description,
                Detail = f.Detail,
                Bytes = f.Bytes,
                RequiresAdmin = false,
                IsSelected = f.IsDuplicate,
                SourcePath = singleFile ? f.FilePaths[0] : Path.GetDirectoryName(f.FilePaths[0]),
                IsFileItem = singleFile,
                TargetPaths = f.FilePaths,
                RecycleBinWarning = rbWarning,
                ActionKind = SmartAuditActionKind.DeleteToRecycleBin
            });
        }
    }

    private static void ScanDevCaches(SmartAuditReport report, IReadOnlyDictionary<string, string> envMap, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        List<DevCacheFinding> findings;
        try { findings = DevDiskAudit.ScanLargeDevCaches(envMap, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (кэши инструментов разработки): " + ex.Message);
            return;
        }

        foreach (var f in findings)
        {
            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.DevCaches,
                Risk = SmartAuditRisk.Low,
                Title = f.Title,
                Description = f.Description,
                Detail = f.Detail,
                Bytes = f.Bytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = f.CacheDirs.FirstOrDefault(),
                TargetPaths = f.CacheDirs,
                ActionKind = SmartAuditActionKind.ClearDevCache
            });
        }
    }

    private static void ScanWslDockerVhdx(SmartAuditReport report, IReadOnlyDictionary<string, string> envMap, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        List<WslVhdxFinding> findings;
        try { findings = DevDiskAudit.ScanWslDockerVhdx(envMap, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (виртуальные диски WSL2/Docker): " + ex.Message);
            return;
        }

        foreach (var f in findings)
        {
            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.WslDockerVhdx,
                Risk = SmartAuditRisk.Medium,
                Title = $"Сжать виртуальный диск {f.Label}",
                Description = f.Description,
                Detail = f.Detail,
                Bytes = f.Bytes,
                RequiresAdmin = f.RequiresAdmin,
                IsSelected = false,
                SourcePath = f.VhdxPath,
                IsFileItem = true,
                ActionKind = SmartAuditActionKind.CompactVhdx
            });
        }
    }

    private static void ScanBrokenStartupAndTasks(
        SmartAuditReport report,
        ISet<char> fixedDrives,
        IReadOnlyDictionary<string, string> envMap,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        List<BrokenStartupFinding> findings;
        try
        {
            findings = SystemHygieneAudit.ScanBrokenStartupAndTasks(
                fixedDrives,
                envMap,
                report.PendingRebootReasons.Count > 0,
                ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (битая автозагрузка и планировщик): " + ex.Message);
            return;
        }

        foreach (var f in findings)
        {
            bool isTask = f.Kind == StartupBrokenKind.ScheduledTask;
            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.BrokenStartupAndTasks,
                Risk = SmartAuditRisk.Low,
                Title = f.Title,
                Description = f.Description,
                Detail = f.Detail,
                Bytes = 0,
                RequiresAdmin = f.RequiresAdmin,
                IsSelected = false,
                RegistryHive = f.Hive,
                RegistryPath = f.RegistryPath,
                RegistryName = f.ValueName,
                TaskPath = f.TaskPath,
                OriginalCommand = f.RawCommand,
                StartupBrokenKind = f.Kind,
                MissingTarget = f.MissingTarget,
                ActionKind = isTask
                    ? SmartAuditActionKind.DisableTask
                    : SmartAuditActionKind.DeleteStartupEntry
            });
        }
    }

    private static void ScanBrokenServices(SmartAuditReport report, ISet<char> fixedDrives, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        List<BrokenServiceFinding> findings;
        try { findings = SystemHygieneAudit.ScanBrokenThirdPartyServices(fixedDrives, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (сломанные сторонние службы): " + ex.Message);
            return;
        }

        foreach (var f in findings)
        {
            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.BrokenServices,
                Risk = SmartAuditRisk.Medium,
                Title = $"Отключить сломанную службу «{f.DisplayName}»",
                Description = f.Description,
                Detail = f.Detail,
                Bytes = 0,
                RequiresAdmin = f.RequiresAdmin,
                IsSelected = false,
                ServiceName = f.ServiceName,
                ActionKind = SmartAuditActionKind.DisableService
            });
        }
    }

    private static void ScanPathDuplicates(SmartAuditReport report, IReadOnlyDictionary<string, string> envMap, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        List<PathDuplicateFinding> findings;
        try { findings = SystemHygieneAudit.ScanPathDuplicates(envMap, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (дубликаты PATH): " + ex.Message);
            return;
        }

        foreach (var f in findings)
        {
            bool isHklm = string.Equals(f.Hive, "HKLM", StringComparison.OrdinalIgnoreCase);
            string title = f.IsCrossHiveShadow
                ? "Убрать дубль System PATH из User PATH"
                : (isHklm ? "Убрать дубликат из System PATH" : "Убрать дубликат из User PATH");

            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.PathHygiene,
                Risk = f.RequiresAdmin ? SmartAuditRisk.Medium : SmartAuditRisk.Low,
                Title = title,
                Description = f.Description,
                Detail = f.Detail,
                Bytes = 0,
                RequiresAdmin = f.RequiresAdmin,
                IsSelected = !f.RequiresAdmin,
                RegistryHive = f.Hive,
                RegistryPath = f.RegistryPath,
                RegistryName = "Path",
                PathEntry = f.RawEntry,
                NormalizedPathKey = f.NormalizedKey,
                IsCrossHivePathDuplicate = f.IsCrossHiveShadow,
                ActionKind = SmartAuditActionKind.DeduplicatePath
            });
        }
    }

    private static void ScanBrokenDevEnvVars(
        SmartAuditReport report,
        ISet<char> fixedDrives,
        IReadOnlyDictionary<string, string> envMap,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        List<BrokenDevEnvFinding> findings;
        try { findings = SystemHygieneAudit.ScanBrokenDevEnvVars(fixedDrives, envMap, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (битые переменные среды): " + ex.Message);
            return;
        }

        foreach (var f in findings)
        {
            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.PathHygiene,
                Risk = f.RequiresAdmin ? SmartAuditRisk.Medium : SmartAuditRisk.Low,
                Title = $"Удалить нерабочую переменную {f.VarName}",
                Description = f.Description,
                Detail = f.Detail,
                Bytes = 0,
                RequiresAdmin = f.RequiresAdmin,
                IsSelected = false,
                RegistryHive = f.Hive,
                RegistryPath = f.RegistryPath,
                RegistryName = f.VarName,
                ActionKind = SmartAuditActionKind.DeleteEnvVar
            });
        }
    }

    private static void ScanPathHygiene(
        SmartAuditReport report,
        HashSet<char> fixedDrives,
        IReadOnlyDictionary<string, string> envVars,
        CancellationToken ct)
    {
        var targets = new[]
        {
            (Hive: "HKCU", Path: HkcuEnvPath, Label: "User PATH", NeedsAdmin: false),
            (Hive: "HKLM", Path: HklmEnvPath, Label: "System PATH", NeedsAdmin: !Environment.IsPrivilegedProcess)
        };

        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            if (Reg.Get(target.Hive, target.Path, "Path") is not string rawPath || string.IsNullOrEmpty(rawPath))
                continue;

            var parts = rawPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var rawEntry in parts)
            {
                ct.ThrowIfCancellationRequested();
                report.TotalPathCount++;

                string expanded = ExpandEnvSoft(rawEntry, envVars);
                if (expanded.Contains('%'))
                    continue; // Unknown variable: never mark as dead.

                if (!SafeFs.IsLocal(expanded))
                    continue;

                char letter = char.ToUpperInvariant(expanded[0]);
                if (!fixedDrives.Contains(letter))
                    continue; // Removable or disconnected drive.

                bool exists;
                try { exists = Directory.Exists(expanded); }
                catch { continue; }

                if (exists) continue;

                report.DeadPathCount++;
                report.Items.Add(new SmartAuditItem
                {
                    Id = $"path-{target.Hive}-{rawEntry.GetHashCode():X8}",
                    Category = SmartAuditCategory.PathHygiene,
                    Risk = target.NeedsAdmin ? SmartAuditRisk.Medium : SmartAuditRisk.Low,
                    Title = $"Убрать нерабочий путь из {target.Label}",
                    Description = rawEntry,
                    Detail = $"Ветвь: {target.Hive}\\{target.Path}\\Path\nРаскрытый путь не найден: {expanded}",
                    Bytes = 0,
                    RequiresAdmin = target.NeedsAdmin,
                    IsSelected = !target.NeedsAdmin,
                    RegistryHive = target.Hive,
                    RegistryPath = target.Path,
                    RegistryName = "Path",
                    PathEntry = rawEntry
                });
            }
        }
    }

    private static void ScanSdkLeftovers(SmartAuditReport report, CancellationToken ct)
    {
        string profile = CleanupPaths.Profile;
        string localAppData = Path.Combine(profile, "AppData", "Local");
        string pythonRoot = Path.Combine(localAppData, "Programs", "Python");

        if (Directory.Exists(pythonRoot) && SafeFs.IsLocalNoLinks(pythonRoot))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(pythonRoot, "Python3*"))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!SafeFs.IsLocalNoLinks(dir)) continue;
                    string exe = Path.Combine(dir, "python.exe");
                    if (File.Exists(exe)) continue;

                    long bytes = DiskAnalyzer.MeasureFolder(dir, ct);
                    string name = Path.GetFileName(dir);
                    report.Items.Add(new SmartAuditItem
                    {
                        Id = $"sdk-py-{name}",
                        Category = SmartAuditCategory.SdkLeftovers,
                        Risk = SmartAuditRisk.Low,
                        Title = $"Удалить остатки {name}",
                        Description = $"Папка без python.exe ({Sh.Size(bytes)}).",
                        Detail = $"Путь: {dir}\nИсполняемый файл python.exe отсутствует.",
                        Bytes = bytes,
                        RequiresAdmin = false,
                        IsSelected = true,
                        SourcePath = dir
                    });
                }
            }
            catch { }
        }

        string ollamaDir = Path.Combine(profile, ".ollama");
        if (Directory.Exists(ollamaDir) && SafeFs.IsLocalNoLinks(ollamaDir))
        {
            try
            {
                string modelsDir = Path.Combine(ollamaDir, "models");
                bool hasModels = Directory.Exists(modelsDir) &&
                                 Directory.EnumerateFiles(modelsDir, "*", SearchOption.AllDirectories).Any();
                if (!hasModels)
                {
                    long bytes = DiskAnalyzer.MeasureFolder(ollamaDir, ct);
                    if (bytes < 5L * 1024 * 1024)
                    {
                        report.Items.Add(new SmartAuditItem
                        {
                            Id = "sdk-ollama-empty",
                            Category = SmartAuditCategory.SdkLeftovers,
                            Risk = SmartAuditRisk.Low,
                            Title = "Удалить пустой хвост .ollama",
                            Description = $"Папка без моделей Ollama ({Sh.Size(bytes)}).",
                            Detail = $"Путь: {ollamaDir}\nМодели не найдены.",
                            Bytes = bytes,
                            RequiresAdmin = false,
                            IsSelected = false,
                            SourcePath = ollamaDir
                        });
                    }
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// Scans for local AI models, incomplete model downloads, browser on-device AI models,
    /// hidden weights inside games/apps, AI updater caches, orphaned DeepSeek data, and redundant installers.
    /// </summary>
}
