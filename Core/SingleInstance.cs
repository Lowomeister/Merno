// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Merno.Core;

/// <summary>
/// Одна копия Merno на пользователя и сеанс. Мьютекс — в Global с явным DACL
/// (администраторы/SYSTEM/текущий пользователь): чужой пользователь не сможет занять имя
/// и помешать запуску. Если имя уже занято объектом другого владельца, защита от второй
/// копии отключается (fail-open), чтобы это не превращалось в отказ в запуске.
/// </summary>
internal static class SingleInstance
{
    internal const string LocalName = @"Local\Merno.SingleInstance";

    /// <summary>Имя мьютекса для текущего пользователя и сеанса.</summary>
    internal static string ActiveName
    {
        get
        {
            var sid = WindowsIdentity.GetCurrent().User?.Value ?? "unknown";
            int session = Process.GetCurrentProcess().SessionId;
            return $@"Global\Merno.SingleInstance.{sid}.{session.ToString(CultureInfo.InvariantCulture)}";
        }
    }

    internal static Mutex Create(out bool created, out bool global)
    {
        string name = ActiveName;
        try
        {
            var security = Security();
            var mutex = MutexAcl.Create(true, name, out created, security);
            if (!created && !TrustedOwner(mutex))
            {
                // имя занял объект другого пользователя/службы — не даём превратить это в отказ в запуске
                mutex.Dispose();
                throw new UnauthorizedAccessException("Мьютекс принадлежит другому пользователю.");
            }
            global = true;
            return mutex;
        }
        catch
        {
            // Global недоступен (политика, чужой объект): остаётся Local-мьютекс этого сеанса.
            global = false;
            return new Mutex(true, LocalName, out created);
        }
    }

    /// <summary>DACL без наследования: полный доступ только администраторам, SYSTEM и текущему пользователю.</summary>
    private static MutexSecurity Security()
    {
        var security = new MutexSecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in new[]
        {
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            WindowsIdentity.GetCurrent().User
        })
        {
            if (sid != null)
                security.AddAccessRule(new MutexAccessRule(sid, MutexRights.FullControl, AccessControlType.Allow));
        }
        return security;
    }

    /// <summary>Владелец существующего мьютекса — текущий пользователь, SYSTEM или администраторы.</summary>
    private static bool TrustedOwner(Mutex mutex)
    {
        try
        {
            var owner = mutex.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner == null) return false;
            var me = WindowsIdentity.GetCurrent().User;
            if (me != null && owner.Equals(me)) return true;
            if (owner.Equals(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null))) return true;
            if (owner.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null))) return true;
            return false;
        }
        catch { return false; }
    }

    /// <summary>
    /// Companion Local\ mutex held only while this process owns the primary Global\ single-instance mutex.
    /// Allows Inno Setup (running elevated in the same session) to detect a running Merno instance via
    /// CheckForMutexes('Local\Merno.SingleInstance') without weakening single-instance DoS protection.
    /// </summary>
    internal static Mutex? CreateInstallerSignal()
    {
        try
        {
            return MutexAcl.Create(false, LocalName, out _, Security());
        }
        catch
        {
            try { return new Mutex(false, LocalName); }
            catch { return null; }
        }
    }

    /// <summary>PID из <c>--updated &lt;pid&gt;</c> или <c>--restart &lt;pid&gt;</c>; 0 — аргумента нет или он некорректный.</summary>
    internal static int UpdatedPid(string[]? args)
    {
        var list = args ?? Array.Empty<string>();
        int i = Array.FindIndex(list, a =>
            a.Equals("--updated", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--restart", StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= list.Length || !int.TryParse(list[i + 1], out int pid) || pid <= 0) return 0;
        return pid;
    }

    /// <summary>Дождаться старой копии при обновлении, даже если она держит старое имя мьютекса.</summary>
    internal static void WaitForOldProcess(string[]? args)
    {
        int pid = UpdatedPid(args);
        if (pid <= 0 || pid == Environment.ProcessId) return;
        try
        {
            using var old = Process.GetProcessById(pid);
            if (!old.ProcessName.Equals("Merno", StringComparison.OrdinalIgnoreCase)) return;
            if (!old.WaitForExit(30_000))
            {
                try { old.Kill(); } catch { }
                try { old.WaitForExit(5_000); } catch { }
            }
        }
        catch { /* процесса уже нет */ }
    }
}
