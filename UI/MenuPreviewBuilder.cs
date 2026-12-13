// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;

namespace Merno.UI;

/// <summary>Объект, для которого открывается контекстное меню Windows.</summary>
internal enum MenuScope
{
    All,
    Files,
    Folders,
    Desktop,
    Drives
}

/// <summary>Тип строки в предпросмотре контекстного меню Windows.</summary>
internal enum MenuPreviewEntryKind
{
    BuiltIn,
    Item,
    Separator
}

/// <summary>Текущее или планируемое состояние пункта в предпросмотре.</summary>
internal enum MenuPreviewItemState
{
    BuiltIn,
    Visible,
    PendingHide,
    PendingShow,
    Hidden
}

/// <summary>Строка модели предпросмотра контекстного меню Windows.</summary>
internal sealed record MenuPreviewEntry(
    MenuPreviewEntryKind Kind,
    string Label,
    MenuPreviewItemState State,
    bool IsJunk = false,
    bool IsDefaultAction = false,
    MenuItemInfo? Source = null)
{
    public static MenuPreviewEntry Separator { get; } =
        new(MenuPreviewEntryKind.Separator, string.Empty, MenuPreviewItemState.BuiltIn);
}

/// <summary>Модель предпросмотра контекстного меню Windows для конкретного типа объекта.</summary>
internal sealed record MenuPreviewModel(
    MenuScope Scope,
    string ScopeLabel,
    IReadOnlyList<MenuPreviewEntry> Entries,
    int TotalMatchingCount,
    int ActiveCount,
    int AlreadyHiddenCount,
    int PendingHideCount,
    int PendingShowCount,
    int ActiveJunkCount,
    int BuiltInCount);

/// <summary>Чистая логика фильтрации по областям и построения предпросмотра контекстного меню Windows (без привязки к WPF).</summary>
internal static class MenuPreviewBuilder
{
    public static string ScopeLabel(MenuScope scope) => scope switch
    {
        MenuScope.Files => "Файлы",
        MenuScope.Folders => "Папки",
        MenuScope.Desktop => "Рабочий стол",
        MenuScope.Drives => "Диски",
        _ => "Все"
    };

    /// <summary>Контекстное меню Windows всегда открывается для конкретного объекта; при фильтре «Все» показываем меню для файлов.</summary>
    public static MenuScope ResolvePreviewScope(MenuScope scope) =>
        scope == MenuScope.All ? MenuScope.Files : scope;

    /// <summary>Проверяет, относится ли пункт меню к выбранному типу объекта.</summary>
    public static bool MatchesScope(MenuItemInfo? item, MenuScope scope)
    {
        if (item == null) return false;
        if (scope == MenuScope.All) return true;

        var tokens = SplitWhere(item.Where);
        var keys = item.VerbKeys;

        return scope switch
        {
            MenuScope.Files => MatchesFiles(tokens, keys),
            MenuScope.Folders => MatchesFolders(tokens, keys),
            MenuScope.Desktop => MatchesDesktop(tokens, keys),
            MenuScope.Drives => MatchesDrives(tokens, keys),
            _ => true
        };
    }

    /// <summary>Отбирает пункты списка по выбранной области («Все», «Файлы», «Папки», «Рабочий стол», «Диски»).</summary>
    public static List<MenuItemInfo> FilterByScope(IEnumerable<MenuItemInfo>? items, MenuScope scope)
    {
        if (items == null) return new List<MenuItemInfo>();
        var list = new List<MenuItemInfo>();
        foreach (var item in items)
        {
            if (item != null && MatchesScope(item, scope)) list.Add(item);
        }
        return list;
    }

    /// <summary>Вычисляет текущее или планируемое состояние пункта с учётом несохранённых переключений.</summary>
    public static MenuPreviewItemState GetItemState(MenuItemInfo item, IReadOnlySet<MenuItemInfo>? pendingToggles = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        bool pending = pendingToggles != null && pendingToggles.Contains(item);
        if (!item.Hidden) return pending ? MenuPreviewItemState.PendingHide : MenuPreviewItemState.Visible;
        return pending ? MenuPreviewItemState.PendingShow : MenuPreviewItemState.Hidden;
    }

    /// <summary>Строит правдивую модель предпросмотра контекстного меню Windows для выбранного типа объекта.</summary>
    public static MenuPreviewModel Build(
        IEnumerable<MenuItemInfo>? items,
        MenuScope scope,
        IReadOnlySet<MenuItemInfo>? pendingToggles = null,
        bool showAlreadyHidden = false)
    {
        var previewScope = ResolvePreviewScope(scope);
        var matching = FilterByScope(items, previewScope)
            .OrderByDescending(i => i.System)
            .ThenBy(i => i.Name ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        int activeCount = 0;
        int alreadyHiddenCount = 0;
        int pendingHideCount = 0;
        int pendingShowCount = 0;
        int activeJunkCount = 0;

        var liveEntries = new List<MenuPreviewEntry>();
        foreach (var item in matching)
        {
            var state = GetItemState(item, pendingToggles);
            switch (state)
            {
                case MenuPreviewItemState.Visible:
                    activeCount++;
                    if (item.Junk) activeJunkCount++;
                    break;
                case MenuPreviewItemState.PendingShow:
                    activeCount++;
                    pendingShowCount++;
                    if (item.Junk) activeJunkCount++;
                    break;
                case MenuPreviewItemState.PendingHide:
                    pendingHideCount++;
                    break;
                case MenuPreviewItemState.Hidden:
                    alreadyHiddenCount++;
                    break;
            }

            if (state != MenuPreviewItemState.Hidden || showAlreadyHidden)
            {
                string label = string.IsNullOrWhiteSpace(item.Name) ? "(без названия)" : item.Name.Trim();
                liveEntries.Add(new MenuPreviewEntry(MenuPreviewEntryKind.Item, label, state, item.Junk, IsDefaultAction: false, Source: item));
            }
        }

        var (topBuiltIns, bottomBuiltIns) = GetBuiltInEntries(previewScope);
        var entries = new List<MenuPreviewEntry>(topBuiltIns.Length + liveEntries.Count + bottomBuiltIns.Length + 2);
        entries.AddRange(topBuiltIns);
        if (liveEntries.Count > 0)
        {
            entries.Add(MenuPreviewEntry.Separator);
            entries.AddRange(liveEntries);
        }
        entries.Add(MenuPreviewEntry.Separator);
        entries.AddRange(bottomBuiltIns);

        return new MenuPreviewModel(
            Scope: previewScope,
            ScopeLabel: ScopeLabel(previewScope),
            Entries: entries,
            TotalMatchingCount: matching.Count,
            ActiveCount: activeCount,
            AlreadyHiddenCount: alreadyHiddenCount,
            PendingHideCount: pendingHideCount,
            PendingShowCount: pendingShowCount,
            ActiveJunkCount: activeJunkCount,
            BuiltInCount: topBuiltIns.Length + bottomBuiltIns.Length);
    }

    /// <summary>Краткая правдивая подпись под заголовком предпросмотра (без выдуманных метрик).</summary>
    public static string FormatSummary(MenuPreviewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var parts = new List<string> { $"Правый клик: {model.ScopeLabel}" };
        if (model.TotalMatchingCount == 0)
        {
            parts.Add("дополнительных пунктов нет");
        }
        else
        {
            parts.Add($"показано {model.ActiveCount} из {model.TotalMatchingCount}");
            if (model.PendingHideCount > 0) parts.Add($"уберётся: {model.PendingHideCount}");
            if (model.PendingShowCount > 0) parts.Add($"вернётся: {model.PendingShowCount}");
        }
        return string.Join(" · ", parts);
    }

    private static (MenuPreviewEntry[] Top, MenuPreviewEntry[] Bottom) GetBuiltInEntries(MenuScope scope) => scope switch
    {
        MenuScope.Desktop => (
            new[]
            {
                BuiltIn("Вид / Сортировка"),
                BuiltIn("Обновить")
            },
            new[]
            {
                BuiltIn("Создать"),
                BuiltIn("Свойства / Персонализация")
            }),
        MenuScope.Drives => (
            new[]
            {
                BuiltIn("Открыть", isDefault: true)
            },
            new[]
            {
                BuiltIn("Копировать"),
                BuiltIn("Свойства")
            }),
        _ => (
            new[]
            {
                BuiltIn("Открыть", isDefault: true)
            },
            new[]
            {
                BuiltIn("Вырезать / Копировать"),
                BuiltIn("Свойства")
            })
    };

    private static MenuPreviewEntry BuiltIn(string label, bool isDefault = false) =>
        new(MenuPreviewEntryKind.BuiltIn, label, MenuPreviewItemState.BuiltIn, IsJunk: false, IsDefaultAction: isDefault, Source: null);

    private static string[] SplitWhere(string? where)
    {
        if (string.IsNullOrWhiteSpace(where)) return Array.Empty<string>();
        return where.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static bool MatchesFiles(string[] tokens, List<string>? verbKeys)
    {
        foreach (var t in tokens)
        {
            if (ContainsAny(t, "файл", "картин", "видео", "музык", "текст", "pdf", "архив")) return true;
        }
        if (verbKeys != null)
        {
            foreach (var k in verbKeys)
            {
                if (string.IsNullOrEmpty(k)) continue;
                if (k.StartsWith(@"*\", StringComparison.OrdinalIgnoreCase)
                    || k.StartsWith(@"AllFilesystemObjects\", StringComparison.OrdinalIgnoreCase)
                    || k.StartsWith(@"SystemFileAssociations\", StringComparison.OrdinalIgnoreCase)
                    || k.StartsWith(".", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool MatchesFolders(string[] tokens, List<string>? verbKeys)
    {
        foreach (var t in tokens)
        {
            if (t.Contains("папк", StringComparison.OrdinalIgnoreCase)) return true;
        }
        if (verbKeys != null)
        {
            foreach (var k in verbKeys)
            {
                if (string.IsNullOrEmpty(k)) continue;
                if (k.StartsWith(@"Directory\", StringComparison.OrdinalIgnoreCase)
                    || k.StartsWith(@"Folder\", StringComparison.OrdinalIgnoreCase)
                    || k.StartsWith(@"AllFilesystemObjects\", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool MatchesDesktop(string[] tokens, List<string>? verbKeys)
    {
        foreach (var t in tokens)
        {
            if (ContainsAny(t, "рабоч", "фон")) return true;
        }
        if (verbKeys != null)
        {
            foreach (var k in verbKeys)
            {
                if (string.IsNullOrEmpty(k)) continue;
                if (k.StartsWith(@"DesktopBackground\", StringComparison.OrdinalIgnoreCase)
                    || k.StartsWith(@"Directory\Background\", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool MatchesDrives(string[] tokens, List<string>? verbKeys)
    {
        foreach (var t in tokens)
        {
            if (t.Contains("диск", StringComparison.OrdinalIgnoreCase)) return true;
        }
        if (verbKeys != null)
        {
            foreach (var k in verbKeys)
            {
                if (string.IsNullOrEmpty(k)) continue;
                if (k.StartsWith(@"Drive\", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    private static bool ContainsAny(string text, params string[] needles)
    {
        foreach (var n in needles)
        {
            if (text.Contains(n, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
