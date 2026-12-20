// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Globalization;
using Microsoft.Win32;

namespace Merno.Core;

/// <summary>Result of checking previously applied tweaks against current live system state.</summary>
public sealed record TweakDriftCheckResult(
    bool Checked,
    bool BuildChanged,
    string? PreviousBuild,
    string? CurrentBuild,
    IReadOnlyList<Tweak> Drifted);

/// <summary>Single technical detail line describing a registry value, service, scheduled task, or script action.</summary>
public sealed record TweakDetailEntry(string Kind, string Target, string Change);

/// <summary>Tracks user-applied tweaks across Windows builds and detects drifted settings without reverting silently.</summary>
public static class TweakDrift
{
    public static string BuildSnapshot(SysInfo? s)
    {
        if (s == null || s.Build <= 0) return "";
        return s.Ubr > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{s.Build}.{s.Ubr}")
            : s.Build.ToString(CultureInfo.InvariantCulture);
    }

    public static bool HasOsBuildChanged(string? previousBuild, string? currentBuild)
    {
        if (string.IsNullOrWhiteSpace(previousBuild) || string.IsNullOrWhiteSpace(currentBuild))
            return false;
        return !string.Equals(previousBuild.Trim(), currentBuild.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool ShouldCheckDrift(
        IReadOnlyCollection<string>? appliedIds,
        string? previousBuild,
        string? currentBuild,
        bool manualCheck)
    {
        if (appliedIds == null || appliedIds.Count == 0)
            return false;
        return manualCheck || HasOsBuildChanged(previousBuild, currentBuild);
    }

    public static List<Tweak> DetectDrift(
        IEnumerable<Tweak> catalog,
        IReadOnlyCollection<string>? appliedIds,
        Func<Tweak, bool> isApplicable,
        Func<Tweak, bool> isApplied)
    {
        var drifted = new List<Tweak>();
        if (catalog == null || appliedIds == null || appliedIds.Count == 0)
            return drifted;

        var tracked = new HashSet<string>(appliedIds.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.OrdinalIgnoreCase);
        if (tracked.Count == 0)
            return drifted;

        foreach (var tweak in catalog)
        {
            if (string.IsNullOrWhiteSpace(tweak.Id) || !tracked.Contains(tweak.Id))
                continue;

            bool applicable = false;
            try { applicable = isApplicable(tweak); } catch { applicable = false; }
            if (!applicable)
                continue;

            bool applied = false;
            try { applied = isApplied(tweak); } catch { applied = false; }
            if (!applied)
                drifted.Add(tweak);
        }

        return drifted;
    }

    public static TweakDriftCheckResult Check(
        IEnumerable<Tweak> catalog,
        AppSettings settings,
        Ctx ctx,
        bool manualCheck,
        Func<Tweak, bool>? isAppliedOverride = null)
    {
        string currentBuild = BuildSnapshot(ctx?.S);
        string? previousBuild = settings?.LastOsBuild;
        bool buildChanged = HasOsBuildChanged(previousBuild, currentBuild);
        var appliedIds = settings?.AppliedTweakIds;

        if (!ShouldCheckDrift(appliedIds, previousBuild, currentBuild, manualCheck))
            return new TweakDriftCheckResult(false, buildChanged, previousBuild, currentBuild, Array.Empty<Tweak>());

        var drifted = DetectDrift(
            catalog,
            appliedIds,
            t => t.Applicable(ctx?.S),
            isAppliedOverride ?? (t => t.IsApplied(ctx)));

        return new TweakDriftCheckResult(true, buildChanged, previousBuild, currentBuild, drifted);
    }

    public static void RecordTweakChanges(
        AppSettings settings,
        IEnumerable<string>? appliedIds,
        IEnumerable<string>? revertedIds,
        string? currentBuild)
    {
        if (settings == null) return;

        var list = settings.AppliedTweakIds ?? new List<string>();
        var set = new HashSet<string>(list.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.OrdinalIgnoreCase);

        if (revertedIds != null)
        {
            foreach (var id in revertedIds)
            {
                if (!string.IsNullOrWhiteSpace(id))
                    set.Remove(id.Trim());
            }
        }

        if (appliedIds != null)
        {
            foreach (var id in appliedIds)
            {
                if (!string.IsNullOrWhiteSpace(id))
                    set.Add(id.Trim());
            }
        }

        settings.AppliedTweakIds = set.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
        if (!string.IsNullOrWhiteSpace(currentBuild))
            settings.LastOsBuild = currentBuild.Trim();
    }

    public static bool IsModified(
        string tweakId,
        bool isCurrentlyApplied,
        bool hasPendingChange,
        IReadOnlyCollection<string>? trackedAppliedIds)
    {
        if (isCurrentlyApplied || hasPendingChange)
            return true;
        if (string.IsNullOrWhiteSpace(tweakId) || trackedAppliedIds == null || trackedAppliedIds.Count == 0)
            return false;
        return trackedAppliedIds.Any(id => string.Equals(id, tweakId, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Builds human-readable technical details (registry paths, values, services, tasks) for a tweak.</summary>
public static class TweakTechnicalDetails
{
    public static List<TweakDetailEntry> BuildLive(Tweak tweak, SysInfo? sysInfo) =>
        Build(
            tweak,
            sysInfo,
            readReg: static (hive, path, name) =>
            {
                try { return Reg.Get(hive, path, name); } catch { return null; }
            },
            readSvcStart: static svc =>
            {
                try { return Reg.ServiceStart(svc); } catch { return null; }
            },
            readTaskEnabled: static task =>
            {
                try
                {
                    var (code, xml) = Tweak.QueryTaskXml(task);
                    return code == 0 ? Tweak.IsTaskXmlEnabled(xml) : null;
                }
                catch { return null; }
            });

    public static List<TweakDetailEntry> Build(
        Tweak tweak,
        SysInfo? sysInfo,
        Func<string, string, string, object?>? readReg = null,
        Func<string, int?>? readSvcStart = null,
        Func<string, bool?>? readTaskEnabled = null)
    {
        var entries = new List<TweakDetailEntry>();
        if (tweak == null) return entries;

        foreach (var r in tweak.Reg.Where(r => r.Applicable(sysInfo)))
        {
            string target = $"{r.Hive}\\{r.Path}\\{r.Name}";
            object? current = null;
            bool hasCurrent = false;
            if (readReg != null)
            {
                hasCurrent = true;
                try { current = readReg(r.Hive, r.Path, r.Name); } catch { current = null; }
            }

            string change;
            if (r.ClearBits != 0)
            {
                string mask = $"0x{r.ClearBits:X}";
                if (hasCurrent && current != null)
                {
                    try
                    {
                        string next = RegOp.ClearFlags(current, r.ClearBits);
                        change = $"{FormatValue(current)} -> {next} (сброс битов {mask})";
                    }
                    catch
                    {
                        change = $"{FormatValue(current)} -> сброс битов {mask}";
                    }
                }
                else
                {
                    change = $"ожидается: сброс битов {mask} (по умолчанию: {FormatValue(r.ExpectedValue(sysInfo), r.Kind)})";
                }
            }
            else
            {
                string expectedText = FormatValue(r.ExpectedValue(sysInfo), r.Kind);
                if (hasCurrent)
                {
                    string currentText = current == null ? "не задано" : FormatValue(current);
                    change = $"{currentText} -> {expectedText}";
                }
                else
                {
                    change = $"ожидается: {expectedText}";
                }
            }

            entries.Add(new TweakDetailEntry("Реестр", target, change));
        }

        foreach (var (svc, start) in tweak.Svc)
        {
            string expectedText = FormatServiceStart(start);
            string change;
            if (readSvcStart != null)
            {
                int? cur = null;
                try { cur = readSvcStart(svc); } catch { cur = null; }
                change = cur.HasValue
                    ? $"{FormatServiceStart(cur.Value)} -> {expectedText}"
                    : $"не найдена / неизвестно -> {expectedText}";
            }
            else
            {
                change = $"ожидается: {expectedText}";
            }

            entries.Add(new TweakDetailEntry("Служба", svc, change));
        }

        foreach (var task in tweak.Tasks)
        {
            string change;
            if (readTaskEnabled != null)
            {
                bool? enabled = null;
                try { enabled = readTaskEnabled(task); } catch { enabled = null; }
                change = enabled switch
                {
                    true => "включена -> отключена",
                    false => "отключена -> отключена",
                    _ => "отключить задачу"
                };
            }
            else
            {
                change = "отключить задачу";
            }

            entries.Add(new TweakDetailEntry("Задача", task, change));
        }

        if (entries.Count == 0)
        {
            entries.Add(new TweakDetailEntry(
                "Действие",
                string.IsNullOrWhiteSpace(tweak.Id) ? "tweak" : tweak.Id,
                tweak.Do != null
                    ? "Изменяет параметр системы через встроенное действие Merno"
                    : "Технические параметры не указаны"));
        }

        return entries;
    }

    public static string FormatServiceStart(int start) => start switch
    {
        0 => "Загрузка (0)",
        1 => "Система (1)",
        2 => "Автоматически (2)",
        3 => "Вручную (3)",
        4 => "Отключена (4)",
        _ => start.ToString(CultureInfo.InvariantCulture)
    };

    public static string FormatValue(object? value, RegistryValueKind? kind = null)
    {
        if (value == null) return "не задано";

        string formatted = value switch
        {
            string s => s.Length == 0 ? "\"\"" : s,
            string[] arr => "[" + string.Join(", ", arr) + "]",
            byte[] bytes => bytes.Length == 0
                ? "(пусто)"
                : BitConverter.ToString(bytes, 0, Math.Min(bytes.Length, 16)).Replace("-", " ") + (bytes.Length > 16 ? " ..." : ""),
            int i when i < 0 || i > 0xFFFF => $"0x{unchecked((uint)i):X8} ({i})",
            long l when l < 0 || l > 0xFFFF => $"0x{unchecked((ulong)l):X8} ({l})",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? ""
        };

        if (kind.HasValue && kind.Value != RegistryValueKind.Unknown)
            return $"{formatted} ({ShortKind(kind.Value)})";
        return formatted;
    }

    private static string ShortKind(RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.DWord => "REG_DWORD",
        RegistryValueKind.QWord => "REG_QWORD",
        RegistryValueKind.String => "REG_SZ",
        RegistryValueKind.ExpandString => "REG_EXPAND_SZ",
        RegistryValueKind.MultiString => "REG_MULTI_SZ",
        RegistryValueKind.Binary => "REG_BINARY",
        _ => kind.ToString()
    };
}
