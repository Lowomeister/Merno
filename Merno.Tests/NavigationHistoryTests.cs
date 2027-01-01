// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class NavigationHistoryTests
{
    [Fact]
    public void EmptyHistoryDoesNotCreateEntries()
    {
        var history = new NavigationHistory();
        Assert.Null(history.Back("PageHome"));
        Assert.Null(history.Forward("PageHome"));
        Assert.False(history.CanGoBack);
        Assert.False(history.CanGoForward);
    }

    [Fact]
    public void RoundTripPreservesWindowsTabAndRemainingForwardEntries()
    {
        var history = new NavigationHistory();
        history.Leave("PageHome");
        history.Leave("Windows");
        Assert.Equal("Windows", history.Back("PageQuick"));
        Assert.Equal("PageHome", history.Back("Windows"));
        Assert.Equal("Windows", history.Forward("PageHome"));
        Assert.True(history.CanGoForward);
        Assert.Equal("PageQuick", history.Forward("Windows"));
        Assert.False(history.CanGoForward);
        Assert.Equal("Windows", history.Back("PageQuick"));
    }

    [Fact]
    public void NewVisitAfterBackDropsForwardBranch()
    {
        var history = new NavigationHistory();
        history.Leave("PageHome");
        Assert.Equal("PageHome", history.Back("PageLog"));
        history.Leave("PageHome");
        Assert.Null(history.Forward("PageSettings"));
        Assert.Equal("PageHome", history.Back("PageSettings"));
    }

    [Fact]
    public void RetainsOnlyThirtyMostRecentPages()
    {
        var history = new NavigationHistory();
        for (int i = 0; i < 50; i++) history.Leave("Page" + i);
        for (int i = 49; i >= 20; i--) Assert.Equal("Page" + i, history.Back("Page" + (i + 1)));
        Assert.False(history.CanGoBack);
        for (int i = 21; i <= 50; i++) Assert.Equal("Page" + i, history.Forward("Page" + (i - 1)));
        Assert.False(history.CanGoForward);
    }
}
