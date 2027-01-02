// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Merno.Tests;

[Collection("WPF UI")]
public class PageShellTests
{
    private static void RunOnSta(Action action)
    {
        Exception failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "WPF STA test did not finish");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static Window CreateOffscreenHost(UIElement content) => new()
    {
        Width = 1100,
        Height = 700,
        Left = -20000,
        Top = 0,
        ShowInTaskbar = false,
        ShowActivated = false,
        WindowStartupLocation = WindowStartupLocation.Manual,
        Content = content
    };

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private static (PageShell Shell, TextBlock Header, Border Main, StackPanel Side) CreateSampleShell(Visibility visibility, bool sideHidden = false)
    {
        var shell = new PageShell { Visibility = visibility, SideHidden = sideHidden };
        var header = new TextBlock { Text = "Header" };
        PageShell.SetPart(header, ShellPart.Header);
        var main = new Border { Child = new TextBlock { Text = "Main" } };
        PageShell.SetPart(main, ShellPart.Main);
        var side = new StackPanel();
        side.Children.Add(new TextBlock { Text = "Side" });
        PageShell.SetPart(side, ShellPart.Side);

        shell.Children.Add(header);
        shell.Children.Add(main);
        shell.Children.Add(side);
        return (shell, header, main, side);
    }

    [Fact]
    public void CollapsedPageShellDefersBuildUntilFirstVisibleAndBuildsOnlyOnce()
    {
        RunOnSta(() =>
        {
            var host = new Grid();
            var (shell, header, main, side) = CreateSampleShell(Visibility.Collapsed);
            host.Children.Add(shell);

            var window = CreateOffscreenHost(host);
            try
            {
                window.Show();
                PumpDispatcher();

                // Collapsed PageShell must stay unbuilt after Window.Loaded.
                Assert.True(shell.IsLoaded);
                Assert.False(shell.IsBuilt);
                Assert.Equal(0, shell.BuildCount);
                Assert.Same(shell, header.Parent);
                Assert.Same(shell, main.Parent);
                Assert.Same(shell, side.Parent);

                // First visibility builds once and reparents Header, Main, and Side into shell chrome.
                shell.Visibility = Visibility.Visible;
                PumpDispatcher();

                Assert.True(shell.IsBuilt);
                Assert.Equal(1, shell.BuildCount);
                Assert.Equal(Visibility.Visible, shell.RailHostVisibility);
                var leftHost = Assert.IsType<Grid>(header.Parent);
                Assert.Same(leftHost, main.Parent);
                Assert.Equal(0, Grid.GetRow(header));
                Assert.Equal(2, Grid.GetRow(main));
                Assert.NotSame(shell, side.Parent);
                Assert.NotSame(leftHost, side.Parent);
                Assert.Single(shell.Children);
                var outerScroll = Assert.IsType<ScrollViewer>(shell.Children[0]);
                var innerGrid = Assert.IsType<Grid>(outerScroll.Content);
                int innerChildrenCount = innerGrid.Children.Count;

                // Repeated Collapsed -> Visible cycles must not rebuild or duplicate children.
                for (int i = 0; i < 3; i++)
                {
                    shell.Visibility = Visibility.Collapsed;
                    PumpDispatcher();
                    shell.Visibility = Visibility.Visible;
                    PumpDispatcher();
                }

                Assert.Equal(1, shell.BuildCount);
                Assert.Single(shell.Children);
                Assert.Equal(innerChildrenCount, innerGrid.Children.Count);
                Assert.Same(leftHost, header.Parent);
                Assert.Same(leftHost, main.Parent);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SideHiddenSetBeforeFirstVisibilityIsPreservedAfterFirstBuild()
    {
        RunOnSta(() =>
        {
            var host = new Grid();
            var (shell, _, _, _) = CreateSampleShell(Visibility.Collapsed, sideHidden: false);
            host.Children.Add(shell);

            var window = CreateOffscreenHost(host);
            try
            {
                window.Show();
                PumpDispatcher();

                Assert.False(shell.IsBuilt);
                // Toggle SideHidden before the shell has ever been visible or built.
                shell.SideHidden = true;
                Assert.False(shell.IsBuilt);

                shell.Visibility = Visibility.Visible;
                PumpDispatcher();

                Assert.True(shell.IsBuilt);
                Assert.Equal(1, shell.BuildCount);
                Assert.True(shell.SideHidden);
                Assert.Equal(Visibility.Collapsed, shell.RailHostVisibility);

                // Toggling SideHidden back to false after build restores the side rail.
                shell.SideHidden = false;
                PumpDispatcher();
                Assert.Equal(Visibility.Visible, shell.RailHostVisibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void NarrowWidthWithSideHiddenStaysViewportBound()
    {
        RunOnSta(() =>
        {
            var host = new Grid();
            var (shell, _, _, _) = CreateSampleShell(Visibility.Visible, sideHidden: true);
            host.Children.Add(shell);

            var window = new Window
            {
                Width = 640,
                Height = 600,
                Left = -20000,
                Top = 0,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Content = host
            };
            try
            {
                window.Show();
                PumpDispatcher();

                // With SideHidden=true at narrow width (<760), PageShell must stay viewport-bound
                // so FloatingDock overlays remain pinned to the bottom of the viewport.
                Assert.True(shell.IsBuilt);
                Assert.False(shell.IsWholePageScrolling);
                Assert.Equal(ShellMode.Normal, shell.Mode);
                Assert.Equal(ScrollBarVisibility.Disabled, shell.OuterScrollVisibility);
                Assert.True(shell.TopRowHeight.IsStar);
                Assert.True(shell.BodyRowHeight.IsStar);

                // Showing the side rail at narrow width transitions cleanly to whole-page scrolling.
                shell.SideHidden = false;
                PumpDispatcher();

                Assert.True(shell.IsWholePageScrolling);
                Assert.Equal(ShellMode.Narrow, shell.Mode);
                Assert.Equal(ScrollBarVisibility.Auto, shell.OuterScrollVisibility);
                Assert.True(shell.TopRowHeight.IsAuto);
                Assert.True(shell.BodyRowHeight.IsAuto);

                // Hiding the side rail again restores viewport-bound layout.
                shell.SideHidden = true;
                PumpDispatcher();

                Assert.False(shell.IsWholePageScrolling);
                Assert.Equal(ShellMode.Normal, shell.Mode);
                Assert.Equal(ScrollBarVisibility.Disabled, shell.OuterScrollVisibility);
                Assert.True(shell.TopRowHeight.IsStar);
                Assert.True(shell.BodyRowHeight.IsStar);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
