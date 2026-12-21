// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows;
using Merno.Core;

namespace Merno;

/// <summary>
/// Граница UAC для неадминистративного UI: массовые действия идут в elevated job через именованный канал,
/// остальные изменения — через явный перезапуск Merno от администратора.
/// </summary>
internal static class Elevation
{
    /// <summary>Optional callback returning true when the main window has active background/elevated tasks.</summary>
    public static Func<bool>? IsBusyCheck { get; set; }

    /// <summary>Returns the trusted root native Merno.exe launcher, or null if not running from a trusted installation.</summary>
    internal static string? TryGetTrustedLauncher() =>
        TryGetTrustedLauncher(Autostart.InstalledExe, ProtectedCode.IsTrustedInstalledFile);

    internal static string? TryGetTrustedLauncher(string installedExe, Func<string?, bool> isTrusted) =>
        !string.IsNullOrEmpty(installedExe) && isTrusted(installedExe) ? installedExe : null;

    /// <summary>Returns the executable for an explicit interactive restart by the user.</summary>
    internal static string? TryGetRestartTarget()
    {
        string? self = Environment.ProcessPath;
        return ChooseRestartTarget(self, TryGetTrustedLauncher(), Updater.CanSelfUpdate(self), File.Exists);
    }

    /// <summary>
    /// Установленная сборка запущена из versions\ и перезапускается через доверенный внешний Merno.exe.
    /// Самостоятельная (dev) сборка перезапускает себя: старая установленная копия не должна молча подменять её.
    /// </summary>
    internal static string? ChooseRestartTarget(string? currentExe, string? trustedLauncher, bool currentIsInstalledPayload, Func<string, bool> fileExists)
    {
        bool usableCurrent = !string.IsNullOrWhiteSpace(currentExe) &&
            currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && fileExists(currentExe);
        if (usableCurrent && !currentIsInstalledPayload) return currentExe;
        if (!string.IsNullOrWhiteSpace(trustedLauncher)) return trustedLauncher;
        return usableCurrent ? currentExe : null;
    }

    /// <summary>true — можно выполнять в текущем процессе; false — пользователь отказался/нужен перезапуск.</summary>
    public static bool Ensure(string what)
    {
        if (App.IsAdmin) return true;
        if (TryGetRestartTarget() == null)
        {
            MessageBox.Show(
                $"Для действия «{what}» нужны права администратора. Не удалось найти исполняемый файл Merno.",
                "Merno", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (IsBusyCheck?.Invoke() == true)
        {
            MessageBox.Show(
                "Сначала дождитесь завершения текущих задач, а затем повторите действие.",
                "Merno", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        var answer = MessageBox.Show(
            $"Для действия «{what}» нужны права администратора. Перезапустить Merno от администратора?",
            "Merno", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) RestartAsAdmin();
        return false;
    }

    public static void RestartAsAdmin()
    {
        string? launcher = TryGetRestartTarget();
        if (launcher == null)
        {
            MessageBox.Show(
                "Не удалось определить исполняемый файл Merno для перезапуска с правами администратора.",
                "Merno", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (IsBusyCheck?.Invoke() == true)
        {
            MessageBox.Show(
                "Сначала дождитесь завершения текущих задач, а затем перезапустите Merno от администратора.",
                "Merno", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            var psi = new ProcessStartInfo(launcher)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"--updated {Environment.ProcessId} --mode-switched"
            };
            Process.Start(psi);
            App.ForceExit = true;
            Application.Current?.Shutdown();
        }
        catch (Exception ex)
        {
            Log.Warn("RestartAsAdmin: " + ex.Message);
            MessageBox.Show("Запуск с правами администратора отменён или не удался. Попробуйте ещё раз.",
                "Merno", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public static void RestartAsUser()
    {
        if (!App.IsAdmin) return;
        string? launcher = TryGetRestartTarget();
        if (launcher == null)
        {
            MessageBox.Show(
                "Не удалось определить исполняемый файл Merno для перезапуска в обычном режиме.",
                "Merno", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (IsBusyCheck?.Invoke() == true)
        {
            MessageBox.Show(
                "Сначала дождитесь завершения текущих задач, а затем выйдите из режима администратора.",
                "Merno", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (Unelevated.RunAndWait(launcher, $"--updated {Environment.ProcessId} --mode-switched", 0, out int err))
        {
            App.ForceExit = true;
            Application.Current?.Shutdown();
            return;
        }
        if (err != Unelevated.ErrorElevationRequired)
            Log.Warn($"RestartAsUser: код {err}");
        string reason = err == Unelevated.ErrorElevationRequired
            ? "Контроль учётных записей отключён в Windows — Проводник уже работает с правами администратора, поэтому запустить обычный процесс нельзя."
            : "Не удалось запустить Merno в обычном режиме. Подробности записаны в журнал.";
        MessageBox.Show(reason, "Merno", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    internal static PipeSecurity CreatePipeSecurity()
    {
        var security = new PipeSecurity();
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User != null)
            security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return security;
    }

    internal static ElevatedResult RunPipeServerExchange(Stream stream, ElevatedJob job, Action<string>? onStatus, Action<string, LogLevel>? onLog, CancellationToken ct) =>
        RunPipeServerExchange(stream, job, onStatus, onLog, onStage: null, idleTimeout: Timeout.InfiniteTimeSpan, ct: ct);

    internal static ElevatedResult RunPipeServerExchange(
        Stream stream,
        ElevatedJob job,
        Action<string>? onStatus,
        Action<string, LogLevel>? onLog,
        Action<ElevatedStageEvent>? onStage,
        TimeSpan idleTimeout,
        CancellationToken ct)
    {
        var utf8 = new UTF8Encoding(false);
        using var writer = new StreamWriter(stream, utf8, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(stream, utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

        writer.WriteLine(JsonSerializer.Serialize(job));

        // Cooperative cancellation: send a cancel control message so helper finishes the active installer/DISM and stops before the next item.
        using var cancelReg = ct.Register(() =>
        {
            try { writer.WriteLine("{\"Kind\":\"cancel\"}"); } catch { }
        });

        ElevatedResult? finalResult = null;
        while (true)
        {
            string? line;
            if (idleTimeout != Timeout.InfiniteTimeSpan && idleTimeout > TimeSpan.Zero)
            {
                using var idleCts = new CancellationTokenSource(idleTimeout);
                try
                {
                    line = reader.ReadLineAsync(idleCts.Token).AsTask().GetAwaiter().GetResult();
                }
                catch (OperationCanceledException) when (idleCts.IsCancellationRequested)
                {
                    return new() { Ok = false, Message = "Фоновая служба Merno перестала отвечать (нет активности более 30 минут). Закройте текущую задачу и попробуйте ещё раз." };
                }
            }
            else
            {
                try
                {
                    line = reader.ReadLineAsync(ct).AsTask().GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    return finalResult ?? new() { Ok = false, Message = "Операция отменена." };
                }
            }
            if (line == null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var msg = JsonSerializer.Deserialize<ElevatedPipeMessage>(line);
                if (msg == null) continue;
                switch (msg.Kind)
                {
                    case "status":
                        if (!string.IsNullOrWhiteSpace(msg.Message)) onStatus?.Invoke(msg.Message);
                        break;
                    case "log":
                        if (!string.IsNullOrWhiteSpace(msg.Message))
                        {
                            var level = Enum.IsDefined(typeof(LogLevel), msg.Level) ? (LogLevel)msg.Level : LogLevel.Info;
                            onLog?.Invoke(msg.Message, level);
                        }
                        break;
                    case "stage":
                        if (msg.Stage != null) onStage?.Invoke(msg.Stage);
                        break;
                    case "result":
                        finalResult = msg.Result;
                        return finalResult ?? new() { Ok = false, Message = "Не удалось получить итог операции. Попробуйте ещё раз." };
                }
            }
            catch { /* игнорируем повреждённую строку прогресса */ }
        }
        return finalResult ?? new() { Ok = false, Message = "Не удалось получить итог операции. Попробуйте ещё раз." };
    }

    /// <summary>Выполнить job: в административном процессе сразу, в обычном — через UAC и именованный канал helper-процесса.</summary>
    public static ElevatedResult Run(
        ElevatedJob job,
        Action<string>? onStatus = null,
        Action<string, LogLevel>? onLog = null,
        Action<ElevatedStageEvent>? onStage = null,
        CancellationToken cancel = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(job.InitiatorSid))
                job.InitiatorSid = WindowsIdentity.GetCurrent().User?.Value;
            if (string.IsNullOrWhiteSpace(job.InitiatorProfile))
                job.InitiatorProfile = CleanupPaths.Profile;
        }
        catch { }

        if (App.IsAdmin) return ElevatedJobRunner.Execute(job, onStatus, onStage, cancel);
        string? launcher = TryGetTrustedLauncher();
        if (launcher == null)
            return new() { Ok = false, Message = "Повышение прав доступно только для установленной версии Merno." };

        string pipeName = ElevatedJobRunner.NewPipeName();
        try
        {
            using var server = NamedPipeServerStreamAcl.Create(
                pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                65536,
                65536,
                CreatePipeSecurity());

            var psi = new ProcessStartInfo(launcher)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"{ElevatedJobRunner.PipeArg} {pipeName}"
            };
            using var process = Process.Start(psi);
            if (process == null) return new() { Ok = false, Message = "Не удалось запустить действие с правами администратора. Попробуйте ещё раз." };

            using (var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            {
                var connectTask = server.WaitForConnectionAsync(connectCts.Token);
                var exitTask = process.WaitForExitAsync(connectCts.Token);
                var completed = Task.WhenAny(connectTask, exitTask).GetAwaiter().GetResult();
                if (completed != connectTask)
                    return new() { Ok = false, Message = "Фоновая служба Merno завершилась раньше времени. Попробуйте повторить действие." };
                connectTask.GetAwaiter().GetResult();
            }

            // Idle timeout (30 min without any status/log/stage activity) instead of killing long-running installers/DISM.
            var result = RunPipeServerExchange(server, job, onStatus, onLog, onStage, TimeSpan.FromMinutes(30), cancel);

            try { process.WaitForExit(10_000); } catch { }
            return result;
        }
        catch (Exception ex)
        {
            Log.Warn("ElevatedJob: " + ex.Message);
            return new() { Ok = false, Message = "Запуск с правами администратора отменён или не удался. Попробуйте ещё раз." };
        }
    }
}
