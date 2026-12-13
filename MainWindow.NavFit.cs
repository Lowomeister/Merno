// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;

namespace Merno;

// Responsive sizing for the H2 single-row 5-Hub header and Concept 3 HubSubNav.
public partial class MainWindow
{
    private bool _navFitBusy;

    private void InitNavFit()
    {
        SizeChanged += (_, _) => UpdateNavFit();
        Loaded += (_, _) => UpdateNavFit();
    }

    private void UpdateNavFit()
    {
        if (_navFitBusy) return;
        double width = ActualWidth > 0 ? ActualWidth : Width;
        if (double.IsNaN(width) || width <= 0) return;
        _navFitBusy = true;
        try
        {
            UpdateHubResponsive(width);
            RefreshHubSubNavForMode();
        }
        finally { _navFitBusy = false; }
    }

    /// <summary>Status string for --shot logs.</summary>
    private string NavFitState() => "5 хабов";
}
