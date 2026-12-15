// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

/// <summary>
/// Единая проверка путей из реестра/чужих файлов. Раскрывает только заранее известные переменные
/// (системные и, для записей текущего пользователя, папки профиля), затем требует локальный диск
/// и отсутствие symlink в компонентах. null — путь небезопасен или не существует.
/// </summary>
internal static class TrustedPaths
{
    static readonly Dictionary<string, string> User = BuildUserMap();

    static Dictionary<string, string> BuildUserMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["LOCALAPPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ["APPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            ["USERPROFILE"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ["TEMP"] = ProcessEnvironment.UserTemp.TrimEnd('\\'),
            ["TMP"] = ProcessEnvironment.UserTemp.TrimEnd('\\'),
            ["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["windir"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["SystemDrive"] = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "",
            ["ProgramFiles"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            ["ProgramW6432"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            ["ProgramFiles(x86)"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            ["CommonProgramFiles"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            ["CommonProgramFiles(x86)"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            ["ProgramData"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        };
        foreach (var name in new[] { "PUBLIC", "ALLUSERSPROFILE", "HOMEDRIVE", "HOMEPATH", "ONEDRIVE" })
        {
            var val = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(val)) map[name] = val;
        }
        return map;
    }

    /// <summary>Путь из HKLM/общей записи: только системные переменные.</summary>
    public static string? FromSystem(string value) => Expand(value, false);

    /// <summary>Путь из HKCU/пользовательской записи: системные переменные и папки профиля.</summary>
    public static string? FromUser(string value) => Expand(value, true);

    /// <summary>Раскрыть переменные в строке команды/аргументов, не проверяя её как путь.</summary>
    public static string ExpandUserText(string value) => ExpandVariables(value, true) ?? "";

    static string? Expand(string value, bool userScope)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string? expanded = ExpandVariables(value.Trim().Trim('"'), userScope);
            if (expanded == null) return null;
            expanded = expanded.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(expanded) || !SafeFs.IsLocal(expanded) || !SafeFs.IsLocalNoLinks(expanded)) return null;
            return Path.GetFullPath(expanded);
        }
        catch { return null; }
    }

    static string? ExpandVariables(string value, bool userScope)
    {
        try
        {
            return userScope
                ? System.Text.RegularExpressions.Regex.Replace(value ?? "", "%([^%]+)%",
                    m => User.TryGetValue(m.Groups[1].Value, out var v) ? v : throw new IOException("Неизвестная переменная в пути."))
                : SystemVariables.Expand(value);
        }
        catch { return null; }
    }
}
