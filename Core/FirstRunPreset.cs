// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using System.Text.Json;

namespace Merno.Core;

/// <summary>
/// Portable JSON configuration for the First-Run wizard (used by the Custom preset and Settings).
/// </summary>
public sealed class FirstRunPreset
{
    public const string FileFilter = "Конфиг Merno (*.json)|*.json|Все файлы (*.*)|*.*";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public int Version { get; set; } = 1;
    public string Name { get; set; } = "Кастомный конфиг";
    public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;
    public string Mode { get; set; } = "custom";
    public List<string> SelectedModeTweaks { get; set; } = new();
    public bool RestorePoint { get; set; }
    public List<string> SelectedLook { get; set; } = new();
    public List<string> SelectedDebloat { get; set; } = new();
    public bool InstallRuntimes { get; set; }
    public List<string> SelectedRuntimes { get; set; } = new();
    public List<string> SelectedApps { get; set; } = new();
    public bool InstallWindowsUpdates { get; set; }
    public bool InstallDrivers { get; set; }
    public bool MuteGpuSound { get; set; }

    public static void Save(string path, FirstRunPreset preset)
    {
        preset.SavedAtUtc = DateTime.UtcNow;
        var json = JsonSerializer.Serialize(preset, JsonOpts);
        File.WriteAllText(path, json);
    }

    public static FirstRunPreset? Load(string path)
    {
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<FirstRunPreset>(json, JsonOpts);
    }
}
