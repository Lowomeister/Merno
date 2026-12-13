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
    public void Build_IncludesStandardBuiltInsAndLiveItemsWithoutAlreadyHiddenByDefault()
    {
        var items = SampleItems();
        var model = MenuPreviewBuilder.Build(items, MenuScope.All);

        Assert.Equal(MenuScope.Files, model.Scope);
        Assert.Equal("Файлы", model.ScopeLabel);
        Assert.Equal(5, model.TotalMatchingCount);
        Assert.Equal(4, model.ActiveCount);
        Assert.Equal(1, model.AlreadyHiddenCount);
        Assert.Equal(0, model.PendingHideCount);
        Assert.Equal(0, model.PendingShowCount);
        Assert.Equal(1, model.ActiveJunkCount);

        var builtIns = model.Entries.Where(e => e.Kind == MenuPreviewEntryKind.BuiltIn).Select(e => e.Label).ToList();
        Assert.Contains("Открыть", builtIns);
        Assert.Contains("Вырезать / Копировать", builtIns);
        Assert.Contains("Свойства", builtIns);
        Assert.Equal(builtIns.Count, model.BuiltInCount);

        var liveLabels = model.Entries.Where(e => e.Kind == MenuPreviewEntryKind.Item).Select(e => e.Label).ToList();
        Assert.Contains("Поделиться", liveLabels);
        Assert.Contains("7-Zip", liveLabels);
        Assert.DoesNotContain("Изменить в Clipchamp", liveLabels);
        Assert.DoesNotContain("Открыть в Терминале", liveLabels);

        var shareEntry = model.Entries.Single(e => e.Label == "Поделиться");
        Assert.True(shareEntry.IsJunk);
        Assert.Equal(MenuPreviewItemState.Visible, shareEntry.State);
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
    public void Build_GeneratesDistinctBuiltInsForDesktopAndDrivesAndTruthfulSummary()
    {
        var items = SampleItems();

        var desktopModel = MenuPreviewBuilder.Build(items, MenuScope.Desktop);
        Assert.Equal("Рабочий стол", desktopModel.ScopeLabel);
        Assert.Contains(desktopModel.Entries, e => e.Kind == MenuPreviewEntryKind.BuiltIn && e.Label == "Обновить");
        Assert.Contains(desktopModel.Entries, e => e.Kind == MenuPreviewEntryKind.Item && e.Label == "Git Bash Here");
        Assert.Contains(desktopModel.Entries, e => e.Kind == MenuPreviewEntryKind.Item && e.Label == "Панель управления NVIDIA");

        var driveModel = MenuPreviewBuilder.Build(items, MenuScope.Drives);
        Assert.Equal("Диски", driveModel.ScopeLabel);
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
}
