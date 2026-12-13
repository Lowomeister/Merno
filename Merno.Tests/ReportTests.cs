// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class ReportTests
{
    [Fact]
    public void ReportTextSurvivesMissingSystemInfoAndEmptyChanges()
    {
        string text = Report.Text(null, null, 0);

        Assert.Contains("СВЕДЕНИЯ О КОМПЬЮТЕРЕ", text);
        Assert.Contains("(сведения не собраны)", text);
        Assert.Contains("(настройки не менялись)", text);
        Assert.Contains("КАК ОТМЕНИТЬ ИЗМЕНЕНИЯ", text);
    }

    [Fact]
    public void ReportTextListsAppliedTweaks()
    {
        var tweak = Catalog.All().First(t => t.Id == "gamemode");
        string text = Report.Text(null, new[] { tweak }, 1024);

        Assert.Contains(tweak.Name, text);
        Assert.Contains("ОЧИСТКА: освобождено", text);
    }

    [Fact]
    public void MissingDesktopIsNotAnException()
    {
        Assert.Null(Report.WriteTo(null, null, null, 0));
        Assert.Null(Report.WriteTo("", null, null, 0));
    }
}
