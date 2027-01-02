// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Management;

namespace Merno.Core;

/// <summary>Прямые WMI/CIM-запросы через System.Management без запуска powershell.exe.</summary>
internal static class Wmi
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    public static bool TryQuery(string wql, Action<ManagementBaseObject> onRow, string? scopePath = null)
    {
        try
        {
            var options = new System.Management.EnumerationOptions
            {
                Timeout = DefaultTimeout,
                ReturnImmediately = true,
                Rewindable = false
            };
            var scope = new ManagementScope(scopePath ?? @"root\cimv2");
            scope.Options.Timeout = DefaultTimeout;
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(wql), options);
            using var results = searcher.Get();
            foreach (ManagementBaseObject row in results)
            {
                using (row) onRow(row);
            }
            return true;
        }
        catch { return false; }
    }

    public static string Str(ManagementBaseObject row, string property)
    {
        try { return row[property]?.ToString()?.Trim() ?? ""; }
        catch { return ""; }
    }

    public static int Int(ManagementBaseObject row, string property, int fallback = 0)
    {
        try
        {
            var value = row[property];
            return value == null ? fallback : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch { return fallback; }
    }

    public static ulong ULong(ManagementBaseObject row, string property, ulong fallback = 0)
    {
        try
        {
            var value = row[property];
            return value == null ? fallback : Convert.ToUInt64(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch { return fallback; }
    }

    public static bool? Bool(ManagementBaseObject row, string property)
    {
        try
        {
            var value = row[property];
            return value == null ? null : Convert.ToBoolean(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch { return null; }
    }

    public static DateTime? Date(ManagementBaseObject row, string property)
    {
        try
        {
            var raw = row[property]?.ToString();
            return string.IsNullOrWhiteSpace(raw) ? null : ManagementDateTimeConverter.ToDateTime(raw);
        }
        catch { return null; }
    }
}
