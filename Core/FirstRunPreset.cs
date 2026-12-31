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
    // Отсутствие поля в старом профиле не должно менять локальную настройку.
    public int? UiScale { get; set; }
    public int? DownloadLimitMbps { get; set; }
    public int? CloseAction { get; set; }
    public bool? AutoUpdateCheck { get; set; }
    public bool? Advanced { get; set; }
    public int? SortStartup { get; set; }
    public int? SortUninstall { get; set; }
    public int? SortClean { get; set; }

    internal IEnumerable<string> Changes(AppSettings current)
    {
        if (Theme != null && Theme != current.Theme) yield return $"Тема после перезапуска — {Theme}";
        if (Logo != null && Logo != current.Logo) yield return $"Значок — {Logo}";
        if (UiScale is int scale && scale != current.UiScale) yield return "Масштаб — " + (scale == 0 ? "авто" : $"{scale}%");
        if (CloseAction is int close && close != current.CloseAction)
            yield return "При закрытии окна — " + (close switch { 1 => "сворачивать в трей", 2 => "выходить", _ => "спрашивать" });
        if (AutoUpdateCheck is bool check && check != current.AutoUpdateCheck)
            yield return check ? "Включить проверку обновлений Merno" : "Выключить проверку обновлений Merno";
        if (Advanced is bool advanced && advanced != current.Advanced)
            yield return advanced ? "Включить расширенный режим" : "Выключить расширенный режим";
        if (SortStartup is int startup && startup != current.SortStartup) yield return $"Сортировка автозагрузки — вариант {startup + 1}";
        if (SortUninstall is int uninstall && uninstall != current.SortUninstall) yield return $"Сортировка программ — вариант {uninstall + 1}";
        if (SortClean is int clean && clean != current.SortClean) yield return $"Сортировка очистки — вариант {clean + 1}";
    }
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
        AllowDuplicateProperties = false,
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

    public static FirstRunPreset Load(string path) => Parse(File.ReadAllText(path));

    internal static FirstRunPreset Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Пустой профиль");
        var fields = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in root.EnumerateObject())
            if (!fields.TryAdd(field.Name, field.Value)) throw new InvalidDataException("Повторяющийся параметр");
        if (fields.TryGetValue("app", out var app) && (app.ValueKind != JsonValueKind.String || app.GetString() != "Merno"))
            throw new InvalidDataException("Файл другой программы");

        // Старый TweaksPlanner записывал версию приложения строкой, а не номер схемы.
        if (fields.TryGetValue("tweaks", out var legacy) && legacy.ValueKind == JsonValueKind.Array
            && !fields.ContainsKey(nameof(SelectedTweaks)) && !fields.ContainsKey(nameof(SelectedModeTweaks)))
        {
            if (fields.TryGetValue("version", out var version) && version.ValueKind != JsonValueKind.String
                && (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int schema) || schema is < 1 or > 2))
                throw new InvalidDataException("Неизвестная версия профиля");
            var ids = Normalize(legacy.Deserialize<List<string>>());
            return new FirstRunPreset { SelectedTweaks = ids, SelectedModeTweaks = new(ids) };
        }

        var preset = root.Deserialize<FirstRunPreset>(JsonOpts);
        if (preset == null || preset.Version is < 1 or > 2)
            throw new InvalidDataException("Неизвестная версия профиля");
        preset.SelectedTweaks = Normalize(preset.SelectedTweaks);
        preset.SelectedModeTweaks = Normalize(preset.SelectedModeTweaks);
        preset.SelectedLook = Normalize(preset.SelectedLook);
        preset.SelectedDebloat = Normalize(preset.SelectedDebloat);
        preset.SelectedApps = Normalize(preset.SelectedApps);
        preset.SelectedRuntimes = Normalize(preset.SelectedRuntimes);
        preset.StartupDisabled = Normalize(preset.StartupDisabled);
        preset.HiddenContextMenu = Normalize(preset.HiddenContextMenu);
        if (preset.AppSettings is { } settings)
        {
            if (settings.UiScale is not (0 or >= 50 and <= 200)) settings.UiScale = null;
            if (settings.CloseAction is < 0 or > 2) settings.CloseAction = null;
            if (settings.SortStartup is < 0 or > 3) settings.SortStartup = null;
            if (settings.SortUninstall is < 0 or > 2) settings.SortUninstall = null;
            if (settings.SortClean is < 0 or > 2) settings.SortClean = null;
        }
        return preset;
    }

    private static List<string> Normalize(List<string>? ids) =>
        ids?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList() ?? new();

    // Общие галочки каталога обозначают как установку, так и удаление. В профиль
    // переносим только установку. Состояние необратимых твиков не переносим вовсе.
    internal static FirstRunPreset ForExport(
        IEnumerable<Tweak> catalog, IEnumerable<string> checkedIds, IEnumerable<string> explicitRemovals,
        IEnumerable<string> selectedRuntimes, IEnumerable<string> installedRuntimes,
        IEnumerable<string> selectedApps, IEnumerable<string> installedApps, FirstRunPlan? wizard)
    {
        var ids = checkedIds.Intersect(catalog.Where(t => t.CanRevert).Select(t => t.Id), StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        if (wizard != null)
            ids.UnionWith(wizard.AllTweaks.Where(t => t.CanRevert).Select(t => t.Id));

        static List<string> Installations(IEnumerable<string> selected, IEnumerable<string> installed,
            IEnumerable<AppItem>? planned) => selected.Except(installed, StringComparer.OrdinalIgnoreCase)
                .Union(planned?.Select(a => a.name) ?? [], StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

        var runtimes = Installations(selectedRuntimes, installedRuntimes, wizard?.Runtimes);
        var tweaks = ids.OrderBy(x => x, StringComparer.Ordinal).ToList();
        return new FirstRunPreset
        {
            SelectedTweaks = tweaks,
            SelectedModeTweaks = wizard?.ModeTweaks.Select(t => t.Id).ToList() ?? new(tweaks),
            SelectedLook = wizard?.LookTweaks.Select(t => t.Id).ToList() ?? new(),
            SelectedDebloat = wizard?.DebloatTweaks.Select(t => t.Id).ToList() ?? explicitRemovals.ToList(),
            SelectedApps = Installations(selectedApps, installedApps, wizard?.Apps),
            SelectedRuntimes = runtimes,
            InstallRuntimes = runtimes.Count > 0,
            InstallWindowsUpdates = wizard?.InstallWindowsUpdates == true,
            InstallDrivers = wizard?.InstallDrivers == true,
            MuteGpuSound = wizard?.MuteGpuSound == true
        };
    }

    // На исходном ПК отсутствие программы (в т.ч. OneDrive) выглядит как применённый твик.
    // Единственный источник разрешения на удаление — отдельный явный выбор SelectedDebloat.
    internal FirstRunPlan Resolve(
        IEnumerable<Tweak> mode, IEnumerable<Tweak> look, IEnumerable<Tweak> removals,
        IEnumerable<AppItem> runtimes, IEnumerable<AppItem> apps,
        IReadOnlySet<string> applied, IReadOnlySet<string> installed, bool hasGpuSound)
    {
        var ids = SelectedTweaks.Concat(SelectedModeTweaks).Concat(SelectedLook).ToHashSet(StringComparer.Ordinal);
        var remove = SelectedDebloat.ToHashSet(StringComparer.Ordinal);
        var runtimeNames = SelectedRuntimes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var appNames = SelectedApps.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Requested(Tweak t) => t.CanRevert && t.Risk < 2 && t.Confirm == null && ids.Contains(t.Id) && !applied.Contains(t.Id);
        return FirstRunPlan.Build(
            mode.Where(Requested),
            look.Where(Requested),
            removals.Where(t => remove.Contains(t.Id) && !applied.Contains(t.Id)),
            runtimes.Where(r => InstallRuntimes && runtimeNames.Contains(r.name) && !installed.Contains(r.name)),
            apps.Where(a => appNames.Contains(a.name) && !installed.Contains(a.name))
                .DistinctBy(a => a.winget ?? a.name, StringComparer.OrdinalIgnoreCase),
            RestorePoint, InstallDrivers, MuteGpuSound && hasGpuSound, InstallWindowsUpdates);
    }
}
