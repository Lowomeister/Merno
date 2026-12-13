// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Diagnostics;
using System.IO;
using System.Windows;
using Merno.Core;

namespace Merno;

/// <summary>
/// Граница UAC для неадминистративного UI: массовые действия идут в elevated job,
/// остальные изменения — через явный перезапуск Merno от администратора.
/// </summary>
internal static class Elevation
{
    /// <summary>true — можно выполнять в текущем процессе; false — пользователь отказался/нужен перезапуск.</summary>
    public static bool Ensure(string what)
    {
        if (App.IsAdmin) return true;
        var answer = MessageBox.Show(
            $"Для действия «{what}» нужны права администратора. Перезапустить Merno от администратора?",
            "Merno", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) RestartAsAdmin();
        return false;
    }

    public static void RestartAsAdmin()
    {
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

    /// <summary>Повышенный запуск — через нативный запускатель: он очищает env до CLR.</summary>
    static string Launcher => File.Exists(Autostart.InstalledExe) ? Autostart.InstalledExe : Environment.ProcessPath;

    /// <summary>Выполнить job: в административном процессе сразу, в обычном — через UAC и elevated helper.</summary>
    public static ElevatedResult Run(ElevatedJob job)
    {
        if (App.IsAdmin) return ElevatedJobRunner.Execute(job);
        string temp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp");
        try { Directory.CreateDirectory(temp); } catch { }
        string jobFile = Path.Combine(temp, "merno-job-" + Guid.NewGuid().ToString("N") + ".json");
        string resultFile = Path.Combine(temp, "merno-result-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(jobFile, System.Text.Json.JsonSerializer.Serialize(job));
            var psi = new ProcessStartInfo(Launcher)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"--elevated-job \"{jobFile}\" \"{resultFile}\""
            };
            using var process = Process.Start(psi);
            if (process == null) return new() { Ok = false, Message = "Не удалось запустить helper." };
            if (!process.WaitForExit(30 * 60_000))
            {
                try { process.Kill(true); } catch { }
                return new() { Ok = false, Message = "Операция не завершилась за 30 минут." };
            }
            if (!File.Exists(resultFile)) return new() { Ok = false, Message = "Helper не вернул результат." };
            return System.Text.Json.JsonSerializer.Deserialize<ElevatedResult>(File.ReadAllText(resultFile))
                   ?? new() { Ok = false, Message = "Пустой результат helper." };
        }
        catch (Exception ex)
        {
            return new() { Ok = false, Message = "Запуск с правами администратора отменён или не удался: " + ex.Message };
        }
        finally
        {
            try { File.Delete(jobFile); } catch { }
            try { File.Delete(resultFile); } catch { }
        }
    }
}
