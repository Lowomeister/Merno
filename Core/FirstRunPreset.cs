// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using System.Text.Json;

namespace Merno.Core;

/// <summary>
/// Snapshot of Merno's own UI/behavior settings persisted inside a unified JSON profile.
/// </summary>
public sealed class AppSettingsSnapshot
{
    public string? Theme { get; set; }
    public string? Logo { get; set; }
    public int UiScale { get; set; }
    public int DownloadLimitMbps { get; set; }
    public int CloseAction { get; set; }
    public bool AutoUpdateCheck { get; set; } = true;
    public bool Advanced { get; set; }
    public int RamCleanMask { get; set; }
    public int SortStartup { get; set; }
    public int SortUninstall { get; set; }
    public int SortClean { get; set; }
}

/// <summary>
/// Portable unified JSON configuration for Merno: covers First-Run wizard, Windows Tweaks,
/// Programs, Runtimes, Autostart, Context Menu, and Merno's own settings.
/// </summary>
public sealed class FirstRunPreset
{
    public const string FileFilter = "Набор настроек Merno (*.json)|*.json|Все файлы (*.*)|*.*";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public int Version { get; set; } = 2;
    public string Name { get; set; } = "Свой набор";
    public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;
    public string Mode { get; set; } = "custom";
    public List<string> SelectedModeTweaks { get; set; } = new();
    /// <summary>All selected/applied Windows tweak IDs across «Настройки Windows» and the wizard.</summary>
    public List<string> SelectedTweaks { get; set; } = new();
    public bool RestorePoint { get; set; }
    public List<string> SelectedLook { get; set; } = new();
    public List<string> SelectedDebloat { get; set; } = new();
    public bool InstallRuntimes { get; set; }
    public List<string> SelectedRuntimes { get; set; } = new();
    public List<string> SelectedApps { get; set; } = new();
    public List<string> StartupDisabled { get; set; } = new();
    public List<string> HiddenContextMenu { get; set; } = new();
    public bool InstallWindowsUpdates { get; set; }
    public bool InstallDrivers { get; set; }
    public bool MuteGpuSound { get; set; }
    public AppSettingsSnapshot? AppSettings { get; set; }

    public static void Save(string path, FirstRunPreset preset)
    {
        preset.SavedAtUtc = DateTime.UtcNow;
        var json = JsonSerializer.Serialize(preset, JsonOpts);
        File.WriteAllText(path, json);
    }

    public static FirstRunPreset? Load(string path)
    {
        var json = File.ReadAllText(path);
        // Support legacy TweaksPlanner JSON files: { "tweaks": [...] }
        using (var doc = JsonDocument.Parse(json))
        {
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("tweaks", out var legacyTweaks) &&
                legacyTweaks.ValueKind == JsonValueKind.Array &&
                !doc.RootElement.TryGetProperty("selectedTweaks", out _) &&
                !doc.RootElement.TryGetProperty("SelectedTweaks", out _) &&
                !doc.RootElement.TryGetProperty("selectedModeTweaks", out _) &&
                !doc.RootElement.TryGetProperty("SelectedModeTweaks", out _))
            {
                var ids = legacyTweaks.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.String)
                    .Select(e => e.GetString()!)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                return new FirstRunPreset
                {
                    Version = 2,
                    Mode = "custom",
                    SelectedTweaks = ids,
                    SelectedModeTweaks = new List<string>(ids)
                };
            }
        }
        return JsonSerializer.Deserialize<FirstRunPreset>(json, JsonOpts);
    }
}
