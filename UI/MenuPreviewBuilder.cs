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

/// <summary>Категория значка Segoe Fluent Icons для пункта контекстного меню.</summary>
internal enum MenuPreviewIconKind
{
    Open,
    Print,
    Shield,
    Share,
    Send,
    Archive,
    Media,
    Image,
    Terminal,
    Edit,
    Folder,
    Pin,
    History,
    Search,
    Copy,
    Cut,
    Delete,
    Refresh,
    View,
    New,
    Properties,
    Disk,
    App
}

/// <summary>Описание визуальной «сцены Windows» за всплывающим контекстным меню.</summary>
internal sealed record MenuPreviewScene(
    MenuScope Scope,
    string Breadcrumb,
    string StageGlyph,
    string TargetName,
    string TargetMeta,
    string TargetGlyph,
    bool IsDesktop);

/// <summary>Строка модели предпросмотра контекстного меню Windows.</summary>
internal sealed record MenuPreviewEntry(
    MenuPreviewEntryKind Kind,
    string Label,
    MenuPreviewItemState State,
    bool IsJunk = false,
    bool IsDefaultAction = false,
    MenuItemInfo? Source = null,
    MenuPreviewIconKind Icon = MenuPreviewIconKind.App,
    bool HasSubmenu = false)
{
    public static MenuPreviewEntry Separator { get; } =
        new(MenuPreviewEntryKind.Separator, string.Empty, MenuPreviewItemState.BuiltIn);
}

/// <summary>Модель предпросмотра контекстного меню Windows для конкретного типа объекта.</summary>
internal sealed record MenuPreviewModel(
    MenuScope Scope,
    string ScopeLabel,
    bool IsClassicMode,
    bool ShowWin11QuickBar,
    bool ShowWin11MoreOptions,
    MenuPreviewScene Scene,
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

    /// <summary>Возвращает описание сцены Windows (заголовок Проводника, выбранный объект и значок) для активной области.</summary>
    public static MenuPreviewScene GetScene(MenuScope scope) => ResolvePreviewScope(scope) switch
    {
        MenuScope.Folders => new(MenuScope.Folders, "Проводник · Папка", "\uE8B7", "Проекты", "Папка", "\uE8B7", IsDesktop: false),
        MenuScope.Desktop => new(MenuScope.Desktop, "Рабочий стол", "\uE7F4", "Рабочий стол", string.Empty, "\uE7F4", IsDesktop: true),
        MenuScope.Drives => new(MenuScope.Drives, "Этот компьютер · Системный диск", "\uE7F4", "Системный диск", "NTFS", "\uEDA2", IsDesktop: false),
        _ => new(MenuScope.Files, "Проводник · Файл", "\uE8B7", "Документ.pdf", "248 КБ", "\uE8A5", IsDesktop: false)
    };

    /// <summary>Подбирает категорию значка по названию пункта контекстного меню.</summary>
    public static MenuPreviewIconKind ClassifyIcon(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return MenuPreviewIconKind.App;
        var s = label.Trim();

        if (ContainsAny(s, "терминал", "terminal", "git", "bash", "powershell", "cmd", "консол")) return MenuPreviewIconKind.Terminal;
        if (ContainsAny(s, "defender", "антивирус", "проверить с помощью", "encryption", "шифров", "безопасн", "kaspersky", "dr.web", "eset", "malwarebytes", "bitlocker")) return MenuPreviewIconKind.Shield;
        if (ContainsAny(s, "7-zip", "winrar", "winzip", "peazip", "архив", "archive", "извлеч", "extract", "compress", "сжать", "zip", "rar")) return MenuPreviewIconKind.Archive;
        if (ContainsAny(s, "печать", "print")) return MenuPreviewIconKind.Print;
        if (ContainsAny(s, "поделиться", "предоставить доступ", "share")) return MenuPreviewIconKind.Share;
        if (ContainsAny(s, "отправить", "sendto", "почт", "mail")) return MenuPreviewIconKind.Send;
        if (ContainsAny(s, "clipchamp", "vlc", "передать на устройство", "воспроизвед", "воспроизвести", "медиаплеер", "плейлист", "видео", "музык", "media", "video", "audio", "play", "cast", "mpc-hc", "potplayer", "aimp", "foobar")) return MenuPreviewIconKind.Media;
        if (ContainsAny(s, "фотограф", "paint", "designer", "обои", "фоном рабочего стола", "wallpaper", "photos", "картин", "изображен", "image", "photoshop", "gimp")) return MenuPreviewIconKind.Image;
        if (ContainsAny(s, "bing", "визуальный поиск", "copilot", "поиск", "search")) return MenuPreviewIconKind.Search;
        if (ContainsAny(s, "прежнюю версию", "previous version", "истори")) return MenuPreviewIconKind.History;
        if (ContainsAny(s, "закрепить", "избранн", "pin", "taskband", "startallback", "start menu")) return MenuPreviewIconKind.Pin;
        if (ContainsAny(s, "блокнот", "notepad", "code", "изменить", "редактир", "edit", "sublime")) return MenuPreviewIconKind.Edit;
        if (ContainsAny(s, "вырезать", "cut")) return MenuPreviewIconKind.Cut;
        if (ContainsAny(s, "копировать", "copy", "путь")) return MenuPreviewIconKind.Copy;
        if (ContainsAny(s, "удалить", "delete")) return MenuPreviewIconKind.Delete;
        if (ContainsAny(s, "обновить", "refresh")) return MenuPreviewIconKind.Refresh;
        if (ContainsAny(s, "вид", "сортиров", "view", "sort")) return MenuPreviewIconKind.View;
        if (ContainsAny(s, "создать", "new")) return MenuPreviewIconKind.New;
        if (ContainsAny(s, "библиотек", "library", "work folders", "рабочие папки", "папк", "folder")) return MenuPreviewIconKind.Folder;
        if (ContainsAny(s, "диск", "storage", "cd burning", "portable", "drive")) return MenuPreviewIconKind.Disk;
        if (ContainsAny(s, "свойства", "персонализац", "nvidia", "amd", "intel", "панель управления", "настройк", "properties")) return MenuPreviewIconKind.Properties;
        if (ContainsAny(s, "открыть", "open")) return MenuPreviewIconKind.Open;

        return MenuPreviewIconKind.App;
    }

    /// <summary>Возвращает глиф Segoe Fluent Icons / Segoe MDL2 Assets для категории значка.</summary>
    public static string IconGlyph(MenuPreviewIconKind kind) => kind switch
    {
        MenuPreviewIconKind.Open => "\uE8E5",
        MenuPreviewIconKind.Print => "\uE749",
        MenuPreviewIconKind.Shield => "\uE83D",
        MenuPreviewIconKind.Share => "\uE72D",
        MenuPreviewIconKind.Send => "\uE724",
        MenuPreviewIconKind.Archive => "\uE7B8",
        MenuPreviewIconKind.Media => "\uE714",
        MenuPreviewIconKind.Image => "\uEB9F",
        MenuPreviewIconKind.Terminal => "\uE756",
        MenuPreviewIconKind.Edit => "\uE70F",
        MenuPreviewIconKind.Folder => "\uE8B7",
        MenuPreviewIconKind.Pin => "\uE718",
        MenuPreviewIconKind.History => "\uE81C",
        MenuPreviewIconKind.Search => "\uE721",
        MenuPreviewIconKind.Copy => "\uE8C8",
        MenuPreviewIconKind.Cut => "\uE8C6",
        MenuPreviewIconKind.Delete => "\uE74D",
        MenuPreviewIconKind.Refresh => "\uE72C",
        MenuPreviewIconKind.View => "\uE8CB",
        MenuPreviewIconKind.New => "\uE710",
        MenuPreviewIconKind.Properties => "\uE713",
        MenuPreviewIconKind.Disk => "\uEDA2",
        _ => "\uE71D"
    };

    /// <summary>Определяет, открывает ли пункт вложенное подменю (показываем стрелку › справа).</summary>
    public static bool HasSubmenu(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return false;
        return ContainsAny(label, "отправить", "предоставить доступ", "добавить в библиотеку", "7-zip", "winrar", "peazip", "открыть с помощью");
    }

    /// <summary>Строит правдивую модель предпросмотра контекстного меню Windows для выбранного типа объекта.</summary>
    public static MenuPreviewModel Build(
        IEnumerable<MenuItemInfo>? items,
        MenuScope scope,
        IReadOnlySet<MenuItemInfo>? pendingToggles = null,
        bool showAlreadyHidden = false,
        bool isClassic = false)
    {
        var previewScope = ResolvePreviewScope(scope);
        var scene = GetScene(previewScope);
        var matching = FilterByScope(items, previewScope)
            .OrderByDescending(i => i.System)
            .ThenBy(i => ShellMenu.CleanDisplayName(i.Name), StringComparer.CurrentCultureIgnoreCase)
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
                string label = ShellMenu.CleanDisplayName(item.Name);
                liveEntries.Add(new MenuPreviewEntry(
                    MenuPreviewEntryKind.Item,
                    label,
                    state,
                    item.Junk,
                    IsDefaultAction: false,
                    Source: item,
                    Icon: ClassifyIcon(label),
                    HasSubmenu: HasSubmenu(label)));
            }
        }

        var (topBuiltIns, bottomBuiltIns) = GetBuiltInEntries(previewScope, isClassic);
        var entries = new List<MenuPreviewEntry>(topBuiltIns.Length + liveEntries.Count + bottomBuiltIns.Length + 2);
        entries.AddRange(topBuiltIns);
        if (liveEntries.Count > 0)
        {
            entries.Add(MenuPreviewEntry.Separator);
            entries.AddRange(liveEntries);
        }
        entries.Add(MenuPreviewEntry.Separator);
        entries.AddRange(bottomBuiltIns);

        int builtInCount = entries.Count(e => e.Kind == MenuPreviewEntryKind.BuiltIn);
        bool showWin11QuickBar = !isClassic && previewScope != MenuScope.Desktop;
        bool showWin11MoreOptions = !isClassic;

        return new MenuPreviewModel(
            Scope: previewScope,
            ScopeLabel: ScopeLabel(previewScope),
            IsClassicMode: isClassic,
            ShowWin11QuickBar: showWin11QuickBar,
            ShowWin11MoreOptions: showWin11MoreOptions,
            Scene: scene,
            Entries: entries,
            TotalMatchingCount: matching.Count,
            ActiveCount: activeCount,
            AlreadyHiddenCount: alreadyHiddenCount,
            PendingHideCount: pendingHideCount,
            PendingShowCount: pendingShowCount,
            ActiveJunkCount: activeJunkCount,
            BuiltInCount: builtInCount);
    }

    /// <summary>Вычисляет, видна ли строка в предпросмотре для выбранной фазы «До / После» и режима «Демо».</summary>
    public static bool IsItemVisibleInPhase(
        MenuItemInfo item,
        MenuPreviewItemState state,
        bool showAfter,
        bool simulateCleanJunk,
        bool hasPendingInScope,
        bool showAlreadyHidden)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (!showAfter)
        {
            // Фаза «До»: при наличии неприменённых правок показываем исходное состояние до них (!Hidden);
            // в режиме сравнения/демо без правок показываем «захламлённое» меню целиком (включая уже скрытые и лишние).
            return hasPendingInScope && !simulateCleanJunk ? !item.Hidden : true;
        }

        // Фаза «После»
        if (simulateCleanJunk && !hasPendingInScope)
        {
            return !item.Hidden && !item.Junk;
        }

        if (showAlreadyHidden)
            return true;

        return state is MenuPreviewItemState.Visible or MenuPreviewItemState.PendingShow;
    }

    /// <summary>Формирует честную подпись для нижней полоски сцены предпросмотра («До» / «После»).</summary>
    public static string FormatPhaseCaption(
        MenuPreviewModel model,
        bool showAfter,
        bool simulateCleanJunk,
        int visibleCount)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.TotalMatchingCount == 0)
            return "Дополнительных пунктов в этой области нет";

        bool hasPending = model.PendingHideCount > 0 || model.PendingShowCount > 0;
        int collapsed = Math.Max(0, model.TotalMatchingCount - visibleCount);

        if (!showAfter)
        {
            if (hasPending && !simulateCleanJunk)
                return $"До ваших изменений · показано {visibleCount} из {model.TotalMatchingCount}";
            return model.ActiveJunkCount > 0 || model.AlreadyHiddenCount > 0
                ? $"Исходное меню · {visibleCount} {PluralPoints(visibleCount)}"
                : $"Текущее меню · {visibleCount} {PluralPoints(visibleCount)}";
        }

        if (simulateCleanJunk && !hasPending)
        {
            return collapsed > 0
                ? $"Чистое меню без лишнего · осталось {visibleCount} (скрыто {collapsed})"
                : $"Лишних пунктов в этой области нет · {visibleCount} {PluralPoints(visibleCount)}";
        }

        if (hasPending)
            return $"После применения · останется {visibleCount} из {model.TotalMatchingCount}";

        return collapsed > 0
            ? $"Текущее меню · показано {visibleCount} из {model.TotalMatchingCount} (скрыто {collapsed})"
            : $"Текущее меню · показано {visibleCount} из {model.TotalMatchingCount}";
    }

    private static string PluralPoints(int n)
    {
        int mod100 = n % 100;
        if (mod100 is >= 11 and <= 14) return "пунктов";
        return (n % 10) switch
        {
            1 => "пункт",
            2 or 3 or 4 => "пункта",
            _ => "пунктов"
        };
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

    private static (MenuPreviewEntry[] Top, MenuPreviewEntry[] Bottom) GetBuiltInEntries(MenuScope scope, bool isClassic) => scope switch
    {
        MenuScope.Desktop => (
            new[]
            {
                BuiltIn("Вид", MenuPreviewIconKind.View, hasSubmenu: true),
                BuiltIn("Сортировка", MenuPreviewIconKind.View, hasSubmenu: true),
                BuiltIn("Обновить", MenuPreviewIconKind.Refresh)
            },
            new[]
            {
                BuiltIn("Создать", MenuPreviewIconKind.New, hasSubmenu: true),
                BuiltIn("Персонализация", MenuPreviewIconKind.Properties)
            }),
        MenuScope.Drives => (
            new[]
            {
                BuiltIn("Открыть", MenuPreviewIconKind.Open, isDefault: true)
            },
            isClassic
                ? new[]
                {
                    BuiltIn("Копировать", MenuPreviewIconKind.Copy),
                    MenuPreviewEntry.Separator,
                    BuiltIn("Свойства", MenuPreviewIconKind.Properties)
                }
                : new[]
                {
                    BuiltIn("Свойства", MenuPreviewIconKind.Properties)
                }),
        _ => (
            new[]
            {
                BuiltIn("Открыть", MenuPreviewIconKind.Open, isDefault: true)
            },
            isClassic
                ? new[]
                {
                    BuiltIn("Вырезать", MenuPreviewIconKind.Cut),
                    BuiltIn("Копировать", MenuPreviewIconKind.Copy),
                    BuiltIn("Удалить", MenuPreviewIconKind.Delete),
                    MenuPreviewEntry.Separator,
                    BuiltIn("Свойства", MenuPreviewIconKind.Properties)
                }
                : new[]
                {
                    BuiltIn("Свойства", MenuPreviewIconKind.Properties)
                })
    };

    private static MenuPreviewEntry BuiltIn(string label, MenuPreviewIconKind icon, bool isDefault = false, bool hasSubmenu = false) =>
        new(MenuPreviewEntryKind.BuiltIn, label, MenuPreviewItemState.BuiltIn, IsJunk: false, IsDefaultAction: isDefault, Source: null, Icon: icon, HasSubmenu: hasSubmenu);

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
