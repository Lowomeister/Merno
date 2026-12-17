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

    /// <summary>true — можно выполнять в текущем процессе; false — пользователь отказался/нужен перезапуск.</summary>
    public static bool Ensure(string what)
    {
        if (App.IsAdmin) return true;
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
        if (IsBusyCheck?.Invoke() == true)
        {
            MessageBox.Show(
                "Сначала дождитесь завершения текущих задач, а затем перезапустите Merno от администратора.",
                "Merno", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            var psi = new ProcessStartInfo(Launcher)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"--updated {Environment.ProcessId}"
            };
            Process.Start(psi);
            App.ForceExit = true;
            Application.Current?.Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Запуск с правами администратора отменён или не удался.\n\n" + ex.Message,
                "Merno", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Повышенный запуск — текущего запущенного Merno.exe (или установленного, если путь недоступен).</summary>
    static string Launcher => !string.IsNullOrEmpty(Environment.ProcessPath) && File.Exists(Environment.ProcessPath)
        ? Environment.ProcessPath
        : Autostart.InstalledExe;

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

    internal static ElevatedResult RunPipeServerExchange(Stream stream, ElevatedJob job, Action<string>? onStatus, Action<string, LogLevel>? onLog, CancellationToken ct)
    {
        var utf8 = new UTF8Encoding(false);
        using var writer = new StreamWriter(stream, utf8, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(stream, utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

        writer.WriteLine(JsonSerializer.Serialize(job));

        ElevatedResult? finalResult = null;
        while (!ct.IsCancellationRequested)
        {
            string? line = reader.ReadLineAsync(ct).AsTask().GetAwaiter().GetResult();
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
                    case "result":
                        finalResult = msg.Result;
                        return finalResult ?? new() { Ok = false, Message = "Пустой результат helper." };
                }
            }
            catch { /* игнорируем повреждённую строку прогресса */ }
        }
        return finalResult ?? new() { Ok = false, Message = "Helper не вернул результат." };
    }

    /// <summary>Выполнить job: в административном процессе сразу, в обычном — через UAC и именованный канал helper-процесса.</summary>
    public static ElevatedResult Run(ElevatedJob job, Action<string>? onStatus = null, Action<string, LogLevel>? onLog = null)
    {
        if (App.IsAdmin) return ElevatedJobRunner.Execute(job, onStatus);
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

            var psi = new ProcessStartInfo(Launcher)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"{ElevatedJobRunner.PipeArg} {pipeName}"
            };
            using var process = Process.Start(psi);
            if (process == null) return new() { Ok = false, Message = "Не удалось запустить helper." };

            using (var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            {
                var connectTask = server.WaitForConnectionAsync(connectCts.Token);
                var exitTask = process.WaitForExitAsync(connectCts.Token);
                var completed = Task.WhenAny(connectTask, exitTask).GetAwaiter().GetResult();
                if (completed != connectTask)
                    return new() { Ok = false, Message = "Helper завершился до подключения к каналу." };
                connectTask.GetAwaiter().GetResult();
            }

            using var runCts = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            ElevatedResult result;
            try
            {
                result = RunPipeServerExchange(server, job, onStatus, onLog, runCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                return new() { Ok = false, Message = "Операция не завершилась за 30 минут." };
            }

            try { process.WaitForExit(10_000); } catch { }
            return result;
        }
        catch (Exception ex)
        {
            return new() { Ok = false, Message = "Запуск с правами администратора отменён или не удался: " + ex.Message };
        }
    }
}
