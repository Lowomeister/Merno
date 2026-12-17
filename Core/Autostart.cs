// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Merno.Core;

/// <summary>
/// Запуск Merno вместе с Windows — задание «Merno» в Планировщике (при входе, с наивысшими правами),
/// поэтому окна UAC при входе нет. Задание создаётся из XML: так можно снять ограничение «3 суток работы»
/// и запуск «только от сети», которые schtasks /SC ONLOGON ставит по умолчанию.
/// </summary>
public static class Autostart
{
    private const string TaskName = "Merno";
    private static string Schtasks => Sh.Sys32("schtasks.exe");
    private static string? Exe => Environment.ProcessPath;

    /// <summary>
    /// Задание запускает Merno с правами администратора без окна UAC. Поэтому оно указывает не туда, где Merno лежит
    /// случайно (Загрузки, Рабочий стол), а на защищённую папку установки (из HKLM\SOFTWARE\Merno\InstallDir
    /// или Program Files\Merno по умолчанию), которую меняет только администратор.
    /// </summary>
    private static string InstallDir => ProtectedCode.ResolveInstallDir();
    public static string InstalledExe => Path.Combine(InstallDir, "Merno.exe");

    /// <summary>Непроверенную переносную копию нельзя автоматически переносить в доверенное место.</summary>
    static string? EnsureInstalledCopy()
    {
        if ((string.Equals(Exe, InstalledExe, StringComparison.OrdinalIgnoreCase) || Updater.CanSelfUpdate(Exe)) &&
            ProtectedCode.IsTrustedInstalledFile(InstalledExe)) return InstalledExe;
        Log.Warn("Автозапуск работает только у установленного Merno. У копии, запущенной не из установки, его нет.");
        return null;
    }

    /// <summary>Путь программы в задании; null — задания нет.</summary>
    public static string? TaskCommand() =>
        TaskCommandFrom(
            () => TryReadTaskCommandCom(TaskName),
            () => Sh.Run(Schtasks, $"/Query /TN \"{TaskName}\" /XML", 15_000, quiet: true));

    internal static string? TaskCommandFrom(
        Func<(bool Handled, string? Command)> comQuery,
        Func<(int Code, string Output)> schtasksQuery)
    {
        var (handled, cmd) = comQuery();
        if (handled) return NormalizeTaskCommand(cmd);
        var (code, xml) = schtasksQuery();
        return code == 0 ? ParseTaskCommandXml(xml) : null;
    }

    internal static string? NormalizeTaskCommand(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string text = raw.Trim().Trim('"').Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>Извлекает путь исполняемого файла из XML задания Планировщика (узел Exec/Command).</summary>
    internal static string? ParseTaskCommandXml(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        string trimmed = xml.Trim().TrimStart('\uFEFF');
        if (trimmed.Length == 0) return null;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            using var sr = new StringReader(trimmed);
            using var reader = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(reader);
            var exec = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Exec");
            var cmd = exec?.Elements().FirstOrDefault(e => e.Name.LocalName == "Command")?.Value;
            return NormalizeTaskCommand(cmd);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Быстрое чтение команды задания через COM Schedule.Service без запуска PowerShell.</summary>
    internal static (bool Handled, string? Command) TryReadTaskCommandCom(string taskName)
    {
        if (string.IsNullOrWhiteSpace(taskName)) return (true, null);
        object? svcObj = null;
        object? rootObj = null;
        object? taskObj = null;
        object? defObj = null;
        object? actionsObj = null;
        object? actObj = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null) return (false, null);
            svcObj = Activator.CreateInstance(type);
            if (svcObj == null) return (false, null);
            dynamic svc = svcObj;
            svc.Connect();
            rootObj = svc.GetFolder("\\");
            if (rootObj == null) return (false, null);
            try
            {
                taskObj = ((dynamic)rootObj).GetTask(taskName);
            }
            catch (FileNotFoundException)
            {
                return (true, null);
            }
            catch (COMException cex) when (cex.HResult == unchecked((int)0x80070002) || cex.HResult == unchecked((int)0x80070003))
            {
                return (true, null);
            }
            if (taskObj == null) return (true, null);
            defObj = ((dynamic)taskObj).Definition;
            if (defObj == null) return (true, null);
            actionsObj = ((dynamic)defObj).Actions;
            if (actionsObj == null) return (true, null);
            dynamic actions = actionsObj;
            int count = (int)actions.Count;
            if (count <= 0) return (true, null);
            for (int i = 1; i <= count; i++)
            {
                actObj = actions[i];
                if (actObj == null) continue;
                try
                {
                    dynamic act = actObj;
                    if ((int)act.Type == 0) // TASK_ACTION_EXEC = 0
                        return (true, NormalizeTaskCommand((string?)act.Path));
                }
                finally
                {
                    Marshal.ReleaseComObject(actObj);
                    actObj = null;
                }
            }
            return (true, null);
        }
        catch
        {
            return (false, null);
        }
        finally
        {
            if (actObj != null) try { Marshal.ReleaseComObject(actObj); } catch { }
            if (actionsObj != null) try { Marshal.ReleaseComObject(actionsObj); } catch { }
            if (defObj != null) try { Marshal.ReleaseComObject(defObj); } catch { }
            if (taskObj != null) try { Marshal.ReleaseComObject(taskObj); } catch { }
            if (rootObj != null) try { Marshal.ReleaseComObject(rootObj); } catch { }
            if (svcObj != null) try { Marshal.ReleaseComObject(svcObj); } catch { }
        }
    }

    public static bool IsEnabled() => TaskCommand() != null;

    public static bool Enable(string? targetUserSid = null)
    {
        string? exe = EnsureInstalledCopy();
        if (string.IsNullOrEmpty(exe)) return false;   // причину EnsureInstalledCopy уже записал в журнал
        string user = !string.IsNullOrWhiteSpace(targetUserSid) && targetUserSid.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
            ? targetUserSid.Trim()
            : System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        string X(string s) => SecurityElement.Escape(s);
        string xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>Запуск Merno в трее при входе в Windows</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{X(user)}</UserId>
      <Delay>PT30S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{X(user)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>""{X(exe)}""</Command>
      <Arguments>--tray</Arguments>
      <WorkingDirectory>{X(Path.GetDirectoryName(exe) ?? InstallDir)}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";
        // не %TEMP%: оттуда файл мог бы подменить любой процесс пользователя до того, как schtasks его прочтёт
        string file;
        try { file = Path.Combine(Log.NewWorkDir("task"), "merno-task.xml"); }
        catch (Exception ex) { Log.Warn("Не удалось включить автозапуск: " + ex.Message); return false; }
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            var (code, outp) = Sh.Run(Schtasks, $"/Create /TN \"{TaskName}\" /XML \"{file}\" /F", 30_000);
            if (code == 0)
            {
                HardenTaskFile();
                Log.Ok("Автозапуск включён: Merno будет запускаться вместе с компьютером");
                return true;
            }
            Log.Warn("Не удалось включить автозапуск: " + outp);
            return false;
        }
        catch (Exception ex) { Log.Warn("Не удалось включить автозапуск: " + ex.Message); return false; }
        finally { try { File.Delete(file); } catch { } }
    }

    /// <summary>
    /// Задача запускает Merno с HighestAvailable, то есть даёт администратора без UAC. Если стандартный пользователь
    /// сможет изменить её файл, он получит администратора при следующем входе. Явный DACL: менять — только SYSTEM и
    /// администраторы, читать — пользователи. Ошибка не отменяет автозапуск: она только пишется в журнал.
    /// </summary>
    static void HardenTaskFile()
    {
        try
        {
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Tasks", TaskName);
            if (!File.Exists(file)) return;
            var (code, outp) = Sh.Run(Sh.Sys32("icacls.exe"),
                $"\"{file}\" /inheritance:r /grant:r *S-1-5-18:(F) *S-1-5-32-544:(F) *S-1-5-32-545:(R)", 15_000);
            if (code == 0) Log.Ok("Права задачи автозапуска ограничены: менять её могут только администраторы");
            else Log.Warn("Не удалось ограничить права задачи автозапуска: " + outp);
        }
        catch (Exception ex) { Log.Warn("Не удалось ограничить права задачи автозапуска: " + ex.Message); }
    }

    public static bool Disable()
    {
        if (TaskCommand() == null) return true;
        var (code, outp) = Sh.Run(Schtasks, $"/Delete /TN \"{TaskName}\" /F", 30_000);
        if (code == 0)
        {
            Log.Ok("Автозапуск выключен");
            return true;
        }
        Log.Warn("Не удалось выключить автозапуск: " + outp);
        return false;
    }

    /// <summary>Задание должно указывать на копию в Program Files, а копия — быть не старше запущенного Merno.
    /// Старые задания (на Загрузки, Рабочий стол…) переводятся на защищённую копию. Возвращает, есть ли задание.</summary>
    public static bool Sync() => SyncDetailed().Enabled;

    /// <summary>Synchronizes the autostart task and reports whether an unsafe task remains (e.g., in non-admin mode).</summary>
    public static (bool Enabled, bool UnsafeTask) SyncDetailed() =>
        SyncFrom(
            TaskCommand(),
            ProtectedCode.IsTrustedInstalledFile(InstalledExe),
            Environment.IsPrivilegedProcess,
            Disable,
            HardenTaskFile);

    internal static (bool Enabled, bool UnsafeTask) SyncFrom(
        string? cmd, bool trustedInstall, bool isPrivileged, Func<bool> disable, Action harden)
    {
        if (cmd == null) return (false, false);
        if (!string.Equals(cmd, InstalledExe, StringComparison.OrdinalIgnoreCase) || !trustedInstall)
        {
            if (!isPrivileged)
            {
                Log.Warn("Обнаружен небезопасный автозапуск Merno, но для его отключения нужны права администратора.");
                return (false, true);
            }
            Log.Warn("Небезопасный автозапуск Merno отключается: путь или разрешения не прошли проверку.");
            if (!disable())
            {
                Log.Warn("Не удалось отключить небезопасное задание Merno. Удалите его в Планировщике заданий.");
                return (false, true);
            }
            return (false, false);
        }
        if (isPrivileged) harden();
        return (true, false);
    }
}
