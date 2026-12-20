// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Merno;

// Responsive sizing for the H2 single-row 5-Hub header, sliding active hub indicator, and page transition micro-animations.
public partial class MainWindow
{
    private bool _navFitBusy;
    private bool? _lastNavCompact;
    private DispatcherTimer? _navFitTimer;
    private bool _hubIndicatorPlaced;
    private bool _hubIndicatorPending;
    private bool _hubIndicatorPendingAnimate;
    private FrameworkElement? _animatingPage;
    private int _pageTransitionGen;

    private bool NavAnimationsEnabled => ShotDir == null && _settings.SmoothAnimations;

    private void InitNavFit()
    {
        SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            if (_isResizing) ScheduleNavFit();
            else UpdateNavFit();
        };
        Loaded += (_, _) =>
        {
            UpdateNavFit();
            UpdateHubIndicator(animate: false);
        };
    }

    private void ScheduleNavFit()
    {
        if (_navFitTimer == null)
        {
            _navFitTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(24)
            };
            _navFitTimer.Tick += (_, _) =>
            {
                _navFitTimer.Stop();
                UpdateNavFit();
            };
        }
        if (!_navFitTimer.IsEnabled)
            _navFitTimer.Start();
    }

    private void FlushNavFitAfterResize()
    {
        _navFitTimer?.Stop();
        UpdateNavFit();
    }

    private void UpdateNavFit()
    {
        if (_navFitBusy) return;
        double width = ActualWidth > 0 ? ActualWidth : Width;
        if (double.IsNaN(width) || width <= 0) return;
        _navFitBusy = true;
        try
        {
            bool compact = width < 980;
            if (_lastNavCompact != compact)
            {
                _lastNavCompact = compact;
                UpdateHubResponsive(width);
            }
            RefreshHubSubNavForMode();
            UpdateHubIndicator(animate: false);
        }
        finally { _navFitBusy = false; }
    }

    private RadioButton? GetActiveHubTab()
    {
        if (HubOverview?.IsChecked == true) return HubOverview;
        if (HubApps?.IsChecked == true) return HubApps;
        if (HubDisk?.IsChecked == true) return HubDisk;
        if (HubSystem?.IsChecked == true) return HubSystem;
        if (HubTools?.IsChecked == true) return HubTools;
        return null;
    }

    private void QueueHubIndicatorUpdate(bool animate)
    {
        if (HubActiveIndicator == null || HubTabsHost == null) return;
        if (!animate || !NavAnimationsEnabled || !HubTabsHost.IsLoaded)
        {
            UpdateHubIndicator(animate: false);
            return;
        }
        _hubIndicatorPendingAnimate |= animate;
        if (_hubIndicatorPending) return;
        _hubIndicatorPending = true;
        // Wait for layout so the newly checked RadioButton's SemiBold width is measured.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            bool shouldAnimate = _hubIndicatorPendingAnimate;
            _hubIndicatorPending = false;
            _hubIndicatorPendingAnimate = false;
            UpdateHubIndicator(shouldAnimate);
        });
    }

    private void UpdateHubIndicator(bool animate)
    {
        if (HubActiveIndicator == null || HubActiveIndicatorTranslate == null || HubActiveIndicatorScale == null || HubTabsHost == null) return;
        var active = GetActiveHubTab();
        if (active == null || !active.IsVisible || active.ActualWidth <= 0 || HubTabsHost.ActualWidth <= 0)
        {
            HubActiveIndicatorTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            HubActiveIndicatorScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            HubActiveIndicator.Visibility = Visibility.Collapsed;
            _hubIndicatorPlaced = false;
            return;
        }

        const double inset = 6.0;
        double targetX = active.TranslatePoint(new Point(0, 0), HubTabsHost).X + inset;
        double targetWidth = Math.Max(0, active.ActualWidth - inset * 2);

        bool shouldAnimate = animate && _hubIndicatorPlaced && NavAnimationsEnabled;
        HubActiveIndicator.Visibility = Visibility.Visible;

        if (!shouldAnimate)
        {
            HubActiveIndicatorTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            HubActiveIndicatorScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            HubActiveIndicatorTranslate.X = targetX;
            HubActiveIndicatorScale.ScaleX = targetWidth;
            _hubIndicatorPlaced = true;
            return;
        }

        double fromX = HubActiveIndicatorTranslate.X;
        double fromW = HubActiveIndicatorScale.ScaleX;
        if (Math.Abs(fromX - targetX) < 0.5 && Math.Abs(fromW - targetWidth) < 0.5)
            return;

        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(240);
        HubActiveIndicatorTranslate.BeginAnimation(
            TranslateTransform.XProperty,
            new DoubleAnimation(fromX, targetX, duration) { EasingFunction = ease },
            HandoffBehavior.SnapshotAndReplace);
        HubActiveIndicatorScale.BeginAnimation(
            ScaleTransform.ScaleXProperty,
            new DoubleAnimation(fromW, targetWidth, duration) { EasingFunction = ease },
            HandoffBehavior.SnapshotAndReplace);
    }

    private int GetHubIndex(FrameworkElement? page)
    {
        if (page == null) return -1;
        if (page == PageHome || page == PageFirstRun) return 0;
        var pageAppUpdates = FindName("PageAppUpdates") as FrameworkElement;
        if (page == PageApps || (pageAppUpdates != null && page == pageAppUpdates)
            || page == PageRuntime || page == PageUninstall || page == PageStore) return 1;
        if (page == PageClean) return 2;
        if (page == PageSystem || page == PageStartup || page == PageDrivers
            || page == PageTweaks || page == PageMenu) return 3;
        if (page == PageTools || page == PageTaskMgr || page == PageQuick
            || page == PageRollback || page == PageLog) return 4;
        return -1;
    }

    private void ResetPageTransition(FrameworkElement page)
    {
        _pageTransitionGen++;
        page.BeginAnimation(OpacityProperty, null);
        page.Opacity = 1;
        if (page.RenderTransform is TranslateTransform tt)
        {
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.BeginAnimation(TranslateTransform.YProperty, null);
            tt.X = 0;
            tt.Y = 0;
        }
        if (_animatingPage == page)
            _animatingPage = null;
    }

    private void PlayPageTransition(FrameworkElement page, FrameworkElement? fromPage = null)
    {
        if (_animatingPage != null && _animatingPage != page)
            ResetPageTransition(_animatingPage);

        ResetPageTransition(page);
        if (!NavAnimationsEnabled) return;

        int fromHub = GetHubIndex(fromPage);
        int toHub = GetHubIndex(page);
        double slideX = (fromHub >= 0 && toHub >= 0 && fromHub != toHub)
            ? (toHub > fromHub ? 18.0 : -18.0)
            : 0.0;

        if (page.RenderTransform is not TranslateTransform tt)
            page.RenderTransform = tt = new TranslateTransform();
        tt.X = slideX;
        tt.Y = 0;
        page.Opacity = 0;
        _animatingPage = page;
        int gen = _pageTransitionGen;

        // Start on Render priority right after ShowPage finishes so layout doesn't eat the animation frames.
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            if (gen != _pageTransitionGen || page.Visibility != Visibility.Visible)
                return;
            if (!NavAnimationsEnabled)
            {
                ResetPageTransition(page);
                return;
            }

            if (slideX != 0)
            {
                var slideEase = new QuarticEase { EasingMode = EasingMode.EaseOut };
                tt.BeginAnimation(
                    TranslateTransform.XProperty,
                    new DoubleAnimation(slideX, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = slideEase },
                    HandoffBehavior.SnapshotAndReplace);
            }

            var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fadeDur = TimeSpan.FromMilliseconds(slideX != 0 ? 200 : 180);
            var opacityAnim = new DoubleAnimation(0, 1, fadeDur) { EasingFunction = fadeEase };
            opacityAnim.Completed += (_, _) =>
            {
                if (gen == _pageTransitionGen)
                    ResetPageTransition(page);
            };
            page.BeginAnimation(
                OpacityProperty,
                opacityAnim,
                HandoffBehavior.SnapshotAndReplace);
        });
    }

    /// <summary>Status string for --shot logs.</summary>
    private string NavFitState() => "5 хабов";
}
