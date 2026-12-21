// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Merno;

// Responsive sizing for the H2 single-row 5-Hub header and sliding active hub indicator.
public partial class MainWindow
{
    private bool _navFitBusy;
    private bool? _lastNavCompact;
    private DispatcherTimer? _navFitTimer;
    private bool _hubIndicatorPlaced;
    private bool _hubIndicatorPending;
    private bool _hubIndicatorPendingAnimate;
    private bool _subNavPillPlaced;
    private bool _subNavPillPending;
    private bool _subNavPillPendingAnimate;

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
            UpdateSubNavIndicator(animate: false);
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
            UpdateSubNavIndicator(animate: false);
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

    private RadioButton? GetActiveSubNavButton()
    {
        foreach (var (_, btn) in _subNavButtons)
            if (btn.IsChecked == true) return btn;
        return null;
    }

    private void ResetSubNavIndicator()
    {
        _subNavPillPlaced = false;
        _subNavPillPending = false;
        _subNavPillPendingAnimate = false;
        if (SubNavActivePill == null || SubNavActivePillTranslate == null) return;
        SubNavActivePillTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        SubNavActivePill.BeginAnimation(OpacityProperty, null);
        SubNavActivePill.Opacity = 1;
        SubNavActivePill.Visibility = Visibility.Collapsed;
    }

    private void QueueSubNavIndicatorUpdate(bool animate)
    {
        if (SubNavActivePill == null || HubSubNavHost == null) return;
        bool wantAnimate = animate && _subNavPillPlaced && NavAnimationsEnabled && HubSubNavHost.IsLoaded;
        var active = GetActiveSubNavButton();
        // Snap synchronously only if already laid out and no animation is needed.
        if (!wantAnimate && active != null && active.IsVisible && active.ActualHeight > 0 && HubSubNavHost.ActualHeight > 0)
        {
            UpdateSubNavIndicator(animate: false);
            return;
        }
        _subNavPillPendingAnimate |= wantAnimate;
        if (_subNavPillPending) return;
        _subNavPillPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            bool shouldAnimate = _subNavPillPendingAnimate;
            _subNavPillPending = false;
            _subNavPillPendingAnimate = false;
            UpdateSubNavIndicator(shouldAnimate);
        });
    }

    private void UpdateSubNavIndicator(bool animate)
    {
        if (SubNavActivePill == null || SubNavActivePillTranslate == null || HubSubNavHost == null) return;
        var active = GetActiveSubNavButton();
        if (HubSubNav?.Visibility != Visibility.Visible || active == null || !active.IsVisible || active.ActualHeight <= 0 || HubSubNavHost.ActualHeight <= 0)
        {
            SubNavActivePillTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            SubNavActivePill.BeginAnimation(OpacityProperty, null);
            SubNavActivePill.Opacity = 1;
            SubNavActivePill.Visibility = Visibility.Collapsed;
            _subNavPillPlaced = false;
            return;
        }

        double targetY = active.TranslatePoint(new Point(0, 0), HubSubNavHost).Y;
        double targetHeight = active.ActualHeight;
        if (Math.Abs(SubNavActivePill.Height - targetHeight) > 0.5)
            SubNavActivePill.Height = targetHeight;

        bool shouldAnimate = animate && _subNavPillPlaced && NavAnimationsEnabled;
        SubNavActivePill.Visibility = Visibility.Visible;

        if (!shouldAnimate)
        {
            SubNavActivePillTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            SubNavActivePill.BeginAnimation(OpacityProperty, null);
            SubNavActivePillTranslate.Y = targetY;
            SubNavActivePill.Opacity = 1;
            _subNavPillPlaced = true;
            return;
        }

        double fromY = SubNavActivePillTranslate.Y;
        if (Math.Abs(fromY - targetY) < 0.5)
            return;

        var slideDuration = TimeSpan.FromMilliseconds(240);
        var slideEase = new QuarticEase { EasingMode = EasingMode.EaseOut };
        SubNavActivePillTranslate.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(fromY, targetY, slideDuration) { EasingFunction = slideEase },
            HandoffBehavior.SnapshotAndReplace);

        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(SubNavActivePill.Opacity, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0.45, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(75)), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(slideDuration), new CubicEase { EasingMode = EasingMode.EaseOut }));
        SubNavActivePill.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>Status string for --shot logs.</summary>
    private string NavFitState() => "5 хабов";
}
