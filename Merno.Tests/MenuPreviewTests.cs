// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;
using Merno.UI;

namespace Merno.Tests;

public class MenuPreviewTests
{
    private static List<MenuItemInfo> SampleItems() =>
    [
        new MenuItemInfo { Name = "Поделиться", Where = "Файлы", System = true, Junk = true, Hidden = false },
        new MenuItemInfo { Name = "Сделать фоном рабочего стола", Where = "Картинки", System = true, Junk = false, Hidden = false, VerbKeys = [@"SystemFileAssociations\image\shell\setdesktopwallpaper"] },
        new MenuItemInfo { Name = "Изменить в Clipchamp", Where = "Видео и картинки", System = true, Junk = true, Hidden = true },
        new MenuItemInfo { Name = "Проверить с помощью Microsoft Defender", Where = "Файлы и папки", System = true, Junk = false, Hidden = false },
        new MenuItemInfo { Name = "Открыть в Терминале", Where = "Папки", System = true, Junk = false, Hidden = false },
        new MenuItemInfo { Name = "Git Bash Here", Where = "Фон папки", System = false, Junk = false, Hidden = false, VerbKeys = [@"Directory\Background\shell\git_shell"] },
        new MenuItemInfo { Name = "Панель управления NVIDIA", Where = "Рабочий стол", System = false, Junk = false, Hidden = false },
        new MenuItemInfo { Name = "Проверить диск в утилите", Where = "Диски", System = false, Junk = false, Hidden = false, VerbKeys = [@"Drive\shell\checktool"] },
        new MenuItemInfo { Name = "7-Zip", Where = "Файлы, Диски", System = false, Junk = false, Hidden = false }
    ];

    [Fact]
    public void FilterByScope_MatchesFilesFoldersDesktopDrivesAccurately()
    {
        var items = SampleItems();

        Assert.Equal(items.Count, MenuPreviewBuilder.FilterByScope(items, MenuScope.All).Count);

        var files = MenuPreviewBuilder.FilterByScope(items, MenuScope.Files).Select(i => i.Name).ToList();
        Assert.Contains("Поделиться", files);
        Assert.Contains("Сделать фоном рабочего стола", files);
        Assert.Contains("Изменить в Clipchamp", files);
        Assert.Contains("Проверить с помощью Microsoft Defender", files);
        Assert.Contains("7-Zip", files);
        Assert.DoesNotContain("Открыть в Терминале", files);
        Assert.DoesNotContain("Панель управления NVIDIA", files);
        Assert.DoesNotContain("Проверить диск в утилите", files);

        var folders = MenuPreviewBuilder.FilterByScope(items, MenuScope.Folders).Select(i => i.Name).ToList();
        Assert.Contains("Проверить с помощью Microsoft Defender", folders);
        Assert.Contains("Открыть в Терминале", folders);
        Assert.Contains("Git Bash Here", folders);
        Assert.DoesNotContain("Поделиться", folders);
        Assert.DoesNotContain("Панель управления NVIDIA", folders);

        var desktop = MenuPreviewBuilder.FilterByScope(items, MenuScope.Desktop).Select(i => i.Name).ToList();
        Assert.Contains("Git Bash Here", desktop);
        Assert.Contains("Панель управления NVIDIA", desktop);
        // «Сделать фоном рабочего стола» имеет Where = «Картинки», не должно попадать в «Рабочий стол»
        Assert.DoesNotContain("Сделать фоном рабочего стола", desktop);
        Assert.DoesNotContain("Поделиться", desktop);

        var drives = MenuPreviewBuilder.FilterByScope(items, MenuScope.Drives).Select(i => i.Name).ToList();
        Assert.Contains("Проверить диск в утилите", drives);
        Assert.Contains("7-Zip", drives);
        Assert.DoesNotContain("Открыть в Терминале", drives);
    }

    [Fact]
    public void FilterByScope_HandlesNullAndEmptyGracefully()
    {
        Assert.Empty(MenuPreviewBuilder.FilterByScope(null, MenuScope.Files));
        Assert.False(MenuPreviewBuilder.MatchesScope(null, MenuScope.All));
        Assert.False(MenuPreviewBuilder.MatchesScope(new MenuItemInfo { Name = "Без места", Where = "" }, MenuScope.Files));
        Assert.True(MenuPreviewBuilder.MatchesScope(new MenuItemInfo { Name = "Без места", Where = "" }, MenuScope.All));
    }

    [Fact]
    public void GetItemState_ReflectsHiddenAndPendingToggles()
    {
        var shown = new MenuItemInfo { Name = "Поделиться", Where = "Файлы", Hidden = false };
        var hidden = new MenuItemInfo { Name = "Изменить в Paint", Where = "Картинки", Hidden = true };

        Assert.Equal(MenuPreviewItemState.Visible, MenuPreviewBuilder.GetItemState(shown));
        Assert.Equal(MenuPreviewItemState.Hidden, MenuPreviewBuilder.GetItemState(hidden));

        var pending = new HashSet<MenuItemInfo> { shown, hidden };
        Assert.Equal(MenuPreviewItemState.PendingHide, MenuPreviewBuilder.GetItemState(shown, pending));
        Assert.Equal(MenuPreviewItemState.PendingShow, MenuPreviewBuilder.GetItemState(hidden, pending));
    }

    [Fact]
    public void Build_Win11ModeShowsQuickBarAndMoreOptionsWithoutClassicCutCopyRows()
    {
        var items = SampleItems();
        var model = MenuPreviewBuilder.Build(items, MenuScope.All, isClassic: false);

        Assert.Equal(MenuScope.Files, model.Scope);
        Assert.Equal("Файлы", model.ScopeLabel);
        Assert.False(model.IsClassicMode);
        Assert.True(model.ShowWin11QuickBar);
        Assert.True(model.ShowWin11MoreOptions);
        Assert.Equal("Проводник · Файл", model.Scene.Breadcrumb);
        Assert.Equal("Документ.pdf", model.Scene.TargetName);
        Assert.False(model.Scene.IsDesktop);

        Assert.Equal(5, model.TotalMatchingCount);
        Assert.Equal(4, model.ActiveCount);
        Assert.Equal(1, model.AlreadyHiddenCount);
        Assert.Equal(0, model.PendingHideCount);
        Assert.Equal(0, model.PendingShowCount);
        Assert.Equal(1, model.ActiveJunkCount);

        var builtIns = model.Entries.Where(e => e.Kind == MenuPreviewEntryKind.BuiltIn).Select(e => e.Label).ToList();
        Assert.Contains("Открыть", builtIns);
        Assert.Contains("Свойства", builtIns);
        Assert.DoesNotContain("Вырезать", builtIns);
        Assert.DoesNotContain("Копировать", builtIns);
        Assert.Equal(builtIns.Count, model.BuiltInCount);

        var liveLabels = model.Entries.Where(e => e.Kind == MenuPreviewEntryKind.Item).Select(e => e.Label).ToList();
        Assert.Contains("Поделиться", liveLabels);
        Assert.Contains("7-Zip", liveLabels);
        Assert.DoesNotContain("Изменить в Clipchamp", liveLabels);
        Assert.DoesNotContain("Открыть в Терминале", liveLabels);

        var shareEntry = model.Entries.Single(e => e.Label == "Поделиться");
        Assert.True(shareEntry.IsJunk);
        Assert.Equal(MenuPreviewItemState.Visible, shareEntry.State);
        Assert.Equal(MenuPreviewIconKind.Share, shareEntry.Icon);

        var sevenZipEntry = model.Entries.Single(e => e.Label == "7-Zip");
        Assert.Equal(MenuPreviewIconKind.Archive, sevenZipEntry.Icon);
        Assert.True(sevenZipEntry.HasSubmenu);
    }

    [Fact]
    public void Build_Win10ClassicModeHidesWin11ChromeAndShowsClassicActionRows()
    {
        var items = SampleItems();
        var model = MenuPreviewBuilder.Build(items, MenuScope.Files, isClassic: true);

        Assert.True(model.IsClassicMode);
        Assert.False(model.ShowWin11QuickBar);
        Assert.False(model.ShowWin11MoreOptions);

        var builtIns = model.Entries.Where(e => e.Kind == MenuPreviewEntryKind.BuiltIn).Select(e => e.Label).ToList();
        Assert.Contains("Открыть", builtIns);
        Assert.Contains("Вырезать", builtIns);
        Assert.Contains("Копировать", builtIns);
        Assert.Contains("Удалить", builtIns);
        Assert.Contains("Свойства", builtIns);
        Assert.Equal(builtIns.Count, model.BuiltInCount);

        var driveClassic = MenuPreviewBuilder.Build(items, MenuScope.Drives, isClassic: true);
        var driveBuiltIns = driveClassic.Entries.Where(e => e.Kind == MenuPreviewEntryKind.BuiltIn).Select(e => e.Label).ToList();
        Assert.Contains("Открыть", driveBuiltIns);
        Assert.Contains("Копировать", driveBuiltIns);
        Assert.Contains("Свойства", driveBuiltIns);
    }

    [Fact]
    public void Build_TracksPendingHideAndPendingShowAndOptionalHiddenView()
    {
        var items = SampleItems();
        var share = items.Single(i => i.Name == "Поделиться");
        var clipchamp = items.Single(i => i.Name == "Изменить в Clipchamp");

        // Снимаем галочку с «Поделиться» и ставим на скрытый «Изменить в Clipchamp»
        var pending = new HashSet<MenuItemInfo> { share, clipchamp };
        var model = MenuPreviewBuilder.Build(items, MenuScope.Files, pending);

        Assert.Equal(4, model.ActiveCount); // было 4: -1 (Поделиться), +1 (Clipchamp)
        Assert.Equal(1, model.PendingHideCount);
        Assert.Equal(1, model.PendingShowCount);
        Assert.Equal(0, model.AlreadyHiddenCount);
        Assert.Equal(1, model.ActiveJunkCount); // Clipchamp junk станет активным, Поделиться — уберётся

        var shareEntry = model.Entries.Single(e => e.Source == share);
        Assert.Equal(MenuPreviewItemState.PendingHide, shareEntry.State);

        var clipEntry = model.Entries.Single(e => e.Source == clipchamp);
        Assert.Equal(MenuPreviewItemState.PendingShow, clipEntry.State);
        Assert.True(clipEntry.IsJunk);

        // Без pending: скрытый Clipchamp появляется только при showAlreadyHidden: true
        var withHidden = MenuPreviewBuilder.Build(items, MenuScope.Files, showAlreadyHidden: true);
        var hiddenEntry = withHidden.Entries.Single(e => e.Source == clipchamp);
        Assert.Equal(MenuPreviewItemState.Hidden, hiddenEntry.State);
    }

    [Fact]
    public void Build_GeneratesDistinctScenesAndBuiltInsForDesktopFoldersAndDrives()
    {
        var items = SampleItems();

        var desktopModel = MenuPreviewBuilder.Build(items, MenuScope.Desktop, isClassic: false);
        Assert.Equal("Рабочий стол", desktopModel.ScopeLabel);
        Assert.Equal("Рабочий стол", desktopModel.Scene.Breadcrumb);
        Assert.True(desktopModel.Scene.IsDesktop);
        Assert.False(desktopModel.ShowWin11QuickBar); // На пустом рабочем столе нет Вырезать/Удалить
        Assert.True(desktopModel.ShowWin11MoreOptions);
        Assert.Contains(desktopModel.Entries, e => e.Kind == MenuPreviewEntryKind.BuiltIn && e.Label == "Вид" && e.HasSubmenu);
        Assert.Contains(desktopModel.Entries, e => e.Kind == MenuPreviewEntryKind.BuiltIn && e.Label == "Обновить");
        Assert.Contains(desktopModel.Entries, e => e.Kind == MenuPreviewEntryKind.BuiltIn && e.Label == "Создать" && e.HasSubmenu);
        Assert.Contains(desktopModel.Entries, e => e.Kind == MenuPreviewEntryKind.Item && e.Label == "Git Bash Here");
        Assert.Contains(desktopModel.Entries, e => e.Kind == MenuPreviewEntryKind.Item && e.Label == "Панель управления NVIDIA");

        var folderModel = MenuPreviewBuilder.Build(items, MenuScope.Folders, isClassic: false);
        Assert.Equal("Проводник · Папка", folderModel.Scene.Breadcrumb);
        Assert.Equal("Проекты", folderModel.Scene.TargetName);
        Assert.True(folderModel.ShowWin11QuickBar);

        var driveModel = MenuPreviewBuilder.Build(items, MenuScope.Drives, isClassic: false);
        Assert.Equal("Диски", driveModel.ScopeLabel);
        Assert.Equal("Этот компьютер · Системный диск", driveModel.Scene.Breadcrumb);
        Assert.Equal("Системный диск", driveModel.Scene.TargetName);
        Assert.Contains(driveModel.Entries, e => e.Kind == MenuPreviewEntryKind.BuiltIn && e.Label == "Открыть");
        Assert.Contains(driveModel.Entries, e => e.Kind == MenuPreviewEntryKind.BuiltIn && e.Label == "Свойства");
        Assert.Contains(driveModel.Entries, e => e.Kind == MenuPreviewEntryKind.Item && e.Label == "Проверить диск в утилите");

        var emptyDrives = MenuPreviewBuilder.Build(Array.Empty<MenuItemInfo>(), MenuScope.Drives);
        Assert.Equal(0, emptyDrives.TotalMatchingCount);
        Assert.DoesNotContain(emptyDrives.Entries, e => e.Kind == MenuPreviewEntryKind.Item);
        string emptySummary = MenuPreviewBuilder.FormatSummary(emptyDrives);
        Assert.Contains("Диски", emptySummary);
        Assert.Contains("дополнительных пунктов нет", emptySummary);
        Assert.DoesNotContain("мс", emptySummary, StringComparison.OrdinalIgnoreCase);

        var pending = new HashSet<MenuItemInfo> { items.Single(i => i.Name == "Поделиться") };
        string pendingSummary = MenuPreviewBuilder.FormatSummary(MenuPreviewBuilder.Build(items, MenuScope.Files, pending));
        Assert.Contains("Файлы", pendingSummary);
        Assert.Contains("уберётся: 1", pendingSummary);
        Assert.DoesNotContain("мс", pendingSummary, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Открыть", "Open")]
    [InlineData("Печать (для картинок)", "Print")]
    [InlineData("Проверить с помощью Microsoft Defender", "Shield")]
    [InlineData("Отправить", "Send")]
    [InlineData("Поделиться", "Share")]
    [InlineData("7-Zip Shell Extension", "Archive")]
    [InlineData("Compressed Archive Folder Context Menu", "Archive")]
    [InlineData("Изменить в Clipchamp", "Media")]
    [InlineData("Воспроизвести в VLC", "Media")]
    [InlineData("Воспроизведение с помощью Медиаплеера", "Media")]
    [InlineData("Добавить в Медиаплеер очередь воспроизведения", "Media")]
    [InlineData("Сделать фоном рабочего стола", "Image")]
    [InlineData("Удалить объект («Фотографии»)", "Image")]
    [InlineData("Открыть в Терминале", "Terminal")]
    [InlineData("Git Bash Here", "Terminal")]
    [InlineData("Добавить в библиотеку", "Folder")]
    [InlineData("Изменить в Блокноте", "Edit")]
    [InlineData("Панель управления NVIDIA", "Properties")]
    [InlineData("Неизвестная утилита", "App")]
    public void ClassifyIcon_MapsContextualFluentCategoriesAccurately(string label, string expectedKind)
    {
        var actual = MenuPreviewBuilder.ClassifyIcon(label);
        Assert.Equal(Enum.Parse<MenuPreviewIconKind>(expectedKind), actual);
        Assert.False(string.IsNullOrEmpty(MenuPreviewBuilder.IconGlyph(actual)));
    }

    [Fact]
    public void ClsidResolution_ResolvesFriendlyNamesFromRegistryOrDllAndNeverExposesRawGuids()
    {
        const string guid = "{a2a9545d-a0c2-42b4-9708-a0b2badd77c9}";

        Assert.True(ShellMenu.IsRawGuid(guid));
        Assert.True(ShellMenu.IsRawGuid("a2a9545d-a0c2-42b4-9708-a0b2badd77c9"));
        Assert.False(ShellMenu.IsRawGuid("7-Zip"));

        Assert.True(ShellMenu.IsGenericExtensionName("Shell Extension"));
        Assert.True(ShellMenu.IsGenericExtensionName("ContextMenuHandler"));
        Assert.True(ShellMenu.IsGenericExtensionName(guid));
        Assert.False(ShellMenu.IsGenericExtensionName("7-Zip Shell Extension"));

        // 1. MUIVerb имеет приоритет над сырым GUID
        Assert.Equal("StartAllBack",
            ShellMenu.ResolveHandlerDisplayName(guid, null, "StartAllBack", null, guid));

        // 2. Если (Default) — шаблонный «Shell Extension», берём осмысленное имя ключа
        Assert.Equal("WinRAR",
            ShellMenu.ResolveHandlerDisplayName("WinRAR", "Shell Extension", null, null, guid));

        // 3. Если ключ — сырой GUID и в CLSID пусто, берём FileDescription из DLL
        Assert.Equal("StartAllBack main library",
            ShellMenu.ResolveHandlerDisplayName(
                guid,
                null,
                null,
                @"C:\Users\Test\AppData\Local\StartAllBack\StartAllBackX64.dll",
                guid,
                fileDescriptionLookup: _ => "StartAllBack main library"));

        // 4. Если FileDescription пустой/шаблонный — берём чистое имя DLL без .dll
        Assert.Equal("StartAllBackX64",
            ShellMenu.ResolveHandlerDisplayName(
                guid,
                "Shell Extension",
                null,
                "\"C:\\Users\\Test\\StartAllBack\\StartAllBackX64.dll\"",
                guid,
                fileDescriptionLookup: _ => "Shell Extension"));

        // 5. Если и имя DLL шаблонное (shellext.dll) — берём имя папки приложения
        Assert.Equal("WinRAR",
            ShellMenu.ResolveHandlerDisplayName(
                guid,
                null,
                null,
                @"C:\Program Files\WinRAR\shellext.dll",
                guid,
                fileDescriptionLookup: _ => null));

        // 6. Если вообще ничего не удалось прочитать — чистая заглушка без сырого {GUID}
        var fallback = ShellMenu.ResolveHandlerDisplayName(guid, guid, null, null, guid, _ => null);
        Assert.Equal(ShellMenu.UnknownExtensionFallback, fallback);
        Assert.False(ShellMenu.IsRawGuid(fallback));
        Assert.DoesNotContain("{", fallback);

        // 7. Даже если сырой GUID случайно попал в MenuItemInfo.Name, предпросмотр его вычищает
        var model = MenuPreviewBuilder.Build(
            [new MenuItemInfo { Name = guid, Where = "Файлы", Hidden = false }],
            MenuScope.Files);
        var entry = model.Entries.Single(e => e.Kind == MenuPreviewEntryKind.Item);
        Assert.Equal(ShellMenu.UnknownExtensionFallback, entry.Label);
        Assert.DoesNotContain("{", entry.Label);
    }

    [Fact]
    public void IsItemVisibleInPhase_HandlesBeforeAfterDemoAndPendingToggles()
    {
        var normal = new MenuItemInfo { Name = "7-Zip", Where = "Файлы", Junk = false, Hidden = false };
        var junk = new MenuItemInfo { Name = "Поделиться", Where = "Файлы", Junk = true, Hidden = false };
        var hidden = new MenuItemInfo { Name = "Изменить в Clipchamp", Where = "Файлы", Junk = true, Hidden = true };

        // Обычный режим «После» без правок: normal и junk видны, hidden скрыт
        Assert.True(MenuPreviewBuilder.IsItemVisibleInPhase(normal, MenuPreviewItemState.Visible, showAfter: true, simulateCleanJunk: false, hasPendingInScope: false, showAlreadyHidden: false));
        Assert.True(MenuPreviewBuilder.IsItemVisibleInPhase(junk, MenuPreviewItemState.Visible, showAfter: true, simulateCleanJunk: false, hasPendingInScope: false, showAlreadyHidden: false));
        Assert.False(MenuPreviewBuilder.IsItemVisibleInPhase(hidden, MenuPreviewItemState.Hidden, showAfter: true, simulateCleanJunk: false, hasPendingInScope: false, showAlreadyHidden: false));

        // Сняли галочку с junk (PendingHide) -> в «После» схлопывается, в «До» виден
        Assert.False(MenuPreviewBuilder.IsItemVisibleInPhase(junk, MenuPreviewItemState.PendingHide, showAfter: true, simulateCleanJunk: false, hasPendingInScope: true, showAlreadyHidden: false));
        Assert.True(MenuPreviewBuilder.IsItemVisibleInPhase(junk, MenuPreviewItemState.PendingHide, showAfter: false, simulateCleanJunk: false, hasPendingInScope: true, showAlreadyHidden: false));

        // Отметили к возврату hidden (PendingShow) -> в «После» виден, в «До» (до изменений) скрыт
        Assert.True(MenuPreviewBuilder.IsItemVisibleInPhase(hidden, MenuPreviewItemState.PendingShow, showAfter: true, simulateCleanJunk: false, hasPendingInScope: true, showAlreadyHidden: false));
        Assert.False(MenuPreviewBuilder.IsItemVisibleInPhase(hidden, MenuPreviewItemState.PendingShow, showAfter: false, simulateCleanJunk: false, hasPendingInScope: true, showAlreadyHidden: false));

        // Режим «Демо» (simulateCleanJunk = true, без pending): в «До» видны все (включая junk и hidden), в «После» — только normal
        Assert.True(MenuPreviewBuilder.IsItemVisibleInPhase(normal, MenuPreviewItemState.Visible, showAfter: false, simulateCleanJunk: true, hasPendingInScope: false, showAlreadyHidden: false));
        Assert.True(MenuPreviewBuilder.IsItemVisibleInPhase(junk, MenuPreviewItemState.Visible, showAfter: false, simulateCleanJunk: true, hasPendingInScope: false, showAlreadyHidden: false));
        Assert.True(MenuPreviewBuilder.IsItemVisibleInPhase(hidden, MenuPreviewItemState.Hidden, showAfter: false, simulateCleanJunk: true, hasPendingInScope: false, showAlreadyHidden: false));

        Assert.True(MenuPreviewBuilder.IsItemVisibleInPhase(normal, MenuPreviewItemState.Visible, showAfter: true, simulateCleanJunk: true, hasPendingInScope: false, showAlreadyHidden: false));
        Assert.False(MenuPreviewBuilder.IsItemVisibleInPhase(junk, MenuPreviewItemState.Visible, showAfter: true, simulateCleanJunk: true, hasPendingInScope: false, showAlreadyHidden: false));
        Assert.False(MenuPreviewBuilder.IsItemVisibleInPhase(hidden, MenuPreviewItemState.Hidden, showAfter: true, simulateCleanJunk: true, hasPendingInScope: false, showAlreadyHidden: false));

        // При showAlreadyHidden = true в обычном режиме все строки показаны
        Assert.True(MenuPreviewBuilder.IsItemVisibleInPhase(hidden, MenuPreviewItemState.Hidden, showAfter: true, simulateCleanJunk: false, hasPendingInScope: false, showAlreadyHidden: true));
    }

    [Fact]
    public void FormatPhaseCaption_ProducesTruthfulSummaries()
    {
        var items = SampleItems();
        var model = MenuPreviewBuilder.Build(items, MenuScope.Files);

        string demoBefore = MenuPreviewBuilder.FormatPhaseCaption(model, showAfter: false, simulateCleanJunk: true, visibleCount: 5);
        Assert.Contains("Исходное меню", demoBefore);
        Assert.Contains("5 пунктов", demoBefore);

        string demoAfter = MenuPreviewBuilder.FormatPhaseCaption(model, showAfter: true, simulateCleanJunk: true, visibleCount: 3);
        Assert.Contains("Чистое меню без лишнего", demoAfter);
        Assert.Contains("осталось 3", demoAfter);
        Assert.Contains("скрыто 2", demoAfter);

        var empty = MenuPreviewBuilder.Build(Array.Empty<MenuItemInfo>(), MenuScope.Drives);
        Assert.Contains("Дополнительных пунктов", MenuPreviewBuilder.FormatPhaseCaption(empty, showAfter: true, simulateCleanJunk: false, visibleCount: 0));
    }
}
