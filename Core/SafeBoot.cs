// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Text.RegularExpressions;

namespace Merno.Core;

internal static class SafeBoot
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    internal static bool NormalBoot => GetSystemMetrics(67) == 0;
    internal static string PendingFile => Path.Combine(Log.DataDir, "safe-boot-entry.txt");
    internal static bool HasPending => File.Exists(PendingFile);
    internal static void Remember(string id) => AtomicFile.Write(PendingFile, id);
    internal static bool CleanupStored() => CleanupStored(PendingFile, Environment.IsPrivilegedProcess, NormalBoot,
        command => Sh.Run(Sh.Sys32("bcdedit.exe"), command, 20_000));

    internal static bool CleanupStored(string pendingFile, bool isPrivileged, bool normalBoot, Func<string, (int Code, string Output)> run)
    {
        if (!File.Exists(pendingFile)) return true;
        if (!isPrivileged) return false;
        bool removed = Cleanup(run, File.ReadAllText(pendingFile).Trim(), normalBoot);
        if (removed) File.Delete(pendingFile);
        return removed;
    }
    internal static bool Cleanup(Func<string, (int Code, string Output)> run, string? id, bool normal)
    {
        if (!normal) return false;
        if (!Regex.IsMatch(id ?? "", @"\A\{[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\}\z"))
            throw new IOException("Сведения о прошлом запуске в безопасном режиме повреждены.");
        var current = run("/enum {current} /v");
        var manager = run("/enum {bootmgr} /v");
        if (current.Code != 0 || manager.Code != 0 || current.Output.Contains(id!, StringComparison.OrdinalIgnoreCase) || manager.Output.Contains(id!, StringComparison.OrdinalIgnoreCase)) return false;
        var entry = run($"/enum {id} /v");
        if (entry.Code != 0)
        {
            var all = run("/enum all /v");
            return all.Code == 0 && !all.Output.Contains(id!, StringComparison.OrdinalIgnoreCase);
        }
        if (!entry.Output.Contains("Merno Safe Mode", StringComparison.Ordinal)) return false;
        return run($"/delete {id}").Code == 0;
    }
    // Отдельная запись BCD запускается через одноразовый bootsequence. Обычная запись не меняется,
    // возврат не зависит от входа пользователя и выполнения RunOnce в безопасном режиме.
    internal static string Prepare(Func<string, (int Code, string Output)> run, Action<string>? remember = null)
    {
        var copy = run("/copy {current} /d \"Merno Safe Mode\"");
        var match = Regex.Match(copy.Output ?? "", @"\{[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\}");
        if (copy.Code != 0 || !match.Success) throw new IOException("Не удалось подготовить запуск в безопасном режиме.");
        string id = match.Value;
        try
        {
            remember?.Invoke(id);
            foreach (var command in new[] { $"/set {id} safeboot minimal", $"/displayorder {id} /remove", $"/bootsequence {id}" })
                if (run(command).Code != 0) throw new IOException("Не удалось настроить запуск в безопасном режиме.");
            return id;
        }
        catch
        {
            if (run($"/delete {id}").Code != 0)
                throw new IOException("Подготовка безопасного режима не завершена. Не перезагружайте компьютер и проверьте параметры загрузки Windows.");
            throw;
        }
    }

    /// <summary>Temporarily pauses Windows Update for 1 day via UX\Settings so a safe-mode reboot does not stall on pending updates.</summary>
    internal static (bool Ok, string? Error) PauseUpdatesForOneDay()
    {
        if (!Environment.IsPrivilegedProcess)
            return (false, "Для паузы обновлений нужны права администратора.");
        try
        {
            const string key = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
            var now = DateTime.UtcNow;
            string start = now.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
            string end = now.AddDays(1).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
            bool ok = Reg.SetNoBackup("HKLM", key, "PauseUpdatesStartTime", start, Microsoft.Win32.RegistryValueKind.String)
                   && Reg.SetNoBackup("HKLM", key, "PauseUpdatesExpiryTime", end, Microsoft.Win32.RegistryValueKind.String)
                   && Reg.SetNoBackup("HKLM", key, "PauseFeatureUpdatesStartTime", start, Microsoft.Win32.RegistryValueKind.String)
                   && Reg.SetNoBackup("HKLM", key, "PauseFeatureUpdatesEndTime", end, Microsoft.Win32.RegistryValueKind.String)
                   && Reg.SetNoBackup("HKLM", key, "PauseQualityUpdatesStartTime", start, Microsoft.Win32.RegistryValueKind.String)
                   && Reg.SetNoBackup("HKLM", key, "PauseQualityUpdatesEndTime", end, Microsoft.Win32.RegistryValueKind.String);
            if (!ok) return (false, "Не удалось записать параметры паузы Windows Update.");
            Log.Ok($"Обновления Windows поставлены на паузу на 1 день (до {end}).");
            return (true, null);
        }
        catch (Exception ex)
        {
            Log.Warn("Пауза обновлений перед безопасным режимом: " + ex.Message);
            return (false, ex.Message);
        }
    }
}
