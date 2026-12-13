// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class ChangePreviewTests
{
    [Fact]
    public void TweakDetailsListRegistryServicesTasksAndReboot()
    {
        var tweak = new Tweak
        {
            Id = "game",
            Name = "Игровой режим",
            Risk = 1,
            Reboot = true,
            Reg = new()
            {
                new RegOp("HKCU", @"Software\Test", "One", 1),
                new RegOp("HKLM", @"Software\Test", "Two", 1)
            },
            Svc = new() { ("SysMain", 4) },
            Tasks = new() { @"\Microsoft\Windows\Test" }
        };

        var item = Assert.Single(ChangePreview.Build(new[] { tweak }, null, null, false));

        Assert.Equal("tweak", item.Kind);
        Assert.Equal("Игровой режим", item.Name);
        Assert.Contains("2 параметра реестра", item.Detail);
        Assert.Contains("1 служба", item.Detail);
        Assert.Contains("1 задача", item.Detail);
        Assert.Contains("нужна перезагрузка", item.Detail);
        Assert.True(item.Warning);
    }

    [Fact]
    public void InapplicableRegistryOpsAreNotCounted()
    {
        var tweak = new Tweak
        {
            Id = "conditional",
            Name = "Только для другой Windows",
            Reg = new()
            {
                new RegOp("HKCU", @"Software\Test", "One", 1) { Cond = _ => false }
            }
        };

        var item = Assert.Single(ChangePreview.Build(new[] { tweak }, null, null, false));

        Assert.Equal("", item.Detail);
        Assert.False(item.Warning);
    }

    [Fact]
    public void IrreversibleTweakIsMarkedAsWarning()
    {
        var tweak = new Tweak { Id = "edge", Name = "Удалить Edge", CanRevert = false };

        var item = Assert.Single(ChangePreview.Build(new[] { tweak }, null, null, false));

        Assert.True(item.Warning);
        Assert.Contains("не откатывается", item.Detail);
    }

    [Fact]
    public void CleanTargetsShowSizeOrCountAndWarnAboutIrreversible()
    {
        var clean = new List<CleanTarget>
        {
            new() { Id = "tmp", Name = "Временные файлы", Size = 3L << 20 },
            new() { Id = "software", Name = "Записи программ", Size = 0, Count = 3 },
            new() { Id = "recycle", Name = "Корзина", Size = 1L << 20, Recycle = true },
            new() { Id = "leftovers", Name = "Остатки программ", Size = -1, Leftovers = true }
        };

        var items = ChangePreview.Build(null, clean, null, false);

        Assert.Equal(4, items.Count);
        Assert.Contains("около", items[0].Detail);
        Assert.Equal("3 записи", items[1].Detail);
        Assert.False(items[0].Warning);
        Assert.True(items[2].Warning);
        Assert.Contains("навсегда", items[2].Detail);
        Assert.Contains("размер неизвестен", items[3].Detail);
        Assert.Contains("не откатывается", items[3].Detail);
    }

    [Fact]
    public void RestorePointIsTheLastPreviewItem()
    {
        var tweak = new Tweak { Id = "one", Name = "Одна настройка" };

        var items = ChangePreview.Build(new[] { tweak }, null, null, restorePoint: true);

        Assert.Equal(2, items.Count);
        Assert.Equal("restore", items[^1].Kind);
        Assert.Equal("Точка восстановления", items[^1].Name);
        Assert.False(items[^1].Warning);
    }

    [Fact]
    public void EmptySelectionProducesEmptyPreview()
    {
        Assert.Empty(ChangePreview.Build(null, null, null, restorePoint: false));
        Assert.Empty(ChangePreview.Build(Array.Empty<Tweak>(), Array.Empty<CleanTarget>(), null, restorePoint: false));
    }
}
