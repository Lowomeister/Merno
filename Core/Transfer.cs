// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Text.Json;

namespace Merno.Core;

/// <summary>Файл переноса настроек на другой компьютер (.merno).</summary>
public class TransferData
{
    public int version { get; set; } = 1;
    public string app { get; set; } = "Merno";
    public string appVersion { get; set; } = App.Version;
    public DateTime date { get; set; } = DateTime.Now;
    public List<string> appliedTweaks { get; set; } = new();
    public List<string> installedCatalogApps { get; set; } = new();
    /// <summary>Скрытые пункты контекстного меню: «Название|Где».</summary>
    public List<string> hiddenContextMenu { get; set; } = new();
}

internal sealed record TransferPlan(List<Tweak> Tweaks, List<AppItem> Programs, List<MenuItemInfo> Menu)
{
    internal IEnumerable<string> Actions =>
        Tweaks.Select(t => $"Применить — {t.Name}")
            .Concat(Programs.Select(a => $"Установить — {a.name}"))
            .Concat(Menu.Select(i => $"Скрыть — {i.Name} ({i.Where})"));
}

public static class Transfer
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, AllowDuplicateProperties = false, PropertyNameCaseInsensitive = true };
    public const string Filter = "Перенос Merno (*.merno)|*.merno|Все файлы (*.*)|*.*";

    public static string MenuKey(MenuItemInfo it) => (it.Name ?? "") + "|" + (it.Where ?? "");

    /// <summary>Собирает текущее состояние. Долго (реестр, winget-каталог, меню) — вызывать не из UI-потока.</summary>
    public static TransferData Collect(Ctx c, IEnumerable<Tweak> tweaks)
    {
        var d = new TransferData();
        // рискованные и необратимые настройки (удаление приложений, отключение защиты) на другой ПК не переносим
        foreach (var t in tweaks.Where(t => t.Risk < 2 && t.CanRevert && t.Confirm == null))
            try { if (t.Applicable(c.S) && t.IsApplied(c)) d.appliedTweaks.Add(t.Id); }
            catch (Exception ex) { Log.Warn($"Перенос, проверка {t.Id}: {ex.GetType().Name}"); }
        try
        {
            var apps = Apps.Load().Where(a => a.tab == null && !Apps.IsYandex(a.name)).ToList();
            var inst = Apps.Installed(apps);
            d.installedCatalogApps.AddRange(apps.Where(a => inst.Contains(a.name)).Select(a => a.name));
        }
        catch (Exception ex) { Log.Warn("Перенос: список программ не собран: " + ex.GetType().Name); throw; }
        try { d.hiddenContextMenu.AddRange(ShellMenu.Scan().Where(i => i.Hidden).Select(MenuKey).Distinct()); }
        catch (Exception ex) { Log.Warn("Перенос: меню не сохранено: " + ex.GetType().Name); throw; }
        return d;
    }

    public static void Save(string file, TransferData d) =>
        File.WriteAllText(file, JsonSerializer.Serialize(d, JsonOptions));

    public static TransferData Load(string file) => Parse(File.ReadAllText(file));

    internal static TransferData Parse(string json)
    {
        var d = JsonSerializer.Deserialize<TransferData>(json, JsonOptions);
        if (d == null || d.app != "Merno" || d.version != 1)
            throw new InvalidDataException("Неизвестный формат переноса Merno");
        d.appliedTweaks ??= new();
        d.installedCatalogApps ??= new();
        d.hiddenContextMenu ??= new();
        d.appliedTweaks.RemoveAll(string.IsNullOrWhiteSpace);
        d.installedCatalogApps.RemoveAll(string.IsNullOrWhiteSpace);
        d.hiddenContextMenu.RemoveAll(string.IsNullOrWhiteSpace);
        return d;
    }

    internal static TransferPlan Plan(TransferData data, Ctx context, IEnumerable<Tweak> catalog,
        IEnumerable<AppItem> programs, Func<IEnumerable<AppItem>, HashSet<string>> installed,
        Func<IEnumerable<MenuItemInfo>> scanMenu)
    {
        var ids = data.appliedTweaks.ToHashSet(StringComparer.Ordinal);
        var tweaks = catalog.Where(t => ids.Contains(t.Id) && t.Risk < 2 && t.CanRevert && t.Confirm == null
            && t.Applicable(context.S) && !t.IsApplied(context)).ToList();
        var names = data.installedCatalogApps.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var apps = programs.Where(a => a.tab == null && names.Contains(a.name) && !string.IsNullOrWhiteSpace(a.winget)
            && !Apps.IsYandex(a.name) && !Apps.IsYandex(a.winget) && Apps.Fits(a, context.S!))
            .DistinctBy(a => a.winget, StringComparer.OrdinalIgnoreCase).ToList();
        if (apps.Count > 0)
        {
            var existing = installed(apps);
            apps.RemoveAll(a => existing.Contains(a.name));
        }
        var keys = data.hiddenContextMenu.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var menu = keys.Count == 0 ? new List<MenuItemInfo>()
            : scanMenu().Where(i => !i.Hidden && keys.Contains(MenuKey(i))).ToList();
        return new(tweaks, apps, menu);
    }

}
