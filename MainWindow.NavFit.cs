// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Threading;

namespace Merno;

// Responsive sizing for the H2 single-row 5-Hub header and Concept 3 HubSubNav.
public partial class MainWindow
{
    private bool _navFitBusy;
    private bool? _lastNavCompact;
    private DispatcherTimer? _navFitTimer;

    private void InitNavFit()
    {
        SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            if (_isResizing) ScheduleNavFit();
            else UpdateNavFit();
        };
        Loaded += (_, _) => UpdateNavFit();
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
        }
        finally { _navFitBusy = false; }
    }

    /// <summary>Status string for --shot logs.</summary>
    private string NavFitState() => "5 хабов";
}
