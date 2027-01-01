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

/// <summary>Snapshot of source machine and UI state used to build a portable <see cref="FirstRunPreset"/>.</summary>
public sealed class FirstRunPresetExportInput
{
    public string Mode { get; init; } = "custom";
    public bool RestorePoint { get; init; }
    public bool InstallRuntimes { get; init; }
    public bool InstallWindowsUpdates { get; init; }
    public bool InstallDrivers { get; init; }
    public bool MuteGpuSound { get; init; }
    public bool WizardBuilt { get; init; }
    public IReadOnlyList<Tweak> CatalogTweaks { get; init; } = Array.Empty<Tweak>();
    /// <summary>Known machine state per tweak ID: (Applicable, Applied).</summary>
    public IReadOnlyDictionary<string, (bool Applicable, bool Applied)> TweakStates { get; init; } =
        new Dictionary<string, (bool, bool)>(StringComparer.Ordinal);
    /// <summary>
    /// Built «Настройки Windows» checkbox states: tweak ID -> (IsChecked, IsEnabled).
    /// Empty when «Настройки Windows» has not been built yet (lazy initialization).
    /// </summary>
    public IReadOnlyDictionary<string, (bool IsChecked, bool IsEnabled)> TweakUiChecks { get; init; } =
        new Dictionary<string, (bool, bool)>(StringComparer.Ordinal);
    /// <summary>Tweak IDs explicitly toggled by the user in «Настройки Windows» (pending changes).</summary>
    public IReadOnlySet<string> PendingUserTweakToggles { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public FirstRunPlan? WizardPlan { get; init; }
    public IReadOnlyCollection<string> SelectedRuntimes { get; init; } = Array.Empty<string>();
    public IReadOnlyCollection<string> SelectedApps { get; init; } = Array.Empty<string>();
    public IReadOnlyCollection<string> StartupDisabled { get; init; } = Array.Empty<string>();
    public IReadOnlyCollection<string> HiddenContextMenu { get; init; } = Array.Empty<string>();
    public AppSettingsSnapshot? AppSettings { get; init; }
}

/// <summary>Resolved import selections separating safe reversible tweaks from explicit vs skipped irreversible actions.</summary>
public sealed class FirstRunPresetImportResult
{
    public IReadOnlyList<string> ModeTweakIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> LookTweakIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> DebloatTweakIds { get; init; } = Array.Empty<string>();
    /// <summary>Tweaks safe to arm in «Настройки Windows» pending selections.</summary>
    public IReadOnlyList<string> PendingTweakIds { get; init; } = Array.Empty<string>();
    /// <summary>Irreversible tweak IDs skipped because intent was ambiguous (legacy profile or non-explicit field).</summary>
    public IReadOnlyList<string> SkippedIrreversibleIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> SkippedIrreversibleNames { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> SourceAppliedTweakIds { get; init; } = Array.Empty<string>();
    public bool IsLegacyProfile { get; init; }
}

/// <summary>
/// Portable unified JSON configuration for Merno: covers First-Run wizard, Windows Tweaks,
/// Programs, Runtimes, Autostart, Context Menu, and Merno's own settings.
/// </summary>
public sealed class FirstRunPreset
{
    public const int CurrentVersion = 3;
    public const string FileFilter = "Набор настроек Merno (*.json)|*.json|Все файлы (*.*)|*.*";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = true
    };

    public int Version { get; set; } = CurrentVersion;
    public string Name { get; set; } = "Свой набор";
    public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;
    public string Mode { get; set; } = "custom";
    public List<string> SelectedModeTweaks { get; set; } = new();
    /// <summary>Portable reversible Windows tweak IDs across «Настройки Windows» and the wizard.</summary>
    public List<string> SelectedTweaks { get; set; } = new();
    /// <summary>Informational snapshot of tweaks already applied on the source PC at export time.</summary>
    public List<string> SourceAppliedTweaks { get; set; } = new();
    public bool RestorePoint { get; set; }
    public List<string> SelectedLook { get; set; } = new();
    /// <summary>Explicitly user-selected debloat items in the First-Run wizard.</summary>
    public List<string> SelectedDebloat { get; set; } = new();
    /// <summary>Explicitly user-selected irreversible tweaks armed intentionally (never already-absent source state).</summary>
    public List<string> ExplicitIrreversibleTweaks { get; set; } = new();
    public bool InstallRuntimes { get; set; }
    public List<string> SelectedRuntimes { get; set; } = new();
    public List<string> SelectedApps { get; set; } = new();
    public List<string> StartupDisabled { get; set; } = new();
    public List<string> HiddenContextMenu { get; set; } = new();
    public bool InstallWindowsUpdates { get; set; }
    public bool InstallDrivers { get; set; }
    public bool MuteGpuSound { get; set; }
    public AppSettingsSnapshot? AppSettings { get; set; }

    internal static bool IsLookTweakId(string id) =>
        id.StartsWith("conv_", StringComparison.Ordinal) || id is "classic_menu" or "file_ext" or "this_pc";

    internal static bool IsWizardModeTweak(Tweak t, SysInfo? sysInfo) =>
        t.CanRevert && t.Risk < 2 && t.Cat != "Защита Windows" && !IsLookTweakId(t.Id) && t.Applicable(sysInfo);

    internal static bool IsWizardDebloatTweak(Tweak t, SysInfo? sysInfo) =>
        t.Cat == "Приложения" && t.Applicable(sysInfo);

    /// <summary>
    /// Builds a v3 preset separating source machine state (<see cref="SourceAppliedTweaks"/>)
    /// from explicitly user-selected portable reversible tweaks and explicit irreversible actions.
    /// Already-applied irreversible tweaks (e.g. OneDrive absent on source PC) are recorded only
    /// in <see cref="SourceAppliedTweaks"/> and never mixed into selectable action lists.
    /// </summary>
    public static FirstRunPreset Build(FirstRunPresetExportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var byId = input.CatalogTweaks.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var sourceApplied = new HashSet<string>(StringComparer.Ordinal);
        var selectedReversible = new HashSet<string>(StringComparer.Ordinal);
        var explicitIrreversible = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (id, st) in input.TweakStates)
        {
            if (st.Applied)
                sourceApplied.Add(id);
        }

        bool hasUiChecks = input.TweakUiChecks.Count > 0;
        foreach (var t in input.CatalogTweaks)
        {
            bool isApplied = sourceApplied.Contains(t.Id);
            if (t.CanRevert)
            {
                if (hasUiChecks)
                {
                    if (input.TweakUiChecks.TryGetValue(t.Id, out var ui) && ui.IsChecked && (ui.IsEnabled || isApplied))
                        selectedReversible.Add(t.Id);
                }
                else
                {
                    bool toggled = input.PendingUserTweakToggles.Contains(t.Id);
                    bool effectiveChecked = toggled ? !isApplied : isApplied;
                    if (effectiveChecked)
                        selectedReversible.Add(t.Id);
                }
            }
            else
            {
                // Irreversible tweak: NEVER export an inactive/already-applied source state as a user action.
                if (hasUiChecks && input.TweakUiChecks.TryGetValue(t.Id, out var uiState) && uiState.IsChecked && !uiState.IsEnabled)
                {
                    sourceApplied.Add(t.Id);
                    continue;
                }
                if (isApplied) continue;
                bool explicitlyArmed = hasUiChecks
                    ? input.TweakUiChecks.TryGetValue(t.Id, out var ui) && ui.IsEnabled && ui.IsChecked && input.PendingUserTweakToggles.Contains(t.Id)
                    : input.PendingUserTweakToggles.Contains(t.Id);
                if (explicitlyArmed)
                    explicitIrreversible.Add(t.Id);
            }
        }

        List<string> modeTweaks;
        List<string> lookTweaks;
        var debloatTweaks = new HashSet<string>(StringComparer.Ordinal);
        var selectedRuntimes = new HashSet<string>(input.SelectedRuntimes, StringComparer.OrdinalIgnoreCase);
        var selectedApps = new HashSet<string>(input.SelectedApps, StringComparer.OrdinalIgnoreCase);
        bool installRuntimes = input.InstallRuntimes;
        bool installWinUpdates = input.InstallWindowsUpdates;
        bool installDrivers = input.InstallDrivers;
        bool muteGpuSound = input.MuteGpuSound;

        if (input.WizardBuilt && input.WizardPlan != null)
        {
            var plan = input.WizardPlan;
            modeTweaks = plan.ModeTweaks
                .Where(t => t.CanRevert)
                .Select(t => t.Id)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            lookTweaks = plan.LookTweaks
                .Where(t => t.CanRevert)
                .Select(t => t.Id)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            foreach (var id in modeTweaks.Concat(lookTweaks))
                selectedReversible.Add(id);

            foreach (var t in plan.DebloatTweaks)
            {
                if (sourceApplied.Contains(t.Id)) continue;
                debloatTweaks.Add(t.Id);
                if (!t.CanRevert) explicitIrreversible.Add(t.Id);
                else selectedReversible.Add(t.Id);
            }

            foreach (var r in plan.Runtimes) selectedRuntimes.Add(r.name);
            foreach (var a in plan.Apps) selectedApps.Add(a.name);
            installRuntimes = input.InstallRuntimes && selectedRuntimes.Count > 0;
            installWinUpdates = plan.InstallWindowsUpdates;
            installDrivers = plan.InstallDrivers;
            muteGpuSound = plan.MuteGpuSound;
        }
        else
        {
            modeTweaks = selectedReversible
                .Where(id => byId.TryGetValue(id, out var t) && t.CanRevert && t.Risk < 2 && t.Cat != "Защита Windows" && !IsLookTweakId(id))
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();
            lookTweaks = selectedReversible
                .Where(IsLookTweakId)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();
            foreach (var id in explicitIrreversible)
            {
                if (byId.TryGetValue(id, out var t) && t.Cat == "Приложения")
                    debloatTweaks.Add(id);
            }
            installRuntimes = selectedRuntimes.Count > 0;
        }

        return new FirstRunPreset
        {
            Version = CurrentVersion,
            Name = input.Mode switch { "gaming" => "Игровой", "custom" => "Свой набор", _ => "Обычный" },
            Mode = input.Mode,
            SelectedModeTweaks = modeTweaks,
            SelectedTweaks = selectedReversible.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            SourceAppliedTweaks = sourceApplied.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            RestorePoint = input.RestorePoint,
            SelectedLook = lookTweaks,
            SelectedDebloat = debloatTweaks.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            ExplicitIrreversibleTweaks = explicitIrreversible.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            InstallRuntimes = installRuntimes,
            SelectedRuntimes = selectedRuntimes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            SelectedApps = selectedApps.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            StartupDisabled = input.StartupDisabled
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            HiddenContextMenu = input.HiddenContextMenu
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            InstallWindowsUpdates = installWinUpdates,
            InstallDrivers = installDrivers,
            MuteGpuSound = muteGpuSound,
            AppSettings = input.AppSettings
        };
    }

    /// <summary>
    /// Resolves an imported preset against the target PC's catalog and current state.
    /// Guarantees that source-applied state and ambiguous/legacy irreversible actions never
    /// auto-enter the First-Run wizard plan or «Настройки Windows» pending changes.
    /// </summary>
    public static FirstRunPresetImportResult ResolveImport(
        FirstRunPreset preset,
        IReadOnlyList<Tweak> catalogTweaks,
        SysInfo? targetSysInfo,
        IReadOnlySet<string> targetAppliedTweaks)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(catalogTweaks);
        ArgumentNullException.ThrowIfNull(targetAppliedTweaks);

        bool isLegacy = preset.Version < CurrentVersion;

        var rawSelected = new HashSet<string>(StringComparer.Ordinal);
        var rawMode = new HashSet<string>(StringComparer.Ordinal);
        var rawLook = new HashSet<string>(StringComparer.Ordinal);
        var rawDebloat = new HashSet<string>(StringComparer.Ordinal);
        var rawExplicitIrrev = new HashSet<string>(StringComparer.Ordinal);
        var sourceApplied = new HashSet<string>(StringComparer.Ordinal);

        foreach (var id in preset.SelectedTweaks ?? Enumerable.Empty<string>())
            if (!string.IsNullOrWhiteSpace(id)) rawSelected.Add(id);
        foreach (var id in preset.SelectedModeTweaks ?? Enumerable.Empty<string>())
            if (!string.IsNullOrWhiteSpace(id)) rawMode.Add(id);
        foreach (var id in preset.SelectedLook ?? Enumerable.Empty<string>())
            if (!string.IsNullOrWhiteSpace(id)) rawLook.Add(id);
        foreach (var id in preset.SelectedDebloat ?? Enumerable.Empty<string>())
            if (!string.IsNullOrWhiteSpace(id)) rawDebloat.Add(id);
        foreach (var id in preset.ExplicitIrreversibleTweaks ?? Enumerable.Empty<string>())
            if (!string.IsNullOrWhiteSpace(id)) rawExplicitIrrev.Add(id);
        foreach (var id in preset.SourceAppliedTweaks ?? Enumerable.Empty<string>())
            if (!string.IsNullOrWhiteSpace(id)) sourceApplied.Add(id);

        var allCandidateIds = new HashSet<string>(StringComparer.Ordinal);
        allCandidateIds.UnionWith(rawSelected);
        allCandidateIds.UnionWith(rawMode);
        allCandidateIds.UnionWith(rawLook);
        allCandidateIds.UnionWith(rawDebloat);
        allCandidateIds.UnionWith(rawExplicitIrrev);

        var modeOut = new List<string>();
        var lookOut = new List<string>();
        var debloatOut = new List<string>();
        var pendingOut = new List<string>();
        var skippedIrrevIds = new List<string>();
        var skippedIrrevNames = new List<string>();

        foreach (var t in catalogTweaks)
        {
            if (!allCandidateIds.Contains(t.Id)) continue;
            if (!t.Applicable(targetSysInfo)) continue;

            if (t.CanRevert)
            {
                if (IsWizardModeTweak(t, targetSysInfo))
                    modeOut.Add(t.Id);
                if (IsLookTweakId(t.Id) && !targetAppliedTweaks.Contains(t.Id))
                    lookOut.Add(t.Id);
                if (!targetAppliedTweaks.Contains(t.Id))
                    pendingOut.Add(t.Id);
            }
            else
            {
                if (targetAppliedTweaks.Contains(t.Id))
                    continue;

                // In v3+, irreversible actions are only trusted when unambiguously listed in SelectedDebloat or ExplicitIrreversibleTweaks.
                // In legacy profiles (Version < 3), irreversible actions are never auto-selected and require explicit user confirmation.
                bool unambiguousExplicit = !isLegacy && (rawDebloat.Contains(t.Id) || rawExplicitIrrev.Contains(t.Id));
                if (unambiguousExplicit)
                {
                    if (IsWizardDebloatTweak(t, targetSysInfo))
                        debloatOut.Add(t.Id);
                    pendingOut.Add(t.Id);
                }
                else
                {
                    skippedIrrevIds.Add(t.Id);
                    skippedIrrevNames.Add(string.IsNullOrWhiteSpace(t.Name) ? t.Id : t.Name);
                }
            }
        }

        return new FirstRunPresetImportResult
        {
            ModeTweakIds = modeOut,
            LookTweakIds = lookOut,
            DebloatTweakIds = debloatOut,
            PendingTweakIds = pendingOut,
            SkippedIrreversibleIds = skippedIrrevIds,
            SkippedIrreversibleNames = skippedIrrevNames,
            SourceAppliedTweakIds = sourceApplied.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            IsLegacyProfile = isLegacy
        };
    }

    /// <summary>Builds the resulting <see cref="FirstRunPlan"/> from a resolved preset import.</summary>
    public static FirstRunPlan BuildPlanFromImport(
        FirstRunPreset preset,
        FirstRunPresetImportResult resolved,
        IReadOnlyList<Tweak> catalogTweaks,
        IReadOnlyList<AppItem> baseRuntimes,
        IReadOnlyList<AppItem> mainApps,
        IReadOnlySet<string> installedApps,
        bool hasGpuSoundOption,
        SysInfo? targetSysInfo)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(resolved);
        ArgumentNullException.ThrowIfNull(catalogTweaks);
        ArgumentNullException.ThrowIfNull(baseRuntimes);
        ArgumentNullException.ThrowIfNull(mainApps);
        ArgumentNullException.ThrowIfNull(installedApps);

        var modeSet = resolved.ModeTweakIds.ToHashSet(StringComparer.Ordinal);
        var lookSet = resolved.LookTweakIds.ToHashSet(StringComparer.Ordinal);
        var debSet = resolved.DebloatTweakIds.ToHashSet(StringComparer.Ordinal);

        var modeTweaks = catalogTweaks.Where(t => IsWizardModeTweak(t, targetSysInfo) && modeSet.Contains(t.Id)).ToList();
        var lookTweaks = catalogTweaks.Where(t => IsLookTweakId(t.Id) && t.Applicable(targetSysInfo) && lookSet.Contains(t.Id)).ToList();
        var debloatTweaks = catalogTweaks.Where(t => IsWizardDebloatTweak(t, targetSysInfo) && debSet.Contains(t.Id)).ToList();

        var rtNames = (preset.SelectedRuntimes ?? new List<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var runtimes = preset.InstallRuntimes
            ? baseRuntimes.Where(r => !installedApps.Contains(r.name) && rtNames.Contains(r.name)).ToList()
            : new List<AppItem>();

        var appNames = (preset.SelectedApps ?? new List<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var apps = mainApps.Where(a => !installedApps.Contains(a.name) && appNames.Contains(a.name)).ToList();

        return FirstRunPlan.Build(
            modeTweaks,
            lookTweaks,
            debloatTweaks,
            runtimes,
            apps,
            restorePointRequested: preset.RestorePoint,
            installDrivers: preset.InstallDrivers,
            muteGpuSound: preset.MuteGpuSound && hasGpuSoundOption,
            installWindowsUpdates: preset.InstallWindowsUpdates);
    }

    /// <summary>Computes the pending «Настройки Windows» tweaks (to turn ON) resulting from an import.</summary>
    public static List<Tweak> ComputePendingTweaks(
        FirstRunPresetImportResult resolved,
        IReadOnlyList<Tweak> catalogTweaks,
        SysInfo? targetSysInfo,
        IReadOnlySet<string> targetAppliedTweaks)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        ArgumentNullException.ThrowIfNull(catalogTweaks);
        ArgumentNullException.ThrowIfNull(targetAppliedTweaks);

        var pendingSet = resolved.PendingTweakIds.ToHashSet(StringComparer.Ordinal);
        return catalogTweaks
            .Where(t => pendingSet.Contains(t.Id) && t.Applicable(targetSysInfo) && !targetAppliedTweaks.Contains(t.Id))
            .ToList();
    }

    public static string Serialize(FirstRunPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return JsonSerializer.Serialize(preset, JsonOpts);
    }

    public static void Save(string path, FirstRunPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        preset.SavedAtUtc = DateTime.UtcNow;
        var json = Serialize(preset);
        File.WriteAllText(path, json);
    }

    public static FirstRunPreset Load(string path) => Parse(File.ReadAllText(path));

    public static FirstRunPreset LoadFromJson(string json) => Parse(json);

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
                && (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int schema) || schema is < 1 or > CurrentVersion))
                throw new InvalidDataException("Неизвестная версия профиля");
            var ids = Normalize(legacy.Deserialize<List<string>>());
            return new FirstRunPreset
            {
                Version = 1,
                Mode = "custom",
                SelectedTweaks = ids,
                SelectedModeTweaks = new(ids)
            };
        }

        bool hasExplicitVersion = fields.TryGetValue("version", out var verProp) && verProp.ValueKind == JsonValueKind.Number;
        var preset = root.Deserialize<FirstRunPreset>(JsonOpts);
        if (preset == null || (hasExplicitVersion && preset.Version is < 1 or > CurrentVersion))
            throw new InvalidDataException("Неизвестная версия профиля");
        if (!hasExplicitVersion)
            preset.Version = 2;

        preset.SelectedTweaks = Normalize(preset.SelectedTweaks);
        preset.SelectedModeTweaks = Normalize(preset.SelectedModeTweaks);
        preset.SourceAppliedTweaks = Normalize(preset.SourceAppliedTweaks);
        preset.SelectedLook = Normalize(preset.SelectedLook);
        preset.SelectedDebloat = Normalize(preset.SelectedDebloat);
        preset.ExplicitIrreversibleTweaks = Normalize(preset.ExplicitIrreversibleTweaks);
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
