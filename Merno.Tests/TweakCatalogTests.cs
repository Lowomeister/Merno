// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Всё, что включают режимы «Обычный», «Игровой» и «Бережный», должно быть видно в «Настройках Windows»:
/// там строки строятся по разделам Catalog.Categories.
/// </summary>
public class TweakCatalogTests
{
    [Theory]
    [InlineData("rec")]
    [InlineData("gaming")]
    [InlineData("minimal")]
    public void Пункты_режима_есть_в_Настройках_Windows(string mode)
    {
        var all = Catalog.All();
        var ids = Catalog.Preset(mode, all).ToHashSet();
        Assert.NotEmpty(ids);
        var hidden = all.Where(t => ids.Contains(t.Id) && !Catalog.Categories.Contains(t.Cat)).Select(t => t.Id + " (" + t.Cat + ")");
        Assert.Empty(hidden);
    }

    [Theory]
    [InlineData("uac_quiet")]
    [InlineData("defender_off")]
    [InlineData("smartscreen_off")]
    [InlineData("vbs_off")]
    public void Отключение_защиты_спрашивает_дважды_и_не_входит_в_режимы(string id)
    {
        var all = Catalog.All();
        var t = all.Single(x => x.Id == id);
        Assert.Equal(2, t.Risk);
        Assert.False(string.IsNullOrWhiteSpace(t.Confirm));
        foreach (var mode in new[] { "rec", "gaming", "minimal" })
            Assert.DoesNotContain(id, Catalog.Preset(mode, all));
    }

    [Fact]
    public void Номера_настроек_не_повторяются()
    {
        var dup = Catalog.All().GroupBy(t => t.Id).Where(g => g.Count() > 1).Select(g => g.Key);
        Assert.Empty(dup);
    }

    [Fact]
    public void Каждая_обратимая_настройка_риска_2_спрашивает_подтверждение()
    {
        var missing = Catalog.All().Where(t => t.Risk == 2 && t.CanRevert && string.IsNullOrWhiteSpace(t.Confirm)).Select(t => t.Id);
        Assert.Empty(missing);
    }

    [Fact]
    public void InputCategoryContainsSafeMouseTweaksAndKeepsMouseAccelInGamingPreset()
    {
        Assert.Contains("Ввод", Catalog.Categories);

        var all = Catalog.All();
        var accel = all.Single(t => t.Id == "mouse_accel");
        var speed = all.Single(t => t.Id == "mouse_speed_default");
        var noSnap = all.Single(t => t.Id == "mouse_no_snap");

        Assert.Equal("Ввод", accel.Cat);
        Assert.Equal("Отключить ускорение курсора", accel.Name);
        Assert.Contains("mouse_accel", Catalog.Preset("gaming", all));

        Assert.Equal("Ввод", speed.Cat);
        Assert.Equal(0, speed.Risk);
        Assert.True(speed.CanRevert);
        Assert.Contains("повторного входа", speed.Desc, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("Ввод", noSnap.Cat);
        Assert.Equal(0, noSnap.Risk);
        Assert.True(noSnap.CanRevert);
        Assert.Contains("повторного входа", noSnap.Desc, StringComparison.OrdinalIgnoreCase);
    }
}
