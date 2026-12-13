// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Merno;

// Адаптивная верхняя полоска разделов: всё, что не помещается по ширине окна,
// автоматически переносится в выпадающее меню «Ещё ▾» без горизонтальной прокрутки.
public partial class MainWindow
{
    private bool _navFitBusy;
    private readonly List<RadioButton> _overflowNavItems = new();

    private RadioButton[] TopNavItems() => new[]
    {
        NavHome, NavApps, NavRuntime, NavDrivers, NavUpdates,
        NavStartup, NavClean, NavTools, NavQuick, NavTweaks, NavMenu
    };

    private void InitNavFit()
    {
        TopNavBar.SizeChanged += (_, _) => UpdateNavFit();
        NavOverflowBtn.Click += (_, _) => OpenNavOverflowMenu();
        Loaded += (_, _) => UpdateNavFit();
    }

    private void OpenNavOverflowMenu()
    {
        if (_overflowNavItems.Count == 0) return;
        var menu = new ContextMenu();
        foreach (var rb in _overflowNavItems)
        {
            var target = rb;
            var mi = new MenuItem
            {
                Header = target.Content?.ToString() ?? "",
                IsCheckable = true,
                IsChecked = target.IsChecked == true
            };
            mi.Click += (_, _) =>
            {
                target.IsChecked = true;
                UpdateNavFit();
            };
            menu.Items.Add(mi);
        }
        menu.PlacementTarget = NavOverflowBtn;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void UpdateNavFit()
    {
        if (_navFitBusy || TopNavBar == null) return;
        double available = TopNavBar.ActualWidth;
        if (available <= 0) return;
        _navFitBusy = true;
        try
        {
            var items = TopNavItems();
            var eligible = new List<RadioButton>(items.Length);
            foreach (var rb in items)
            {
                bool isAdvanced = rb == NavTweaks || rb == NavMenu;
                if (isAdvanced && !_settings.Advanced)
                {
                    rb.Visibility = Visibility.Collapsed;
                    continue;
                }
                rb.Visibility = Visibility.Visible;
                rb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                eligible.Add(rb);
            }

            double totalWidth = eligible.Sum(r => r.DesiredSize.Width);
            _overflowNavItems.Clear();

            if (totalWidth <= available - 4)
            {
                NavOverflowBtn.Visibility = Visibility.Collapsed;
                return;
            }

            double budget = Math.Max(0, available - 76); // место под «Ещё ▾»
            double used = 0;
            bool activeInOverflow = false;
            foreach (var rb in eligible)
            {
                double w = rb.DesiredSize.Width;
                if (used + w <= budget || used == 0)
                {
                    rb.Visibility = Visibility.Visible;
                    used += w;
                }
                else
                {
                    rb.Visibility = Visibility.Collapsed;
                    _overflowNavItems.Add(rb);
                    if (rb.IsChecked == true) activeInOverflow = true;
                }
            }

            NavOverflowBtn.Visibility = _overflowNavItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            NavOverflowBtn.Foreground = activeInOverflow ? B("Accent") : B("Sub");
        }
        finally { _navFitBusy = false; }
    }

    /// <summary>Для снимков (--shot): сколько пунктов ушло в «Ещё ▾».</summary>
    private string NavFitState() =>
        _overflowNavItems.Count == 0 ? "все влезли" : $"в «Ещё»: {_overflowNavItems.Count}";
}
