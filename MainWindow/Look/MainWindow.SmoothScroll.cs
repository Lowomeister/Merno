// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Merno;

// Smooth mouse-wheel scrolling for ScrollViewer instances across MainWindow.
public partial class MainWindow
{
    private const double SmoothScrollWheelScale = 0.85;
    private const double SmoothScrollDecayRate = 16.5; // matches ~0.24 lerp/frame at 60 Hz
    private const double SmoothScrollSnapEpsilon = 0.5;
    private const double SmoothScrollMaxDeltaSeconds = 0.05;

    private bool _smoothScrollWired;
    private bool _smoothScrollRunning;
    private long _smoothScrollLastTimestamp;
    private TimeSpan _smoothScrollLastRenderingTime = TimeSpan.MinValue;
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
        StopSmoothScrollLoop();
        _smoothScrollTargets.Clear();
        _smoothScrollKeys.Clear();
    }

    private void OnSmoothScrollPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0) return;
        if (!_settingsLoaded) return;

        var modifiers = Keyboard.Modifiers;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;

        var source = e.OriginalSource as DependencyObject;
        var sv = FindScrollableViewer(source, e.Delta);
        if (sv == null) return;

        // Logical/item-based ScrollViewers (e.g. virtualized ListViews) measure offsets in rows, not pixels.
        // Let WPF handle their wheel scrolling natively instead of scaling by pixel factor.
        if (sv.CanContentScroll) return;

        if (!_settings.SmoothAnimations)
        {
            if (IsInsideWorkbenchScroll(source))
            {
                double nextOffset = Math.Clamp(sv.VerticalOffset - e.Delta * SmoothScrollWheelScale, 0.0, sv.ScrollableHeight);
                if (Math.Abs(nextOffset - sv.VerticalOffset) >= SmoothScrollSnapEpsilon)
                {
                    sv.ScrollToVerticalOffset(nextOffset);
                    e.Handled = true;
                }
            }
            return;
        }

        double baseOffset = _smoothScrollTargets.TryGetValue(sv, out double existing)
            ? existing
            : sv.VerticalOffset;
        double target = Math.Clamp(baseOffset - e.Delta * SmoothScrollWheelScale, 0.0, sv.ScrollableHeight);

        if (Math.Abs(target - sv.VerticalOffset) < SmoothScrollSnapEpsilon)
        {
            _smoothScrollTargets.Remove(sv);
            if (_smoothScrollTargets.Count == 0)
                StopSmoothScrollLoop();
            return;
        }

        _smoothScrollTargets[sv] = target;
        e.Handled = true;
        EnsureSmoothScrollLoopRunning();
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
                && sv.ScrollableHeight > (sv.CanContentScroll ? 0.0 : SmoothScrollSnapEpsilon))
            {
                double epsilon = sv.CanContentScroll ? 0.001 : SmoothScrollSnapEpsilon;
                double effectiveOffset = _smoothScrollTargets.TryGetValue(sv, out double existing)
                    ? existing
                    : sv.VerticalOffset;

                bool atTopScrollingUp = wheelDelta > 0 && effectiveOffset <= epsilon;
                bool atBottomScrollingDown = wheelDelta < 0 && effectiveOffset >= sv.ScrollableHeight - epsilon;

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

    private void EnsureSmoothScrollLoopRunning()
    {
        if (_smoothScrollRunning) return;
        _smoothScrollRunning = true;
        _smoothScrollLastTimestamp = Stopwatch.GetTimestamp();
        _smoothScrollLastRenderingTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnSmoothScrollRendering;
    }

    private void StopSmoothScrollLoop()
    {
        if (!_smoothScrollRunning) return;
        _smoothScrollRunning = false;
        _smoothScrollLastRenderingTime = TimeSpan.MinValue;
        CompositionTarget.Rendering -= OnSmoothScrollRendering;
    }

    private void OnSmoothScrollRendering(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs args)
        {
            if (args.RenderingTime == _smoothScrollLastRenderingTime)
                return;
            _smoothScrollLastRenderingTime = args.RenderingTime;
        }

        if (!_settingsLoaded || !_settings.SmoothAnimations || _smoothScrollTargets.Count == 0)
        {
            _smoothScrollTargets.Clear();
            _smoothScrollKeys.Clear();
            StopSmoothScrollLoop();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        double dt = Math.Clamp(
            (now - _smoothScrollLastTimestamp) / (double)Stopwatch.Frequency,
            0.0,
            SmoothScrollMaxDeltaSeconds);
        _smoothScrollLastTimestamp = now;
        if (dt <= 0.0) return;

        double alpha = 1.0 - Math.Exp(-SmoothScrollDecayRate * dt);

        _smoothScrollKeys.Clear();
        _smoothScrollKeys.AddRange(_smoothScrollTargets.Keys);

        foreach (var sv in _smoothScrollKeys)
        {
            if (!_smoothScrollTargets.TryGetValue(sv, out double rawTarget))
                continue;

            if (!sv.IsLoaded
                || !sv.IsVisible
                || !sv.IsEnabled
                || sv.CanContentScroll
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
                sv.ScrollToVerticalOffset(current + delta * alpha);
            }
        }

        _smoothScrollKeys.Clear();

        if (_smoothScrollTargets.Count == 0)
            StopSmoothScrollLoop();
    }
}
