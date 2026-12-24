// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace Merno;

// Smooth mouse-wheel scrolling for ScrollViewer instances across MainWindow.
public partial class MainWindow
{
    private const double SmoothScrollWheelScale = 0.85;
    private const double SmoothScrollLerpFactor = 0.24;
    private const double SmoothScrollSnapEpsilon = 0.5;

    private bool _smoothScrollWired;
    private DispatcherTimer? _smoothScrollTimer;
    private readonly Dictionary<ScrollViewer, double> _smoothScrollTargets = new();
    private readonly List<ScrollViewer> _smoothScrollKeys = new();

    private void InitSmoothScroll()
    {
        if (_smoothScrollWired) return;
        _smoothScrollWired = true;

        AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler(OnSmoothScrollPreviewMouseWheel), handledEventsToo: false);
        Closed += OnSmoothScrollWindowClosed;
    }

    private void OnSmoothScrollWindowClosed(object? sender, EventArgs e)
    {
        _smoothScrollTargets.Clear();
        _smoothScrollKeys.Clear();
        _smoothScrollTimer?.Stop();
    }

    private void OnSmoothScrollPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0) return;
        if (!_settingsLoaded) return;

        var modifiers = Keyboard.Modifiers;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;

        var source = e.OriginalSource as DependencyObject;
        if (!_settings.SmoothAnimations)
        {
            if (IsInsideWorkbenchScroll(source))
            {
                var targetSv = FindScrollableViewer(source, e.Delta);
                if (targetSv != null)
                {
                    double nextOffset = Math.Clamp(targetSv.VerticalOffset - e.Delta * SmoothScrollWheelScale, 0.0, targetSv.ScrollableHeight);
                    if (Math.Abs(nextOffset - targetSv.VerticalOffset) >= SmoothScrollSnapEpsilon)
                    {
                        targetSv.ScrollToVerticalOffset(nextOffset);
                        e.Handled = true;
                    }
                }
            }
            return;
        }

        var sv = FindScrollableViewer(source, e.Delta);
        if (sv == null) return;

        double baseOffset = _smoothScrollTargets.TryGetValue(sv, out double existing)
            ? existing
            : sv.VerticalOffset;
        double target = Math.Clamp(baseOffset - e.Delta * SmoothScrollWheelScale, 0.0, sv.ScrollableHeight);

        if (Math.Abs(target - sv.VerticalOffset) < SmoothScrollSnapEpsilon)
        {
            _smoothScrollTargets.Remove(sv);
            return;
        }

        _smoothScrollTargets[sv] = target;
        e.Handled = true;
        EnsureSmoothScrollTimerRunning();
    }

    private bool IsInsideWorkbenchScroll(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current != null)
        {
            if (ReferenceEquals(current, TweakWorkbenchScroll)
                || ReferenceEquals(current, MenuWorkbenchScroll)
                || ReferenceEquals(current, DiskWorkbenchScroll)
                || ReferenceEquals(current, TaskMgrWorkbenchScroll))
                return true;

            current = GetParentObject(current);
        }

        return false;
    }

    private ScrollViewer? FindScrollableViewer(DependencyObject? source, int wheelDelta)
    {
        DependencyObject? current = source;
        while (current != null)
        {
            if (current is ScrollViewer sv
                && sv.IsVisible
                && sv.IsEnabled
                && sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled
                && sv.ScrollableHeight > SmoothScrollSnapEpsilon)
            {
                double effectiveOffset = _smoothScrollTargets.TryGetValue(sv, out double existing)
                    ? existing
                    : sv.VerticalOffset;

                bool atTopScrollingUp = wheelDelta > 0 && effectiveOffset <= SmoothScrollSnapEpsilon;
                bool atBottomScrollingDown = wheelDelta < 0 && effectiveOffset >= sv.ScrollableHeight - SmoothScrollSnapEpsilon;

                if (!atTopScrollingUp && !atBottomScrollingDown)
                    return sv;
            }

            current = GetParentObject(current);
        }

        return null;
    }

    private static DependencyObject? GetParentObject(DependencyObject child)
    {
        if (child is Visual or Visual3D)
        {
            var visualParent = VisualTreeHelper.GetParent(child);
            if (visualParent != null)
                return visualParent;
        }

        return LogicalTreeHelper.GetParent(child);
    }

    private void EnsureSmoothScrollTimerRunning()
    {
        if (_smoothScrollTimer == null)
        {
            _smoothScrollTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _smoothScrollTimer.Tick += OnSmoothScrollTick;
        }

        if (!_smoothScrollTimer.IsEnabled)
            _smoothScrollTimer.Start();
    }

    private void OnSmoothScrollTick(object? sender, EventArgs e)
    {
        if (!_settingsLoaded || !_settings.SmoothAnimations || _smoothScrollTargets.Count == 0)
        {
            _smoothScrollTargets.Clear();
            _smoothScrollKeys.Clear();
            _smoothScrollTimer?.Stop();
            return;
        }

        _smoothScrollKeys.Clear();
        _smoothScrollKeys.AddRange(_smoothScrollTargets.Keys);

        foreach (var sv in _smoothScrollKeys)
        {
            if (!_smoothScrollTargets.TryGetValue(sv, out double rawTarget))
                continue;

            if (!sv.IsLoaded
                || !sv.IsVisible
                || !sv.IsEnabled
                || sv.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled
                || sv.ScrollableHeight <= SmoothScrollSnapEpsilon)
            {
                _smoothScrollTargets.Remove(sv);
                continue;
            }

            double target = Math.Clamp(rawTarget, 0.0, sv.ScrollableHeight);
            if (target != rawTarget)
                _smoothScrollTargets[sv] = target;

            double current = sv.VerticalOffset;
            double delta = target - current;

            if (Math.Abs(delta) < SmoothScrollSnapEpsilon)
            {
                sv.ScrollToVerticalOffset(target);
                _smoothScrollTargets.Remove(sv);
            }
            else
            {
                sv.ScrollToVerticalOffset(current + delta * SmoothScrollLerpFactor);
            }
        }

        _smoothScrollKeys.Clear();

        if (_smoothScrollTargets.Count == 0)
            _smoothScrollTimer?.Stop();
    }
}
