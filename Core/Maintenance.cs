// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Merno.Core;

// ===================================================== ОЧИСТКА
public class CleanTarget
{
    public string Id = "", Name = "", Hint = "";
    public string[] Paths = Array.Empty<string>();
    public string Filter = "*";
    public bool Default, Recycle, Dism, StopWU, Leftovers;
    public long Size = -2; // -2 — не считали
    /// <summary>Временные папки: не трогаем свежие (моложе 2 часов) и занятые файлы — ими пользуются запущенные программы.
    /// Иначе Merno показывал бы «можно освободить 2 ГБ», а удалить эти файлы было бы нельзя (запись экрана, установщик…).</summary>
    public bool SkipBusy;
    public int MinAgeHours;
    /// <summary>Сколько найдено штук (для остатков программ: записи + папки). Нужен, когда места они почти не занимают.</summary>
    public int Count;
    /// <summary>Требуются ли права администратора (корзина, кэш браузеров и приложений принадлежат текущему пользователю).</summary>
    public bool NeedsAdmin => Id is not ("recycle" or "browser_cache" or "app_cache");
}

public static class Cleaner
{
    public static List<CleanTarget> Targets() => Targets(CleanupPaths.Profile,
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));

    internal static List<CleanTarget> Targets(string profile, string windows, string programData)
    {
        string E(string template) => CleanupPaths.Expand(template, profile, windows, programData);
        return new()
        {
            new() { Id="tmp", Name="Временные файлы", Default=true, SkipBusy=true,
                    Paths=new[]{ E(@"%TEMP%"), E(@"%SystemRoot%\Temp") },
                    Hint="Временные файлы программ и Windows. Занятые и свежие файлы не трогаются." },
            new() { Id="wu_cache", Name="Кэш обновлений Windows", Default=true, StopWU=true,
                    Paths=new[]{
                        E(@"%SystemRoot%\SoftwareDistribution\Download"),
                        E(@"%SystemRoot%\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"),
                        E(@"%SystemRoot%\SoftwareDistribution\DeliveryOptimization")
                    },
                    Hint="Ранее скачанные файлы обновлений. При необходимости Windows загрузит их снова. При активной установке обновлений пропускается." },
            new() { Id="recycle", Name="Корзина (удаляется навсегда)", Default=false, Recycle=true,
                    Hint="Файлы, которые ты уже удалил. Восстановить после очистки нельзя." },
            new() { Id="browser_cache", Name="Кэш браузеров", Default=false, SkipBusy=true,
                    Paths=CleanupPaths.BrowserCachePaths(profile, windows, programData),
                    Hint="Кэш картинок и скриптов Chrome, Edge, Brave, Opera и Vivaldi (включая каналы Beta, Dev, Canary и Nightly), а также скачанные установщики обновлений EdgeUpdate. Вкладки, пароли и входы на сайты не трогаются." },
            new() { Id="app_cache", Name="Кэш Discord и Steam", Default=false, SkipBusy=true,
                    Paths=new[]{
                        E(@"%APPDATA%\discord\Cache\Cache_Data"),
                        E(@"%APPDATA%\discord\Code Cache"),
                        E(@"%APPDATA%\discord\GPUCache"),
                        E(@"%LOCALAPPDATA%\Steam\htmlcache\Cache\Cache_Data"),
                        E(@"%LOCALAPPDATA%\Steam\htmlcache\Code Cache"),
                        E(@"%LOCALAPPDATA%\Steam\htmlcache\GPUCache")
                    },
                    Hint="Кэш картинок и страниц внутри Discord и Steam. Вход в аккаунты, игры и настройки сохраняются." },
            new() { Id="leftovers", Name="Остатки удалённых программ", Default=false, Leftovers=true,
                    Hint="Могут содержать настройки и сохранения. Удалённые папки нельзя вернуть через откат." },
            new() { Id="dumps_logs", Name="Отчёты о сбоях и старые журналы (>7 дней)", Default=false, MinAgeHours=168,
                    Paths=new[]{
                        E(@"%LOCALAPPDATA%\CrashDumps"),
                        E(@"%ProgramData%\Microsoft\Windows\WER\ReportArchive"),
                        E(@"%ProgramData%\Microsoft\Windows\WER\ReportQueue"),
                        E(@"%SystemRoot%\Minidump"),
                        E(@"%SystemRoot%\LiveKernelReports"),
                        E(@"%SystemRoot%\Logs\CBS"),
                        E(@"%SystemRoot%\Panther")
                    },
                    Hint="Отчёты о сбоях и системные журналы старше 7 дней. Могут понадобиться для диагностики." },
        };
    }

    /// <summary>Standalone DISM WinSxS component cleanup (invoked intentionally from Disk Maintenance, not checkboxes).</summary>
    public static void CleanWinSxS(Action<string>? onProgress = null)
    {
        using var operation = SystemOperation.TryEnter();
        if (operation == null)
        {
            Log.Skip("Очистка WinSxS пропущена: сейчас идёт установка обновлений или драйверов.");
            throw new InvalidOperationException("Очистка WinSxS пропущена. Дождитесь завершения обновлений Windows.");
        }
        var why = WuBusyReason();
        if (why != null)
        {
            Log.Skip($"Очистка WinSxS пропущена: {why}.");
            throw new InvalidOperationException("Очистка WinSxS пропущена. Дождитесь завершения обновлений Windows.");
        }
        onProgress?.Invoke("Глубокая очистка обновлений Windows… Обычно занимает 5–30 минут");
        Log.Head("Глубокая очистка обновлений Windows (DISM WinSxS)");
        var (code, output) = RunWinSxS();
        if (WinSxSError(code, output) is { } error) throw new IOException(error);
        Log.Ok("Глубокая очистка обновлений Windows (DISM) завершена.");
    }

    private static (int Code, string Output) RunWinSxS() =>
        Sh.Run(Sh.Sys32("dism.exe"), "/Online /Cleanup-Image /StartComponentCleanup /Quiet", 1_800_000);

    internal static string? WinSxSError(int code, string output) =>
        code == 0 ? null : code == -1 && output == Sh.TimedOut
            ? "Очистка WinSxS может ещё выполняться. Время ожидания DISM истекло. Не выключайте компьютер и не запускайте очистку повторно до завершения DISM."
            : $"Не удалось очистить WinSxS. Код DISM: {code}.";

    [StructLayout(LayoutKind.Sequential)]
    struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

    internal static bool Safe(string path, IEnumerable<string> allowedRoots) =>
        CleanupPaths.ApprovedRoot(path, allowedRoots) != null;

    // По ID заново берём неизменённую политику. Путь/маска/флаги из строки интерфейса не дают расширить очистку.
    internal static CleanTarget? CanonicalTarget(CleanTarget? requested, IEnumerable<CleanTarget> catalog) =>
        requested == null ? null : catalog.FirstOrDefault(t => t.Id == requested.Id);

    [StructLayout(LayoutKind.Sequential)]
    struct SERVICE_STATUS
    {
        public uint dwServiceType, dwCurrentState, dwControlsAccepted, dwWin32ExitCode, dwServiceSpecificExitCode, dwCheckPoint, dwWaitHint;
    }

    const uint SC_MANAGER_CONNECT = 0x0001;
    const uint SERVICE_QUERY_STATUS = 0x0004;
    internal const uint ServiceStopped = 1;
    internal const uint ServiceStartPending = 2;
    internal const uint ServiceStopPending = 3;
    internal const uint ServiceRunningState = 4;
    internal const int ErrorServiceAlreadyRunning = 1056;
    internal const int ErrorServiceNotActive = 1062;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint dwAccess);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool CloseServiceHandle(IntPtr hSCObject);

    // ---- состояние служб через Win32 SCM (без запуска sc.exe) ----
    // Неизвестное состояние не означает, что служба остановлена.
    internal static bool? PollServiceState(Func<uint?> queryState, bool? expectedRunning,
        int timeoutMs, int steadyGraceMs, Action<int> sleep, Func<long> nowMs)
    {
        long start = nowMs();
        int graceLimit = Math.Min(steadyGraceMs, timeoutMs);
        bool sawExpectedPending = false;
        while (queryState() is uint state)
        {
            if (state == ServiceRunningState)
            {
                if (expectedRunning != false || sawExpectedPending || nowMs() - start >= graceLimit)
                    return true;
            }
            else if (state == ServiceStopped)
            {
                if (expectedRunning != true || sawExpectedPending || nowMs() - start >= graceLimit)
                    return false;
            }
            else if (state is ServiceStartPending or ServiceStopPending)
            {
                if ((expectedRunning == true && state == ServiceStartPending) ||
                    (expectedRunning == false && state == ServiceStopPending))
                    sawExpectedPending = true;
                if (nowMs() - start >= timeoutMs) return null;
            }
            else
            {
                return null;
            }
            sleep(200);
        }
        return null;
    }

    static bool? QueryServiceRunning(string svc, bool? expectedRunning)
    {
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return null;
        IntPtr hSvc = IntPtr.Zero;
        try
        {
            hSvc = OpenServiceW(scm, svc, SERVICE_QUERY_STATUS);
            if (hSvc == IntPtr.Zero) return null;
            return PollServiceState(
                () => QueryServiceStatus(hSvc, out var status) ? status.dwCurrentState : (uint?)null,
                expectedRunning,
                timeoutMs: 30_000,
                steadyGraceMs: 5_000,
                Thread.Sleep,
                () => Environment.TickCount64);
        }
        finally
        {
            if (hSvc != IntPtr.Zero) CloseServiceHandle(hSvc);
            CloseServiceHandle(scm);
        }
    }

    static bool? ServiceRunning(string svc) => QueryServiceRunning(svc, expectedRunning: null);

    static bool? WaitForServiceState(string svc, bool expectedRunning) => QueryServiceRunning(svc, expectedRunning);

    /// <summary>Merno сам ставит обновления Windows или драйверы в фоне — кэш обновлений трогать нельзя
    /// (TrustedInstaller на этапе скачивания ещё не запущен, поэтому одной проверки службы мало).</summary>
    public static volatile bool UpdatesInstalling;

    /// <summary>Почему сейчас нельзя чистить кэш обновлений (null — можно). Текст продолжает «пропущено: …».</summary>
    static string? WuBusyReason()
    {
        if (UpdatesInstalling || SystemOperation.InstallerFinishing) return "сейчас устанавливаются обновления, повтори очистку позже";
        if (Reg.KeyExists("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
            return "сначала перезагрузи компьютер";
        var installer = ServiceRunning("TrustedInstaller");
        if (installer == null) return "не удалось проверить состояние службы установки обновлений";
        if (installer.Value)
            return "Windows сейчас устанавливает обновления, повтори позже";
        return null;
    }

    /// <summary>Файл занят или только что менялся — им пользуется запущенная программа, удалять нельзя.</summary>
    internal static bool Busy(FileInfo f, CleanTarget target, DateTime utcNow, bool checkLock = true)
    {
        try
        {
            if (f.LastWriteTimeUtc > utcNow.AddHours(-Math.Max(target.MinAgeHours, target.SkipBusy ? 2 : 0))) return true;
            if (!checkLock || !target.SkipBusy) return false;
            if (f.Length < 1L << 20) return false;   // маленькие не проверяем — быстрее
            using var s = f.Open(FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch { return true; }
    }

    internal static IEnumerable<FileInfo> Files(string dir, CleanTarget target, IEnumerable<string> allowedRoots,
        bool checkLock = true, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!Safe(dir, allowedRoots)) yield break;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, MatchType = MatchType.Simple };
        IEnumerator<FileInfo> it;
        try { it = new DirectoryInfo(dir).EnumerateFiles(target.Filter, opts).GetEnumerator(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Skip($"Очистка ({target.Id}): папка недоступна ({ex.GetType().Name}).");
            yield break;
        }
        DateTime utcNow = DateTime.UtcNow;
        using (it)
        {
            while (true)
            {
                // перебор может упасть на середине (папку удалили, диск занят) — тогда просто заканчиваем, а не роняем очистку
                FileInfo fi;
                ct.ThrowIfCancellationRequested();
                try { if (!it.MoveNext()) break; fi = it.Current; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Skip($"Очистка ({target.Id}): обход папки прерван ({ex.GetType().Name}).");
                    break;
                }
                if (!Busy(fi, target, utcNow, checkLock)) yield return fi;
            }
        }
    }

    // Both measurement and preview use canonical targets, without opening files for exclusive access.
    internal static IEnumerable<(string Path, long Bytes)> MeasureFiles(CleanTarget canonical, CancellationToken ct)
    {
        int skipped = 0;
        foreach (var dir in canonical.Paths)
        foreach (var fi in Files(dir, canonical, canonical.Paths, checkLock: false, ct: ct))
        {
            long length;
            try { length = Math.Max(0, fi.Length); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
                continue;
            }
            yield return (fi.FullName, length);
        }
        if (skipped > 0) Log.Skip($"Очистка ({canonical.Id}): недоступных файлов — {skipped}.");
    }

    public static long Measure(CleanTarget t, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var requested = t;
        var catalog = Targets();
        var canonical = CanonicalTarget(t, catalog);
        if (canonical == null) return 0;
        t = canonical;
        if (t.Dism) return -1;
        if (t.Leftovers)
        {
            ct.ThrowIfCancellationRequested();
            long s = Leftovers.Measure(out var n);
            ct.ThrowIfCancellationRequested();
            requested.Count = n;
            return s;
        }
        if (t.Recycle)
        {
            ct.ThrowIfCancellationRequested();
            var estimate = MeasureRecycleBinEstimate();
            ct.ThrowIfCancellationRequested();
            return estimate.MeasurementUnavailable ? -1 : estimate.TotalBytes ?? 0;
        }
        long total = 0;
        foreach (var (_, bytes) in MeasureFiles(t, ct))
            total += bytes;
        return total;
    }

    public sealed record RecycleBinVolumeEstimate(
        string VolumeRoot,
        long? Bytes,
        long? ItemCount,
        bool Available);

    public sealed record RecycleBinEstimate(
        IReadOnlyList<RecycleBinVolumeEstimate> Volumes,
        long? TotalBytes,
        int AvailableVolumeCount,
        int UnavailableVolumeCount)
    {
        public bool AnyUnavailable => UnavailableVolumeCount > 0;
        public bool MeasurementUnavailable => AvailableVolumeCount == 0;
    }

    public sealed record RecycleBinVolumeFreed(
        string VolumeRoot,
        long? FreedBytes,
        bool Available);

    public sealed record RecycleBinCleanAccounting(
        IReadOnlyList<RecycleBinVolumeFreed> Volumes,
        long? TotalFreedBytes,
        bool MeasurementUnavailable,
        bool PartiallyUnavailable);

    internal static IReadOnlyList<string> EnumerateFixedReadyVolumeRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    string? root = NormalizeDriveRoot(d.Name);
                    if (!string.IsNullOrEmpty(root)) roots.Add(root);
                }
                catch { }
            }
        }
        catch { }

        var sorted = roots.ToArray();
        Array.Sort(sorted, StringComparer.OrdinalIgnoreCase);
        return sorted;
    }

    internal static (bool Ok, long Bytes, long Items) TryQueryRecycleBinDetails(string? driveRoot)
    {
        try
        {
            string? root = NormalizeDriveRoot(driveRoot);
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(root, ref info) != 0)
                return (false, 0, 0);
            return (true, Math.Max(0, info.i64Size), Math.Max(0, info.i64NumItems));
        }
        catch
        {
            return (false, 0, 0);
        }
    }

    internal static long? TryQueryRecycleBinSize(string? driveRoot)
    {
        var (ok, bytes, _) = TryQueryRecycleBinDetails(driveRoot);
        return ok ? bytes : null;
    }

    internal static long? TryGetAvailableFreeSpace(string? driveRoot)
    {
        try
        {
            string? root = NormalizeDriveRoot(driveRoot);
            if (string.IsNullOrEmpty(root)) return null;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Measures Recycle Bin separately per fixed volume and aggregates total cross-volume estimate.</summary>
    public static RecycleBinEstimate MeasureRecycleBinEstimate() =>
        MeasureRecycleBinEstimateCore(EnumerateFixedReadyVolumeRoots, TryQueryRecycleBinDetails);

    internal static RecycleBinEstimate MeasureRecycleBinEstimateCore(
        Func<IReadOnlyList<string>> enumerateVolumes,
        Func<string, (bool Ok, long Bytes, long Items)> queryVolumeRecycleBin)
    {
        ArgumentNullException.ThrowIfNull(enumerateVolumes);
        ArgumentNullException.ThrowIfNull(queryVolumeRecycleBin);

        IReadOnlyList<string> rawRoots;
        try { rawRoots = enumerateVolumes() ?? Array.Empty<string>(); }
        catch { rawRoots = Array.Empty<string>(); }

        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in rawRoots)
        {
            string? root = NormalizeDriveRoot(raw);
            if (!string.IsNullOrEmpty(root)) normalized.Add(root);
        }

        var sortedRoots = normalized.ToArray();
        Array.Sort(sortedRoots, StringComparer.OrdinalIgnoreCase);

        if (sortedRoots.Length == 0)
            return new RecycleBinEstimate(Array.Empty<RecycleBinVolumeEstimate>(), null, 0, 0);

        var volumes = new List<RecycleBinVolumeEstimate>(sortedRoots.Length);
        long total = 0;
        int available = 0;
        int unavailable = 0;

        foreach (var root in sortedRoots)
        {
            (bool ok, long bytes, long items) res;
            try { res = queryVolumeRecycleBin(root); }
            catch { res = (false, 0, 0); }

            if (res.ok)
            {
                long safeBytes = Math.Max(0, res.bytes);
                long safeItems = Math.Max(0, res.items);
                volumes.Add(new RecycleBinVolumeEstimate(root, safeBytes, safeItems, Available: true));
                total += safeBytes;
                available++;
            }
            else
            {
                volumes.Add(new RecycleBinVolumeEstimate(root, null, null, Available: false));
                unavailable++;
            }
        }

        return new RecycleBinEstimate(
            Volumes: volumes,
            TotalBytes: available == 0 ? null : total,
            AvailableVolumeCount: available,
            UnavailableVolumeCount: unavailable);
    }

    internal static RecycleBinCleanAccounting ComputeRecycleBinFreed(
        IReadOnlyList<string> volumeRoots,
        IReadOnlyDictionary<string, long?> beforeRecycleBytes,
        IReadOnlyDictionary<string, long?> afterRecycleBytes,
        IReadOnlyDictionary<string, long?> beforeFreeBytes,
        IReadOnlyDictionary<string, long?> afterFreeBytes)
    {
        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (volumeRoots != null)
        {
            foreach (var raw in volumeRoots)
            {
                string? root = NormalizeDriveRoot(raw);
                if (!string.IsNullOrEmpty(root)) normalized.Add(root);
            }
        }

        var sorted = normalized.ToArray();
        Array.Sort(sorted, StringComparer.OrdinalIgnoreCase);
        if (sorted.Length == 0)
            return new RecycleBinCleanAccounting(Array.Empty<RecycleBinVolumeFreed>(), null, MeasurementUnavailable: true, PartiallyUnavailable: false);

        var perVolume = new List<RecycleBinVolumeFreed>(sorted.Length);
        long totalFreed = 0;
        int available = 0;
        int unavailable = 0;

        foreach (var root in sorted)
        {
            long? beforeRb = beforeRecycleBytes.TryGetValue(root, out var bRb) ? bRb : null;
            long? afterRb = afterRecycleBytes.TryGetValue(root, out var aRb) ? aRb : null;
            long? beforeFree = beforeFreeBytes.TryGetValue(root, out var bFr) ? bFr : null;
            long? afterFree = afterFreeBytes.TryGetValue(root, out var aFr) ? aFr : null;

            bool hasRb = beforeRb.HasValue && afterRb.HasValue;
            bool hasFree = beforeFree.HasValue && afterFree.HasValue;

            if (!hasRb && !hasFree)
            {
                perVolume.Add(new RecycleBinVolumeFreed(root, null, Available: false));
                unavailable++;
                continue;
            }

            long freed;
            if (hasRb && hasFree)
            {
                long rbDelta = Math.Max(0, beforeRb!.Value - afterRb!.Value);
                long freeDelta = Math.Max(0, afterFree!.Value - beforeFree!.Value);
                freed = (beforeRb.Value == 0 && afterRb.Value == 0)
                    ? 0
                    : (freeDelta > 0 ? freeDelta : rbDelta);
            }
            else if (hasFree)
            {
                freed = Math.Max(0, afterFree!.Value - beforeFree!.Value);
            }
            else
            {
                freed = Math.Max(0, beforeRb!.Value - afterRb!.Value);
            }

            perVolume.Add(new RecycleBinVolumeFreed(root, freed, Available: true));
            totalFreed += freed;
            available++;
        }

        bool measurementUnavailable = available == 0;
        bool partiallyUnavailable = available > 0 && unavailable > 0;
        return new RecycleBinCleanAccounting(
            Volumes: perVolume,
            TotalFreedBytes: measurementUnavailable ? null : totalFreed,
            MeasurementUnavailable: measurementUnavailable,
            PartiallyUnavailable: partiallyUnavailable);
    }

    internal static CleanOutcome CleanRecycleBinCore(
        string targetName,
        Func<IReadOnlyList<string>> enumerateVolumes,
        Func<string, long?> queryRecycleBin,
        Func<string, long?> queryFreeSpace,
        Func<(bool Ok, string? Error)> emptyRecycleBin,
        Action<string>? logOk = null,
        Action<string>? logWarn = null)
    {
        IReadOnlyList<string> volumes;
        try { volumes = enumerateVolumes() ?? Array.Empty<string>(); }
        catch { volumes = Array.Empty<string>(); }

        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in volumes)
        {
            string? root = NormalizeDriveRoot(raw);
            if (!string.IsNullOrEmpty(root)) normalized.Add(root);
        }
        var sortedVolumes = normalized.ToArray();
        Array.Sort(sortedVolumes, StringComparer.OrdinalIgnoreCase);

        var beforeRb = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);
        var beforeFree = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in sortedVolumes)
        {
            try { beforeRb[root] = queryRecycleBin(root); } catch { beforeRb[root] = null; }
            try { beforeFree[root] = queryFreeSpace(root); } catch { beforeFree[root] = null; }
        }

        var (rbOk, rbErr) = emptyRecycleBin();

        var afterRb = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);
        var afterFree = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in sortedVolumes)
        {
            try { afterRb[root] = queryRecycleBin(root); } catch { afterRb[root] = null; }
            try { afterFree[root] = queryFreeSpace(root); } catch { afterFree[root] = null; }
        }

        var accounting = ComputeRecycleBinFreed(sortedVolumes, beforeRb, afterRb, beforeFree, afterFree);

        if (!rbOk)
        {
            string errMsg = string.IsNullOrWhiteSpace(rbErr)
                ? "Не удалось очистить корзину. Возможно, часть файлов занята."
                : rbErr;
            (logWarn ?? Log.Warn)($"{targetName}: {errMsg}");
            return new CleanOutcome(
                accounting.TotalFreedBytes ?? 0,
                Skipped: false,
                Failed: true,
                Message: errMsg,
                FreedUnavailable: accounting.MeasurementUnavailable || accounting.PartiallyUnavailable);
        }

        if (accounting.MeasurementUnavailable)
        {
            const string msg = "Корзина очищена, но измерить освобождённое место по томам не удалось.";
            (logWarn ?? Log.Warn)($"{targetName}: {msg}");
            return new CleanOutcome(0, Skipped: false, Failed: false, Message: msg, FreedUnavailable: true);
        }

        long totalFreed = accounting.TotalFreedBytes ?? 0;
        if (accounting.PartiallyUnavailable)
        {
            var missing = accounting.Volumes
                .Where(v => !v.Available)
                .Select(v => v.VolumeRoot.TrimEnd('\\'))
                .ToList();
            string msg = $"Часть томов не удалось измерить ({string.Join(", ", missing)}).";
            (logOk ?? Log.Ok)($"{targetName}: освобождено {Sh.Size(totalFreed)} ({msg})");
            return new CleanOutcome(totalFreed, Skipped: false, Failed: false, Message: msg, FreedUnavailable: true);
        }

        var volDetails = accounting.Volumes
            .Where(v => v.Available && v.FreedBytes > 0)
            .Select(v => $"{v.VolumeRoot.TrimEnd('\\')} {Sh.Size(v.FreedBytes!.Value)}")
            .ToList();
        string suffix = volDetails.Count > 0 ? $" ({string.Join(", ", volDetails)})" : "";
        (logOk ?? Log.Ok)($"{targetName}: освобождено {Sh.Size(totalFreed)}{suffix}");
        return new CleanOutcome(totalFreed, Skipped: false, Failed: false, Message: null, FreedUnavailable: false);
    }

    /// <summary>Размер корзины на указанном диске (или по всем дискам, если <paramref name="driveRoot"/> не задан).</summary>
    public static long MeasureRecycleBin(string? driveRoot = null)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            var estimate = MeasureRecycleBinEstimate();
            if (!estimate.MeasurementUnavailable)
                return estimate.TotalBytes ?? 0;
        }
        var (ok, bytes, _) = TryQueryRecycleBinDetails(driveRoot);
        return ok ? bytes : 0;
    }

    internal static void CleanFiles(CleanTarget target, IReadOnlyCollection<string> allowedRoots)
    {
        foreach (var path in target.Paths)
        {
            string? root = CleanupPaths.ApprovedRoot(path, allowedRoots);
            if (root == null) continue;
            // Files(..., checkLock: true) уже отфильтровал свежие и занятые файлы, а SafeFs.DeleteUnder безопасно пропустит занятые.
            foreach (var file in Files(path, target, allowedRoots, checkLock: true))
                SafeFs.DeleteUnder(file.FullName, root);
            // Не повторяем удаление всего дерева: там могли остаться свежие/занятые или новые файлы.
            if (target.Filter == "*") SafeFs.PruneEmpty(path, root);
        }
    }

    static long FreeSpace() => new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!).AvailableFreeSpace;

    public readonly record struct CleanOutcome(
        long Freed,
        bool Skipped,
        bool Failed,
        string? Message,
        bool FreedUnavailable = false);

    static (bool Ok, string? Error) EmptyRecycleBinSta()
    {
        var (ok, err, _) = EmptyRecycleBinCore(null, TimeSpan.FromSeconds(20), CancellationToken.None, allowFallback: false);
        return (ok, err);
    }

    /// <summary>
    /// Очищает корзину на указанном диске (или на всех дисках, если <paramref name="driveRoot"/> не задан).
    /// При зависании или сбое <c>SHEmptyRecycleBin</c> для локального фиксированного диска выполняет
    /// резервную очистку каталога <c>$Recycle.Bin\&lt;SID&gt;</c> текущего пользователя через <c>cmd /c rd /s /q</c>.
    /// </summary>
    public static (bool Ok, string? Error, bool UsedFallback) EmptyRecycleBin(
        string? driveRoot,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
        => EmptyRecycleBinCore(driveRoot, timeout ?? TimeSpan.FromSeconds(20), ct, allowFallback: true);

    static string? NormalizeDriveRoot(string? driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot)) return null;
        string s = driveRoot.Trim();
        if (s.Length == 1 && char.IsLetter(s[0])) return char.ToUpperInvariant(s[0]) + ":\\";
        if (s.Length == 2 && char.IsLetter(s[0]) && s[1] == ':') return char.ToUpperInvariant(s[0]) + ":\\";
        return Path.GetPathRoot(s);
    }

    static bool IsValidUserSid(string? sid) =>
        !string.IsNullOrEmpty(sid) &&
        sid.StartsWith("S-1-", StringComparison.Ordinal) &&
        System.Text.RegularExpressions.Regex.IsMatch(sid, @"^S-1-[\d-]+$");

    static (bool Ok, string? Error, bool UsedFallback) EmptyRecycleBinCore(
        string? driveRoot,
        TimeSpan? timeout,
        CancellationToken ct,
        bool allowFallback)
    {
        if (ct.IsCancellationRequested)
            return (false, "Операция отменена.", false);

        string? root = NormalizeDriveRoot(driveRoot);
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(root, ref info) == 0 && info.i64NumItems == 0 && info.i64Size == 0)
                return (true, null, false);
        }
        catch { }

        int hr = 0;
        bool timedOut = false;
        if (timeout == null && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            hr = SHEmptyRecycleBin(IntPtr.Zero, root, 0x7);
        }
        else
        {
            var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            // SHEmptyRecycleBin uses Shell COM objects; running on STA avoids MTA marshaling stalls.
            var thread = new Thread(() =>
            {
                try { tcs.TrySetResult(SHEmptyRecycleBin(IntPtr.Zero, root, 0x7)); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            })
            {
                IsBackground = true
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            try
            {
                hr = timeout.HasValue
                    ? tcs.Task.WaitAsync(timeout.Value, ct).GetAwaiter().GetResult()
                    : tcs.Task.WaitAsync(ct).GetAwaiter().GetResult();
            }
            catch (TimeoutException)
            {
                timedOut = true;
                Log.Warn($"Корзина ({root ?? "все диски"}): превышено время ожидания SHEmptyRecycleBin ({timeout!.Value.TotalSeconds:0} с).");
            }
            catch (OperationCanceledException)
            {
                return (false, "Операция отменена.", false);
            }
            catch (Exception ex)
            {
                hr = ex.HResult != 0 ? ex.HResult : unchecked((int)0x80004005);
                Log.Warn($"Корзина ({root ?? "все диски"}): ошибка SHEmptyRecycleBin: {ex.Message}");
            }
        }

        // S_OK (0) or E_UNEXPECTED (0x8000FFFF, often returned when Recycle Bin is already empty)
        if (!timedOut && (hr == 0 || hr == unchecked((int)0x8000FFFF)))
            return (true, null, false);

        if (!timedOut)
            Log.Warn($"Корзина ({root ?? "все диски"}): SHEmptyRecycleBin вернул код 0x{hr:X8}");

        if (allowFallback && root != null && !ct.IsCancellationRequested)
        {
            try
            {
                if (!SafeFs.IsLocal(root))
                    return (false, "Диск не является локальным. Резервная очистка корзины пропущена.", false);

                var drive = new DriveInfo(root);
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                    return (false, "Резервная очистка корзины доступна только для фиксированных дисков.", false);

                using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                string? sid = identity.User?.Value;
                if (!IsValidUserSid(sid))
                    return (false, "Не удалось очистить корзину для текущей учётной записи.", false);

                string sidPath = Path.Combine(root, "$Recycle.Bin", sid!);
                if (!SafeFs.IsLocal(sidPath))
                    return (false, "Недопустимый путь корзины пользователя.", false);

                if (!Directory.Exists(sidPath))
                    return (true, null, true);

                var (code, output) = Sh.Run(Sh.Sys32("cmd.exe"), $"/c rd /s /q \"{sidPath}\"", 120_000);
                if (code == 0 || !Directory.Exists(sidPath) || MeasureRecycleBin(root) == 0)
                    return (true, null, true);

                Log.Warn($"Корзина ({root}): резервная очистка завершилась с кодом {code}: {(output ?? "").Trim()}");
                return (false, "Не удалось полностью очистить корзину. Возможно, часть файлов занята.", true);
            }
            catch (Exception ex)
            {
                Log.Warn($"Корзина ({root}): ошибка резервной очистки: {ex.Message}");
                return (false, "Не удалось очистить корзину. Возможно, часть файлов занята.", true);
            }
        }

        return (false, "Не удалось очистить корзину. Возможно, часть файлов занята.", false);
    }

    /// <summary>Название пункта для строки состояния: «временные файлы Windows» (без пояснения в скобках).</summary>
    static string StepName(CleanTarget t)
    {
        var n = t.Name ?? "";
        int b = n.IndexOf(" (", StringComparison.Ordinal);
        if (b > 0) n = n[..b];
        return n.Length > 1 && !(char.IsUpper(n[0]) && char.IsUpper(n[1])) ? char.ToLower(n[0]) + n[1..] : n;
    }

    // Снимок обеих служб делаем до первой команды. Даже при тайм-ауте или исключении
    // служба могла успеть остановиться, поэтому проверяем её и в finally.
    internal static string? CleanUpdateCacheCore(Func<string, bool?> running,
        Func<string, bool, int> change, Action clean, Action<string> warn,
        Func<string, bool, bool?>? waitForState = null)
    {
        string[] services = { "wuauserv", "bits" };
        var restore = new Stack<string>();
        var errors = new List<string>();
        // Обработчик журнала может обращаться к окну. Вызываем его после восстановления служб.
        var diagnostics = new List<string>();
        bool? Read(string service, bool? expectedRunning = null)
        {
            try
            {
                return expectedRunning is bool expected && waitForState != null
                    ? waitForState(service, expected)
                    : running(service);
            }
            catch (Exception ex)
            {
                diagnostics.Add($"Проверка службы {service}: {ex.GetType().Name} (0x{ex.HResult:X8}).");
                return null;
            }
        }

        bool Change(string service, bool start)
        {
            string action = start ? "Запуск" : "Остановка";
            try
            {
                int code = change(service, start);
                bool alreadyInState = start ? code == ErrorServiceAlreadyRunning : code == ErrorServiceNotActive;
                if ((code == 0 || alreadyInState) && Read(service, code == 0 ? start : null) == start)
                    return true;
                diagnostics.Add($"{action} службы {service}: состояние не подтверждено, код sc.exe {code}.");
            }
            catch (Exception ex)
            {
                diagnostics.Add($"{action} службы {service}: {ex.GetType().Name} (0x{ex.HResult:X8}).");
            }
            return false;
        }

        var active = new List<string>();
        foreach (string service in services)
        {
            bool? state = Read(service);
            if (state == null)
            {
                diagnostics.ForEach(warn);
                return $"Не удалось проверить состояние службы {service}. Кэш обновлений не очищен.";
            }
            if (state.Value) active.Add(service);
        }
        try
        {
            foreach (string service in active)
            {
                restore.Push(service);
                if (Change(service, false)) continue;
                errors.Add($"Не удалось остановить службу {service}. Кэш обновлений не очищен.");
                break;
            }
            if (errors.Count == 0)
            {
                // Службу мог повторно запустить другой процесс.
                if (services.Any(service => Read(service) != false))
                    errors.Add("Не удалось подтвердить остановку служб. Кэш обновлений не очищен.");
                else clean();
            }
        }
        catch (Exception ex)
        {
            diagnostics.Add($"Очистка кэша обновлений: {ex.GetType().Name} (0x{ex.HResult:X8}).");
            errors.Add("Не удалось завершить очистку кэша обновлений.");
        }
        finally
        {
            foreach (string service in restore)
                if (Read(service) != true && !Change(service, true))
                    errors.Add($"Не удалось восстановить работу службы {service}. Проверь её состояние.");
        }
        diagnostics.ForEach(warn);
        return errors.Count == 0 ? null : string.Join(" ", errors);
    }

    /// <summary>Очищает пункт. progress получает текущий шаг для строки состояния (вызывается из фонового потока).</summary>
    public static long Clean(CleanTarget t, Action<string>? progress = null) => CleanDetailed(t, progress).Freed;

    /// <summary>Очищает пункт и возвращает структурированный результат (освобождено / пропущено / ошибка).</summary>
    public static CleanOutcome CleanDetailed(CleanTarget t, Action<string>? progress = null)
    {
        var catalog = Targets();
        var ct = CanonicalTarget(t, catalog);
        if (ct == null) return new CleanOutcome(0, false, true, "Неизвестный пункт очистки");
        t = ct;
        // С установкой обновлений Windows и драйверов конфликтуют только файлы обновлений и компоненты Windows.
        // Временные файлы, эскизы и т.п. чистятся и во время установки. Занято: пункт пропускается с явным статусом.
        using var operation = t.StopWU || t.Dism ? SystemOperation.TryEnter() : null;
        if ((t.StopWU || t.Dism) && operation == null)
        {
            const string skipMsg = "Пропущено: идёт установка обновлений или драйверов. Повтори после неё.";
            Log.Skip($"{t.Name}: {skipMsg}");
            return new CleanOutcome(0, true, false, skipMsg);
        }
        void P(string s) { try { progress?.Invoke(s); } catch { } }
        if (t.StopWU)
        {
            var why = WuBusyReason();
            if (why != null)
            {
                string skipMsg = "Пропущено: " + why;
                Log.Skip($"{t.Name}: {skipMsg}");
                return new CleanOutcome(0, true, false, skipMsg);
            }
        }
        if (t.Recycle)
        {
            P("Чищу корзину…");
            return CleanRecycleBinCore(
                t.Name,
                EnumerateFixedReadyVolumeRoots,
                TryQueryRecycleBinSize,
                TryGetAvailableFreeSpace,
                EmptyRecycleBinSta);
        }
        long before = FreeSpace();
        string? err = null;
        if (t.StopWU)
        {
            P("Чищу файлы обновлений…");
            // sc.exe адресует одну службу, без каскадной остановки зависимостей net stop /y.
            err = CleanUpdateCacheCore(ServiceRunning,
                (service, start) => Sh.Run(Sh.Sys32("sc.exe"), $"{(start ? "start" : "stop")} {service}", 60_000).Code,
                () => CleanFiles(t, catalog.SelectMany(c => c.Paths).ToArray()), Log.Warn,
                WaitForServiceState);
        }
        else if (t.Dism)
        {
            P("Удаляю старые копии обновлений Windows. Это может занять 5–30 минут…");
            Log.Skip("  Чищу хранилище компонентов (DISM /StartComponentCleanup)…");
            var (dismCode, output) = RunWinSxS();
            err = WinSxSError(dismCode, output);
        }
        else if (t.Leftovers) { P("Ищу остатки удалённых программ…"); Leftovers.Clean(P); }
        else
        {
            P($"Чищу: {StepName(t)}…");
            CleanFiles(t, catalog.SelectMany(c => c.Paths).ToArray());
        }
        long freed = Math.Max(0, FreeSpace() - before);
        if (err != null)
        {
            Log.Warn($"{t.Name}: {err}");
            return new CleanOutcome(freed, false, true, err);
        }
        Log.Ok($"{t.Name}: освобождено {Sh.Size(freed)}");
        return new CleanOutcome(freed, false, false, null);
    }
}

// ===================================================== АВТОЗАГРУЗКА
public enum StartKind { Registry, Folder, Task, Store }

public class StartupItem
{
    public string Name = "", Command = "", Scope = "", Hive = "", ApprovedPath = "";
    /// <summary>Понятное имя: русское для известных записей, название приложения Store или описание из exe. null — показываем Name.</summary>
    public string? Title;
    public StartKind Kind;
    public string? TaskPath;
    public string? RunKey;     // для записей реестра — путь ключа Run   // для задач планировщика — полный путь задачи; для приложений Store — путь ключа
    public bool Enabled, Protected;
    /// <summary>Можно убрать из автозагрузки совсем (свои записи пользователя).</summary>
    public bool Removable;
    /// <summary>Настоящий файл программы (exe, lnk, dll) — для значка и «Показать в Проводнике». null — файла нет.</summary>
    public string? FilePath;
    /// <summary>Откуда брать значок: файл (exe, ico, png) или «путь,номер». null — рисуем букву.</summary>
    public string? IconPath;
    /// <summary>Кто сделал программу (из свойств exe). null — неизвестно.</summary>
    public string? Company;
}

public static class Startup
{
    static readonly string Protect = @"SecurityHealth|RtkAud|Realtek|igfx|\bIntel(?!li)|NvBackend|\bAMD|Radeon|Synaptics|\bETD|\bElan(?!ce)|Waves|Dolby|Nahimic|MSI_|\bASUS|Armoury|Lenovo|Vanguard|vgtray|FACEIT|BattlEye|EasyAntiCheat|Defender";   // короткие слова — целиком: «AMD» не должно совпадать с «ProgramData»
    // OneDriveSetup в Protect не нужен: это установщик OneDrive при первом входе, а не драйвер и не защита
    const string RunCU = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string AppData = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
    const string Packages = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    /// <summary>Русские названия известных программ: в exe у них английское описание (или файла уже нет). Ключ: имя файла.</summary>
    static readonly Dictionary<string, string> KnownFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SecurityHealthSystray.exe"] = "Значок «Безопасность Windows»",
        ["OneDriveSetup.exe"] = "Установка OneDrive",
        ["MicrosoftEdgeUpdate.exe"] = "Обновление Microsoft Edge",
    };
    /// <summary>Названия приложений Store, если в пакете неудачное или его не прочитать. Ключ: семейство пакета.</summary>
    static readonly Dictionary<string, string> KnownStore = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.GamingApp_8wekyb3d8bbwe"] = "Xbox",                                  // в пакете написано «XBOX»
        ["9426MICRO-STARINTERNATION.MSICenter_kzh8wxbdkxb8p"] = "MSI Center",
    };

    static readonly System.Text.RegularExpressions.Regex UrlInText = new(
        @"\s*[-–—|(]?\s*(?:https?://|www\.)\S+\)?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Описание exe без адреса сайта: «Discord - https://discord.com/» → «Discord».</summary>
    internal static string CleanDescription(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var t = UrlInText.Replace(text, "").Trim(' ', '-', '–', '—', '|', ',', ':');
        // слитное описание («OneDriveLauncher») — словами
        return !t.Contains(' ') && CamelBreak.IsMatch(t) ? NameFromKey(t) ?? t : t;
    }

    static readonly System.Text.RegularExpressions.Regex KeyTail = new(
        @"(?:[\s_-]*\{[0-9A-Fa-f-]{32,36}\}|[\s_-]+[0-9A-Fa-f]{16,}|[\s_-]*S-1-5-[\d-]+)\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly System.Text.RegularExpressions.Regex KeyAuto = new(
        @"[\s_-]*Auto[\s_-]?(?:Run|Launch|Start)(?![a-z])", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly System.Text.RegularExpressions.Regex KeyService = new(
        @"[\s_-]*(?:Task|Startup|Logon)\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly System.Text.RegularExpressions.Regex CamelBreak = new(
        @"(?<=[a-z0-9])(?=[A-Z][a-z])|(?<=[A-Z])(?=[A-Z][a-z])", System.Text.RegularExpressions.RegexOptions.Compiled);   // «v2rayN» не делится

    /// <summary>Марки, которые пишутся слитно: при делении слов склеиваем обратно («|» — место, где поделится).</summary>
    static readonly string[] Brands = { "One|Drive", "One|Note", "Power|Shell", "Ge|Force", "Team|Viewer", "You|Tube", "Whats|App", "Play|Station", "Java|Script" };

    /// <summary>
    /// Понятное имя из названия записи Run или задачи, когда у exe нет описания:
    /// без хеша, GUID и SID в конце, без служебных AutoRun/AutoLaunch/Task/Startup, слитные слова — раздельно.
    /// «GoogleChromeAutoLaunch_27E7…» → «Google Chrome», «OneDrive Reporting Task-S-1-5-21-…» → «OneDrive Reporting».
    /// null — ничего разумного не осталось.
    /// </summary>
    internal static string? NameFromKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        string s = key.Trim();
        for (int i = 0; i < 3; i++)
        {
            string before = s;
            s = KeyTail.Replace(s, "");
            s = KeyAuto.Replace(s, "");
            s = KeyService.Replace(s, "");
            if (s == before) break;
        }
        s = s.Replace('_', ' ').Trim(' ', '-', '.');
        // слитное имя («GoogleChrome», «MSICenter») делим на слова; где пробелы уже есть («OneDrive Reporting») — не трогаем
        if (!s.Contains(' '))
        {
            s = CamelBreak.Replace(s, " ");
            foreach (var brand in Brands) s = s.Replace(brand.Replace("|", " "), brand.Replace("|", ""));   // «One Drive» → «OneDrive»
        }
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s{2,}", " ").Trim();
        return s.Length >= 2 ? s : null;
    }

    /// <summary>Известное русское название записи. Файлу оно даётся, только если тот лежит в папке Windows или Program Files:
    /// строку в HKCU Run может записать любая программа, и чужой exe с тем же именем не должен выглядеть системным.</summary>
    internal static string? KnownTitle(StartupItem it)
    {
        try
        {
            if (it.Kind == StartKind.Store) return it.Command != null && KnownStore.TryGetValue(it.Command, out var s) ? s : null;
            var file = it.FilePath ?? ExeOf(it.Command);   // у OneDriveSetup файла часто уже нет, имя берём из команды
            if (string.IsNullOrWhiteSpace(file) || !Path.IsPathRooted(file) || !KnownFiles.TryGetValue(Path.GetFileName(file), out var t)) return null;
            var full = Path.GetFullPath(file);
            foreach (var f in new[] { Environment.SpecialFolder.System, Environment.SpecialFolder.SystemX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                var root = Environment.GetFolderPath(f);
                if (root.Length > 0 && full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return t;
            }
        }
        catch { }
        return null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int SHLoadIndirectString(string src, StringBuilder buf, int size, IntPtr reserved);

    /// <summary>Индексирует HKCU\...\Repository\Packages один раз за проход Startup.List() по ключу семейства (Name_PublisherId).</summary>
    static Dictionary<string, List<string>> BuildPackageFamilyIndex(RegistryKey? repo)
    {
        var index = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (repo == null) return index;
        try
        {
            foreach (var full in repo.GetSubKeyNames())
            {
                int firstUs = full.IndexOf('_');
                int lastUs = full.LastIndexOf('_');
                if (firstUs <= 0 || lastUs <= firstUs || lastUs + 1 >= full.Length) continue;
                string fam = string.Concat(full.AsSpan(0, firstUs), "_", full.AsSpan(lastUs + 1));
                if (!index.TryGetValue(fam, out var list))
                {
                    list = new List<string>(2);
                    index[fam] = list;
                }
                list.Add(full);
            }
        }
        catch { }
        return index;
    }

    /// <summary>Название приложения Microsoft Store, как в меню «Пуск» и на языке Windows («MSI Center», «Терминал Windows»).
    /// null — не нашли, тогда остаётся имя из пакета.</summary>
    static string? StoreTitle(string family, RegistryKey? repo, Dictionary<string, List<string>> pkgIndex)
    {
        try
        {
            if (repo == null || !pkgIndex.TryGetValue(family, out var matches)) return null;
            int us = family.LastIndexOf('_');
            if (us <= 0) return null;
            string name = family[..us];
            foreach (var full in matches)
            {
                using var k = repo.OpenSubKey(full);
                if (k?.GetValue("PackageRootFolder") is not string dir || !SafeFs.IsLocal(dir) || !Directory.Exists(dir)) continue;   // старая версия пакета, её уже нет
                if (!InProtectedPackageRoot(dir, full, family)) continue;   // HKCU пишет любая программа: ресурсы из папки пользователя не разбираем
                var t = PackageText(full, name, k.GetValue("DisplayName") as string);
                if (t != null) return t;
            }
        }
        catch { }
        return null;
    }

    /// <summary>Папка пакета — ровно та, что создаёт система: Program Files\WindowsApps\&lt;полное имя&gt; или
    /// Windows\SystemApps\&lt;семейство&gt; (там создают папки только система и TrustedInstaller). Иначе не читаем ресурсы
    /// от администратора: ветку Repository в HKCU может подделать обычная программа и подсунуть свой файл ресурсов,
    /// а так подделка может указать только на настоящую защищённую папку этого же пакета.
    /// Остаточный риск: пакет, зарегистрированный из папки пользователя в режиме разработчика, сюда не проходит,
    /// но откуда именно SHLoadIndirectString берёт папку пакета, не проверено.</summary>
    internal static bool InProtectedPackageRoot(string dir, string full, string family)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(full) || string.IsNullOrWhiteSpace(family) ||
                full.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || family.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                full.Contains("..") || family.Contains("..") || !Path.IsPathFullyQualified(dir) || dir.StartsWith(@"\\")) return false;
            var path = Path.GetFullPath(dir).TrimEnd('\\');
            var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            var sys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SystemApps");
            return (apps.Length > 12 && string.Equals(path, Path.Combine(apps, full), StringComparison.OrdinalIgnoreCase)) ||
                   (sys.Length > 11 && string.Equals(path, Path.Combine(sys, family), StringComparison.OrdinalIgnoreCase));
        }
        catch { }
        return false;
    }

    /// <summary>DisplayName пакета: готовый текст или ссылка на строку в его ресурсах («ms-resource:…», «@{пакет?ms-resource:…}»).
    /// Открываем ресурсы только этого же пакета: значение лежит в HKCU, и чужую ссылку (например, «@файл.dll,-1») не читаем.</summary>
    internal static string? PackageText(string full, string name, string? s)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        const string res = "ms-resource:";
        if (s.StartsWith(res, StringComparison.OrdinalIgnoreCase))
        {   // короткая ссылка «ms-resource:AppName» → «@{полное имя?ms-resource://Имя/Resources/AppName}»
            var key = s[res.Length..];
            if (!key.StartsWith("//"))
            {
                if (!key.StartsWith("/")) key = "/" + key;
                if (!key.Contains("resources", StringComparison.OrdinalIgnoreCase)) key = "/Resources" + key;
                key = "//" + name + key;
            }
            s = "@{" + full + "?" + res + key + "}";
        }
        if (s.StartsWith("@"))
        {
            if (!s.StartsWith("@{" + full + "?" + res, StringComparison.OrdinalIgnoreCase) || !s.EndsWith("}")) return null;
            var sb = new StringBuilder(512);
            if (SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) != 0) return null;
            s = sb.ToString().Trim();
        }
        return s.Length >= 2 && !s.StartsWith(res, StringComparison.OrdinalIgnoreCase) ? s : null;
    }

    static bool IsEnabled(string hive, string approvedPath, string name)
    {
        var v = Reg.Get(hive, approvedPath, name) as byte[];
        return v == null || v.Length == 0 || v[0] % 2 == 0;
    }
    static bool IsProtected(string s) => System.Text.RegularExpressions.Regex.IsMatch(s ?? "", Protect, System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Путь к exe из строки запуска: "C:\..\a.exe" --min → C:\..\a.exe</summary>
    public static string? ExeOf(string? cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return null;
        cmd = cmd.Trim();
        string p;
        if (cmd.StartsWith("\"")) { int e = cmd.IndexOf('"', 1); if (e <= 1) return null; p = cmd[1..e]; }
        else
        {
            int i = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            p = i > 0 ? cmd[..(i + 4)] : cmd.Split(' ')[0];
        }
        if (!Path.IsPathFullyQualified(p) && !p.Contains('%'))
            return p.Contains('\\') || p.Contains('/') ? null : p.Trim('"');   // голое имя найдёт Locate
        var expanded = TrustedPaths.ExpandUserText(p).Trim().Trim('"');
        return Path.IsPathFullyQualified(expanded) && SafeFs.IsLocal(expanded) ? Path.GetFullPath(expanded) : null;
    }
    static string? Describe(string cmd)
    {
        try
        {
            var exe = ExeOf(cmd);
            if (exe == null || !SafeFs.IsLocalNoLinks(exe) || !File.Exists(exe)) return null;
            if (Environment.IsPrivilegedProcess && !Helper.IsSystemPath(exe) && !AppSettings.ReadOnly) return Helper.Text(exe);   // HKCU-файл разбирает helper без прав
            var d = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
            var t = (d.FileDescription ?? "").Trim();
            if (t.Length < 3) t = (d.ProductName ?? "").Trim();
            t = CleanDescription(t);
            return t.Length >= 3 ? t : null;
        }
        catch { return null; }
    }

    public static List<StartupItem> List()
    {
        var res = new List<StartupItem>();
        // 1. Реестр: Run для пользователя и для всех
        var keys = new (string Hive, string Run, string Approved, string Scope)[]
        {
            ("HKCU", RunCU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "текущий пользователь"),
            ("HKLM", RunCU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "все пользователи"),
            ("HKLM", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32", "все пользователи"),
        };
        foreach (var k in keys)
        {
            try
            {
                using var root = Reg.Root(k.Hive);
                using var key = root.OpenSubKey(k.Run);
                if (key == null) continue;
                foreach (var n in key.GetValueNames().Where(x => x.Length > 0))
                {
                    var cmd = key.GetValue(n)?.ToString() ?? "";
                    res.Add(new StartupItem
                    {
                        Name = n, Command = cmd, Scope = k.Scope, Hive = k.Hive, ApprovedPath = k.Approved, Kind = StartKind.Registry,
                        Enabled = IsEnabled(k.Hive, k.Approved, n), Protected = IsProtected(n + " " + cmd), Title = Describe(cmd),
                        RunKey = k.Run
                    });
                }
            }
            catch { }
        }
        // 2. Папки автозагрузки
        var folders = new (string Dir, string Hive, string Scope)[]
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.Startup), "HKCU", "папка автозагрузки"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "HKLM", "папка автозагрузки (все)"),
        };
        foreach (var f in folders)
        {
            if (!Directory.Exists(f.Dir)) continue;
            string[] files;
            try { files = Directory.GetFiles(f.Dir); } catch { continue; }
            foreach (var file in files.Where(x => !x.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
            {
                string n = Path.GetFileName(file);
                const string ap = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";
                res.Add(new StartupItem { Name = n, Title = Path.GetFileNameWithoutExtension(n), Command = file, Scope = f.Scope, Hive = f.Hive, ApprovedPath = ap,
                                          Kind = StartKind.Folder, Enabled = IsEnabled(f.Hive, ap, n) });
            }
        }
        // 3. Приложения из Microsoft Store (Discord, Spotify, Teams…) — их не видно в реестре Run
        using var repo = Registry.CurrentUser.OpenSubKey(Packages);
        var pkgIndex = BuildPackageFamilyIndex(repo);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(AppData);
            if (root != null)
                foreach (var pkg in root.GetSubKeyNames())
                {
                    using var pk = root.OpenSubKey(pkg);
                    if (pk == null) continue;
                    foreach (var task in pk.GetSubKeyNames())
                    {
                        using var tk = pk.OpenSubKey(task);
                        if (tk?.GetValue("State") is not int state) continue;
                        // название из пакета; не нашли — из имени пакета: SpotifyAB.SpotifyMusic_zpdnekdrzrea0 → SpotifyMusic
                        var fam = pkg.Split('_')[0]; var nice = fam.Contains('.') ? fam[(fam.LastIndexOf('.') + 1)..] : fam;
                        res.Add(new StartupItem { Name = task, Title = StoreTitle(pkg, repo, pkgIndex) ?? NameFromKey(nice) ?? nice, Command = pkg, Scope = "приложение Microsoft Store", Kind = StartKind.Store,
                                                  TaskPath = AppData + "\\" + pkg + "\\" + task, Enabled = state == 2 || state == 4 });
                    }
                }
        }
        catch { }
        // 4. Задачи планировщика, которые запускаются при входе в Windows (COM Schedule.Service — без запуска PowerShell)
        try { ReadStartupTasksCom(res); }
        catch { }
        // убрать совсем можно всё, кроме системного и приложений Store (их можно только выключить)
        foreach (var x in res) x.Removable = !x.Protected && x.Kind != StartKind.Store;
        ResolveFiles(res, repo, pkgIndex);
        // известные записи — по-русски; после ResolveFiles, он сам дописывает Title из exe
        foreach (var x in res) { var t = KnownTitle(x); if (t != null) x.Title = t; }
        // описания нет (или файла уже нет): вместо «GoogleChromeAutoLaunch_27E7…» — «Google Chrome»; сырое имя остаётся в подсказке
        foreach (var x in res.Where(x => x.Title == null && x.Kind is StartKind.Registry or StartKind.Task))
        {
            var n = NameFromKey(x.Name);
            if (n != null && n != x.Name) x.Title = n;
        }
        return res.OrderBy(x => x.Protected).ThenBy(x => x.Title ?? x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Чтение задач планировщика с триггером входа/загрузки через COM Schedule.Service (в разы быстрее PowerShell).</summary>
    private static void ReadStartupTasksCom(List<StartupItem> res)
    {
        var type = Type.GetTypeFromProgID("Schedule.Service");
        if (type == null) return;
        object? svcObj = Activator.CreateInstance(type);
        if (svcObj == null) return;
        try
        {
            dynamic svc = svcObj;
            svc.Connect();
            object? rootObj = svc.GetFolder("\\");
            if (rootObj != null)
            {
                try { WalkTaskFolderCom(rootObj, res); }
                finally { Marshal.ReleaseComObject(rootObj); }
            }
        }
        finally { Marshal.ReleaseComObject(svcObj); }
    }

    private static void WalkTaskFolderCom(object folderObj, List<StartupItem> res)
    {
        dynamic folder = folderObj;
        string folderPath = "";
        try { folderPath = (string?)folder.Path ?? ""; } catch { }
        if (folderPath.Equals(@"\Microsoft", StringComparison.OrdinalIgnoreCase) ||
            folderPath.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
            return;

        object? tasksObj = null;
        try
        {
            tasksObj = folder.GetTasks(1); // 1 = TASK_ENUM_HIDDEN (включая скрытые задачи)
            dynamic tasks = tasksObj;
            string currentSid = "";
            string currentUser = "";
            try
            {
                using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                currentSid = id.User?.Value ?? "";
                currentUser = id.Name ?? "";
            }
            catch { }
            int count = (int)tasks.Count;
            for (int i = 1; i <= count; i++)
            {
                object? taskObj = null;
                try
                {
                    taskObj = tasks[i];
                    dynamic task = taskObj;
                    bool isBootOrLogon = false;
                    bool hasEnabledTrigger = false;
                    string cmd = "";
                    object? defObj = task.Definition;
                    if (defObj != null)
                    {
                        try
                        {
                            dynamic def = defObj;
                            object? triggersObj = def.Triggers;
                            if (triggersObj != null)
                            {
                                try
                                {
                                    dynamic triggers = triggersObj;
                                    int tCount = (int)triggers.Count;
                                    for (int ti = 1; ti <= tCount; ti++)
                                    {
                                        object? trObj = triggers[ti];
                                        try
                                        {
                                            dynamic tr = trObj;
                                            int tType = (int)tr.Type;
                                            if (tType != 8 && tType != 9) continue; // BOOT=8, LOGON=9
                                            if (tType == 9)
                                            {
                                                string trUser = "";
                                                try { trUser = ((string?)tr.UserId ?? "").Trim(); } catch { }
                                                if (trUser.Length > 0 && !TriggerMatchesCurrentUser(trUser, currentSid, currentUser, Environment.UserName))
                                                    continue;
                                            }
                                            isBootOrLogon = true;
                                            bool trEnabled = true;
                                            try { trEnabled = (bool)tr.Enabled; } catch { }
                                            if (trEnabled) hasEnabledTrigger = true;
                                        }
                                        finally { if (trObj != null) Marshal.ReleaseComObject(trObj); }
                                    }
                                }
                                finally { Marshal.ReleaseComObject(triggersObj); }
                            }
                            if (isBootOrLogon)
                            {
                                object? actionsObj = def.Actions;
                                if (actionsObj != null)
                                {
                                    try
                                    {
                                        dynamic actions = actionsObj;
                                        if ((int)actions.Count > 0)
                                        {
                                            object? actObj = actions[1];
                                            try
                                            {
                                                dynamic act = actObj;
                                                if ((int)act.Type == 0)
                                                {
                                                    var actPath = ((string?)act.Path ?? "").Trim();
                                                    var actArgs = "";
                                                    try { actArgs = ((string?)act.Arguments ?? "").Trim(); } catch { }
                                                    cmd = string.IsNullOrEmpty(actArgs) ? actPath : $"{actPath} {actArgs}";
                                                } // TASK_ACTION_EXEC=0
                                            }
                                            finally { if (actObj != null) Marshal.ReleaseComObject(actObj); }
                                        }
                                    }
                                    finally { Marshal.ReleaseComObject(actionsObj); }
                                }
                            }
                        }
                        finally { Marshal.ReleaseComObject(defObj); }
                    }
                    if (!isBootOrLogon) continue;
                    string name = (string?)task.Name ?? "";
                    string path = (string?)task.Path ?? "";
                    int state = (int)task.State; // 1 = Disabled
                    bool taskEnabled = state != 1;
                    try { taskEnabled = taskEnabled && (bool)task.Enabled; } catch { }
                    res.Add(new StartupItem
                    {
                        Name = name,
                        Title = Describe(cmd),
                        Command = cmd,
                        Scope = "задача планировщика",
                        Kind = StartKind.Task,
                        TaskPath = path,
                        Enabled = taskEnabled && hasEnabledTrigger,
                        Protected = IsProtected(name + " " + cmd)
                    });
                }
                catch { }
                finally { if (taskObj != null) Marshal.ReleaseComObject(taskObj); }
            }
        }
        catch { }
        finally { if (tasksObj != null) Marshal.ReleaseComObject(tasksObj); }

        object? subsObj = null;
        try
        {
            subsObj = folder.GetFolders(0);
            dynamic subs = subsObj;
            int sCount = (int)subs.Count;
            for (int i = 1; i <= sCount; i++)
            {
                object? subObj = null;
                try { subObj = subs[i]; WalkTaskFolderCom(subObj, res); }
                catch { }
                finally { if (subObj != null) Marshal.ReleaseComObject(subObj); }
            }
        }
        catch { }
        finally { if (subsObj != null) Marshal.ReleaseComObject(subsObj); }
    }

    // ---------- файл и значок для каждой записи ----------
    // Одного первого слова команды мало: без значка остались бы приложения Microsoft Store, команды без полного
    // пути («ctfmon»), запуск через rundll32/cmd/powershell и программы, у которых в exe нет своей картинки.

    /// <summary>Программы-«обёртки»: их значок ничего не говорит, настоящий файл — в аргументах.</summary>
    static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    { "rundll32.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "conhost.exe", "mshta.exe", "regsvr32.exe", "explorer.exe" };

    static readonly System.Text.RegularExpressions.Regex PathInArgs = new(
        @"([A-Za-z]:\\[^""<>|?*\r\n]+?\.(?:exe|dll|lnk|ico|bat|cmd|ps1|vbs|js))(?=[""\s,]|$)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Полный путь к файлу по имени без папки: «App Paths», System32, Windows, PATH.</summary>
    static string? Locate(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return null;
        exe = exe.Trim().Trim('"');
        try
        {
            if (Path.IsPathRooted(exe))
            {
                var trusted = TrustedPaths.FromUser(exe) ?? TrustedPaths.FromSystem(exe);
                if (trusted != null) return trusted;
                return null;
            }
            var name = Path.HasExtension(exe) ? exe : exe + ".exe";
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var k = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + name);
                if (k?.GetValue(null) is string ap)
                {
                    var trusted = TrustedPaths.FromUser(ap) ?? TrustedPaths.FromSystem(ap);
                    if (trusted != null) return trusted;
                }
            }
            var dirs = new List<string> { Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) };
            dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            foreach (var d in dirs)
            {
                try
                {
                    var dir = TrustedPaths.FromUser(d) ?? TrustedPaths.FromSystem(d);
                    if (dir == null) continue;
                    var f = Path.Combine(dir, name);
                    if (SafeFs.IsLocalNoLinks(f) && File.Exists(f)) return f;
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    /// <summary>Настоящий файл из строки запуска. Для rundll32/cmd/powershell — файл из аргументов.</summary>
    public static string? FileOf(string? cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return null;
        var x = TrustedPaths.ExpandUserText(cmd.Trim());
        var first = Locate(ExeOf(x));
        if (first != null && !Hosts.Contains(Path.GetFileName(first))) return first;
        foreach (System.Text.RegularExpressions.Match m in PathInArgs.Matches(x))
        {
            var f = m.Groups[1].Value;
            if (first != null && f.Equals(first, StringComparison.OrdinalIgnoreCase)) continue;
            if (!Hosts.Contains(Path.GetFileName(f)) && SafeFs.IsLocalNoLinks(f) && File.Exists(f)) return f;
        }
        return first;
    }

    /// <summary>Записи «Программ и компонентов»: папка установки и значок.</summary>
    static List<(string Dir, string Icon)> UninstallIcons()
    {
        var res = new List<(string, string)>();
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var un = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (un == null) continue;
                foreach (var sub in un.GetSubKeyNames())
                {
                    try
                    {
                        using var k = un.OpenSubKey(sub);
                        if (k?.GetValue("DisplayIcon") is not string icon || string.IsNullOrWhiteSpace(icon)) continue;
                        var iconFile = icon.Trim(); int c = iconFile.LastIndexOf(','), iconIndex = 0;
                        if (c > 2 && int.TryParse(iconFile[(c + 1)..].Trim(), out var parsedIndex)) { iconIndex = parsedIndex; iconFile = iconFile[..c].Trim().Trim('"'); }
                        iconFile = TrustedPaths.FromUser(iconFile);
                        if (iconFile == null) continue;
                        icon = iconIndex != 0 ? iconFile + "," + iconIndex : iconFile;
                        var dir = (k.GetValue("InstallLocation") as string)?.Trim().Trim('"');
                        dir = dir == null ? null : TrustedPaths.FromUser(dir);
                        if (string.IsNullOrEmpty(dir)) dir = Path.GetDirectoryName(iconFile);
                        if (!string.IsNullOrEmpty(dir)) res.Add((dir.TrimEnd('\\') + "\\", icon));
                    }
                    catch { }
                }
            }
            catch { }
        }
        return res;
    }

    /// <summary>Логотип приложения Microsoft Store по имени семейства пакета (Name_PublisherId).</summary>
    static string? StoreLogo(string family, RegistryKey? repo, Dictionary<string, List<string>> pkgIndex)
    {
        try
        {
            if (repo != null && pkgIndex.TryGetValue(family, out var matches))
            {
                foreach (var full in matches)
                {
                    using var k = repo.OpenSubKey(full);
                    var dir = k?.GetValue("PackageRootFolder") as string;
                    // HKCU пишет любая программа: читаем манифест только из настоящей защищённой папки пакета
                    if (dir == null || !InProtectedPackageRoot(dir, full, family)) continue;
                    var manifest = Path.Combine(dir, "AppxManifest.xml");
                    if (!SafeFs.IsLocal(manifest) || !SafeFs.IsLocalNoLinks(manifest) || !File.Exists(manifest)) continue;
                    long size;
                    try { size = new FileInfo(manifest).Length; } catch { continue; }
                    if (size > 256 * 1024) continue;   // обычный манифест меньше; не разбираем гигантский файл
                    var xml = File.ReadAllText(manifest);
                    // значок из списка приложений (квадратный) лучше, чем логотип магазина
                    foreach (var pat in new[] { @"Square44x44Logo=""([^""]+)""", @"<Logo>([^<]+)</Logo>" })
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(xml, pat);
                        if (!m.Success) continue;
                        var logo = FileIcons.AppxLogo(dir, m.Groups[1].Value.Trim());
                        if (logo != null) return logo;
                    }
                    var appIdMatch = System.Text.RegularExpressions.Regex.Match(xml, @"<Application\b[^>]*\bId=""([^""]+)""");
                    string appId = appIdMatch.Success ? appIdMatch.Groups[1].Value.Trim() : "App";
                    return $"shell:AppsFolder\\{family}!{appId}";
                }
            }
        }
        catch { }
        return !string.IsNullOrWhiteSpace(family) && family.Contains('_') ? $"shell:AppsFolder\\{family}!App" : null;
    }

    /// <summary>Находит для каждой записи настоящий файл и значок.</summary>
    static void ResolveFiles(List<StartupItem> items, RegistryKey? repo, Dictionary<string, List<string>> pkgIndex)
    {
        List<(string Dir, string Icon)>? uninstall = null;
        foreach (var it in items)
        {
            try
            {
                if (it.Kind == StartKind.Store) { it.IconPath = StoreLogo(it.Command, repo, pkgIndex); continue; }
                it.FilePath = it.Kind == StartKind.Folder ? (File.Exists(it.Command) ? it.Command : null) : FileOf(it.Command);
                if (it.FilePath == null) continue;
                // Не вызываем Describe повторно для того же exe, который уже проверялся при чтении Run/Task.
                if (it.Title == null && it.FilePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    var origExe = it.Kind is StartKind.Registry or StartKind.Task ? ExeOf(it.Command) : null;
                    if (origExe == null || !string.Equals(origExe, it.FilePath, StringComparison.OrdinalIgnoreCase))
                        it.Title = Describe("\"" + it.FilePath + "\"");
                }
                if (Helper.IsSystemPath(it.FilePath))
                    try { var c = (System.Diagnostics.FileVersionInfo.GetVersionInfo(it.FilePath).CompanyName ?? "").Trim(); if (c.Length >= 2) it.Company = c; } catch { }
                it.IconPath = it.FilePath;
                // у exe/dll нет своей картинки (служебные помощники, обновлялки) — берём значок программы из «Программ и компонентов»
                var ext = Path.GetExtension(it.FilePath);
                if ((ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)) && !FileIcons.HasOwnIcon(it.FilePath))
                {
                    uninstall ??= UninstallIcons();
                    var best = uninstall.Where(u => it.FilePath.StartsWith(u.Dir, StringComparison.OrdinalIgnoreCase))
                                        .OrderByDescending(u => u.Dir.Length).FirstOrDefault();
                    if (best.Icon != null) it.IconPath = best.Icon;
                }
            }
            catch { }
        }
    }

    /// <summary>Заглушка для значения «выключено» в ключе Run. В Windows ноль или пустое значение интерпретируется
    /// как «использовать настройку по умолчанию», поэтому заглушка всегда ненулевая и неизменна — иначе при каждом
    /// переключении включ→выкл→включ нужно было бы пересчитывать её (раньше она бралась из DateTime.Now, что ломало
    /// тестируемость и делало состояние недетерминированным).</summary>
    public static long DisabledRunPlaceholder => (long)1 << 62;

    /// <summary>Быстрое переключение задачи Планировщика через COM Schedule.Service (без запуска двух schtasks.exe).</summary>
    private static (bool Handled, bool Ok) TrySetTaskEnabledCom(string? taskPath, bool enable)
    {
        if (string.IsNullOrWhiteSpace(taskPath)) return (true, false);
        object? svcObj = null;
        object? folderObj = null;
        object? taskObj = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null) return (false, false);
            svcObj = Activator.CreateInstance(type);
            if (svcObj == null) return (false, false);
            dynamic svc = svcObj;
            svc.Connect();

            string normalized = taskPath.Trim();
            if (!normalized.StartsWith('\\')) normalized = "\\" + normalized;
            int slash = normalized.LastIndexOf('\\');
            string folderPath = slash <= 0 ? "\\" : normalized[..slash];
            string taskName = slash >= 0 ? normalized[(slash + 1)..] : normalized;

            try
            {
                folderObj = svc.GetFolder(folderPath);
                if (folderObj == null) return (true, false);
                taskObj = ((dynamic)folderObj).GetTask(taskName);
                if (taskObj == null) return (true, false);
            }
            catch (FileNotFoundException) { return (true, false); }
            catch (DirectoryNotFoundException) { return (true, false); }
            catch (COMException cex) when (cex.HResult == unchecked((int)0x80070002) || cex.HResult == unchecked((int)0x80070003))
            {
                return (true, false);
            }

            dynamic task = taskObj;
            bool wasEnabled = (bool)task.Enabled;
            if (wasEnabled != enable)
            {
                if (enable) Backup.AddTaskOff(taskPath); else Backup.AddTask(taskPath);
            }
            if (enable)
            {
                // Ensure at least one boot/logon trigger is enabled when re-enabling a task.
                try
                {
                    dynamic def = task.Definition;
                    dynamic triggers = def.Triggers;
                    bool touched = false;
                    int tCount = (int)triggers.Count;
                    for (int ti = 1; ti <= tCount; ti++)
                    {
                        dynamic tr = triggers[ti];
                        int tType = (int)tr.Type;
                        if ((tType == 8 || tType == 9) && !(bool)tr.Enabled)
                        {
                            tr.Enabled = true;
                            touched = true;
                        }
                    }
                    if (touched)
                    {
                        ((dynamic)folderObj).RegisterTaskDefinition(taskName, def, 4 /* TASK_UPDATE */, null, null, 3 /* TASK_LOGON_INTERACTIVE_TOKEN */, null);
                    }
                }
                catch { }
            }
            task.Enabled = enable;
            return (true, (bool)task.Enabled == enable);
        }
        catch
        {
            return (false, false);
        }
        finally
        {
            if (taskObj != null) try { Marshal.ReleaseComObject(taskObj); } catch { }
            if (folderObj != null) try { Marshal.ReleaseComObject(folderObj); } catch { }
            if (svcObj != null) try { Marshal.ReleaseComObject(svcObj); } catch { }
        }
    }

    internal static bool TriggerMatchesCurrentUser(string triggerUserId, string currentSid, string currentFullUser, string currentShortUser)
    {
        if (string.IsNullOrWhiteSpace(triggerUserId)) return true;
        string u = triggerUserId.Trim();
        if (!string.IsNullOrEmpty(currentSid) && u.Equals(currentSid, StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.IsNullOrEmpty(currentFullUser) && u.Equals(currentFullUser, StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.IsNullOrEmpty(currentShortUser) && u.Equals(currentShortUser, StringComparison.OrdinalIgnoreCase)) return true;
        int slash = u.LastIndexOf('\\');
        if (slash >= 0 && !string.IsNullOrEmpty(currentShortUser) &&
            u[(slash + 1)..].Equals(currentShortUser, StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    /// <summary>Включение/отключение как в Диспетчере задач — полностью обратимо.
    /// false — Windows не подтвердила изменение; состояние строки в этом случае не меняется.</summary>
    public static bool SetEnabled(StartupItem it, bool enable)
    {
        bool ok;
        switch (it.Kind)
        {
            case StartKind.Task:
                var (comHandled, comOk) = TrySetTaskEnabledCom(it.TaskPath, enable);
                if (comHandled)
                {
                    ok = comOk;
                    break;
                }
                bool wasEnabled = true;
                var (qc, xml) = Sh.Run(Sh.Sys32("schtasks.exe"), $"/Query /TN \"{it.TaskPath}\" /XML", 20_000, quiet: true);
                if (qc == 0) wasEnabled = !xml.Contains("<Enabled>false</Enabled>", StringComparison.OrdinalIgnoreCase);
                if (qc == 0 && wasEnabled != enable)
                {
                    // откат вернёт прежнее состояние: выключенную задачу снова включит, включённую — выключит
                    if (enable) Backup.AddTaskOff(it.TaskPath!); else Backup.AddTask(it.TaskPath!);
                }
                var (code, _) = Sh.Run(Sh.Sys32("schtasks.exe"), $"/Change /TN \"{it.TaskPath}\" {(enable ? "/ENABLE" : "/DISABLE")}", 30_000);
                ok = code == 0;
                break;
            case StartKind.Store:
                ok = false;
                try
                {
                    using var k = Registry.CurrentUser.OpenSubKey(it.TaskPath!, true);
                    if (k != null)
                    {
                        // состояние из HKCU сохраняем для «Отката изменений» до записи
                        if (Backup.Current != null) Backup.Record("HKCU", it.TaskPath!, "State", k);
                        int want = enable ? 2 : 1;
                        k.SetValue("State", want, RegistryValueKind.DWord);
                        ok = k.GetValue("State") is int state && state == want;
                    }
                }
                catch (Exception ex) { Log.Warn($"Автозагрузка, приложение Store: {ex.Message}"); }
                break;
            default:
                byte[] val = enable
                    ? new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }
                    : new byte[] { 3, 0, 0, 0 }.Concat(BitConverter.GetBytes(DisabledRunPlaceholder)).ToArray();
                ok = Reg.Set(it.Hive, it.ApprovedPath, it.Name, val, RegistryValueKind.Binary) && IsEnabled(it.Hive, it.ApprovedPath, it.Name) == enable;
                break;
        }
        if (!ok)
        {
            Log.Warn($"Автозагрузка: «{it.Title ?? it.Name}» (Windows всё ещё показывает прежнее состояние)");
            return false;
        }
        it.Enabled = enable;
        Log.Write($"Автозагрузка: «{it.Title ?? it.Name}»: {(enable ? "включена" : "выключена")}");
        return true;
    }

    /// <summary>Добавить программу в автозагрузку текущего пользователя. Не перезаписывает чужую запись молча: при совпадении имени подбирает уникальное имя и записывает откат.</summary>
    public static string? Add(string path, string? args = null)
    {
        var baseName = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "Program";
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {   // ярлык — копируем в папку автозагрузки, так сохраняются его параметры
            string startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            string fileName = Path.GetFileName(path);
            string dest = Path.Combine(startupDir, fileName);
            string finalName = baseName;
            int n = 2;
            while (File.Exists(dest))
            {
                finalName = $"{baseName} ({n++})";
                dest = Path.Combine(startupDir, finalName + ".lnk");
            }
            File.Copy(path, dest, overwrite: false);
            Log.Ok($"Добавлено в автозагрузку: {finalName}");
            return finalName;
        }
        else
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunCU, true);
            string finalName = baseName;
            int n = 2;
            while (k.GetValue(finalName) != null)
            {
                finalName = $"{baseName} ({n++})";
            }
            using var session = Backup.Session();
            Backup.Record("HKCU", RunCU, finalName, k);
            k.SetValue(finalName, $"\"{path}\"" + (string.IsNullOrWhiteSpace(args) ? "" : " " + args.Trim()), RegistryValueKind.String);
            Backup.Save();
            Log.Ok($"Добавлено в автозагрузку: {finalName}");
            return finalName;
        }
    }

    /// <summary>Убрать запись из автозагрузки совсем (кроме защищённых и приложений Store).
    /// false — Windows не подтвердила удаление; строку в интерфейсе оставляем.</summary>
    public static bool Remove(StartupItem it)
    {
        if (!it.Removable) return false;
        bool ok = false;
        switch (it.Kind)
        {
            case StartKind.Folder:
                // папка автозагрузки в профиле доступна пользователю — удаляем только внутри неё, через SafeFs
                foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) })
                {
                    string? root = !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? SafeFs.RootFinal(dir) : null;
                    if (root != null && SafeFs.DeleteUnder(it.Command, root)) { ok = !File.Exists(it.Command); if (ok) break; }
                }
                break;
            case StartKind.Task:
                ok = Sh.Run(Sh.Sys32("schtasks.exe"), $"/Delete /TN \"{it.TaskPath}\" /F", 30_000).Code == 0;
                break;
            case StartKind.Registry:
                try
                {
                    using (var root = Reg.Root(it.Hive))
                    using (var k = root.OpenSubKey(it.RunKey ?? RunCU, true))
                    {
                        if (k != null)
                        {
                            // запись Run сохраняем до удаления: «Откат изменений» вернёт её
                            if (Backup.Current != null) Backup.Record(it.Hive, it.RunKey ?? RunCU, it.Name, k);
                            k.DeleteValue(it.Name, false);
                        }
                    }
                    ok = !Reg.Has(it.Hive, it.RunKey ?? RunCU, it.Name);
                }
                catch (Exception ex) { Log.Warn($"Автозагрузка, удаление: {ex.Message}"); }
                break;
        }
        if (!ok)
        {
            Log.Warn($"Автозагрузка: «{it.Title ?? it.Name}» (Windows всё ещё показывает эту программу в автозагрузке)");
            return false;
        }
        Log.Write($"Убрано из автозагрузки: {it.Title ?? it.Name}");
        return true;
    }
}

// ===================================================== ИНСТРУМЕНТЫ
public static class Tools
{
    /// <summary>on — следующий запуск в безопасном режиме (с сетью нет — минимальный), off — обычный. Затем перезагрузка.</summary>
    public static void SafeMode(bool on)
    {
        var bcd = Sh.Sys32("bcdedit.exe");
        (int Code, string Output) Run(string command) => Sh.Run(bcd, command, 20_000);
        string? temporary = null;
        if (on)
        {
            SafeBoot.CleanupStored();
            if (File.Exists(SafeBoot.PendingFile)) throw new IOException("Прошлый запуск в безопасном режиме ещё не завершён. Сначала загрузи Windows в обычном режиме.");
            temporary = SafeBoot.Prepare(Run, SafeBoot.Remember);
        }
        else if (Run("/deletevalue {current} safeboot").Code != 0)
            throw new IOException("Не удалось вернуть обычный запуск Windows. Перезагрузка отменена.");
        var result = Sh.Run(Sh.Sys32("shutdown.exe"), "/r /t 5", 10_000);
        if (result.Code != 0)
        {
            if (temporary != null && Run($"/delete {temporary}").Code != 0)
                throw new IOException("Перезагрузка не началась, а подготовленный безопасный режим убрать не удалось. Проверь параметры загрузки Windows.");
            throw new IOException("Не удалось начать перезагрузку Windows.");
        }
        Log.Ok(on ? "Windows один раз запустится в безопасном режиме, затем вернётся к обычному запуску" : "Обычный запуск Windows возвращён");
    }

    public static (bool Ok, string Message) Repair() => RepairCore(
        () => Sh.Run(Sh.Sys32("dism.exe"), "/Online /Cleanup-Image /RestoreHealth", 3_600_000),
        () => Sh.Run(Sh.Sys32("sfc.exe"), "/scannow", 3_600_000),
        Log.Write);

    internal static (bool Ok, string Message) RepairCore(
        Func<(int Code, string Output)> dism,
        Func<(int Code, string Output)> sfc,
        Action<string, LogLevel> log)
    {
        (bool, string) TimedOut(string tool)
        {
            string message = $"Время ожидания {tool} истекло. Проверка может ещё выполняться. Не выключайте компьютер и не запускайте проверку повторно до завершения {tool}.";
            log(message, LogLevel.Warn);
            return (false, message);
        }

        log("Проверяю и чиню Windows (от 10 до 30 минут)", LogLevel.Head);
        var (c1, dismOutput) = dism();
        if (c1 == -1 && dismOutput == Sh.TimedOut) return TimedOut("DISM");
        log(c1 == 0 ? "Шаг 1 из 2: образ Windows проверен" : "Шаг 1 из 2: образ Windows проверить не удалось, продолжаю", c1 == 0 ? LogLevel.Ok : LogLevel.Warn);
        log("Шаг 2 из 2: проверяю системные файлы", LogLevel.Head);
        var (c2, sfcOutput) = sfc();
        if (c2 == -1 && sfcOutput == Sh.TimedOut) return TimedOut("SFC");
        log(c2 == 0 ? "Готово. Проверка системных файлов завершена" : "Исправить всё не удалось. Перезагрузи компьютер и запусти проверку ещё раз",
            c2 == 0 ? LogLevel.Ok : LogLevel.Warn);
        if (c1 == 0 && c2 == 0)
            return (true, "Проверка системных файлов завершена.");
        var parts = new List<string>();
        if (c1 != 0) parts.Add($"DISM вернул код {c1}");
        if (c2 != 0) parts.Add($"SFC вернул код {c2}");
        log("Проверка Windows завершилась с ошибками: " + string.Join(", ", parts), LogLevel.Warn);
        return (false, "Проверка Windows завершилась с ошибками. Перезагрузи компьютер и повтори проверку. Подробности записаны в журнал (Настройки → Журнал).");
    }

    public sealed record OptimizeVolumeTarget(
        string DriveLetter,
        string? VolumeGuidPath = null,
        uint? VolumeSerialNumber = null,
        string? DevicePath = null)
    {
        public bool HasIdentity =>
            !string.IsNullOrWhiteSpace(VolumeGuidPath) ||
            VolumeSerialNumber.HasValue ||
            !string.IsNullOrWhiteSpace(DevicePath);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(
        string lpszVolumeMountPoint,
        StringBuilder lpszVolumeName,
        uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(
        string lpRootPathName,
        StringBuilder? lpVolumeNameBuffer,
        int nVolumeNameSize,
        out uint lpVolumeSerialNumber,
        out uint lpMaximumComponentLength,
        out uint lpFileSystemFlags,
        StringBuilder? lpFileSystemNameBuffer,
        int nFileSystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(
        string lpDeviceName,
        StringBuilder lpTargetPath,
        uint ucchMax);

    internal static string? NormalizeVolumeDriveLetter(string? drive)
    {
        if (string.IsNullOrWhiteSpace(drive)) return null;
        string trimmed = drive.Trim();
        if (trimmed.Length == 0 || !char.IsAsciiLetter(trimmed[0])) return null;
        if (trimmed.Length == 1) return char.ToUpperInvariant(trimmed[0]).ToString();
        if (trimmed[1] == ':') return char.ToUpperInvariant(trimmed[0]).ToString();
        return null;
    }

    internal static string? NormalizeVolumeGuidPath(string? guidPath)
    {
        if (string.IsNullOrWhiteSpace(guidPath)) return null;
        string trimmed = guidPath.Trim();
        return trimmed.Length == 0 ? null : trimmed.TrimEnd('\\');
    }

    internal static string? NormalizeVolumeDevicePath(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath)) return null;
        string trimmed = devicePath.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    internal static OptimizeVolumeTarget? NormalizeVolumeTarget(OptimizeVolumeTarget? volume)
    {
        if (volume == null) return null;
        string? letter = NormalizeVolumeDriveLetter(volume.DriveLetter);
        if (letter == null) return null;
        return new OptimizeVolumeTarget(
            letter,
            NormalizeVolumeGuidPath(volume.VolumeGuidPath),
            volume.VolumeSerialNumber,
            NormalizeVolumeDevicePath(volume.DevicePath));
    }

    internal static bool MatchesVolumeTarget(OptimizeVolumeTarget saved, OptimizeVolumeTarget live)
    {
        string? savedLetter = NormalizeVolumeDriveLetter(saved.DriveLetter);
        string? liveLetter = NormalizeVolumeDriveLetter(live.DriveLetter);
        if (savedLetter == null || liveLetter == null || !string.Equals(savedLetter, liveLetter, StringComparison.OrdinalIgnoreCase))
            return false;

        string? savedGuid = NormalizeVolumeGuidPath(saved.VolumeGuidPath);
        string? liveGuid = NormalizeVolumeGuidPath(live.VolumeGuidPath);
        string? savedDevice = NormalizeVolumeDevicePath(saved.DevicePath);
        string? liveDevice = NormalizeVolumeDevicePath(live.DevicePath);

        // Any conflicting mutually present identity field immediately rejects the match.
        if (savedGuid != null && liveGuid != null && !string.Equals(savedGuid, liveGuid, StringComparison.OrdinalIgnoreCase))
            return false;
        if (saved.VolumeSerialNumber.HasValue && live.VolumeSerialNumber.HasValue && saved.VolumeSerialNumber.Value != live.VolumeSerialNumber.Value)
            return false;
        if (savedDevice != null && liveDevice != null && !string.Equals(savedDevice, liveDevice, StringComparison.OrdinalIgnoreCase))
            return false;

        bool savedHasIdentity = savedGuid != null || saved.VolumeSerialNumber.HasValue || savedDevice != null;
        if (!savedHasIdentity)
            return true;

        // When saved captured volume identity, require at least one matching identity proof on live.
        bool matchedGuid = savedGuid != null && liveGuid != null && string.Equals(savedGuid, liveGuid, StringComparison.OrdinalIgnoreCase);
        bool matchedSerial = saved.VolumeSerialNumber.HasValue && live.VolumeSerialNumber.HasValue && saved.VolumeSerialNumber.Value == live.VolumeSerialNumber.Value;
        bool matchedDevice = savedDevice != null && liveDevice != null && string.Equals(savedDevice, liveDevice, StringComparison.OrdinalIgnoreCase);
        return matchedGuid || matchedSerial || matchedDevice;
    }

    /// <summary>
    /// Computes the strict intersection of saved target volumes and currently eligible Fixed NTFS volumes,
    /// enforcing volume identity when captured and never adding volumes absent from <paramref name="savedTargets"/>.
    /// </summary>
    internal static IReadOnlyList<OptimizeVolumeTarget> IntersectOptimizeVolumes(
        IEnumerable<OptimizeVolumeTarget>? savedTargets,
        IEnumerable<OptimizeVolumeTarget>? liveEligibleVolumes)
    {
        if (savedTargets == null || liveEligibleVolumes == null)
            return Array.Empty<OptimizeVolumeTarget>();

        var liveList = new List<OptimizeVolumeTarget>();
        foreach (var raw in liveEligibleVolumes)
        {
            var norm = NormalizeVolumeTarget(raw);
            if (norm != null) liveList.Add(norm);
        }
        if (liveList.Count == 0)
            return Array.Empty<OptimizeVolumeTarget>();

        var matched = new Dictionary<string, OptimizeVolumeTarget>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawSaved in savedTargets)
        {
            var saved = NormalizeVolumeTarget(rawSaved);
            if (saved == null) continue;

            var liveMatch = liveList.FirstOrDefault(live => MatchesVolumeTarget(saved, live));
            if (liveMatch == null) continue;

            // Preserve the verified live/saved identity fields on the intersected target.
            var resolved = new OptimizeVolumeTarget(
                liveMatch.DriveLetter,
                liveMatch.VolumeGuidPath ?? saved.VolumeGuidPath,
                liveMatch.VolumeSerialNumber ?? saved.VolumeSerialNumber,
                liveMatch.DevicePath ?? saved.DevicePath);
            matched[resolved.DriveLetter] = resolved;
        }

        if (matched.Count == 0)
            return Array.Empty<OptimizeVolumeTarget>();

        return matched.Values
            .OrderBy(v => v.DriveLetter, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Enumerates currently eligible Fixed NTFS volumes with their OS volume identity (GUID, serial, device path).</summary>
    public static IReadOnlyList<OptimizeVolumeTarget> GetEligibleFixedNtfsVolumes()
    {
        var result = new Dictionary<string, OptimizeVolumeTarget>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    if (!string.Equals(d.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase)) continue;
                    string? letter = NormalizeVolumeDriveLetter(d.Name);
                    if (letter == null) continue;

                    string root = letter + ":\\";
                    string? guidPath = null;
                    try
                    {
                        var guidBuf = new StringBuilder(128);
                        if (GetVolumeNameForVolumeMountPointW(root, guidBuf, (uint)guidBuf.Capacity))
                            guidPath = NormalizeVolumeGuidPath(guidBuf.ToString());
                    }
                    catch { }

                    uint? serial = null;
                    try
                    {
                        var fsBuf = new StringBuilder(64);
                        if (GetVolumeInformationW(root, null, 0, out uint s, out _, out _, fsBuf, fsBuf.Capacity))
                            serial = s;
                    }
                    catch { }

                    string? devicePath = null;
                    try
                    {
                        var devBuf = new StringBuilder(512);
                        if (QueryDosDeviceW(letter + ":", devBuf, (uint)devBuf.Capacity) > 0)
                        {
                            string rawDev = devBuf.ToString();
                            int nul = rawDev.IndexOf('\0');
                            devicePath = NormalizeVolumeDevicePath(nul >= 0 ? rawDev[..nul] : rawDev);
                        }
                    }
                    catch { }

                    result[letter] = new OptimizeVolumeTarget(letter, guidPath, serial, devicePath);
                }
                catch { }
            }
        }
        catch { }

        return result.Values
            .OrderBy(v => v.DriveLetter, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string EscapePowerShellSingleQuoted(string value) =>
        value.Replace("\r", "", StringComparison.Ordinal)
             .Replace("\n", "", StringComparison.Ordinal)
             .Replace("\0", "", StringComparison.Ordinal)
             .Replace("'", "''", StringComparison.Ordinal);

    /// <summary>
    /// Builds a PowerShell script targeting ONLY the explicit intersected volumes (never re-expanding to all Fixed NTFS drives)
    /// and re-checking filesystem, drive type, and volume GUID right before Optimize-Volume.
    /// </summary>
    internal static string BuildOptimizeVolumesScript(IReadOnlyList<OptimizeVolumeTarget> targets)
    {
        var entries = new List<string>(targets.Count);
        foreach (var raw in targets)
        {
            var t = NormalizeVolumeTarget(raw);
            if (t == null) continue;
            string guidLiteral = string.IsNullOrWhiteSpace(t.VolumeGuidPath)
                ? ""
                : EscapePowerShellSingleQuoted(t.VolumeGuidPath);
            entries.Add($"  @{{ Letter = '{t.DriveLetter}'; Guid = '{guidLiteral}' }}");
        }

        return "$targets = @(\n" + string.Join("\n", entries) + "\n)\n" + @"foreach ($t in $targets) {
  $dl = $t.Letter
  $expectedGuid = $t.Guid
  try {
    $vol = Get-Volume -DriveLetter $dl -ErrorAction Stop
    if ($vol.FileSystem -ne 'NTFS' -or $vol.DriveType -ne 'Fixed') {
      ""Диск ${dl}: пропущен (неподходящий том)""
      continue
    }
    if ($expectedGuid) {
      $actualGuid = if ($vol.Path) { $vol.Path } else { $vol.UniqueId }
      if (-not $actualGuid -or -not $actualGuid.TrimEnd('\').Equals($expectedGuid.TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase)) {
        ""Диск ${dl}: пропущен (том изменился)""
        continue
      }
    }
    # Windows сама выбирает: TRIM для SSD, дефрагментация для HDD
    Optimize-Volume -DriveLetter $dl -ErrorAction Stop
    ""Диск ${dl}: готово""
  }
  catch { ""Диск ${dl}: не удалось оптимизировать"" }
}";
    }

    public static (bool Ok, string Message) OptimizeDisks() =>
        OptimizeDisks(GetEligibleFixedNtfsVolumes());

    public static (bool Ok, string Message) OptimizeDisks(IReadOnlyCollection<OptimizeVolumeTarget> targetVolumes) =>
        OptimizeDisksCore(
            targetVolumes,
            targets => Sh.PS(BuildOptimizeVolumesScript(targets), 7_200_000),
            GetEligibleFixedNtfsVolumes);

    internal static (bool Ok, string Message) OptimizeDisksCore(
        IEnumerable<OptimizeVolumeTarget>? targetVolumes,
        Func<IReadOnlyList<OptimizeVolumeTarget>, (int Code, string Output)> runPowerShell,
        Func<IReadOnlyList<OptimizeVolumeTarget>>? readLiveVolumes = null)
    {
        ArgumentNullException.ThrowIfNull(runPowerShell);

        IReadOnlyList<OptimizeVolumeTarget> requested;
        if (targetVolumes == null)
        {
            requested = Array.Empty<OptimizeVolumeTarget>();
        }
        else if (readLiveVolumes != null)
        {
            requested = IntersectOptimizeVolumes(targetVolumes, readLiveVolumes());
        }
        else
        {
            var dedup = new Dictionary<string, OptimizeVolumeTarget>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in targetVolumes)
            {
                var norm = NormalizeVolumeTarget(raw);
                if (norm != null) dedup[norm.DriveLetter] = norm;
            }
            requested = dedup.Values.OrderBy(v => v.DriveLetter, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        if (requested.Count == 0)
        {
            const string noneMsg = "Подходящие локальные диски для оптимизации не найдены.";
            Log.Skip(noneMsg);
            return (false, noneMsg);
        }

        Log.Head($"Ускоряю диски ({string.Join(", ", requested.Select(v => v.DriveLetter + ":"))})");
        var (code, o) = runPowerShell(requested);
        var lines = (o ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        if (code != 0 && lines.Count == 0)
        {
            Log.Warn("Не удалось оптимизировать диски: " + (string.IsNullOrWhiteSpace(o) ? $"код {code}" : o.Trim()));
            return (false, "Не удалось оптимизировать диски. Подробности записаны в журнал (Настройки → Журнал).");
        }
        var issues = new List<string>();
        foreach (var l in lines)
        {
            if (l.Contains("не удалось", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("пропущен", StringComparison.OrdinalIgnoreCase))
            {
                Log.Warn(l);
                issues.Add(l);
            }
            else Log.Ok(l);
        }
        if (code != 0 || issues.Count > 0)
        {
            if (issues.Count == 0) Log.Warn($"Оптимизация дисков завершилась с кодом {code}");
            string msg = issues.Count > 0 ? string.Join("; ", issues) : "Не удалось оптимизировать диски. Подробности записаны в журнал (Настройки → Журнал).";
            return (false, msg);
        }
        return (true, lines.Count > 0 ? string.Join("; ", lines) : "Оптимизация дисков завершена.");
    }

    public static void NetReset()
    {
        Log.Head("Чиню интернет");
        foreach (var command in new[] { ("ipconfig.exe", "/flushdns"), ("netsh.exe", "winsock reset"), ("netsh.exe", "int ip reset") })
        {
            var (code, output) = Sh.Run(Sh.Sys32(command.Item1), command.Item2);
            string? skipped = null;
            bool ok = command.Item2 == "int ip reset" ? NetIpResetOk(code, output, out skipped) : code == 0;
            if (!ok) throw new IOException("Сброс сети завершился не полностью. Проверь журнал и настройки VPN/адресов.");
            if (skipped != null) Log.Skip("netsh int ip reset: Windows не дала сбросить один служебный раздел (" + skipped + "). Так бывает в Windows 10 и 11, сеть сброшена");
        }
        Log.Ok("Сеть сброшена. Перезагрузи компьютер.");
    }

    /// <summary>
    /// «netsh int ip reset» выходит с кодом 1 даже от администратора: один раздел Windows сбросить не даёт
    /// («Resetting , failed. Access is denied.» / «Сброс  - сбой. Отказано в доступе.»), остальное «OK!»
    /// (так на Windows 10 и 11). Успех: код 0, или код 1, когда строк «OK!» не меньше 10,
    /// а неудачная строка с тем же первым словом («Resetting»/«Сброс») не больше одной. skipped — эта строка.
    /// </summary>
    internal static bool NetIpResetOk(int code, string output, out string? skipped)
    {
        skipped = null;
        if (code == 0) return true;
        if (code != 1 || string.IsNullOrEmpty(output)) return false;
        var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var ok = lines.Where(l => l.EndsWith("OK!", StringComparison.Ordinal)).ToList();
        if (ok.Count < 10) return false;
        string word = ok[0].Split(' ')[0];
        var failed = lines.Where(l => l.StartsWith(word + " ", StringComparison.Ordinal) && !l.EndsWith("OK!", StringComparison.Ordinal)).ToList();
        if (failed.Count > 1) return false;
        skipped = failed.Count == 1 ? failed[0] : "без подробностей";
        return true;
    }
}

// ===================================================== ОТЧЁТ
public static class Report
{
    /// <summary>Сохранить отчёт на рабочий стол. null — сохранить не удалось (это не должно отменять уже сделанные изменения).</summary>
    public static string? Write(SysInfo s, IEnumerable<Tweak>? applied, long freed) =>
        WriteTo(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), s, applied, freed);

    internal static string? WriteTo(string desktop, SysInfo s, IEnumerable<Tweak>? applied, long freed)
    {
        try
        {
            string text = Text(s, applied, freed);
            if (string.IsNullOrWhiteSpace(desktop)) throw new IOException("Рабочий стол пользователя недоступен.");
            string file = Path.Combine(desktop, $"Отчёт Merno {DateTime.Now:yyyy-MM-dd HH-mm}.txt");
            Unelevated.WriteText(file, text);
            Log.Ok($"Отчёт сохранён на рабочий стол: {Path.GetFileName(file)}");
            return file;
        }
        catch (Exception ex)
        {
            Log.Warn("Отчёт не сохранён: " + ex.Message);
            return null;
        }
    }

    internal static string Text(SysInfo s, IEnumerable<Tweak>? applied, long freed)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Merno {App.Version}: что сделано на компьютере");
        sb.AppendLine($"Дата: {DateTime.Now:dd.MM.yyyy HH:mm}");   // без имени компьютера: отчёт часто пересылают
        sb.AppendLine(new string('=', 64));
        sb.AppendLine();
        sb.AppendLine("СВЕДЕНИЯ О КОМПЬЮТЕРЕ");
        sb.AppendLine(s?.ToText() ?? "(сведения не собраны)" + Environment.NewLine);   // пустая строка перед следующим разделом
        sb.AppendLine("ВКЛЮЧЁННЫЕ НАСТРОЙКИ");
        var list = applied?.ToList() ?? new();
        if (list.Count == 0) sb.AppendLine("  (настройки не менялись)");
        foreach (var t in list) { sb.AppendLine($"  ✓ [{t.Cat}] {t.Name}"); if (!string.IsNullOrEmpty(t.Desc)) sb.AppendLine($"      {t.Desc}"); }
        if (freed > 0) { sb.AppendLine(); sb.AppendLine($"ОЧИСТКА: освобождено {Sh.Size(freed)}"); }
        sb.AppendLine();
        sb.AppendLine("КАК ОТМЕНИТЬ ИЗМЕНЕНИЯ");
        sb.AppendLine("  1. Запусти Merno → «Настройки» → «Откат изменений» → выбери запись → «Вернуть как было».");
        sb.AppendLine("  2. Если не помогло: там же нажми «Восстановление системы» и выбери точку «Merno» с нужной датой (если её удалось создать).");
        sb.AppendLine("  Прежние значения сохраняются для настроек, записей автозагрузки из реестра и Store, а также лимита скорости. Ярлыки из папки автозагрузки, очистку файлов и удалённые приложения вернуть нельзя.");
        sb.AppendLine(new string('=', 64));
        return sb.ToString();
    }
}
