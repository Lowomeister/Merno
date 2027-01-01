// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

namespace Merno.Tests;

public class WindowLifecycleTests
{
    [Theory]
    [InlineData(null, false, false)]
    [InlineData("", false, false)]
    [InlineData(null, true, true)]
    [InlineData(@"C:\shots", false, true)]
    [InlineData(@"C:\shots", true, true)]
    public void ShouldSkipStartupSplashSkipsInShotAndTrayModes(string shotDir, bool startInTray, bool expected)
    {
        Assert.Equal(expected, MainWindow.ShouldSkipStartupSplash(shotDir, startInTray));
    }

    [Theory]
    [InlineData(null, false, true)]
    [InlineData("", false, true)]
    [InlineData(@"C:\shots", false, false)]
    [InlineData(null, true, false)]
    [InlineData(@"C:\shots", true, false)]
    public void WinterDriftStorageAndSnowTimerDisabledInShotOrReadOnlyMode(string shotDir, bool readOnlySettings, bool expected)
    {
        Assert.Equal(expected, MainWindow.CanUseWinterDriftStorage(shotDir, readOnlySettings));
        Assert.Equal(expected, MainWindow.ShouldRunAppSnowTimer(shotDir, readOnlySettings));
    }

    [Fact]
    public void ThemeSwapDisposesOldTrayBeforeCreatingNewWindowWithoutRestoringOnSuccess()
    {
        var steps = new List<string>();
        Exception caught = null;

        bool swapped = MainWindow.RunThemeSwapWithTrayRollback(
            disposeOldTray: () => steps.Add("dispose"),
            createAndShowNewWindow: () =>
            {
                steps.Add("create");
                return true;
            },
            restoreOldTray: () => steps.Add("restore"),
            onError: ex => caught = ex);

        Assert.True(swapped);
        Assert.Null(caught);
        Assert.Equal(new[] { "dispose", "create" }, steps);
    }

    [Fact]
    public void ThemeSwapRestoresOldTrayWhenCreatingNewWindowThrows()
    {
        var steps = new List<string>();
        Exception caught = null;

        bool swapped = MainWindow.RunThemeSwapWithTrayRollback(
            disposeOldTray: () => steps.Add("dispose"),
            createAndShowNewWindow: () =>
            {
                steps.Add("create");
                throw new InvalidOperationException("boom");
            },
            restoreOldTray: () => steps.Add("restore"),
            onError: ex => caught = ex);

        Assert.False(swapped);
        Assert.IsType<InvalidOperationException>(caught);
        Assert.Equal(new[] { "dispose", "create", "restore" }, steps);
    }

    [Fact]
    public void ThemeSwapRestoresOldTrayWhenCreatingNewWindowReturnsFalse()
    {
        var steps = new List<string>();

        bool swapped = MainWindow.RunThemeSwapWithTrayRollback(
            disposeOldTray: () => steps.Add("dispose"),
            createAndShowNewWindow: () =>
            {
                steps.Add("create");
                return false;
            },
            restoreOldTray: () => steps.Add("restore"));

        Assert.False(swapped);
        Assert.Equal(new[] { "dispose", "create", "restore" }, steps);
    }

    [Theory]
    [InlineData("PageHome", false, false, false, "PageHome")]
    [InlineData("PageHome", true, true, true, "PageHome")]
    [InlineData("PageDrivers", false, false, false, "PageDrivers")]
    [InlineData("PageDrivers", true, false, false, "Windows")]
    [InlineData("PageSettings", false, false, false, "PageSettings")]
    [InlineData("PageSettings", false, true, false, "Look")]
    [InlineData("PageSettings", false, false, true, "Contact")]
    public void ResolveHistoryPageNamePreservesSettingsAndDriversSubTabs(
        string pageName,
        bool isDriversWinTab,
        bool isSettingsLookTab,
        bool isSettingsContactTab,
        string expected)
    {
        Assert.Equal(
            expected,
            MainWindow.ResolveHistoryPageName(pageName, isDriversWinTab, isSettingsLookTab, isSettingsContactTab));
    }
}
