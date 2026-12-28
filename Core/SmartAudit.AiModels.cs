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
    private static void ScanLocalAiModels(SmartAuditReport report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        string profile = CleanupPaths.Profile;
        var ctx = new AiScanContext
        {
            Profile = profile,
            LocalAppData = Path.Combine(profile, "AppData", "Local"),
            LocalLowAppData = Path.Combine(profile, "AppData", "LocalLow"),
            RoamingAppData = Path.Combine(profile, "AppData", "Roaming"),
            DocumentsDir = Path.Combine(profile, "Documents"),
            DownloadsDir = Path.Combine(profile, "Downloads"),
            EnvMap = BuildSoftEnvMap()
        };

        var aiItems = new List<SmartAuditItem>();

        // Group 1: Incomplete Ollama model downloads (>= 50 MB).
        var ollamaRoots = ResolveOllamaModelRoots(ctx, ct);
        ScanOllamaIncompleteDownloads(ctx, ollamaRoots, aiItems, ct);

        // Group 2: Downloaded local models & caches of popular AI engines + Ollama program itself (>= 100 MB).
        ScanOllamaReadyModels(ctx, ollamaRoots, aiItems, ct);
        ScanOllamaProgram(ctx, aiItems, ct);
        ScanHuggingFaceCaches(ctx, aiItems, ct);
        ScanKnownAiEngineCaches(ctx, aiItems, ct);

        // Group 3: Built-in browser on-device AI models (>= 100 MB).
        ScanBrowserOnDeviceAiModels(ctx, aiItems, ct);

        // Group 5: Updater caches, orphaned DeepSeek data, and large AI installers in Downloads (>= 100 MB).
        // Executed before Group 4 so all checked directories are registered in ctx.CheckedDirs.
        ScanAiUpdaterCaches(ctx, aiItems, ct);
        ScanOrphanedDeepSeekData(ctx, aiItems, ct);
        ScanRedundantAiInstallers(ctx, aiItems, ct);

        // Group 4: Hidden local model weights inside games, apps, Documents, and Downloads (>= 100 MB).
        ScanHiddenLocalModels(ctx, aiItems, ct);

        foreach (var item in aiItems
            .OrderByDescending(i => i.IsSelected)
            .ThenByDescending(i => i.Bytes))
        {
            report.Items.Add(item);
        }
    }

    private static List<(string Root, bool IsDefault)> ResolveOllamaModelRoots(AiScanContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var roots = new List<(string Root, bool IsDefault)>();
        var seenCanonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPhysical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string defaultOllamaRoot = Path.Combine(ctx.Profile, ".ollama");
        ctx.RegisterCheckedDir(defaultOllamaRoot);

        void TryAddRoot(string? rawPath, bool isDefault)
        {
            if (!TryNormalizeSafeExistingDir(rawPath, out string canonical))
                return;
            string? physical = SafeFs.RootFinal(canonical);
            if (!seenCanonical.Add(canonical))
                return;
            if (!string.IsNullOrEmpty(physical) && !seenPhysical.Add(physical))
                return;
            ctx.RegisterCheckedDir(canonical);
            roots.Add((canonical, isDefault));
        }

        TryAddRoot(Path.Combine(defaultOllamaRoot, "models"), isDefault: true);

        string? envModels = GetExpandedEnvPath("OLLAMA_MODELS", ctx.EnvMap);
        if (!string.IsNullOrWhiteSpace(envModels))
            TryAddRoot(envModels, isDefault: false);

        return roots;
    }

    private static void ScanOllamaIncompleteDownloads(
        AiScanContext ctx,
        IReadOnlyList<(string Root, bool IsDefault)> ollamaRoots,
        List<SmartAuditItem> items,
        CancellationToken ct)
    {
        foreach (var (modelsRoot, isDefault) in ollamaRoots)
        {
            ct.ThrowIfCancellationRequested();
            string blobsDir = Path.Combine(modelsRoot, "blobs");
            if (!TryNormalizeSafeExistingDir(blobsDir, out string canonicalBlobs))
                continue;

            var partialFiles = new List<FoundFileEntry>();
            long totalBytes = 0;

            try
            {
                var opts = new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                foreach (var fi in new DirectoryInfo(canonicalBlobs).EnumerateFiles("*-partial*", opts))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!TryNormalizeSafeExistingFile(fi.FullName, out string canonicalFile))
                        continue;

                    long len;
                    DateTime mtime;
                    try
                    {
                        len = fi.Length;
                        mtime = fi.LastWriteTimeUtc;
                    }
                    catch { continue; }

                    if (len <= 0) continue;
                    totalBytes += len;
                    partialFiles.Add(new FoundFileEntry(canonicalFile, len, mtime));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { continue; }

            if (totalBytes < MinPartialAiDownloadBytes || partialFiles.Count == 0)
                continue;

            foreach (var f in partialFiles)
                ctx.CountedPartialFiles.Add(f.Path);

            string titleSuffix = isDefault ? "" : $" ({FormatLocationTag(canonicalBlobs)})";
            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId("ai-ollama-partial", canonicalBlobs),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Low,
                Title = $"Удалить недокачанные файлы моделей Ollama{titleSuffix}",
                Description = $"Остались незавершённые загрузки моделей ({partialFiles.Count} шт., {Sh.Size(totalBytes)}). Их безопасно удалить.",
                Detail = $"Папка: {canonicalBlobs}\nФайлы незавершённых загрузок:\n{FormatFileListForDetail(partialFiles)}\nЭти временные фрагменты остаются после прерванного скачивания модели и больше не нужны.",
                Bytes = totalBytes,
                RequiresAdmin = false,
                IsSelected = true,
                SourcePath = canonicalBlobs,
                ActionKind = SmartAuditActionKind.DeleteFiles,
                TargetPaths = partialFiles.Select(f => f.Path).ToList(),
                LockedHintAppName = "Ollama"
            });
        }
    }

    private static void ScanOllamaReadyModels(
        AiScanContext ctx,
        IReadOnlyList<(string Root, bool IsDefault)> ollamaRoots,
        List<SmartAuditItem> items,
        CancellationToken ct)
    {
        foreach (var (modelsRoot, isDefault) in ollamaRoots)
        {
            ct.ThrowIfCancellationRequested();

            var excludedInRoot = ctx.CountedPartialFiles
                .Where(p => p.StartsWith(modelsRoot + "\\", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var excludedSet = excludedInRoot.Count > 0
                ? new HashSet<string>(excludedInRoot, StringComparer.OrdinalIgnoreCase)
                : null;

            long readyBytes = MeasureDirectoryBytesExcluding(modelsRoot, excludedSet, ct);
            if (readyBytes < MinLocalAiBytes)
                continue;

            string titleSuffix = isDefault ? "" : $" ({FormatLocationTag(modelsRoot)})";
            string extraNote = excludedInRoot.Count > 0
                ? "\nНедокачанные файлы из этой же папки вынесены отдельным пунктом."
                : "";

            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId("ai-ollama-models", modelsRoot),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Medium,
                Title = $"Удалить скачанные модели Ollama{titleSuffix}",
                Description = $"Локальные модели Ollama занимают {Sh.Size(readyBytes)}. При необходимости их можно скачать заново.",
                Detail = $"Путь: {modelsRoot}\nУдаляются скачанные файлы моделей. Сама программа Ollama останется установленной.{extraNote}",
                Bytes = readyBytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = modelsRoot,
                ActionKind = SmartAuditActionKind.DeleteDirectories,
                TargetPaths = new List<string> { modelsRoot },
                ExcludedPaths = excludedInRoot.Count > 0 ? excludedInRoot : null,
                LockedHintAppName = "Ollama"
            });
        }
    }

    private static void ScanOllamaProgram(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        string progDir = Path.Combine(ctx.LocalAppData, "Programs", "Ollama");
        string localDataDir = Path.Combine(ctx.LocalAppData, "Ollama");
        string roamingAppExe = Path.Combine(ctx.RoamingAppData, "ollama app.exe");

        ctx.RegisterCheckedDir(progDir);
        ctx.RegisterCheckedDir(localDataDir);

        if (!TryNormalizeSafeExistingDir(progDir, out string canonicalProgDir))
            return;

        var existingPaths = new List<(string Path, long Bytes)>();
        long progBytes = DiskAnalyzer.MeasureFolder(canonicalProgDir, ct);
        existingPaths.Add((canonicalProgDir, progBytes));
        long totalBytes = progBytes;

        if (TryNormalizeSafeExistingDir(localDataDir, out string canonicalLocalDir))
        {
            long localBytes = DiskAnalyzer.MeasureFolder(canonicalLocalDir, ct);
            existingPaths.Add((canonicalLocalDir, localBytes));
            totalBytes += localBytes;
        }

        if (TryNormalizeSafeExistingFile(roamingAppExe, out string canonicalRoamingFile))
        {
            long fileBytes = GetFileLengthSafe(canonicalRoamingFile);
            existingPaths.Add((canonicalRoamingFile, fileBytes));
            totalBytes += fileBytes;
        }
        else if (TryNormalizeSafeExistingDir(roamingAppExe, out string canonicalRoamingDir))
        {
            ctx.RegisterCheckedDir(canonicalRoamingDir);
            long dirBytes = DiskAnalyzer.MeasureFolder(canonicalRoamingDir, ct);
            existingPaths.Add((canonicalRoamingDir, dirBytes));
            totalBytes += dirBytes;
        }

        if (totalBytes < MinLocalAiBytes)
            return;

        string uninsCandidate = Path.Combine(canonicalProgDir, "unins000.exe");
        string? validUninstaller = TryNormalizeSafeExistingFile(uninsCandidate, out string canonicalUnins)
            ? canonicalUnins
            : null;

        var detailLines = new List<string> { "Будут удалены программа и служебные файлы Ollama:" };
        foreach (var (p, b) in existingPaths)
            detailLines.Add($"• {p} ({Sh.Size(b)})");
        detailLines.Add(validUninstaller != null
            ? $"Сначала будет запущено тихое штатное удаление ({validUninstaller}), затем безопасно очистятся оставшиеся файлы."
            : "Штатный файл удаления не найден, поэтому папки программы будут очищены напрямую.");
        detailLines.Add("Скачанные модели в папке .ollama удаляются отдельным пунктом.");

        items.Add(new SmartAuditItem
        {
            Id = "ai-ollama-program",
            Category = SmartAuditCategory.LocalAiModels,
            Risk = SmartAuditRisk.Medium,
            Title = "Удалить программу Ollama",
            Description = $"Установленная программа Ollama и её служебные файлы занимают {Sh.Size(totalBytes)}.",
            Detail = string.Join("\n", detailLines),
            Bytes = totalBytes,
            RequiresAdmin = false,
            IsSelected = false,
            SourcePath = canonicalProgDir,
            ActionKind = SmartAuditActionKind.UninstallAppAndClean,
            TargetPaths = existingPaths.Select(x => x.Path).ToList(),
            UninstallerPath = validUninstaller,
            UninstallerArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
            LockedHintAppName = "Ollama"
        });
    }

    private static void ScanHuggingFaceCaches(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var rawCandidates = new List<string>();
        string? hubCacheEnv = GetExpandedEnvPath("HUGGINGFACE_HUB_CACHE", ctx.EnvMap);
        if (!string.IsNullOrWhiteSpace(hubCacheEnv))
            rawCandidates.Add(hubCacheEnv);

        string? hfHomeEnv = GetExpandedEnvPath("HF_HOME", ctx.EnvMap);
        if (!string.IsNullOrWhiteSpace(hfHomeEnv))
        {
            string hfHomeHub = Path.Combine(hfHomeEnv, "hub");
            if (TryNormalizeSafeExistingDir(hfHomeHub, out string canonicalHfHomeHub))
                rawCandidates.Add(canonicalHfHomeHub);
            else if (TryNormalizeSafeExistingDir(hfHomeEnv, out string canonicalHfHome))
                rawCandidates.Add(canonicalHfHome);

            if (TryNormalizeSafeExistingDir(hfHomeEnv, out string canonicalHomeForSkip))
                ctx.RegisterCheckedDir(canonicalHomeForSkip);
        }

        string defaultHub = Path.Combine(ctx.Profile, ".cache", "huggingface", "hub");
        rawCandidates.Add(defaultHub);
        ctx.RegisterCheckedDir(Path.Combine(ctx.Profile, ".cache", "huggingface"));

        var uniqueDirs = DeduplicateDirectoriesNoOverlap(rawCandidates);
        foreach (var dir in uniqueDirs)
        {
            ct.ThrowIfCancellationRequested();
            ctx.RegisterCheckedDir(dir);

            long bytes = DiskAnalyzer.MeasureFolder(dir, ct);
            if (bytes < MinLocalAiBytes)
                continue;

            bool isDefault = string.Equals(dir, Path.GetFullPath(defaultHub).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            string suffix = isDefault ? "" : $" ({FormatLocationTag(dir)})";

            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId("ai-hf-cache", dir),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Medium,
                Title = $"Очистить кэш моделей Hugging Face{suffix}",
                Description = $"Скачанные локальные модели занимают {Sh.Size(bytes)}. При следующем запуске нужные файлы загрузятся снова.",
                Detail = $"Путь: {dir}\nВ этой папке хранятся скачанные локальные модели и кэш Hugging Face.",
                Bytes = bytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = dir,
                ActionKind = SmartAuditActionKind.DeleteDirectories,
                TargetPaths = new List<string> { dir },
                LockedHintAppName = null
            });
        }
    }

    private static void ScanKnownAiEngineCaches(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        var specs = new (string IdPrefix, string Title, string EngineNote, string? LockApp, string[] Paths)[]
        {
            (
                "ai-lmstudio",
                "Удалить модели LM Studio",
                "Локальные модели LM Studio",
                "LM Studio",
                new[]
                {
                    Path.Combine(ctx.Profile, ".lmstudio", "models"),
                    Path.Combine(ctx.Profile, ".cache", "lm-studio", "models")
                }
            ),
            (
                "ai-gpt4all",
                "Удалить модели GPT4All",
                "Локальные модели GPT4All",
                "GPT4All",
                new[]
                {
                    Path.Combine(ctx.LocalAppData, "nomic.ai", "GPT4All")
                }
            ),
            (
                "ai-jan",
                "Удалить модели Jan",
                "Локальные модели Jan",
                "Jan",
                new[]
                {
                    Path.Combine(ctx.Profile, "jan", "models"),
                    Path.Combine(ctx.RoamingAppData, "Jan", "data", "models")
                }
            ),
            (
                "ai-torch",
                "Очистить кэш нейросетей PyTorch",
                "Локальный кэш моделей PyTorch",
                null,
                new[] { Path.Combine(ctx.Profile, ".cache", "torch") }
            ),
            (
                "ai-whisper",
                "Очистить кэш моделей Whisper",
                "Локальные модели распознавания речи Whisper",
                null,
                new[] { Path.Combine(ctx.Profile, ".cache", "whisper") }
            ),
            (
                "ai-clip",
                "Очистить кэш моделей CLIP",
                "Локальный кэш моделей CLIP",
                null,
                new[] { Path.Combine(ctx.Profile, ".cache", "clip") }
            ),
            (
                "ai-modelscope",
                "Очистить кэш моделей ModelScope",
                "Локальный кэш моделей ModelScope",
                null,
                new[] { Path.Combine(ctx.Profile, ".cache", "modelscope") }
            ),
            (
                "ai-insightface",
                "Очистить модели InsightFace",
                "Локальные модели InsightFace",
                null,
                new[] { Path.Combine(ctx.Profile, ".insightface") }
            ),
            (
                "ai-easyocr",
                "Очистить модели EasyOCR",
                "Локальные модели распознавания текста EasyOCR",
                null,
                new[] { Path.Combine(ctx.Profile, ".EasyOCR") }
            ),
            (
                "ai-paddleocr",
                "Очистить модели PaddleOCR",
                "Локальные модели распознавания текста PaddleOCR",
                null,
                new[] { Path.Combine(ctx.Profile, ".paddleocr") }
            )
        };

        foreach (var spec in specs)
        {
            ct.ThrowIfCancellationRequested();
            var uniqueDirs = DeduplicateDirectoriesNoOverlap(spec.Paths);
            foreach (var dir in uniqueDirs)
                ctx.RegisterCheckedDir(dir);

            var heavyDirs = new List<(string Path, long Bytes)>();
            long totalBytes = 0;

            foreach (var dir in uniqueDirs)
            {
                ct.ThrowIfCancellationRequested();
                long bytes = DiskAnalyzer.MeasureFolder(dir, ct);
                if (bytes <= 0) continue;
                heavyDirs.Add((dir, bytes));
                totalBytes += bytes;
            }

            if (totalBytes < MinLocalAiBytes || heavyDirs.Count == 0)
                continue;

            string pathsDetail = heavyDirs.Count == 1
                ? $"Путь: {heavyDirs[0].Path}"
                : "Пути:\n" + string.Join("\n", heavyDirs.Select(d => $"• {d.Path} ({Sh.Size(d.Bytes)})"));

            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId(spec.IdPrefix, heavyDirs[0].Path),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Medium,
                Title = spec.Title,
                Description = $"{spec.EngineNote} занимают {Sh.Size(totalBytes)}. При следующем запуске нужные файлы можно скачать заново.",
                Detail = $"{pathsDetail}\nЕсли вы больше не используете эти модели, папку можно безопасно очистить.",
                Bytes = totalBytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = heavyDirs[0].Path,
                ActionKind = SmartAuditActionKind.DeleteDirectories,
                TargetPaths = heavyDirs.Select(d => d.Path).ToList(),
                LockedHintAppName = spec.LockApp
            });
        }
    }

    private static void ScanBrowserOnDeviceAiModels(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // Google Chrome channels (Stable, Beta, Dev, SxS/Canary).
        string googleRoot = Path.Combine(ctx.LocalAppData, "Google");
        if (TryNormalizeExistingTraversalRoot(googleRoot, out string canonicalGoogle))
        {
            foreach (var channelDir in EnumerateDirectSubdirsSafe(canonicalGoogle, "Chrome*", ct))
            {
                ct.ThrowIfCancellationRequested();
                string modelDir = Path.Combine(channelDir, "User Data", "OptGuideOnDeviceModel");
                if (!TryNormalizeSafeExistingDir(modelDir, out string canonicalModelDir))
                    continue;

                ctx.RegisterCheckedDir(canonicalModelDir);
                long bytes = DiskAnalyzer.MeasureFolder(canonicalModelDir, ct);
                if (bytes < MinLocalAiBytes)
                    continue;

                string folderName = Path.GetFileName(channelDir);
                string browserName = FormatChromeChannelName(folderName);
                string lockName = string.Equals(folderName, "Chrome", StringComparison.OrdinalIgnoreCase)
                    ? "Chrome"
                    : browserName;

                items.Add(new SmartAuditItem
                {
                    Id = BuildAiItemId("ai-browser-chrome", canonicalModelDir),
                    Category = SmartAuditCategory.LocalAiModels,
                    Risk = SmartAuditRisk.Medium,
                    Title = $"Удалить встроенную ИИ-модель {browserName}",
                    Description = $"Встроенная локальная модель браузера занимает {Sh.Size(bytes)}. Можно освободить место, если вы не пользуетесь ИИ-функциями браузера.",
                    Detail = $"Путь: {canonicalModelDir}\nВнимание: браузер может скачать эту модель снова после обновления или перезапуска, если не отключить флаг chrome://flags/#optimization-guide-on-device-model.",
                    Bytes = bytes,
                    RequiresAdmin = false,
                    IsSelected = false,
                    SourcePath = canonicalModelDir,
                    ActionKind = SmartAuditActionKind.DeleteDirectories,
                    TargetPaths = new List<string> { canonicalModelDir },
                    LockedHintAppName = lockName
                });
            }
        }

        // Microsoft Edge channels (Stable, Beta, Dev, SxS/Canary).
        string msRoot = Path.Combine(ctx.LocalAppData, "Microsoft");
        if (TryNormalizeExistingTraversalRoot(msRoot, out string canonicalMs))
        {
            foreach (var channelDir in EnumerateDirectSubdirsSafe(canonicalMs, "Edge*", ct))
            {
                ct.ThrowIfCancellationRequested();
                string userData = Path.Combine(channelDir, "User Data");
                var candidates = new[]
                {
                    Path.Combine(userData, "OptGuideOnDeviceModel"),
                    Path.Combine(userData, "EdgeOnDeviceModel")
                };

                var foundDirs = new List<(string Path, long Bytes)>();
                long totalBytes = 0;

                foreach (var dir in DeduplicateDirectoriesNoOverlap(candidates))
                {
                    ct.ThrowIfCancellationRequested();
                    ctx.RegisterCheckedDir(dir);
                    long bytes = DiskAnalyzer.MeasureFolder(dir, ct);
                    if (bytes <= 0) continue;
                    foundDirs.Add((dir, bytes));
                    totalBytes += bytes;
                }

                if (totalBytes < MinLocalAiBytes || foundDirs.Count == 0)
                    continue;

                string folderName = Path.GetFileName(channelDir);
                string browserName = FormatEdgeChannelName(folderName);
                string pathsDetail = foundDirs.Count == 1
                    ? $"Путь: {foundDirs[0].Path}"
                    : "Пути:\n" + string.Join("\n", foundDirs.Select(d => $"• {d.Path} ({Sh.Size(d.Bytes)})"));

                items.Add(new SmartAuditItem
                {
                    Id = BuildAiItemId("ai-browser-edge", foundDirs[0].Path),
                    Category = SmartAuditCategory.LocalAiModels,
                    Risk = SmartAuditRisk.Medium,
                    Title = $"Удалить встроенную ИИ-модель {browserName}",
                    Description = $"Встроенная локальная модель браузера занимает {Sh.Size(totalBytes)}. Можно освободить место, если вы не пользуетесь ИИ-функциями браузера.",
                    Detail = $"{pathsDetail}\nВнимание: браузер может скачать эту модель снова после обновления или перезапуска, если не отключить флаг edge://flags/#optimization-guide-on-device-model (в Chrome аналогичный флаг: chrome://flags/#optimization-guide-on-device-model).",
                    Bytes = totalBytes,
                    RequiresAdmin = false,
                    IsSelected = false,
                    SourcePath = foundDirs[0].Path,
                    ActionKind = SmartAuditActionKind.DeleteDirectories,
                    TargetPaths = foundDirs.Select(d => d.Path).ToList(),
                    LockedHintAppName = browserName
                });
            }
        }
    }

    private static void ScanAiUpdaterCaches(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!TryNormalizeExistingTraversalRoot(ctx.LocalAppData, out string canonicalLocal))
            return;

        var knownUpdaterLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["@deepseek-aidsh-desktop-updater"] = "DeepSeek",
            ["lm-studio-updater"] = "LM Studio",
            ["jan-updater"] = "Jan",
            ["ollama-updater"] = "Ollama",
            ["gpt4all-updater"] = "GPT4All",
            ["anythingllm-desktop-updater"] = "AnythingLLM",
            ["msty-updater"] = "Msty"
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dir in EnumerateDirectSubdirsSafe(canonicalLocal, "*", ct))
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(dir);
            if (string.IsNullOrWhiteSpace(name)) continue;

            string? appLabel = null;
            if (knownUpdaterLabels.TryGetValue(name, out string? mapped))
                appLabel = mapped;
            else if (name.Contains("deepseek", StringComparison.OrdinalIgnoreCase) &&
                     name.Contains("updater", StringComparison.OrdinalIgnoreCase))
                appLabel = "DeepSeek";

            if (appLabel == null)
                continue;

            if (!TryNormalizeSafeExistingDir(dir, out string canonicalDir) || !seen.Add(canonicalDir))
                continue;

            ctx.RegisterCheckedDir(canonicalDir);
            long bytes = DiskAnalyzer.MeasureFolder(canonicalDir, ct);
            if (bytes < MinLocalAiBytes)
                continue;

            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId("ai-updater-cache", canonicalDir),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Low,
                Title = $"Очистить кэш обновлений {appLabel}",
                Description = $"Временные файлы загруженных обновлений занимают {Sh.Size(bytes)}. Их безопасно удалить.",
                Detail = $"Путь: {canonicalDir}\nПапка хранит скачанные установщики обновлений. Установленная программа продолжит работать нормально.",
                Bytes = bytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = canonicalDir,
                ActionKind = SmartAuditActionKind.DeleteDirectories,
                TargetPaths = new List<string> { canonicalDir },
                LockedHintAppName = appLabel
            });
        }
    }

    private static void ScanOrphanedDeepSeekData(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var candidateDirs = new[]
        {
            Path.Combine(ctx.Profile, ".dsh"),
            Path.Combine(ctx.LocalAppData, "DeepSeekHarness"),
            Path.Combine(ctx.RoamingAppData, "@deepseek-ai")
        };

        var existingDirs = DeduplicateDirectoriesNoOverlap(candidateDirs);
        foreach (var dir in existingDirs)
            ctx.RegisterCheckedDir(dir);

        if (existingDirs.Count == 0)
            return;

        if (IsDeepSeekInstalled(ctx))
            return;

        var measured = new List<(string Path, long Bytes)>();
        long totalBytes = 0;

        foreach (var dir in existingDirs)
        {
            ct.ThrowIfCancellationRequested();
            long bytes = DiskAnalyzer.MeasureFolder(dir, ct);
            if (bytes <= 0) continue;
            measured.Add((dir, bytes));
            totalBytes += bytes;
        }

        if (totalBytes < MinLocalAiBytes || measured.Count == 0)
            return;

        string detail = "Найдены папки данных удалённой программы DeepSeek:\n" +
            string.Join("\n", measured.Select(m => $"• {m.Path} ({Sh.Size(m.Bytes)})")) +
            "\nСама программа DeepSeek не найдена среди установленных приложений.";

        items.Add(new SmartAuditItem
        {
            Id = "ai-deepseek-orphan",
            Category = SmartAuditCategory.LocalAiModels,
            Risk = SmartAuditRisk.Low,
            Title = "Удалить оставшиеся данные DeepSeek",
            Description = $"Программа DeepSeek не установлена, но её данные занимают {Sh.Size(totalBytes)}.",
            Detail = detail,
            Bytes = totalBytes,
            RequiresAdmin = false,
            IsSelected = true,
            SourcePath = measured[0].Path,
            ActionKind = SmartAuditActionKind.DeleteDirectories,
            TargetPaths = measured.Select(m => m.Path).ToList(),
            LockedHintAppName = "DeepSeek"
        });
    }

    private static void ScanRedundantAiInstallers(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!TryNormalizeExistingTraversalRoot(ctx.DownloadsDir, out string canonicalDownloads))
            return;

        var grouped = new Dictionary<string, List<FoundFileEntry>>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (var fi in new DirectoryInfo(canonicalDownloads).EnumerateFiles("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                string ext = fi.Extension;
                if (!ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".msi", StringComparison.OrdinalIgnoreCase))
                    continue;

                long len;
                DateTime mtime;
                try
                {
                    len = fi.Length;
                    mtime = fi.LastWriteTimeUtc;
                }
                catch { continue; }

                if (len < MinLocalAiBytes)
                    continue;

                string? family = MatchAiInstallerFamily(fi.Name);
                if (family == null)
                    continue;

                if (!TryNormalizeSafeExistingFile(fi.FullName, out string canonicalFile))
                    continue;

                if (!grouped.TryGetValue(family, out var list))
                {
                    list = new List<FoundFileEntry>();
                    grouped[family] = list;
                }
                list.Add(new FoundFileEntry(canonicalFile, len, mtime));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { return; }

        DateTime staleCutoffUtc = DateTime.UtcNow.AddDays(-30);

        foreach (var (family, files) in grouped)
        {
            ct.ThrowIfCancellationRequested();
            if (files.Count == 0) continue;

            bool installed = IsAiAppFamilyInstalled(ctx, family);
            List<FoundFileEntry> redundant;
            string reason;

            if (installed)
            {
                redundant = files.OrderByDescending(f => f.Length).ToList();
                reason = $"Программа {family} уже установлена, поэтому файл установщика больше не нужен.";
            }
            else if (files.Count >= 2)
            {
                redundant = files
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Skip(1)
                    .ToList();
                reason = $"В папке «Загрузки» есть более новая копия установщика {family}.";
            }
            else if (files[0].LastWriteTimeUtc <= staleCutoffUtc)
            {
                redundant = files;
                reason = $"Установщик {family} хранится в папке «Загрузки» дольше 30 дней.";
            }
            else
            {
                continue;
            }

            long totalBytes = redundant.Sum(f => f.Length);
            if (totalBytes < MinLocalAiBytes)
                continue;

            string title = redundant.Count == 1
                ? $"Удалить установщик {family} из Загрузок"
                : $"Удалить установщики {family} из Загрузок ({redundant.Count} шт.)";

            string descReason = installed
                ? "Программа уже установлена."
                : files.Count >= 2
                    ? "В Загрузках есть более свежая версия установщика."
                    : "Старый файл установщика в Загрузках.";

            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId("ai-installer", family + "|" + redundant[0].Path),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Low,
                Title = title,
                Description = $"Крупный файл установщика занимает {Sh.Size(totalBytes)}. {descReason}",
                Detail = $"Папка: {canonicalDownloads}\nФайлы к удалению:\n{FormatFileListForDetail(redundant)}\n{reason}",
                Bytes = totalBytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = canonicalDownloads,
                ActionKind = SmartAuditActionKind.DeleteFiles,
                TargetPaths = redundant.Select(f => f.Path).ToList(),
                LockedHintAppName = null
            });
        }
    }

    private static void ScanHiddenLocalModels(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var scanRoots = new (string Path, string Label, bool IsAppData)[]
        {
            (ctx.LocalLowAppData, "AppData\\LocalLow", true),
            (ctx.LocalAppData, "AppData\\Local", true),
            (ctx.RoamingAppData, "AppData\\Roaming", true),
            (ctx.DocumentsDir, "Документы", false),
            (ctx.DownloadsDir, "Загрузки", false)
        };

        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groups = new Dictionary<string, (string ScanRoot, string ScanRootLabel, bool IsAppData, List<FoundFileEntry> Files)>(
            StringComparer.OrdinalIgnoreCase);

        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        foreach (var (rawRoot, rootLabel, isAppData) in scanRoots)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryNormalizeExistingTraversalRoot(rawRoot, out string canonicalRoot))
                continue;

            int rootDepth = CountPathSeparators(canonicalRoot);
            int entryCounter = 0;

            try
            {
                var enumerable = new FileSystemEnumerable<(string Path, long Length, DateTime LastWriteUtc)>(
                    canonicalRoot,
                    (ref FileSystemEntry entry) =>
                    {
                        string fullPath = Path.Combine(entry.Directory.ToString(), entry.FileName.ToString());
                        return (fullPath, entry.Length, entry.LastWriteTimeUtc.UtcDateTime);
                    },
                    enumOpts)
                {
                    ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                    {
                        ct.ThrowIfCancellationRequested();
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                            return false;

                        string dirName = entry.FileName.ToString();
                        if (HiddenModelSkipDirNames.Contains(dirName))
                            return false;

                        string parentDir = entry.Directory.ToString();
                        int childDepth = CountPathSeparators(parentDir) - rootDepth + 1;
                        if (childDepth > HiddenModelMaxDepth)
                            return false;

                        if (ShouldSkipHiddenModelSubdir(canonicalRoot, parentDir, dirName, ctx))
                            return false;

                        string fullDir = Path.Combine(parentDir, dirName);
                        return !ctx.IsAlreadyCheckedDir(fullDir);
                    },
                    ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                    {
                        if ((++entryCounter & 0xFF) == 0)
                            ct.ThrowIfCancellationRequested();

                        if (entry.IsDirectory)
                            return false;
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                            return false;
                        if (entry.Length < MinLocalAiBytes)
                            return false;

                        return IsHiddenModelWeightFileName(entry.FileName);
                    }
                };

                foreach (var hit in enumerable)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!TryNormalizeSafeExistingFile(hit.Path, out string canonicalFile))
                        continue;
                    if (!seenFiles.Add(canonicalFile))
                        continue;

                    string? parentFolder = Path.GetDirectoryName(canonicalFile);
                    if (string.IsNullOrWhiteSpace(parentFolder))
                        continue;

                    string canonicalFolder = parentFolder.TrimEnd('\\');
                    if (!groups.TryGetValue(canonicalFolder, out var bucket))
                    {
                        bucket = (canonicalRoot, rootLabel, isAppData, new List<FoundFileEntry>());
                        groups[canonicalFolder] = bucket;
                    }
                    bucket.Files.Add(new FoundFileEntry(canonicalFile, hit.Length, hit.LastWriteUtc));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Ignore inaccessible roots safely.
            }
        }

        foreach (var (folderPath, bucket) in groups)
        {
            ct.ThrowIfCancellationRequested();
            if (bucket.Files.Count == 0) continue;

            long totalBytes = bucket.Files.Sum(f => f.Length);
            if (totalBytes < MinLocalAiBytes)
                continue;

            string label = DeriveFriendlyModelGroupLabel(folderPath, bucket.ScanRoot, bucket.ScanRootLabel);
            var orderedFiles = bucket.Files.OrderByDescending(f => f.Length).ToList();

            string detail =
                $"Папка: {folderPath}\n" +
                $"Крупные файлы моделей:\n{FormatFileListForDetail(orderedFiles)}\n" +
                "Внимание: игра или программа может скачать эту модель заново при следующем запуске. Будут удалены только перечисленные файлы моделей, остальные файлы папки не затрагиваются.";

            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId("ai-hidden-weights", folderPath),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Medium,
                Title = $"Удалить файлы ИИ-моделей в «{label}»",
                Description = $"Найдено файлов моделей: {orderedFiles.Count} ({Sh.Size(totalBytes)}). Удаляются только файлы моделей, сама папка сохранится.",
                Detail = detail,
                Bytes = totalBytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = folderPath,
                ActionKind = SmartAuditActionKind.DeleteFiles,
                TargetPaths = orderedFiles.Select(f => f.Path).ToList(),
                LockedHintAppName = bucket.IsAppData ? label : null
            });
        }
    }

    private static bool IsHiddenModelWeightFileName(ReadOnlySpan<char> fileName)
    {
        ReadOnlySpan<char> ext = Path.GetExtension(fileName);
        if (ext.IsEmpty) return false;
        foreach (string candidate in HiddenModelWeightExtensions)
        {
            if (ext.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool ShouldSkipHiddenModelSubdir(
        string scanRoot,
        string parentDir,
        string dirName,
        AiScanContext ctx)
    {
        string trimmedParent = parentDir.TrimEnd('\\');
        bool isDirectChildOfRoot = string.Equals(trimmedParent, scanRoot, StringComparison.OrdinalIgnoreCase);

        if (string.Equals(scanRoot, ctx.LocalAppData, StringComparison.OrdinalIgnoreCase))
        {
            if (isDirectChildOfRoot)
            {
                if (LocalAppDataSkipTopDirs.Contains(dirName))
                    return true;
                if (dirName.StartsWith("Opera", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            string relParent = GetRelativeSubpath(scanRoot, trimmedParent);
            if (string.Equals(relParent, "Google", StringComparison.OrdinalIgnoreCase) &&
                dirName.StartsWith("Chrome", StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(relParent, "Microsoft", StringComparison.OrdinalIgnoreCase))
            {
                if (dirName.StartsWith("Edge", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("OneDrive", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("CLR_v4.0", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("CLR_v4.0_32", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("Internet Explorer", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("Terminal Server Client", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("TokenBroker", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("Vault", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("Credentials", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (string.Equals(relParent, "Steam", StringComparison.OrdinalIgnoreCase) &&
                (dirName.Equals("htmlcache", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("appcache", StringComparison.OrdinalIgnoreCase)))
                return true;

            if (string.Equals(relParent, @"Steam\steamapps", StringComparison.OrdinalIgnoreCase) &&
                dirName.Equals("shadercache", StringComparison.OrdinalIgnoreCase))
                return true;

            // Skip Chromium-style browser profile folders under AppData\Local.
            if (dirName.Equals("User Data", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        else if (string.Equals(scanRoot, ctx.RoamingAppData, StringComparison.OrdinalIgnoreCase))
        {
            if (isDirectChildOfRoot)
            {
                if (RoamingAppDataSkipTopDirs.Contains(dirName))
                    return true;
                if (dirName.StartsWith("Opera", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            string relParent = GetRelativeSubpath(scanRoot, trimmedParent);
            if (string.Equals(relParent, "Microsoft", StringComparison.OrdinalIgnoreCase) &&
                (dirName.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("Protect", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("Crypto", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("SystemCertificates", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("Credentials", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("Vault", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        else if (string.Equals(scanRoot, ctx.LocalLowAppData, StringComparison.OrdinalIgnoreCase))
        {
            if (isDirectChildOfRoot && LocalLowAppDataSkipTopDirs.Contains(dirName))
                return true;

            string relParent = GetRelativeSubpath(scanRoot, trimmedParent);
            if (string.Equals(relParent, "Microsoft", StringComparison.OrdinalIgnoreCase) &&
                (dirName.Equals("CryptnetUrlCache", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("Internet Explorer", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("Windows", StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        return false;
    }

    private static string DeriveFriendlyModelGroupLabel(string folderPath, string scanRoot, string scanRootLabel)
    {
        if (string.Equals(folderPath, scanRoot, StringComparison.OrdinalIgnoreCase))
            return scanRootLabel;

        string rel = GetRelativeSubpath(scanRoot, folderPath);
        if (string.IsNullOrWhiteSpace(rel))
            return scanRootLabel;

        var parts = rel.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return scanRootLabel;

        for (int i = parts.Length - 1; i >= 0; i--)
        {
            if (!GenericModelFolderNames.Contains(parts[i]))
                return parts[i];
        }

        return parts[^1];
    }

    private static bool IsDeepSeekInstalled(AiScanContext ctx)
    {
        if (ctx.InstalledDisplayNames.Any(n => n.Contains("deepseek", StringComparison.OrdinalIgnoreCase)))
            return true;

        var searchRoots = new[]
        {
            Path.Combine(ctx.LocalAppData, "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        };

        foreach (var root in searchRoots)
        {
            if (!TryNormalizeExistingTraversalRoot(root, out string canonicalRoot))
                continue;

            foreach (var dir in EnumerateDirectSubdirsSafe(canonicalRoot, "*", CancellationToken.None))
            {
                string name = Path.GetFileName(dir);
                if (!name.Contains("deepseek", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (DirectoryContainsAnyExe(dir))
                    return true;
            }
        }

        return false;
    }

    private static bool IsAiAppFamilyInstalled(AiScanContext ctx, string family)
    {
        if (string.Equals(family, "DeepSeek", StringComparison.OrdinalIgnoreCase))
            return IsDeepSeekInstalled(ctx);

        if (string.Equals(family, "Ollama", StringComparison.OrdinalIgnoreCase))
        {
            string ollamaProg = Path.Combine(ctx.LocalAppData, "Programs", "Ollama");
            if (Directory.Exists(ollamaProg) && DirectoryContainsAnyExe(ollamaProg))
                return true;
            return ctx.InstalledDisplayNames.Any(n => n.Contains("ollama", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "LM Studio", StringComparison.OrdinalIgnoreCase))
        {
            if (DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "LM Studio")) ||
                DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "LM-Studio")))
                return true;
            return ctx.InstalledDisplayNames.Any(n =>
                n.Contains("lm studio", StringComparison.OrdinalIgnoreCase) ||
                n.Contains("lmstudio", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "GPT4All", StringComparison.OrdinalIgnoreCase))
        {
            string chatExe = Path.Combine(ctx.LocalAppData, "nomic.ai", "GPT4All", "bin", "chat.exe");
            if (TryNormalizeSafeExistingFile(chatExe, out _))
                return true;
            return ctx.InstalledDisplayNames.Any(n => n.Contains("gpt4all", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "Jan", StringComparison.OrdinalIgnoreCase))
        {
            if (DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "jan")))
                return true;
            return ctx.InstalledDisplayNames.Any(n =>
                n.Equals("Jan", StringComparison.OrdinalIgnoreCase) ||
                n.StartsWith("Jan ", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "AnythingLLM", StringComparison.OrdinalIgnoreCase))
        {
            if (DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "anythingllm-desktop")))
                return true;
            return ctx.InstalledDisplayNames.Any(n => n.Contains("anythingllm", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "Msty", StringComparison.OrdinalIgnoreCase))
        {
            if (DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "Msty")))
                return true;
            return ctx.InstalledDisplayNames.Any(n => n.Contains("msty", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "Pinokio", StringComparison.OrdinalIgnoreCase))
        {
            if (DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "Pinokio")))
                return true;
            return ctx.InstalledDisplayNames.Any(n => n.Contains("pinokio", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "ComfyUI", StringComparison.OrdinalIgnoreCase))
        {
            if (DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "ComfyUI")) ||
                DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "@comfyorgcomfyui-electron")))
                return true;
            return ctx.InstalledDisplayNames.Any(n => n.Contains("comfyui", StringComparison.OrdinalIgnoreCase));
        }

        return false;
    }

    private static string? MatchAiInstallerFamily(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;

        if (Regex.IsMatch(fileName, @"^deepseek[-_.]?(harness|desktop|setup|installer)", RegexOptions.IgnoreCase))
            return "DeepSeek";
        if (Regex.IsMatch(fileName, @"^OllamaSetup|^ollama[-_.]?windows", RegexOptions.IgnoreCase))
            return "Ollama";
        if (Regex.IsMatch(fileName, @"^LM[-_.]?Studio[-_.\s]", RegexOptions.IgnoreCase))
            return "LM Studio";
        if (Regex.IsMatch(fileName, @"^gpt4all[-_.]?(installer|setup)", RegexOptions.IgnoreCase))
            return "GPT4All";
        if (Regex.IsMatch(fileName, @"^jan[-_.]?(win|setup|installer)", RegexOptions.IgnoreCase))
            return "Jan";
        if (Regex.IsMatch(fileName, @"^AnythingLLMDesktop", RegexOptions.IgnoreCase))
            return "AnythingLLM";
        if (Regex.IsMatch(fileName, @"^Msty[-_.]", RegexOptions.IgnoreCase))
            return "Msty";
        if (Regex.IsMatch(fileName, @"^Pinokio[-_.]", RegexOptions.IgnoreCase))
            return "Pinokio";
        if (Regex.IsMatch(fileName, @"^ComfyUI.*(Setup|Installer)", RegexOptions.IgnoreCase))
            return "ComfyUI";

        return null;
    }

    private static List<string> ReadInstalledDisplayNames()
    {
        var names = new List<string>();
        var hives = new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine };
        var views = new[] { RegistryView.Registry64, RegistryView.Registry32 };

        foreach (var hive in hives)
        foreach (var view in views)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var sub = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (sub == null) continue;
                foreach (var keyName in sub.GetSubKeyNames())
                {
                    try
                    {
                        using var entry = sub.OpenSubKey(keyName);
                        if (entry?.GetValue("DisplayName") is string dn && !string.IsNullOrWhiteSpace(dn))
                            names.Add(dn.Trim());
                    }
                    catch { }
                }
            }
            catch { }
        }

        return names;
    }

    private static bool DirectoryContainsAnyExe(string dir)
    {
        if (!TryNormalizeSafeExistingDir(dir, out string canonical))
            return false;
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            if (Directory.EnumerateFiles(canonical, "*.exe", opts).Any())
                return true;

            foreach (var sub in Directory.EnumerateDirectories(canonical, "*", opts).Take(6))
            {
                if (Directory.EnumerateFiles(sub, "*.exe", opts).Any())
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static string FormatChromeChannelName(string folderName)
    {
        if (folderName.Equals("Chrome", StringComparison.OrdinalIgnoreCase)) return "Google Chrome";
        if (folderName.Equals("Chrome SxS", StringComparison.OrdinalIgnoreCase)) return "Google Chrome Canary";
        return "Google " + folderName;
    }

    private static string FormatEdgeChannelName(string folderName)
    {
        if (folderName.Equals("Edge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
        if (folderName.Equals("Edge SxS", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge Canary";
        return "Microsoft " + folderName;
    }

    private static string FormatLocationTag(string path)
    {
        string? root = Path.GetPathRoot(path);
        string leaf = Path.GetFileName(path.TrimEnd('\\'));
        if (!string.IsNullOrEmpty(root) && root.Length >= 2)
            return $"{char.ToUpperInvariant(root[0])}: {leaf}";
        return leaf;
    }

    private static string FormatFileListForDetail(IReadOnlyList<FoundFileEntry> files, int maxShown = 12)
    {
        var lines = new List<string>();
        foreach (var f in files.OrderByDescending(x => x.Length).Take(maxShown))
            lines.Add($"• {Path.GetFileName(f.Path)} ({Sh.Size(f.Length)})");
        if (files.Count > maxShown)
            lines.Add($"• и ещё файлов: {files.Count - maxShown}");
        return string.Join("\n", lines);
    }

    private static string? GetExpandedEnvPath(string name, IReadOnlyDictionary<string, string> envMap)
    {
        string? raw = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Process);
        if (string.IsNullOrWhiteSpace(raw))
            raw = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
        if (string.IsNullOrWhiteSpace(raw))
            raw = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine);
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string trimmed = raw.Trim().Trim('"');
        if (trimmed.Contains('%'))
            trimmed = ExpandEnvSoft(trimmed, envMap);
        if (trimmed.Contains('%'))
            return null;

        return trimmed;
    }

    private static bool TryNormalizeSafeExistingDir(string? path, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!SafeFs.IsLocalNoLinks(path) || SafeFs.IsProtectedSystemPath(path))
                return false;

            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length <= 3 || !SafeFs.IsLocalNoLinks(full) || SafeFs.IsProtectedSystemPath(full))
                return false;

            if (!Directory.Exists(full))
                return false;

            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                return false;

            canonical = full;
            return true;
        }
        catch { return false; }
    }

    private static bool TryNormalizeExistingTraversalRoot(string? path, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!SafeFs.IsLocalNoLinks(path))
                return false;

            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length <= 3 || !Directory.Exists(full))
                return false;

            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                return false;

            canonical = full;
            return true;
        }
        catch { return false; }
    }

    private static bool TryNormalizeSafeExistingFile(string? path, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!SafeFs.IsLocalNoLinks(path) || SafeFs.IsProtectedSystemPath(path))
                return false;

            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length <= 3 || !SafeFs.IsLocalNoLinks(full) || SafeFs.IsProtectedSystemPath(full))
                return false;

            if (!File.Exists(full))
                return false;

            if (!SafeFs.IsPlainOrWofFile(full))
                return false;

            canonical = full;
            return true;
        }
        catch { return false; }
    }

    private static List<string> DeduplicateDirectoriesNoOverlap(IEnumerable<string> rawPaths)
    {
        var candidates = new List<(string Canonical, string? Physical)>();
        var seenCanonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPhysical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in rawPaths)
        {
            if (!TryNormalizeSafeExistingDir(raw, out string canonical))
                continue;
            string? physical = SafeFs.RootFinal(canonical);
            if (!seenCanonical.Add(canonical))
                continue;
            if (!string.IsNullOrEmpty(physical) && !seenPhysical.Add(physical))
                continue;
            candidates.Add((canonical, physical));
        }

        // Remove any parent/child overlaps, preferring more specific child paths when both are present.
        var result = new List<string>();
        foreach (var item in candidates.OrderByDescending(c => c.Canonical.Length))
        {
            bool overlapsExisting = result.Any(existing =>
                IsSameOrSubPath(existing, item.Canonical) || IsSameOrSubPath(item.Canonical, existing));
            if (!overlapsExisting)
                result.Add(item.Canonical);
        }

        return result;
    }

    private static bool IsSameOrSubPath(string candidate, string root) =>
        string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase) ||
        candidate.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> EnumerateDirectSubdirsSafe(string parentDir, string pattern, CancellationToken ct)
    {
        IEnumerable<string> dirs;
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            dirs = Directory.EnumerateDirectories(parentDir, pattern, opts).ToList();
        }
        catch { yield break; }

        foreach (var dir in dirs)
        {
            ct.ThrowIfCancellationRequested();
            if (!SafeFs.IsLocalNoLinks(dir))
                continue;
            bool isReparse;
            try { isReparse = (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0; }
            catch { continue; }
            if (isReparse) continue;
            yield return dir;
        }
    }

    private static long MeasureDirectoryBytesExcluding(
        string dir,
        HashSet<string>? excludedFiles,
        CancellationToken ct)
    {
        if (excludedFiles == null || excludedFiles.Count == 0)
            return DiskAnalyzer.MeasureFolder(dir, ct);

        long total = 0;
        int counter = 0;
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            var enumerable = new FileSystemEnumerable<long>(
                dir,
                (ref FileSystemEntry entry) => entry.Length,
                opts)
            {
                ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                {
                    ct.ThrowIfCancellationRequested();
                    return (entry.Attributes & FileAttributes.ReparsePoint) == 0;
                },
                ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                {
                    if ((++counter & 0xFF) == 0)
                        ct.ThrowIfCancellationRequested();
                    if (entry.IsDirectory || (entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        return false;
                    string full = Path.Combine(entry.Directory.ToString(), entry.FileName.ToString());
                    return !excludedFiles.Contains(full);
                }
            };

            foreach (long len in enumerable)
                total += len;
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return total;
    }

    private static long GetFileLengthSafe(string filePath)
    {
        try { return new FileInfo(filePath).Length; }
        catch { return 0; }
    }

    private static string GetRelativeSubpath(string root, string fullPath)
    {
        if (fullPath.Length <= root.Length) return "";
        if (!fullPath.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return "";
        return fullPath[(root.Length + 1)..];
    }

    private static int CountPathSeparators(string path)
    {
        int count = 0;
        foreach (char c in path)
            if (c == '\\') count++;
        return count;
    }

    private static string BuildAiItemId(string prefix, string key)
    {
        uint hash = 2166136261u;
        foreach (char ch in key.ToLowerInvariant())
        {
            hash ^= ch;
            hash *= 16777619u;
        }
        return $"{prefix}-{hash:X8}";
    }

}
