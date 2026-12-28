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
    private static void ApplyRecycleBin(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        string? root = item.SourcePath;
        if (string.IsNullOrWhiteSpace(root) || !SafeFs.IsLocal(root))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: недопустимый диск.");
            return;
        }

        var (ok, error, usedFallback) = Cleaner.EmptyRecycleBin(root, timeout: null, ct: ct);
        if (ok)
        {
            result.AppliedCount++;
            result.BytesFreedTotal += item.Bytes;
            RecordTouchedDrive(result, root);
            string note = usedFallback ? " (быстрая очистка по SID)" : "";
            result.Messages.Add($"{item.Title}: готово{note}.");
        }
        else
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: {error ?? "не удалось очистить."}");
        }
    }

    private static void ApplyOffloadMove(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        string? src = item.SourcePath;
        string? dst = item.TargetPath;
        if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(dst))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не указан путь источника или назначения.");
            return;
        }

        if (!SafeFs.IsLocalNoLinks(src) || SafeFs.IsProtectedSystemPath(src) || IsProtectedUserFolderRoot(src))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: небезопасный или защищённый источник.");
            return;
        }

        string fullSrc;
        try { fullSrc = Path.GetFullPath(src).TrimEnd('\\'); }
        catch
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: недопустимый путь источника.");
            return;
        }

        bool isFile = File.Exists(fullSrc);
        bool isDir = !isFile && Directory.Exists(fullSrc);
        if (!isFile && !isDir)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: источник не найден на диске.");
            return;
        }

        string fullDst;
        try { fullDst = Path.GetFullPath(dst).TrimEnd('\\'); }
        catch
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: недопустимый путь назначения.");
            return;
        }

        if (!SafeFs.IsLocal(fullDst))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: диск назначения должен быть локальным.");
            return;
        }

        if (char.ToUpperInvariant(fullSrc[0]) == char.ToUpperInvariant(fullDst[0]))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: выберите другой диск назначения.");
            return;
        }

        if (Directory.Exists(fullDst) || File.Exists(fullDst))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: путь назначения уже существует ({fullDst}).");
            return;
        }

        string? dstParent = Path.GetDirectoryName(fullDst);
        if (string.IsNullOrWhiteSpace(dstParent) || !HasSafeExistingAncestor(dstParent))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: небезопасная папка назначения.");
            return;
        }

        if (isFile && !SafeFs.IsPlainOrWofFile(fullSrc))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: исходный файл является ссылкой и пропущен.");
            return;
        }

        long srcBytes = isFile ? GetFileLengthSafe(fullSrc) : DiskAnalyzer.MeasureFolder(fullSrc, ct);
        if (srcBytes <= 0)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не удалось измерить размер источника.");
            return;
        }

        try
        {
            var destDrive = new DriveInfo(fullDst[..3]);
            if (!destDrive.IsReady || destDrive.AvailableFreeSpace < srcBytes + MinMoveFreeMarginBytes)
            {
                result.FailedCount++;
                result.Messages.Add($"{item.Title}: недостаточно свободного места на диске {destDrive.Name}.");
                return;
            }
        }
        catch
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не удалось проверить свободное место на назначении.");
            return;
        }

        try
        {
            if (!Directory.Exists(dstParent))
                Directory.CreateDirectory(dstParent);
            if (!SafeFs.IsLocalNoLinks(dstParent))
            {
                result.FailedCount++;
                result.Messages.Add($"{item.Title}: папка назначения не прошла проверку безопасности.");
                return;
            }
        }
        catch (Exception ex)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не удалось создать папку назначения ({ex.Message}).");
            return;
        }

        if (isFile)
        {
            if (!CopyFileVerified(fullSrc, fullDst, srcBytes, ct, out string? copyError))
            {
                result.FailedCount++;
                result.Messages.Add($"{item.Title}: {copyError ?? "ошибка копирования файла"}. Исходный файл сохранён.");
                return;
            }

            string? srcParent = Path.GetDirectoryName(fullSrc);
            string? srcParentRoot = !string.IsNullOrWhiteSpace(srcParent) ? SafeFs.RootFinal(srcParent) : null;
            if (string.IsNullOrEmpty(srcParentRoot))
            {
                result.FailedCount++;
                result.Messages.Add($"{item.Title}: копия проверена в {fullDst}, но исходный файл не удалось безопасно удалить.");
                return;
            }

            bool removed = SafeFs.DeleteUnder(fullSrc, srcParentRoot) || !File.Exists(fullSrc);
            if (removed)
            {
                result.AppliedCount++;
                result.BytesFreedTotal += srcBytes;
                RecordTouchedDrive(result, fullSrc);
                RecordTouchedDrive(result, fullDst);
                result.Messages.Add($"{item.Title}: перенесено {Sh.Size(srcBytes)} в {fullDst} (размер проверен байт-в-байт).");
            }
            else
            {
                result.AppliedCount++;
                RecordTouchedDrive(result, fullSrc);
                RecordTouchedDrive(result, fullDst);
                result.Messages.Add($"{item.Title}: копия проверена в {fullDst}, но исходный файл занят и остался на месте.");
            }
            return;
        }

        var (code, output) = Sh.Run(
            Sh.Sys32("robocopy.exe"),
            $"\"{fullSrc}\" \"{fullDst}\" /E /R:2 /W:2 /NP /NFL /NDL",
            timeoutMs: 1_800_000,
            quiet: true);

        if (code >= 8)
        {
            result.FailedCount++;
            string err = string.IsNullOrWhiteSpace(output) ? $"код {code}" : $"код {code}";
            result.Messages.Add($"{item.Title}: ошибка копирования robocopy ({err}). Исходная папка сохранена.");
            return;
        }

        long dstBytes = DiskAnalyzer.MeasureFolder(fullDst, ct);
        if (dstBytes != srcBytes)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: размер после копирования не совпал ({Sh.Size(srcBytes)} vs {Sh.Size(dstBytes)}). Исходная папка сохранена.");
            return;
        }

        string? rootFinal = SafeFs.RootFinal(fullSrc);
        if (rootFinal == null)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: копия проверена, но источник не удалось безопасно удалить (проверьте права).");
            return;
        }

        SafeFs.DeleteTree(fullSrc, rootFinal, withSelf: false);
        bool removedRoot = SafeFs.DeleteRoot(fullSrc, rootFinal);

        if (removedRoot || !Directory.Exists(fullSrc))
        {
            result.AppliedCount++;
            result.BytesFreedTotal += srcBytes;
            RecordTouchedDrive(result, fullSrc);
            RecordTouchedDrive(result, fullDst);
            result.Messages.Add($"{item.Title}: перенесено {Sh.Size(srcBytes)} в {fullDst} (размер проверен байт-в-байт).");
        }
        else
        {
            result.AppliedCount++;
            RecordTouchedDrive(result, fullSrc);
            RecordTouchedDrive(result, fullDst);
            result.Messages.Add($"{item.Title}: копия проверена в {fullDst}, но часть исходных файлов занята и осталась на месте.");
        }
    }

    internal static bool CopyFileVerified(
        string fullSrc,
        string fullDst,
        long expectedBytes,
        CancellationToken ct,
        out string? error)
    {
        error = null;
        try
        {
            const int bufferSize = 1024 * 1024;
            byte[] buffer = new byte[bufferSize];
            long copied = 0;

            using (var srcStream = new FileStream(fullSrc, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan))
            using (var dstStream = new FileStream(fullDst, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize))
            {
                int read;
                while ((read = srcStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    dstStream.Write(buffer, 0, read);
                    copied += read;
                }
                dstStream.Flush(flushToDisk: true);
            }

            long actualDst = new FileInfo(fullDst).Length;
            if (copied != expectedBytes || actualDst != expectedBytes)
            {
                TryDeletePartialFile(fullDst);
                error = $"размер после копирования не совпал ({Sh.Size(expectedBytes)} vs {Sh.Size(actualDst)})";
                return false;
            }

            try { File.SetLastWriteTimeUtc(fullDst, File.GetLastWriteTimeUtc(fullSrc)); }
            catch { }

            return true;
        }
        catch (OperationCanceledException)
        {
            TryDeletePartialFile(fullDst);
            error = "копирование отменено";
            return false;
        }
        catch (Exception ex)
        {
            TryDeletePartialFile(fullDst);
            error = $"ошибка копирования ({ex.Message})";
            return false;
        }
    }

    private static void TryDeletePartialFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private static bool HasSafeExistingAncestor(string path)
    {
        if (!SafeFs.IsLocal(path))
            return false;

        try
        {
            string cur = Path.GetFullPath(path).TrimEnd('\\');
            string? root = Path.GetPathRoot(cur);
            if (string.IsNullOrEmpty(root))
                return false;

            while (!string.IsNullOrEmpty(cur))
            {
                if (cur.Length <= root.Length)
                    return SafeFs.IsLocal(root);

                if (Directory.Exists(cur))
                    return SafeFs.IsLocalNoLinks(cur);

                if (EntryExistsIncludingReparse(cur))
                    return false;

                string? next = Path.GetDirectoryName(cur);
                if (string.IsNullOrEmpty(next) || string.Equals(next, cur, StringComparison.OrdinalIgnoreCase))
                    break;
                cur = next;
            }
        }
        catch { }

        return false;
    }

    private static void ApplyDeleteToRecycleBin(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (item.TargetPaths is { Count: > 0 } multiTargets)
        {
            ApplyDeleteMultipleToRecycleBin(item, multiTargets, result, ct);
            return;
        }

        string? src = item.SourcePath;
        if (string.IsNullOrWhiteSpace(src) ||
            !SafeFs.IsLocalNoLinks(src) ||
            SafeFs.IsProtectedSystemPath(src) ||
            IsProtectedUserFolderRoot(src))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: небезопасный или защищённый путь.");
            return;
        }

        string fullSrc;
        try { fullSrc = Path.GetFullPath(src).TrimEnd('\\'); }
        catch
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: недопустимый путь.");
            return;
        }

        bool isFile = File.Exists(fullSrc);
        bool isDir = !isFile && Directory.Exists(fullSrc);
        if (!isFile && !isDir)
        {
            result.AppliedCount++;
            result.Messages.Add($"{item.Title}: объект уже отсутствует.");
            return;
        }

        if (isFile && !SafeFs.IsPlainOrWofFile(fullSrc))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: файл является ссылкой и пропущен.");
            return;
        }

        long bytesBefore = isFile ? GetFileLengthSafe(fullSrc) : DiskAnalyzer.MeasureFolder(fullSrc, ct);
        var (ok, error) = TrySendToRecycleBin(fullSrc);
        if (ok)
        {
            result.AppliedCount++;
            result.BytesRecycledTotal += bytesBefore;
            RecordTouchedDrive(result, fullSrc);
            result.Messages.Add($"{item.Title}: перемещено в Корзину ({Sh.Size(bytesBefore)}). Можно восстановить из Корзины.");
        }
        else
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: {error ?? "не удалось переместить в Корзину."} Исходный объект сохранён на месте.");
        }
    }

    private static void ApplyDeleteMultipleToRecycleBin(
        SmartAuditItem item,
        IReadOnlyList<string> multiTargets,
        SmartAuditApplyResult result,
        CancellationToken ct)
    {
        long recycledBytes = 0;
        int recycledCount = 0;
        int alreadyAbsent = 0;
        int failedCount = 0;
        string? firstError = null;
        bool canceled = false;

        foreach (var raw in multiTargets)
        {
            if (ct.IsCancellationRequested)
            {
                canceled = true;
                break;
            }

            if (string.IsNullOrWhiteSpace(raw) ||
                !SafeFs.IsLocalNoLinks(raw) ||
                SafeFs.IsProtectedSystemPath(raw) ||
                IsProtectedUserFolderRoot(raw))
            {
                failedCount++;
                firstError ??= "небезопасный или защищённый путь.";
                continue;
            }

            string fullPath;
            try { fullPath = Path.GetFullPath(raw).TrimEnd('\\'); }
            catch
            {
                failedCount++;
                firstError ??= "недопустимый путь.";
                continue;
            }

            bool isFile = File.Exists(fullPath);
            bool isDir = !isFile && Directory.Exists(fullPath);
            if (!isFile && !isDir)
            {
                alreadyAbsent++;
                continue;
            }

            if (isFile && !SafeFs.IsPlainOrWofFile(fullPath))
            {
                failedCount++;
                firstError ??= "файл является ссылкой и пропущен.";
                continue;
            }

            long bytesBefore = isFile ? GetFileLengthSafe(fullPath) : DiskAnalyzer.MeasureFolder(fullPath, ct);
            var (ok, error) = TrySendToRecycleBin(fullPath);
            if (ok)
            {
                recycledBytes += bytesBefore;
                recycledCount++;
                RecordTouchedDrive(result, fullPath);
            }
            else
            {
                failedCount++;
                firstError ??= error ?? "не удалось переместить в Корзину.";
            }
        }

        if (recycledBytes > 0)
            result.BytesRecycledTotal += recycledBytes;

        if (canceled)
        {
            result.FailedCount++;
            result.Messages.Add(recycledBytes > 0
                ? $"{item.Title}: отменено (успело отправиться в Корзину {Sh.Size(recycledBytes)})."
                : $"{item.Title}: отменено.");
        }
        else if (failedCount == 0)
        {
            result.AppliedCount++;
            result.Messages.Add(recycledCount > 0
                ? $"{item.Title}: перемещено в Корзину ({recycledCount} шт., {Sh.Size(recycledBytes)}). Можно восстановить из Корзины."
                : $"{item.Title}: файлы уже отсутствуют ({alreadyAbsent} шт.).");
        }
        else
        {
            result.FailedCount++;
            result.Messages.Add(recycledCount > 0
                ? $"{item.Title}: в Корзину отправлено {recycledCount} шт. ({Sh.Size(recycledBytes)}), ошибок: {failedCount} ({firstError})."
                : $"{item.Title}: {firstError ?? "не удалось переместить в Корзину."} Исходные файлы сохранены на месте.");
        }
    }

    /// <summary>
    /// Moves a local file or directory to the Recycle Bin on an STA thread using COM <c>IFileOperation</c>
    /// with <c>FOFX_RECYCLEONDELETE</c>, which refuses to silently permanently delete items exceeding Recycle Bin capacity.
    /// </summary>
    internal static (bool Ok, string? Error) TrySendToRecycleBin(string fullPath)
    {
        (bool Ok, string? Error) outcome = (false, "Не удалось выполнить операцию.");
        using var done = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            IFileOperation? fileOp = null;
            IShellItem? shellItem = null;
            try
            {
                Type? opType = Type.GetTypeFromCLSID(CLSID_FileOperation);
                if (opType == null)
                {
                    outcome = (false, "COM-служба IFileOperation недоступна.");
                    return;
                }

                fileOp = Activator.CreateInstance(opType) as IFileOperation;
                if (fileOp == null)
                {
                    outcome = (false, "Не удалось создать экземпляр IFileOperation.");
                    return;
                }

                uint flags = FOF_ALLOWUNDO | FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOFX_RECYCLEONDELETE;
                int hr = fileOp.SetOperationFlags(flags);
                if (hr < 0)
                {
                    outcome = (false, $"Не удалось настроить параметры Корзины (0x{hr:X8}).");
                    return;
                }

                Guid iid = IID_IShellItem;
                hr = SHCreateItemFromParsingName(fullPath, IntPtr.Zero, ref iid, out shellItem);
                if (hr < 0 || shellItem == null)
                {
                    outcome = (false, $"Не удалось открыть объект для перемещения в Корзину (0x{hr:X8}).");
                    return;
                }

                hr = fileOp.DeleteItem(shellItem, IntPtr.Zero);
                if (hr < 0)
                {
                    outcome = (false, $"Не удалось запланировать удаление в Корзину (0x{hr:X8}).");
                    return;
                }

                hr = fileOp.PerformOperations();
                fileOp.GetAnyOperationsAborted(out bool aborted);

                if (hr == COPYENGINE_E_RECYCLE_SIZE_TOO_BIG)
                {
                    outcome = (false, "объект больше лимита Корзины — безвозвратное удаление отменено, перенесите на другой диск или удалите вручную.");
                }
                else if (hr is COPYENGINE_E_RECYCLE_FORCE_NUKE or COPYENGINE_E_RECYCLE_BIN_NOT_FOUND)
                {
                    outcome = (false, "Корзина на этом диске отключена или недоступна — безвозвратное удаление отменено.");
                }
                else if (hr == COPYENGINE_E_RECYCLE_PATH_TOO_LONG)
                {
                    outcome = (false, "путь слишком длинный для Корзины.");
                }
                else if (hr < 0 || aborted)
                {
                    outcome = (false, aborted
                        ? "операция перемещения в Корзину была прервана."
                        : $"не удалось переместить в Корзину (код 0x{hr:X8}, возможно, файлы открыты).");
                }
                else if (Path.Exists(fullPath))
                {
                    outcome = (false, "объект остался на диске (возможно, файлы заняты другой программой).");
                }
                else
                {
                    outcome = (true, null);
                }
            }
            catch (Exception ex)
            {
                outcome = (false, $"ошибка Корзины: {ex.Message}");
            }
            finally
            {
                if (shellItem != null)
                {
                    try { Marshal.ReleaseComObject(shellItem); } catch { }
                }
                if (fileOp != null)
                {
                    try { Marshal.ReleaseComObject(fileOp); } catch { }
                }
                done.Set();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        done.Wait();
        return outcome;
    }

    private static void ApplyStartupMove(SmartAuditItem item, SmartAuditApplyResult result)
    {
        string? srcExe = item.SourcePath;
        string? dstExe = item.TargetPath;
        string? hive = item.RegistryHive;
        string? regPath = item.RegistryPath;
        string? regName = item.RegistryName;
        string? rawCmd = item.OriginalCommand;

        if (string.IsNullOrWhiteSpace(srcExe) || string.IsNullOrWhiteSpace(dstExe) ||
            string.IsNullOrWhiteSpace(hive) || string.IsNullOrWhiteSpace(regPath) ||
            string.IsNullOrWhiteSpace(regName))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: неполные данные записи.");
            return;
        }

        if (!SafeFs.IsLocalNoLinks(srcExe) || !File.Exists(srcExe))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: исходный файл не найден или небезопасен.");
            return;
        }

        if (File.Exists(dstExe))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: файл назначения уже существует ({dstExe}).");
            return;
        }

        string? dstDir = Path.GetDirectoryName(dstExe);
        if (string.IsNullOrWhiteSpace(dstDir))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: некорректный путь назначения.");
            return;
        }

        bool wasRunning = false;
        try
        {
            var sampler = new ProcessSampler();
            var running = sampler.Sample()
                .Where(p => !string.IsNullOrWhiteSpace(p.ExecutablePath) &&
                            string.Equals(p.ExecutablePath, srcExe, StringComparison.OrdinalIgnoreCase))
                .ToList();

            wasRunning = running.Count > 0;
            foreach (var proc in running)
            {
                var (killed, killErr) = ProcessManager.Kill(proc.Pid, entireTree: false);
                if (!killed)
                {
                    result.FailedCount++;
                    result.Messages.Add($"{item.Title}: не удалось завершить процесс ({killErr ?? proc.Pid.ToString()}).");
                    return;
                }
            }

            if (wasRunning)
                Thread.Sleep(400);
        }
        catch (Exception ex)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: ошибка при проверке запущенных процессов: {ex.Message}");
            return;
        }

        try
        {
            Directory.CreateDirectory(dstDir);
            File.Move(srcExe, dstExe, overwrite: false);
        }
        catch (Exception ex)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не удалось перенести файл: {ex.Message}");
            return;
        }

        string args = ExtractArguments(rawCmd, srcExe);
        string newCommand = string.IsNullOrWhiteSpace(args)
            ? $"\"{dstExe}\""
            : $"\"{dstExe}\" {args}";

        bool regSaved = false;
        try
        {
            using var session = Backup.Session();
            if (Backup.Current != null)
                Backup.Current.Title = $"Умный аудит: перенос автозапуска {regName}";
            regSaved = Reg.Set(hive, regPath, regName, newCommand, RegistryValueKind.String);
            Backup.Save();
        }
        catch (Exception ex)
        {
            result.Messages.Add($"{item.Title}: ошибка сохранения резервной копии реестра: {ex.Message}");
        }

        if (!regSaved)
        {
            try { File.Move(dstExe, srcExe, overwrite: false); } catch { }
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не удалось обновить запись автозапуска. Файл возвращён.");
            return;
        }

        if (wasRunning)
        {
            bool restarted = Unelevated.Open(dstExe, string.IsNullOrWhiteSpace(args) ? null : args);
            string restartNote = restarted ? " и перезапущена" : ", но перезапустить не удалось";
            result.Messages.Add($"{item.Title}: перенесено в {dstExe}{restartNote}.");
        }
        else
        {
            result.Messages.Add($"{item.Title}: перенесено в {dstExe}.");
        }

        result.AppliedCount++;
        if (SafeFs.IsLocal(srcExe) && SafeFs.IsLocal(dstExe) &&
            char.ToUpperInvariant(srcExe[0]) != char.ToUpperInvariant(dstExe[0]))
        {
            RecordTouchedDrive(result, srcExe);
            RecordTouchedDrive(result, dstExe);
        }
    }

    private static void ApplyPathHygieneBatch(
        IReadOnlyList<SmartAuditItem> pathItems,
        SmartAuditApplyResult result,
        CancellationToken ct)
    {
        // 1. Delete broken allowlisted developer environment variables (each recorded in Backup).
        var envVarItems = pathItems
            .Where(i => i.ActionKind == SmartAuditActionKind.DeleteEnvVar)
            .ToList();

        foreach (var envItem in envVarItems)
        {
            if (ct.IsCancellationRequested)
            {
                result.Messages.Add("Выполнение отменено пользователем.");
                return;
            }

            var (ok, msg) = SystemHygieneAudit.DeleteDevEnvVar(
                envItem.RegistryHive ?? "",
                envItem.RegistryPath ?? "",
                envItem.RegistryName ?? "");
            if (ok)
                result.AppliedCount++;
            else
                result.FailedCount++;
            result.Messages.Add(msg);
        }

        // 2. Dead PATH entry removal & PATH deduplication per hive (HKCU / HKLM).
        var grouped = pathItems
            .Where(i => i.ActionKind != SmartAuditActionKind.DeleteEnvVar &&
                        !string.IsNullOrWhiteSpace(i.RegistryHive) &&
                        !string.IsNullOrWhiteSpace(i.RegistryPath))
            .GroupBy(i => (Hive: i.RegistryHive!, Path: i.RegistryPath!))
            .ToList();

        if (grouped.Count == 0)
            return;

        var envMap = BuildSoftEnvMap();
        bool anyChanged = false;
        try
        {
            using var session = Backup.Session();
            if (Backup.Current != null)
                Backup.Current.Title = "Умный аудит: очистка и дедупликация PATH";

            foreach (var group in grouped)
            {
                ct.ThrowIfCancellationRequested();
                bool isHklm = string.Equals(group.Key.Hive, "HKLM", StringComparison.OrdinalIgnoreCase);
                string scope = isHklm ? "System PATH" : "User PATH";

                if (isHklm && !Environment.IsPrivilegedProcess)
                {
                    result.FailedCount += group.Count();
                    result.Messages.Add("System PATH: требуются права администратора.");
                    continue;
                }

                if (Reg.Get(group.Key.Hive, group.Key.Path, "Path") is not string rawPath)
                {
                    result.FailedCount += group.Count();
                    result.Messages.Add($"{group.Key.Hive} PATH: не удалось прочитать текущее значение.");
                    continue;
                }

                var deadItems = group
                    .Where(i => i.ActionKind == SmartAuditActionKind.Default && !string.IsNullOrWhiteSpace(i.PathEntry))
                    .ToList();
                var dedupeItems = group
                    .Where(i => i.ActionKind == SmartAuditActionKind.DeduplicatePath && !string.IsNullOrWhiteSpace(i.NormalizedPathKey))
                    .ToList();

                string workingPath = rawPath;
                var removedDeadEntries = new List<string>();

                if (deadItems.Count > 0)
                {
                    var toRemove = new HashSet<string>(
                        deadItems.Select(i => i.PathEntry!.Trim()),
                        StringComparer.OrdinalIgnoreCase);

                    var currentParts = workingPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var kept = new List<string>(currentParts.Length);

                    foreach (var p in currentParts)
                    {
                        if (toRemove.Contains(p))
                        {
                            removedDeadEntries.Add(p);
                            continue;
                        }
                        kept.Add(p);
                    }

                    workingPath = string.Join(";", kept);
                }

                int dedupeRemoved = 0;
                if (dedupeItems.Count > 0)
                {
                    var dedupeKeys = dedupeItems
                        .Where(i => !i.IsCrossHivePathDuplicate)
                        .Select(i => i.NormalizedPathKey!)
                        .ToList();
                    var crossHiveDropKeys = dedupeItems
                        .Where(i => i.IsCrossHivePathDuplicate)
                        .Select(i => i.NormalizedPathKey!)
                        .ToList();

                    workingPath = SystemHygieneAudit.DeduplicatePathValue(
                        workingPath,
                        dedupeKeys,
                        crossHiveDropKeys,
                        envMap,
                        out dedupeRemoved);
                }

                if (removedDeadEntries.Count == 0 && dedupeRemoved == 0)
                    continue;

                if (Reg.Set(group.Key.Hive, group.Key.Path, "Path", workingPath, RegistryValueKind.ExpandString))
                {
                    anyChanged = true;

                    if (removedDeadEntries.Count > 0)
                    {
                        int removed = removedDeadEntries.Count;
                        result.AppliedCount += removed;
                        string detailMsg = removed switch
                        {
                            1 => $"{scope}: удалён нерабочий путь «{removedDeadEntries[0]}».",
                            <= 3 => $"{scope}: удалены нерабочие пути ({removed}): {string.Join(", ", removedDeadEntries)}.",
                            _ => $"{scope}: удалено нерабочих путей: {removed} ({string.Join(", ", removedDeadEntries.Take(2))} и ещё {removed - 2})."
                        };
                        result.Messages.Add(detailMsg);
                    }

                    if (dedupeRemoved > 0)
                    {
                        result.AppliedCount += dedupeItems.Count;
                        result.Messages.Add($"{scope}: удалено лишних дубликатов записей: {dedupeRemoved}.");
                    }
                }
                else
                {
                    result.FailedCount += group.Count();
                    result.Messages.Add($"{group.Key.Hive} PATH: не удалось записать обновлённое значение.");
                }
            }

            if (anyChanged)
                Backup.Save();
        }
        catch (Exception ex)
        {
            result.Messages.Add($"PATH: ошибка сохранения: {ex.Message}");
        }

        if (anyChanged)
            BroadcastEnvironmentChange();
    }

    private static void ApplyWslVhdxCompact(SmartAuditItem item, SmartAuditApplyResult result)
    {
        var (ok, freed, msg) = DevDiskAudit.CompactVhdx(item.SourcePath);
        if (freed > 0)
        {
            result.BytesFreedTotal += freed;
            RecordTouchedDrive(result, item.SourcePath);
        }

        if (ok)
            result.AppliedCount++;
        else
            result.FailedCount++;

        result.Messages.Add($"{item.Title}: {msg}");
    }

    private static void ApplyDevCacheClear(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        var dirs = item.TargetPaths != null && item.TargetPaths.Count > 0
            ? item.TargetPaths
            : (!string.IsNullOrWhiteSpace(item.SourcePath) ? new List<string> { item.SourcePath } : new List<string>());

        var (ok, freed, msg) = DevDiskAudit.ClearDevCache(dirs, item.Title, ct);
        if (freed > 0)
        {
            result.BytesFreedTotal += freed;
            RecordLocalAiTouchedDrives(result, item);
        }

        if (ok)
        {
            result.AppliedCount++;
            RecordLocalAiTouchedDrives(result, item);
        }
        else
        {
            result.FailedCount++;
        }

        result.Messages.Add(msg);
    }

    private static void ApplyBrokenStartupItem(SmartAuditItem item, SmartAuditApplyResult result)
    {
        var finding = new BrokenStartupFinding
        {
            Id = item.Id,
            Kind = item.StartupBrokenKind ?? (item.ActionKind == SmartAuditActionKind.DisableTask
                ? StartupBrokenKind.ScheduledTask
                : StartupBrokenKind.RegistryRun),
            Title = item.Title,
            Description = item.Description,
            Detail = item.Detail,
            Hive = item.RegistryHive,
            RegistryPath = item.RegistryPath,
            ValueName = item.RegistryName,
            TaskPath = item.TaskPath,
            RawCommand = item.OriginalCommand ?? "",
            MissingTarget = item.MissingTarget ?? "",
            RequiresAdmin = item.RequiresAdmin
        };

        var (ok, msg) = SystemHygieneAudit.ApplyBrokenStartupOrTask(finding);
        if (ok)
            result.AppliedCount++;
        else
            result.FailedCount++;
        result.Messages.Add(msg);
    }

    private static void ApplyBrokenServiceItem(SmartAuditItem item, SmartAuditApplyResult result)
    {
        var (ok, msg) = SystemHygieneAudit.DisableBrokenService(item.ServiceName ?? "");
        if (ok)
            result.AppliedCount++;
        else
            result.FailedCount++;
        result.Messages.Add(msg);
    }

    private static void ApplySdkLeftoverDelete(SmartAuditItem item, SmartAuditApplyResult result)
    {
        string? dir = item.SourcePath;
        if (string.IsNullOrWhiteSpace(dir) || !SafeFs.IsLocalNoLinks(dir) || SafeFs.IsProtectedSystemPath(dir))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: недопустимый путь.");
            return;
        }

        if (!Directory.Exists(dir))
        {
            result.AppliedCount++;
            result.Messages.Add($"{item.Title}: папка уже удалена.");
            return;
        }

        string? rootFinal = SafeFs.RootFinal(dir);
        if (rootFinal == null)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: папка является ссылкой или недоступна.");
            return;
        }

        SafeFs.DeleteTree(dir, rootFinal, withSelf: false);
        bool ok = SafeFs.DeleteRoot(dir, rootFinal);
        if (ok || !Directory.Exists(dir))
        {
            result.AppliedCount++;
            result.BytesFreedTotal += item.Bytes;
            RecordTouchedDrive(result, dir);
            result.Messages.Add($"{item.Title}: удалено ({Sh.Size(item.Bytes)}).");
        }
        else
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не удалось удалить часть файлов (возможно, заняты).");
        }
    }

    private static void ApplyLocalAiItem(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        switch (item.ActionKind)
        {
            case SmartAuditActionKind.DeleteFiles:
                ApplyLocalAiDeleteFiles(item, result, ct);
                break;
            case SmartAuditActionKind.UninstallAppAndClean:
                ApplyLocalAiUninstallAndClean(item, result, ct);
                break;
            default:
                ApplyLocalAiDeleteDirectories(item, result, ct);
                break;
        }
    }

    private static void ApplyLocalAiDeleteFiles(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        var files = item.TargetPaths;
        if (files == null || files.Count == 0)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: список файлов к удалению пуст.");
            return;
        }

        var parentRoots = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        long freedBytes = 0;
        int deletedCount = 0;
        int failedCount = 0;
        bool canceled = false;

        foreach (var rawFile in files)
        {
            if (ct.IsCancellationRequested)
            {
                canceled = true;
                break;
            }

            if (string.IsNullOrWhiteSpace(rawFile))
                continue;

            string fullFile;
            try { fullFile = Path.GetFullPath(rawFile).TrimEnd('\\'); }
            catch
            {
                failedCount++;
                continue;
            }

            if (SafeFs.IsProtectedSystemPath(fullFile) || !SafeFs.IsLocal(fullFile))
            {
                failedCount++;
                continue;
            }

            if (!SafeFs.IsLocalNoLinks(fullFile))
            {
                if (IsAlreadyAbsentInSafeParent(fullFile))
                    continue;
                failedCount++;
                continue;
            }

            if (!File.Exists(fullFile))
                continue;

            if (!SafeFs.IsPlainOrWofFile(fullFile))
            {
                failedCount++;
                continue;
            }

            string? parentDir = Path.GetDirectoryName(fullFile);
            if (string.IsNullOrWhiteSpace(parentDir))
            {
                failedCount++;
                continue;
            }

            if (!parentRoots.TryGetValue(parentDir, out string? rootFinal))
            {
                rootFinal = SafeFs.RootFinal(parentDir);
                parentRoots[parentDir] = rootFinal;
            }

            if (string.IsNullOrEmpty(rootFinal))
            {
                failedCount++;
                continue;
            }

            long sizeBefore = GetFileLengthSafe(fullFile);
            bool ok = false;
            try
            {
                ok = SafeFs.DeleteUnder(fullFile, rootFinal) || !File.Exists(fullFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                ok = false;
            }

            if (ok)
            {
                freedBytes += sizeBefore;
                deletedCount++;
            }
            else
            {
                failedCount++;
            }
        }

        if (freedBytes > 0)
        {
            result.BytesFreedTotal += freedBytes;
            RecordLocalAiTouchedDrives(result, item);
        }

        if (canceled)
        {
            result.FailedCount++;
            result.Messages.Add(freedBytes > 0
                ? $"{item.Title}: отменено (успело освободиться {Sh.Size(freedBytes)})."
                : $"{item.Title}: отменено.");
        }
        else if (failedCount == 0)
        {
            result.AppliedCount++;
            RecordLocalAiTouchedDrives(result, item);
            result.Messages.Add(deletedCount > 0
                ? $"{item.Title}: удалено ({Sh.Size(freedBytes)})."
                : $"{item.Title}: файлы уже удалены.");
        }
        else
        {
            result.FailedCount++;
            string hint = BuildLockedFileHint(item.LockedHintAppName);
            result.Messages.Add(freedBytes > 0
                ? $"{item.Title}: освобождено {Sh.Size(freedBytes)}, но часть файлов занята — {hint}."
                : $"{item.Title}: не удалось удалить файлы (возможно, они заняты) — {hint}.");
        }
    }

    private static void ApplyLocalAiDeleteDirectories(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        var dirs = item.TargetPaths != null && item.TargetPaths.Count > 0
            ? item.TargetPaths
            : (!string.IsNullOrWhiteSpace(item.SourcePath) ? new List<string> { item.SourcePath } : new List<string>());

        if (dirs.Count == 0)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не указана папка для очистки.");
            return;
        }

        var excludedSet = item.ExcludedPaths != null && item.ExcludedPaths.Count > 0
            ? new HashSet<string>(item.ExcludedPaths, StringComparer.OrdinalIgnoreCase)
            : null;

        long totalFreed = 0;
        int failedDirs = 0;
        bool canceled = false;

        foreach (var rawDir in dirs)
        {
            if (ct.IsCancellationRequested)
            {
                canceled = true;
                break;
            }

            if (string.IsNullOrWhiteSpace(rawDir))
                continue;

            string fullDir;
            try { fullDir = Path.GetFullPath(rawDir).TrimEnd('\\'); }
            catch
            {
                failedDirs++;
                continue;
            }

            if (SafeFs.IsProtectedSystemPath(fullDir) || !SafeFs.IsLocal(fullDir))
            {
                failedDirs++;
                continue;
            }

            if (!SafeFs.IsLocalNoLinks(fullDir))
            {
                if (IsAlreadyAbsentInSafeParent(fullDir))
                    continue;
                failedDirs++;
                continue;
            }

            if (!Directory.Exists(fullDir))
                continue;

            string? rootFinal = SafeFs.RootFinal(fullDir);
            if (string.IsNullOrEmpty(rootFinal))
            {
                failedDirs++;
                continue;
            }

            long bytesBefore = MeasureDirectoryBytesExcluding(fullDir, excludedSet, ct);

            try
            {
                if (excludedSet == null || excludedSet.Count == 0)
                {
                    SafeFs.DeleteTree(fullDir, rootFinal, withSelf: false);
                    SafeFs.DeleteRoot(fullDir, rootFinal);
                }
                else
                {
                    DeleteTreeWithExclusions(fullDir, rootFinal, excludedSet, ct);
                    SafeFs.PruneEmpty(fullDir, rootFinal);
                    if (!DirectoryHasAnyEntries(fullDir))
                        SafeFs.DeleteRoot(fullDir, rootFinal);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Remaining files will be accounted for below.
            }

            long bytesAfter = Directory.Exists(fullDir)
                ? MeasureDirectoryBytesExcluding(fullDir, excludedSet, CancellationToken.None)
                : 0;
            totalFreed += Math.Max(0, bytesBefore - bytesAfter);

            if (ct.IsCancellationRequested)
            {
                canceled = true;
                break;
            }

            bool hasRemaining = excludedSet == null || excludedSet.Count == 0
                ? Directory.Exists(fullDir)
                : Directory.Exists(fullDir) && DirectoryHasNonExcludedFiles(fullDir, excludedSet);

            if (hasRemaining)
                failedDirs++;
        }

        if (totalFreed > 0)
        {
            result.BytesFreedTotal += totalFreed;
            RecordLocalAiTouchedDrives(result, item);
        }

        if (canceled)
        {
            result.FailedCount++;
            result.Messages.Add(totalFreed > 0
                ? $"{item.Title}: отменено (успело освободиться {Sh.Size(totalFreed)})."
                : $"{item.Title}: отменено.");
        }
        else if (failedDirs == 0)
        {
            result.AppliedCount++;
            RecordLocalAiTouchedDrives(result, item);
            result.Messages.Add(totalFreed > 0
                ? $"{item.Title}: удалено ({Sh.Size(totalFreed)})."
                : $"{item.Title}: уже очищено.");
        }
        else
        {
            result.FailedCount++;
            string hint = BuildLockedFileHint(item.LockedHintAppName);
            result.Messages.Add(totalFreed > 0
                ? $"{item.Title}: освобождено {Sh.Size(totalFreed)}, но часть файлов занята — {hint}."
                : $"{item.Title}: не удалось удалить файлы (возможно, они открыты) — {hint}.");
        }
    }

    private static void ApplyLocalAiUninstallAndClean(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        var targets = item.TargetPaths ?? new List<string>();
        long bytesBefore = MeasurePathsTotal(targets, ct);

        if (!string.IsNullOrWhiteSpace(item.UninstallerPath))
        {
            string unins = item.UninstallerPath;
            if (!SafeFs.IsLocal(unins) || SafeFs.IsProtectedSystemPath(unins))
            {
                result.FailedCount++;
                result.Messages.Add($"{item.Title}: файл удаления не прошёл проверку безопасности.");
                return;
            }

            bool uninsSafe = SafeFs.IsLocalNoLinks(unins);
            if (!uninsSafe)
            {
                if (!IsAlreadyAbsentInSafeParent(unins))
                {
                    result.FailedCount++;
                    result.Messages.Add($"{item.Title}: файл удаления не прошёл проверку безопасности.");
                    return;
                }
            }
            else if (File.Exists(unins))
            {
                if (!SafeFs.IsPlainOrWofFile(unins))
                {
                    result.FailedCount++;
                    result.Messages.Add($"{item.Title}: файл удаления не прошёл проверку безопасности.");
                    return;
                }

                string args = string.IsNullOrWhiteSpace(item.UninstallerArgs)
                    ? "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART"
                    : item.UninstallerArgs;

                DateTime started = DateTime.Now;
                // User-profile uninstallers always run unelevated via Explorer token, matching Uninstall.cs security policy.
                if (!Unelevated.RunAndWait(unins, args, timeoutMs: 10 * 60_000, out int err))
                {
                    result.FailedCount++;
                    string hint = BuildLockedFileHint(item.LockedHintAppName);
                    result.Messages.Add(err == Unelevated.ErrorElevationRequired
                        ? $"{item.Title}: не удалось запустить штатное удаление без прав администратора. Удалите программу через «Параметры» → «Приложения»."
                        : $"{item.Title}: не удалось запустить штатное удаление (код {err}) — {hint}.");
                    return;
                }

                // Inno Setup unins000.exe spawns a temporary copy and exits immediately; wait for the child uninstaller to finish.
                DateTime deadline = started.AddMinutes(5);
                while (DateTime.Now < deadline && IsInnoUninstallerRunning(started))
                {
                    if (ct.IsCancellationRequested)
                        break;
                    Thread.Sleep(500);
                }
            }
        }

        // Safely clean any leftover files or directories via SafeFs.
        int remainingCount = 0;
        bool canceled = ct.IsCancellationRequested;
        foreach (var rawPath in targets)
        {
            if (ct.IsCancellationRequested)
            {
                canceled = true;
                break;
            }

            if (string.IsNullOrWhiteSpace(rawPath))
                continue;

            string fullPath;
            try { fullPath = Path.GetFullPath(rawPath).TrimEnd('\\'); }
            catch
            {
                remainingCount++;
                continue;
            }

            if (SafeFs.IsProtectedSystemPath(fullPath) || !SafeFs.IsLocal(fullPath))
            {
                remainingCount++;
                continue;
            }

            if (!SafeFs.IsLocalNoLinks(fullPath))
            {
                if (IsAlreadyAbsentInSafeParent(fullPath))
                    continue;
                remainingCount++;
                continue;
            }

            try
            {
                if (Directory.Exists(fullPath))
                {
                    string? rootFinal = SafeFs.RootFinal(fullPath);
                    if (!string.IsNullOrEmpty(rootFinal))
                    {
                        SafeFs.DeleteTree(fullPath, rootFinal, withSelf: false);
                        SafeFs.DeleteRoot(fullPath, rootFinal);
                    }
                    if (Directory.Exists(fullPath))
                        remainingCount++;
                }
                else if (File.Exists(fullPath))
                {
                    string? parentDir = Path.GetDirectoryName(fullPath);
                    string? rootFinal = !string.IsNullOrWhiteSpace(parentDir) ? SafeFs.RootFinal(parentDir) : null;
                    if (!string.IsNullOrEmpty(rootFinal) && SafeFs.IsPlainOrWofFile(fullPath))
                        SafeFs.DeleteUnder(fullPath, rootFinal);
                    if (File.Exists(fullPath))
                        remainingCount++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                remainingCount++;
            }
        }

        long bytesAfter = MeasurePathsTotal(targets, CancellationToken.None);
        long freed = Math.Max(0, bytesBefore - bytesAfter);
        if (freed > 0)
        {
            result.BytesFreedTotal += freed;
            RecordLocalAiTouchedDrives(result, item);
        }

        if (canceled)
        {
            result.FailedCount++;
            result.Messages.Add(freed > 0
                ? $"{item.Title}: отменено (успело освободиться {Sh.Size(freed)})."
                : $"{item.Title}: отменено.");
        }
        else if (remainingCount == 0)
        {
            result.AppliedCount++;
            RecordLocalAiTouchedDrives(result, item);
            result.Messages.Add(freed > 0
                ? $"{item.Title}: удалено ({Sh.Size(freed)})."
                : $"{item.Title}: программа уже удалена.");
        }
        else
        {
            result.FailedCount++;
            string hint = BuildLockedFileHint(item.LockedHintAppName);
            result.Messages.Add(freed > 0
                ? $"{item.Title}: освобождено {Sh.Size(freed)}, но часть файлов занята — {hint}."
                : $"{item.Title}: файлы программы заняты — {hint}.");
        }
    }

    private static void DeleteTreeWithExclusions(
        string dir,
        string rootFinal,
        HashSet<string> excludedFiles,
        CancellationToken ct)
    {
        IEnumerable<string> entries;
        try { entries = Directory.EnumerateFileSystemEntries(dir).ToList(); }
        catch { return; }

        foreach (var entry in entries)
        {
            if (ct.IsCancellationRequested)
                return;

            FileAttributes attrs;
            try { attrs = File.GetAttributes(entry); }
            catch { continue; }

            if ((attrs & FileAttributes.Directory) != 0 && (attrs & FileAttributes.ReparsePoint) == 0)
            {
                DeleteTreeWithExclusions(entry, rootFinal, excludedFiles, ct);
                if (!DirectoryHasAnyEntries(entry))
                    SafeFs.DeleteUnder(entry, rootFinal);
            }
            else
            {
                string fullEntry;
                try { fullEntry = Path.GetFullPath(entry).TrimEnd('\\'); }
                catch { continue; }

                if (excludedFiles.Contains(fullEntry))
                    continue;

                SafeFs.DeleteUnder(entry, rootFinal);
            }
        }
    }

    private static bool DirectoryHasAnyEntries(string dir)
    {
        try { return Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch { return true; }
    }

    private static bool DirectoryHasNonExcludedFiles(string dir, HashSet<string> excludedFiles)
    {
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var file in Directory.EnumerateFiles(dir, "*", opts))
            {
                string full = Path.GetFullPath(file).TrimEnd('\\');
                if (!excludedFiles.Contains(full))
                    return true;
            }
            return false;
        }
        catch { return true; }
    }

    private static long MeasurePathsTotal(IEnumerable<string> paths, CancellationToken ct)
    {
        long total = 0;
        foreach (var p in paths)
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(p)) continue;
            if (!SafeFs.IsLocalNoLinks(p) || SafeFs.IsProtectedSystemPath(p)) continue;
            if (Directory.Exists(p))
                total += DiskAnalyzer.MeasureFolder(p, ct);
            else if (File.Exists(p) && SafeFs.IsPlainOrWofFile(p))
                total += GetFileLengthSafe(p);
        }
        return total;
    }

    private static bool IsInnoUninstallerRunning(DateTime started)
    {
        bool running = false;
        foreach (var pr in Process.GetProcesses())
        {
            try
            {
                if (!running)
                {
                    string name = pr.ProcessName;
                    bool matches = name.StartsWith("unins", StringComparison.OrdinalIgnoreCase) ||
                                   name.StartsWith("_iu", StringComparison.OrdinalIgnoreCase);
                    if (matches && pr.StartTime >= started.AddSeconds(-2))
                        running = true;
                }
            }
            catch { }
            finally
            {
                try { pr.Dispose(); } catch { }
            }
        }
        return running;
    }

    /// <summary>
    /// Returns true when <paramref name="fullPath"/> is local, non-protected, absent from disk
    /// (not even a dangling reparse point), and its nearest existing ancestor has no symbolic links.
    /// </summary>
    private static bool IsAlreadyAbsentInSafeParent(string fullPath)
    {
        if (!SafeFs.IsLocal(fullPath) || SafeFs.IsProtectedSystemPath(fullPath))
            return false;

        try
        {
            string normalized = Path.GetFullPath(fullPath).TrimEnd('\\');
            string? root = Path.GetPathRoot(normalized);
            if (string.IsNullOrEmpty(root) || normalized.Length <= root.Length)
                return false;

            string? cur = Path.GetDirectoryName(normalized);
            while (!string.IsNullOrEmpty(cur) && cur.Length >= root.Length)
            {
                if (SafeFs.IsLocalNoLinks(cur))
                    return !EntryExistsIncludingReparse(normalized);

                // Existing ancestor failed IsLocalNoLinks: symlink or inaccessible path.
                if (EntryExistsIncludingReparse(cur))
                    return false;

                string? next = Path.GetDirectoryName(cur);
                if (string.Equals(next, cur, StringComparison.OrdinalIgnoreCase))
                    break;
                cur = next;
            }
        }
        catch { }

        return false;
    }

    private static bool EntryExistsIncludingReparse(string fullPath)
    {
        if (Path.Exists(fullPath))
            return true;
        try
        {
            _ = File.GetAttributes(fullPath);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch { return true; }
    }

    private static void RecordTouchedDrive(SmartAuditApplyResult result, string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) && SafeFs.IsLocal(path))
            result.TouchedDrives.Add(char.ToUpperInvariant(path[0]));
    }

    private static void RecordLocalAiTouchedDrives(SmartAuditApplyResult result, SmartAuditItem item)
    {
        RecordTouchedDrive(result, item.SourcePath);
        if (item.TargetPaths != null)
        {
            foreach (var path in item.TargetPaths)
                RecordTouchedDrive(result, path);
        }
        RecordTouchedDrive(result, item.UninstallerPath);
    }

    private static string BuildLockedFileHint(string? appName)
    {
        if (!string.IsNullOrWhiteSpace(appName))
            return $"закройте {appName} и повторите";
        return "закройте программу, которая использует эти файлы, и повторите";
    }

    private static List<SmartAuditDriveDelta> BuildDriveDeltas(
        IReadOnlyList<SmartAuditDriveSnapshot> before,
        IReadOnlyList<SmartAuditDriveSnapshot> after)
    {
        var afterMap = after.ToDictionary(d => d.Letter);
        var deltas = new List<SmartAuditDriveDelta>();

        foreach (var b in before)
        {
            if (!afterMap.TryGetValue(b.Letter, out var a))
                continue;

            double beforeGb = b.FreeBytes / BytesPerGb;
            double afterGb = a.FreeBytes / BytesPerGb;
            double growthPct = b.FreeBytes > 0
                ? (a.FreeBytes - b.FreeBytes) * 100.0 / b.FreeBytes
                : 0;

            deltas.Add(new SmartAuditDriveDelta(
                b.Letter,
                Math.Round(beforeGb, 2),
                Math.Round(afterGb, 2),
                Math.Round(growthPct, 1),
                Math.Round(b.UsedPercent, 1),
                Math.Round(a.UsedPercent, 1),
                b.IsSsd));
        }

        return deltas;
    }

    internal static Dictionary<string, string> BuildSoftEnvMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                map[key] = value;
        }

        foreach (System.Collections.DictionaryEntry de in Environment.GetEnvironmentVariables(EnvironmentVariableTarget.Machine))
            if (de.Key is string k && de.Value is string v) Add(k, v);

        foreach (System.Collections.DictionaryEntry de in Environment.GetEnvironmentVariables(EnvironmentVariableTarget.User))
            if (de.Key is string k && de.Value is string v) Add(k, v);

        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Add("SystemRoot", win);
        Add("windir", win);
        Add("SystemDrive", Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\'));
        Add("ProgramFiles", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add("ProgramW6432", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add("ProgramFiles(x86)", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add("CommonProgramFiles", Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles));
        Add("CommonProgramFiles(x86)", Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86));
        Add("ProgramData", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        Add("USERPROFILE", CleanupPaths.Profile);
        Add("LOCALAPPDATA", Path.Combine(CleanupPaths.Profile, "AppData", "Local"));
        Add("APPDATA", Path.Combine(CleanupPaths.Profile, "AppData", "Roaming"));

        return map;
    }

    internal static string ExpandEnvSoft(string input, IReadOnlyDictionary<string, string> env) =>
        Regex.Replace(input, @"%([^%]+)%", m =>
            env.TryGetValue(m.Groups[1].Value, out string? val) && !string.IsNullOrEmpty(val)
                ? val
                : m.Value);

    internal static string ExtractArguments(string? rawCommand, string resolvedExe)
    {
        if (string.IsNullOrWhiteSpace(rawCommand)) return "";
        string trimmed = rawCommand.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1 && endQuote + 1 < trimmed.Length)
                return trimmed[(endQuote + 1)..].Trim();
            return "";
        }

        if (trimmed.StartsWith(resolvedExe, StringComparison.OrdinalIgnoreCase) && trimmed.Length > resolvedExe.Length)
            return trimmed[resolvedExe.Length..].Trim();

        int idx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (idx > 0 && idx + 4 < trimmed.Length)
            return trimmed[(idx + 4)..].Trim();

        return "";
    }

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

    private static void ScanDriverLeftovers(SmartAuditReport report, CancellationToken ct)
    {
        DriverAuditReport drvReport;
        try
        {
            drvReport = DriverAudit.Scan(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (драйверы): " + ex.Message);
            return;
        }

        report.DriverAudit = drvReport;
        bool isAdmin = drvReport.IsAdmin;
        bool wmiOk = drvReport.ActiveQuerySucceeded;

        foreach (var f in drvReport.Findings)
        {
            bool isProtected = f.IsProtected || f.Kind == DriverFindingKind.ActiveProtected;
            bool isRemovableStorePkg = f.Kind is DriverFindingKind.OldInactive or DriverFindingKind.InactiveAltGpuVersion;
            bool blockedByWmi = isRemovableStorePkg && !wmiOk;
            bool requiresAdmin = !isProtected && !isAdmin;

            string verText = !string.IsNullOrEmpty(f.MarketingVersion) && !string.IsNullOrEmpty(f.Version) && f.MarketingVersion != f.Version
                ? $"{f.MarketingVersion} ({f.Version})"
                : (!string.IsNullOrEmpty(f.MarketingVersion) ? f.MarketingVersion : f.Version);

            var descParts = new List<string>();
            if (!string.IsNullOrEmpty(f.OemInf)) descParts.Add(f.OemInf);
            if (!string.IsNullOrEmpty(verText)) descParts.Add($"версия {verText}");
            if (!string.IsNullOrEmpty(f.Date)) descParts.Add($"от {f.Date}");
            string description = descParts.Count > 0
                ? string.Join(" · ", descParts)
                : (f.Note ?? "");

            if (!string.IsNullOrEmpty(f.Note) && descParts.Count > 0)
                description += "\n" + f.Note;

            var detailLines = new List<string>();
            if (!string.IsNullOrEmpty(f.OemInf)) detailLines.Add($"Пакет: {f.OemInf}");
            if (!string.IsNullOrEmpty(f.OriginalInfName)) detailLines.Add($"Исходный INF: {f.OriginalInfName}");
            if (!string.IsNullOrEmpty(verText)) detailLines.Add($"Версия: {verText}");
            if (!string.IsNullOrEmpty(f.Date)) detailLines.Add($"Дата: {f.Date}");
            if (!string.IsNullOrEmpty(f.RepositoryPath)) detailLines.Add($"Путь: {f.RepositoryPath}");
            if (!string.IsNullOrEmpty(f.Note)) detailLines.Add(f.Note);

            SmartAuditRisk risk = f.Kind switch
            {
                DriverFindingKind.ActiveProtected => SmartAuditRisk.Low,
                DriverFindingKind.InstallerLeftover => SmartAuditRisk.Low,
                DriverFindingKind.OrphanFolder => SmartAuditRisk.Low,
                DriverFindingKind.InactiveAltGpuVersion => SmartAuditRisk.Medium,
                DriverFindingKind.OldInactive => f.IsSuperseded ? SmartAuditRisk.Low : SmartAuditRisk.Medium,
                _ => SmartAuditRisk.Medium
            };

            // Safe defaults: never pre-select protected packages, newer/alt GPU versions, or non-superseded standalone packages.
            bool preSelect = !isProtected
                && !requiresAdmin
                && !blockedByWmi
                && (f.Kind == DriverFindingKind.OrphanFolder
                    || f.Kind == DriverFindingKind.InstallerLeftover
                    || (f.Kind == DriverFindingKind.OldInactive && f.IsSuperseded));

            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.DriverLeftovers,
                Risk = risk,
                Title = f.DisplayName,
                Description = description,
                Detail = string.Join("\n", detailLines),
                Bytes = f.Bytes,
                RequiresAdmin = requiresAdmin || blockedByWmi,
                IsSelected = preSelect,
                SourcePath = f.RepositoryPath,
                DriverKind = f.Kind,
                DriverInf = f.OemInf,
                DriverVersion = verText,
                DriverDate = f.Date,
                IsProtected = isProtected,
                IsNewerThanActiveGpu = f.IsNewerThanActiveGpu
            });
        }
    }

    private static void ApplyDriverLeftoverItem(SmartAuditItem item, SmartAuditApplyResult result)
    {
        if (item.IsProtected || item.DriverKind == DriverFindingKind.ActiveProtected)
        {
            result.FailedCount++;
            result.Messages.Add($"Пропущен защищённый активный драйвер: {item.Title}");
            return;
        }

        if (!DriverAudit.IsCurrentProcessAdmin())
        {
            result.FailedCount++;
            result.Messages.Add($"Нужны права администратора для удаления: {item.Title}");
            return;
        }

        (bool Ok, string Message) outcome = item.DriverKind switch
        {
            DriverFindingKind.OldInactive or DriverFindingKind.InactiveAltGpuVersion
                => DriverAudit.DeleteDriverPackage(item.DriverInf),
            DriverFindingKind.OrphanFolder
                => DriverAudit.DeleteOrphanFolder(item.SourcePath),
            DriverFindingKind.InstallerLeftover
                => DriverAudit.DeleteInstallerLeftover(item.SourcePath),
            _ => (false, $"Неизвестный тип элемента драйвера: {item.Title}")
        };

        if (outcome.Ok)
        {
            result.AppliedCount++;
            result.BytesFreedTotal += item.Bytes;
            char driveLetter = !string.IsNullOrWhiteSpace(item.SourcePath) && item.SourcePath.Length >= 2 && item.SourcePath[1] == ':'
                ? char.ToUpperInvariant(item.SourcePath[0])
                : 'C';
            result.TouchedDrives.Add(driveLetter);
            result.Messages.Add(outcome.Message);
        }
        else
        {
            result.FailedCount++;
            result.Messages.Add(outcome.Message);
        }
    }
}
