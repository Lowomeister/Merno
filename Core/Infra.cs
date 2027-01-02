// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.Text;

namespace Merno.Core;

public enum LogLevel { Info, Ok, Warn, Skip, Head }

/// <summary>Журнал: пишет в файл и уведомляет интерфейс.</summary>
public static class Log
{
    public static readonly string DataDir;
    public static readonly string LogFile;
    public static string? DataWarning { get; private set; }
    public static event Action<string, LogLevel>? Written;
    private static readonly object _lock = new();
    private static StreamWriter? _logWriter;
    private static readonly UTF8Encoding LogUtf8 = new(false);

    /// <summary>Что заметили при подготовке папки данных (журнала ещё нет) — запишем, как только он появится.</summary>
    static readonly List<string> _startNotes = new();

    static Log()
    {
        string common = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Merno");
        // Ошибка защиты — ошибка запуска. В профиль пользователя не переходим.
        try { TrustedDataDirectory.Prepare(common, n => { DataWarning = n; _startNotes.Add(n); }); }
        catch (Exception ex)
        {
            // В режиме снимков (--shot) и в unit-тестах без прав администратора не роняем запуск.
            // Повышенный процесс не должен продолжать работу с недоверенной папкой данных.
            if (Environment.IsPrivilegedProcess) throw;
            _startNotes.Add("Папка данных недоступна без прав: " + ex.Message);
        }
        DataDir = common;
        LogDir = System.IO.Path.Combine(DataDir, "logs");
        try { Directory.CreateDirectory(LogDir); } catch { LogDir = DataDir; }
        LogFile = System.IO.Path.Combine(LogDir, $"log-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CloseWriter();
        TidyLogs();
        foreach (var n in _startNotes) Write(n, LogLevel.Warn);
        if (_tidyNote != null) Write(_tidyNote, LogLevel.Skip);
    }

    static string? _tidyNote;

    /// <summary>Журналы — отдельной папкой: logs\ внутри DataDir (C:\ProgramData\Merno).</summary>
    public static string LogDir { get; private set; }
    /// <summary>Внутренние ошибки (App.xaml.cs) — рядом с журналами.</summary>
    public static string ErrorsFile => System.IO.Path.Combine(LogDir, "errors.log");

    /// <summary>Сколько журналов хранить: этот запуск и два предыдущих — хватит, чтобы разобрать ошибку.</summary>
    const int KeepLogs = 3;

    /// <summary>При запуске: старые журналы — в logs\, лишние (больше KeepLogs) — удалить, errors.log — не больше 256 КБ.
    /// Удаление — через SafeFs, как везде в ProgramData.</summary>
    static void TidyLogs()
    {
        try
        {
            string baseDir = DataDir;
            string? root = SafeFs.RootFinal(baseDir);
            if (root == null) return;
            // журналы прежних версий лежали прямо в корне папки данных — переносим их в папку logs
            var old = Directory.GetFiles(baseDir, "log-*.txt").Concat(LogDir != baseDir ? Directory.GetFiles(LogDir, "log-*.txt") : Array.Empty<string>())
                               .Where(f => !string.Equals(f, LogFile, StringComparison.OrdinalIgnoreCase))
                               .OrderByDescending(f => System.IO.Path.GetFileName(f), StringComparer.Ordinal).ToList();
            int keepOld = KeepLogs - 1;   // текущий файл ещё не создан — он третий
            foreach (var f in old.Skip(keepOld)) SafeFs.DeleteUnder(f, root);
            if (LogDir != baseDir)
            {
                foreach (var f in old.Take(keepOld).Where(f => string.Equals(System.IO.Path.GetDirectoryName(f), baseDir, StringComparison.OrdinalIgnoreCase)))
                    try { File.Move(f, System.IO.Path.Combine(LogDir, System.IO.Path.GetFileName(f)), true); } catch { }
                string oldErr = System.IO.Path.Combine(baseDir, "errors.log");
                if (File.Exists(oldErr) && !File.Exists(ErrorsFile)) try { File.Move(oldErr, ErrorsFile); } catch { }
            }
            // errors.log растёт со всех запусков — оставляем свежую половину
            var ei = new FileInfo(ErrorsFile);
            if (ei.Exists && ei.Length > 256 * 1024)
            {
                using var input = new FileStream(ErrorsFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                input.Seek(-128 * 1024, SeekOrigin.End);
                using var reader = new StreamReader(input, Encoding.UTF8);
                reader.ReadLine(); // drop the partial first line, including a possibly split UTF-8 character
                string text = reader.ReadToEnd();
                AtomicFile.Write(ErrorsFile, "(начало обрезано)\n" + text);
            }
            if (old.Count > keepOld) _tidyNote = $"Удалены старые журналы: {old.Count - keepOld} (хранятся последние {KeepLogs})";
        }
        catch (Exception ex) { _startNotes.Add("Уборка журналов: " + ex.Message); }
    }

    /// <summary>Уникальная защищённая папка для установщиков и рабочих файлов.</summary>
    public static string NewWorkDir(string name) => TrustedDataDirectory.CreateWorkDirectory(DataDir, name);

    private static void CloseWriter()
    {
        lock (_lock)
        {
            try { _logWriter?.Dispose(); } catch { }
            _logWriter = null;
        }
    }

    public static void Write(string text, LogLevel level = LogLevel.Info)
    {
        string prefix = level switch
        {
            LogLevel.Ok => "[+]", LogLevel.Warn => "[!]", LogLevel.Skip => "[-]", LogLevel.Head => "===", _ => "   "
        };
        // журнал видят на экране, на скриншотах и в «Скопировать сведения» — без имени пользователя, имени ПК и пути к его папке
        string line = $"{prefix} {CrashReport.Sanitize(text, int.MaxValue)}";
        lock (_lock)
        {
            try
            {
                if (_logWriter == null)
                {
                    var fs = new FileStream(LogFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    try
                    {
                        _logWriter = new StreamWriter(fs, LogUtf8) { AutoFlush = true };
                    }
                    catch
                    {
                        fs.Dispose();
                        throw;
                    }
                }
                _logWriter.WriteLine($"[{DateTime.Now:HH:mm:ss}] {line}");
            }
            catch
            {
                try { _logWriter?.Dispose(); } catch { }
                _logWriter = null;
            }
        }
        Written?.Invoke(line, level);
    }

    public static void Ok(string t) => Write(t, LogLevel.Ok);
    public static void Warn(string t) => Write(t, LogLevel.Warn);
    public static void Skip(string t) => Write(t, LogLevel.Skip);
    public static void Head(string t) => Write(t, LogLevel.Head);
    public static void Error(Exception error)
    {
        string text = CrashReport.CompactException(error?.ToString());
        lock (_lock)
        {
            try { File.AppendAllText(ErrorsFile, $"[{DateTime.Now:dd.MM.yyyy HH:mm:ss}] {App.Version}\n{text}\n\n", Encoding.UTF8); }
            catch (Exception ex) { Warn("Не удалось сохранить отдельный отчёт об ошибке: " + ex.Message); }
        }
        Warn(text);
    }
}

/// <summary>Запуск внешних программ и PowerShell.</summary>
public static class Sh
{
    /// <summary>Вывод Run, если программа не уложилась во время (код -1).</summary>
    public const string TimedOut = "Программа не ответила вовремя. Результат неизвестен.";
    /// <summary>Вывод RunStream/RunCancellable, если пользователь отменил операцию (код -1).</summary>
    public const string Cancelled = "Операция отменена.";
    internal const string InstallerStillRunning = "Время ожидания истекло. Установщик может ещё работать. Проверь результат перед повтором.";
    internal const string InstallerWaitCancelled = "Ожидание отменено. Установщик может ещё работать.";

    private static Encoding? _oem;
    // Нативные утилиты (powercfg, sc, net, dism…) пишут в OEM-кодировке консоли (cp866 в русской Windows).
    private static Encoding OemEncoding()
    {
        if (_oem != null) return _oem;
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            _oem = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch { _oem = Encoding.UTF8; }
        return _oem;
    }

    /// <summary>
    /// Имя без пути («powershell.exe») → полный путь в системной папке Windows.
    /// Иначе Windows сначала ищет программу рядом с Merno и в текущей папке (например, в «Загрузках»),
    /// и подброшенный туда файл запустился бы с правами администратора.
    /// </summary>
    public static string? Resolve(string? file)
    {
        return Resolve(file, new[] { Environment.SystemDirectory, System.IO.Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0"),
                                    Environment.GetFolderPath(Environment.SpecialFolder.Windows) });
    }

    internal static string? Resolve(string? file, IEnumerable<string> systemDirectories)
    {
        if (string.IsNullOrWhiteSpace(file)) return null;
        if (System.IO.Path.IsPathFullyQualified(file)) return File.Exists(file) ? file : null;
        if (file.Contains('\\') || file.Contains('/') || file.Contains(':')) return null;
        string name = System.IO.Path.HasExtension(file) ? file : file + ".exe";
        foreach (var dir in systemDirectories)
        {
            var p = System.IO.Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <param name="quiet">не писать ошибку в журнал — для проверок «есть ли такое», где «нет» — обычный ответ</param>
    public static (int Code, string Output) Run(string? file, string? args, int timeoutMs = 600_000, bool quiet = false) =>
        RunCancellable(file, args, timeoutMs, quiet, CancellationToken.None);

    internal static (int Code, string Output) RunCancellable(string? file, string? args, int timeoutMs, bool quiet, CancellationToken ct) =>
        WingetRequests.IsWinget(file)
            ? WingetRequests.Shared.Run(file!, args ?? "", timeoutMs, false, ms => RunCore(file, args, null, ms, quiet, ct), ct: ct)
            : RunCore(file, args, stdin: null, timeoutMs, quiet, ct);

    internal enum TimeoutAction { LeaveRunning, StopProcess, StopTree }

    internal static TimeoutAction OnTimeout(string file)
    {
        string name = System.IO.Path.GetFileName(file);
        if (name.Equals("dism.exe", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("sfc.exe", StringComparison.OrdinalIgnoreCase)) return TimeoutAction.LeaveRunning;
        return WingetRequests.IsWinget(file) ? TimeoutAction.StopProcess : TimeoutAction.StopTree;
    }

    private static void StopProcess(Process process, bool entireProcessTree)
    {
        try
        {
            process.Kill(entireProcessTree: entireProcessTree);
            if (!process.WaitForExit(2000)) Log.Warn("Процесс не подтвердил завершение после остановки.");
        }
        catch (InvalidOperationException) when (process.HasExited) { /* завершился до вызова Kill */ }
        catch (Exception ex) when (entireProcessTree)
        {
            try
            {
                process.Kill(entireProcessTree: false);
                if (!process.WaitForExit(2000)) Log.Warn("Процесс не подтвердил завершение после остановки.");
            }
            catch (InvalidOperationException) when (process.HasExited) { }
            catch (Exception innerEx) { Log.Warn($"Не удалось остановить процесс ({innerEx.GetType().Name})."); }
            Log.Skip($"Остановка дерева процессов: {ex.GetType().Name}");
        }
        catch (Exception ex) { Log.Warn($"Не удалось остановить процесс ({ex.GetType().Name})."); }
    }

    private static void StopTimedOutProcess(Process process, string file)
    {
        var action = OnTimeout(file);
        if (action == TimeoutAction.LeaveRunning)
        {
            Log.Warn("Превышено время ожидания. Обслуживание Windows может ещё выполняться.");
            return;
        }
        // У дочернего MSI/EXE может идти запись файлов. По умолчанию для winget останавливаем только сам winget.
        StopProcess(process, entireProcessTree: action == TimeoutAction.StopTree);
    }

    private static void ObserveReadFailure(Task task) =>
        task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

    private static (int Code, string Output) RunCore(string? file, string? args, string? stdin, int timeoutMs, bool quiet, CancellationToken ct = default)
    {
        file = Resolve(file);
        if (file == null) return (-1, "Программа недоступна или её путь небезопасен.");
        try
        {
            bool isPs = file.EndsWith("powershell.exe", StringComparison.OrdinalIgnoreCase);
            // winget при перенаправленном выводе пишет UTF-8, а не OEM-кодировку
            bool isWinget = System.IO.Path.GetFileName(file).StartsWith("winget", StringComparison.OrdinalIgnoreCase);
            var enc = isPs || isWinget ? new UTF8Encoding(false) : OemEncoding();
            var psi = new ProcessStartInfo(file, args ?? "")
            {
                UseShellExecute = false,
                WorkingDirectory = Environment.SystemDirectory,   // не «Загрузки» — оттуда могли бы подгрузиться чужие файлы
                CreateNoWindow = true,
                RedirectStandardInput = stdin != null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                StandardOutputEncoding = enc,
                StandardErrorEncoding = enc
            };
            if (stdin != null) psi.StandardInputEncoding = isPs ? new UTF8Encoding(false) : OemEncoding();
            ProcessEnvironment.Configure(psi);
            using var p = Process.Start(psi);
            if (p == null) return (-1, "не удалось запустить " + file);
            var outTask = BoundedOutput.ReadAsync(p.StandardOutput);
            var errTask = BoundedOutput.ReadAsync(p.StandardError);
            // исключения в задачах чтения всегда наблюдаем, чтобы не было UnobservedTaskException
            ObserveReadFailure(outTask);
            ObserveReadFailure(errTask);
            if (stdin != null)
            {
                try { p.StandardInput.Write(stdin); p.StandardInput.WriteLine(); }
                catch (IOException ex) { Log.Warn($"Не удалось передать данные процессу (0x{ex.HResult:X8})."); }
                finally
                {
                    try { p.StandardInput.Close(); }
                    catch (IOException ex) { Log.Skip($"Вход процесса закрыт (0x{ex.HResult:X8})."); }
                }
            }
            if (!WaitForExitWithCancel(p, timeoutMs, ct))
            {
                if (ct.IsCancellationRequested) StopProcess(p, entireProcessTree: true);
                else StopTimedOutProcess(p, file);
                return (-1, ct.IsCancellationRequested ? "Отменено." : TimedOut);
            }
            // Чтение потоков ограничено ожиданием ниже; дочерний процесс мог унаследовать pipe.
            try { Task.WaitAll(new[] { outTask, errTask }, 5000); }
            catch (AggregateException ex) { Log.Warn($"Ошибка чтения вывода процесса ({ex.GetBaseException().GetType().Name})."); }
            if (!outTask.IsCompletedSuccessfully || !errTask.IsCompletedSuccessfully || outTask.Result.Truncated || errTask.Result.Truncated) return (-1, "Вывод процесса неполный или превышает допустимый размер.");
            string stdout = outTask.Result.Text.Trim().TrimStart('\uFEFF');
            string stderr = errTask.Result.Text.Trim().TrimStart('\uFEFF');
            int code = p.ExitCode;
            if (stderr.Length > 0 && (code != 0 || isPs))
            {
                if (!quiet) Log.Write($"    {System.IO.Path.GetFileName(file)}: код {code}, есть диагностический вывод.");
                // вызывающему коду нужна причина ошибки, если обычного вывода нет
                if (stdout.Length == 0) stdout = stderr;
            }
            return (code, stdout);
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }

    private static bool WaitForExitWithCancel(Process process, int timeoutMs, CancellationToken ct)
    {
        if (!ct.CanBeCanceled) return process.WaitForExit(timeoutMs);
        if (ct.IsCancellationRequested) return false;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            process.WaitForExitAsync(timeoutCts.Token).GetAwaiter().GetResult();
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static bool WaitForExitWithCancelAndIdle(
        Process process,
        int timeoutMs,
        CancellationToken ct,
        int idleTimeoutMs,
        Func<long> getLastActivityTick)
    {
        if (idleTimeoutMs <= 0)
            return WaitForExitWithCancel(process, timeoutMs, ct);
        if (ct.IsCancellationRequested) return false;

        long deadline = Environment.TickCount64 + Math.Max(1, (long)timeoutMs);
        while (true)
        {
            long now = Environment.TickCount64;
            long totalRemaining = deadline - now;
            if (totalRemaining <= 0) return false;

            long lastActivity = getLastActivityTick();
            long idleElapsed = Math.Max(0, now - lastActivity);
            long idleRemaining = idleTimeoutMs - idleElapsed;
            if (idleRemaining <= 0) return false;

            int sliceMs = (int)Math.Min(Math.Min(totalRemaining, idleRemaining), int.MaxValue);
            try
            {
                using var sliceCts = ct.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                    : new CancellationTokenSource();
                sliceCts.CancelAfter(Math.Max(1, sliceMs));
                process.WaitForExitAsync(sliceCts.Token).GetAwaiter().GetResult();
                return true;
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested) return false;
            }
        }
    }

    private const string PsStdinCommand =
        "-NoProfile -NonInteractive -Command \"& { [Console]::InputEncoding=[Text.Encoding]::UTF8; $s=[Console]::In.ReadToEnd(); & ([ScriptBlock]::Create($s)) }\"";

    /// <summary>Выполнить PowerShell-скрипт (вывод и stdin в UTF-8, без EncodedCommand).</summary>
    public static (int Code, string Output) PS(string script, int timeoutMs = 600_000)
    {
        string full = PowerShellScript(script, stream: false);
        return RunCore(Resolve("powershell.exe"), PsStdinCommand, full, timeoutMs, quiet: false);
    }

    /// <summary>
    /// PowerShell с построчным выводом: каждая строка сразу отдаётся в onLine (фон-поток),
    /// поэтому долгая установка может показывать этап и текущий пункт, а не одно «работаю…».
    /// </summary>
    public static (int Code, string Output) PSStream(string script, Action<string> onLine, int timeoutMs = 600_000)
    {
        string full = PowerShellScript(script, stream: true);
        return RunStreamCore(Resolve("powershell.exe"), PsStdinCommand, full, onLine, timeoutMs);
    }

    /// <summary>Запуск программы с построчным выводом (UTF-8): каждая строка сразу уходит в onLine (фон-поток).
    /// Строки делятся и по «\r» — так затёртые «крутилки» не склеиваются с текстом.</summary>
    public static (int Code, string Output) RunStream(string? file, string? args, Action<string>? onLine, int timeoutMs = 600_000) =>
        RunStream(file, args, onLine, timeoutMs, CancellationToken.None);

    internal static (int Code, string Output) RunStream(string? file, string? args, Action<string>? onLine, int timeoutMs,
        CancellationToken ct, Func<bool>? installerStarted = null, int idleTimeoutMs = 0, Func<long>? getLastActivityTick = null) =>
        WingetRequests.IsWinget(file)
            ? WingetRequests.Shared.Run(file!, args ?? "", timeoutMs, true,
                ms => RunStreamCore(file, args, null, onLine, ms, ct: ct, installerStarted: installerStarted,
                    idleTimeoutMs: idleTimeoutMs, getLastActivityTick: getLastActivityTick),
                onLine != null, ct: ct)
            : RunStreamCore(file, args, stdin: null, onLine, timeoutMs, ct: ct, installerStarted: installerStarted,
                idleTimeoutMs: idleTimeoutMs, getLastActivityTick: getLastActivityTick);

    internal static (int Code, string Output) PSInstall(UpdateStop signal, string script, int timeoutMs,
        Action<string>? onLine = null) =>
        RunStreamCore(Resolve("powershell.exe"), PsStdinCommand,
            PowerShellScript(signal.Script + script, stream: true), onLine, timeoutMs, signal);

    private static (int Code, string Output) RunStreamCore(string? file, string? args, string? stdin, Action<string>? onLine,
        int timeoutMs, UpdateStop? installer = null, CancellationToken ct = default, Func<bool>? installerStarted = null,
        int idleTimeoutMs = 0, Func<long>? getLastActivityTick = null)
    {
        if (ct.IsCancellationRequested) return (-1, Cancelled);
        file = Resolve(file);
        if (file == null) return (-1, "Программа недоступна или её путь небезопасен.");
        Process? owned = null;
        try
        {
            bool isPs = file.EndsWith("powershell.exe", StringComparison.OrdinalIgnoreCase);
            var psi = new ProcessStartInfo(file, args ?? "")
            {
                UseShellExecute = false,
                WorkingDirectory = Environment.SystemDirectory,   // не «Загрузки» — оттуда могли бы подгрузиться чужие файлы
                CreateNoWindow = true,
                RedirectStandardInput = stdin != null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };
            if (stdin != null) psi.StandardInputEncoding = isPs ? new UTF8Encoding(false) : OemEncoding();
            ProcessEnvironment.Configure(psi);
            var p = owned = Process.Start(psi);
            if (p == null) return (-1, "не удалось запустить " + System.IO.Path.GetFileName(file));
            long lastOutputTick = Environment.TickCount64;
            void RecordOutput(string line, bool forward)
            {
                Volatile.Write(ref lastOutputTick, Environment.TickCount64);
                if (forward) Volatile.Read(ref onLine)?.Invoke(line);
            }
            var outTask = BoundedOutput.ReadAsync(p.StandardOutput,
                onLine == null && idleTimeoutMs <= 0 ? null : line => RecordOutput(line, forward: onLine != null));
            var errTask = BoundedOutput.ReadAsync(p.StandardError,
                (installer == null && onLine != null) || idleTimeoutMs > 0
                    ? line => RecordOutput(line, forward: installer == null && onLine != null)
                    : null);
            ObserveReadFailure(outTask);
            ObserveReadFailure(errTask);
            if (stdin != null)
            {
                try { p.StandardInput.Write(stdin); p.StandardInput.WriteLine(); }
                catch (IOException ex) { Log.Warn($"Не удалось передать данные процессу (0x{ex.HResult:X8})."); }
                finally
                {
                    try { p.StandardInput.Close(); }
                    catch (IOException ex) { Log.Skip($"Вход процесса закрыт (0x{ex.HResult:X8})."); }
                }
            }
            long EffectiveActivityTick()
            {
                long t = Volatile.Read(ref lastOutputTick);
                if (getLastActivityTick != null)
                {
                    long ext = getLastActivityTick();
                    if (ext > t) t = ext;
                }
                return t;
            }
            bool exited = WaitForExitWithCancelAndIdle(p, timeoutMs, ct, idleTimeoutMs, EffectiveActivityTick);
            if (!exited)
            {
                if (ct.IsCancellationRequested)
                {
                    Interlocked.Exchange(ref onLine, null);
                    if (installerStarted?.Invoke() == true)
                    {
                        _ = SystemOperation.FinishInstallerAsync(p);
                        owned = null;
                        return (-1, InstallerWaitCancelled);
                    }
                    StopProcess(p, entireProcessTree: true);
                    return (-1, Cancelled);
                }
                if (installer != null)
                {
                    Interlocked.Exchange(ref onLine, null);
                    installer.RequestStop();
                    _ = SystemOperation.FinishInstallerAsync(p);
                    owned = null;
                    Log.Warn("Превышено время ожидания. Установщик завершает текущее действие.");
                    return (-1, TimedOut);
                }
                // Ничего не выводящий установщик может продолжать запись. Сохраняем
                // процесс и блокировку до его выхода, как при отмене ожидания.
                if (installerStarted?.Invoke() == true)
                {
                    Interlocked.Exchange(ref onLine, null);
                    _ = SystemOperation.FinishInstallerAsync(p);
                    owned = null;
                    Log.Warn(InstallerStillRunning);
                    return (-1, TimedOut);
                }
                StopTimedOutProcess(p, file);
                if (WingetRequests.IsWinget(file) || idleTimeoutMs > 0) return (-1, TimedOut);
            }
            try { Task.WaitAll(new[] { outTask, errTask }, 5000); }
            catch (AggregateException ex) { Log.Warn($"Ошибка чтения вывода процесса ({ex.GetBaseException().GetType().Name})."); }
            if (!outTask.IsCompletedSuccessfully || !errTask.IsCompletedSuccessfully) return (-1, "Не удалось дочитать вывод процесса.");
            string output = (outTask.Result.Text + "\n" + errTask.Result.Text).Trim();
            return !exited || outTask.Result.Truncated || errTask.Result.Truncated ? (-1, output) : (p.ExitCode, output);
        }
        catch (Exception ex) { return (-1, ex.Message); }
        finally { owned?.Dispose(); }
    }

    public static string Sys32(string exe) => System.IO.Path.Combine(Environment.SystemDirectory, exe);

    internal static string PowerShellScript(string script, bool stream) =>
        "$env:PSModulePath='" + Esc(ProcessEnvironment.ModulePath) + "';" +
        "$ErrorActionPreference='Continue';" +
        "$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script;

    public static void Open(string target)
    {
        if (!Unelevated.Open(target)) Log.Warn("Не удалось открыть объект с обычными правами пользователя.");
    }

    /// <summary>Reveals a file or folder in Explorer without executing files.</summary>
    public static void Reveal(string target)
    {
        if (!Unelevated.RevealInExplorer(target)) Log.Warn("Не удалось показать объект в Проводнике.");
    }

    public static string Size(long b)
    {
        if (b < 0) return "неизвестно";
        if (b >= 1L << 30) return $"{b / (double)(1L << 30):0.00} ГБ";
        if (b >= 1L << 20) return $"{b / (double)(1L << 20):0} МБ";
        return $"{b / 1024.0:0} КБ";
    }

    /// <summary>Свободное место на диске одной строкой: «свободно 487 из 952 ГБ». Меньше 10 ГБ свободно — с одним знаком после запятой
    /// («свободно 3,4 из 59 ГБ»), чтобы не писать «0 из 59 ГБ». capital — с заглавной буквы, если строка начинает предложение.</summary>
    public static string FreeOf(long free, long total, bool capital = false)
    {
        const long Gb = 1L << 30;
        string f = free < 10 * Gb ? (Math.Floor(free / (double)Gb * 10) / 10).ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")) : (free >> 30).ToString();
        string text = $"свободно {f} из {total >> 30} ГБ";
        return capital ? char.ToUpper(text[0]) + text.Substring(1) : text;
    }

    /// <summary>Текст для строки в одинарных кавычках PowerShell. PowerShell считает кавычкой не только ', но и ‘ ’ ‚ ‛ —
    /// их тоже нужно удваивать, иначе имя файла с такой кавычкой выходит из строки и выполняется как код.</summary>
    public static string Esc(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        var sb = new StringBuilder(s.Length + 8);
        foreach (char c in s)
        {
            sb.Append(c);
            if (c == '\'' || c == '‘' || c == '’' || c == '‚' || c == '‛') sb.Append(c);
        }
        return sb.ToString();
    }
}
