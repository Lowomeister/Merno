// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Merno;

// Full keyboard navigation across hubs, sub-navigation, content, search, and scrollable areas.
public partial class MainWindow
{
    private bool _keyboardWired;

    private void InitKeyboard()
    {
        if (_keyboardWired) return;
        _keyboardWired = true;
        PreviewKeyDown += OnWindowKeyboardPreviewKeyDown;
    }

    private void OnWindowKeyboardPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (Tour.Visibility == Visibility.Visible) return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        // Alt+1..5 switches between the 5 top hubs
        if (mods == ModifierKeys.Alt)
        {
            if (TryHandleAltHubShortcut(key))
            {
                e.Handled = true;
                return;
            }
        }

        // F1 opens Help
        if (mods == ModifierKeys.None && key == Key.F1)
        {
            ShowPageByName("PageHelp");
            Dispatcher.BeginInvoke(new Action(() => FocusZone(KeyboardZone.Content)), System.Windows.Threading.DispatcherPriority.Input);
            e.Handled = true;
            return;
        }

        // F6 / Shift+F6 cycles through Header -> SubNav -> Content -> Search
        if ((mods == ModifierKeys.None || mods == ModifierKeys.Shift) && key == Key.F6)
        {
            CycleKeyboardZone(reverse: mods == ModifierKeys.Shift);
            e.Handled = true;
            return;
        }

        // Esc: close popup -> clear active input -> leave header to content -> GoBack -> focus active hub
        if (mods == ModifierKeys.None && key == Key.Escape)
        {
            if (HandleEscapeKey())
            {
                e.Handled = true;
                return;
            }
        }

        // Enter toggles RadioButton, CheckBox, or Expander header (Button already handles Enter natively)
        if (mods == ModifierKeys.None && key == Key.Enter)
        {
            if (HandleEnterActivation(Keyboard.FocusedElement as DependencyObject))
            {
                e.Handled = true;
                return;
            }
        }

        // Up / Down arrows navigate focusable elements within the active zone (preserving native behavior inside text/list/slider/combo controls)
        if (mods == ModifierKeys.None && (key == Key.Up || key == Key.Down))
        {
            if (HandleVerticalArrowNavigation(key == Key.Down))
            {
                e.Handled = true;
                return;
            }
        }

        // PageUp / PageDown / Home / End scroll the active ScrollViewer when focus is not in an input control
        if (mods == ModifierKeys.None && (key == Key.PageUp || key == Key.PageDown || key == Key.Home || key == Key.End))
        {
            if (HandleScrollKey(key))
            {
                e.Handled = true;
                return;
            }
        }
    }

    private bool TryHandleAltHubShortcut(Key key)
    {
        RadioButton? hub = key switch
        {
            Key.D1 or Key.NumPad1 => HubOverview,
            Key.D2 or Key.NumPad2 => HubApps,
            Key.D3 or Key.NumPad3 => HubDisk,
            Key.D4 or Key.NumPad4 => HubSystem,
            Key.D5 or Key.NumPad5 => HubTools,
            _ => null
        };
        if (hub == null) return false;

        if (hub == HubOverview) ShowPage(HomeStart());
        else if (hub == HubApps) ShowPage(PageApps);
        else if (hub == HubDisk) ShowPage(PageClean);
        else if (hub == HubSystem) ShowPage(PageStartup);
        else if (hub == HubTools) ShowPage(PageTools);

        hub.Focus();
        return true;
    }

    private enum KeyboardZone { Header, SubNav, Content, Search }

    private void CycleKeyboardZone(bool reverse)
    {
        var zones = new List<KeyboardZone> { KeyboardZone.Header };
        if (HubSubNav.Visibility == Visibility.Visible)
            zones.Add(KeyboardZone.SubNav);
        zones.Add(KeyboardZone.Content);
        zones.Add(KeyboardZone.Search);

        var current = DetectCurrentZone(Keyboard.FocusedElement as DependencyObject);
        int idx = zones.IndexOf(current);
        int nextIdx = idx < 0
            ? 0
            : (idx + (reverse ? -1 : 1) + zones.Count) % zones.Count;

        for (int attempt = 0; attempt < zones.Count; attempt++)
        {
            var candidate = zones[(nextIdx + (reverse ? -attempt : attempt) + zones.Count) % zones.Count];
            if (FocusZone(candidate)) return;
        }
    }

    private KeyboardZone DetectCurrentZone(DependencyObject? focused)
    {
        if (focused == null) return KeyboardZone.Content;
        if (ReferenceEquals(focused, NavSearch) || IsDescendantOf(focused, NavSearch)
            || ReferenceEquals(focused, GlobalSearch) || IsDescendantOf(focused, GlobalSearch))
            return KeyboardZone.Search;
        if (IsDescendantOf(focused, SideBar)) return KeyboardZone.Header;
        if (IsDescendantOf(focused, HubSubNav)) return KeyboardZone.SubNav;
        return KeyboardZone.Content;
    }

    private bool FocusZone(KeyboardZone zone)
    {
        switch (zone)
        {
            case KeyboardZone.Header:
            {
                var hub = ActiveHubButton();
                if (hub != null && hub.IsVisible && hub.IsEnabled)
                    return hub.Focus();
                return FocusFirstIn(SideBar);
            }
            case KeyboardZone.SubNav:
            {
                if (HubSubNav.Visibility != Visibility.Visible) return false;
                var active = _subNavButtons.FirstOrDefault(x => x.Button.IsChecked == true && x.Button.IsVisible && x.Button.IsEnabled).Button;
                if (active != null) return active.Focus();
                return FocusFirstIn(HubSubNav);
            }
            case KeyboardZone.Content:
            {
                var page = ActiveVisiblePage();
                return page != null && FocusFirstIn(page);
            }
            case KeyboardZone.Search:
            {
                if (PageSearch.Visibility == Visibility.Visible && GlobalSearch.IsVisible && GlobalSearch.IsEnabled)
                    return GlobalSearch.Focus();
                if (NavSearch.IsVisible && NavSearch.IsEnabled)
                    return NavSearch.Focus();
                return false;
            }
            default:
                return false;
        }
    }

    private RadioButton? ActiveHubButton()
    {
        foreach (var hub in new[] { HubOverview, HubApps, HubDisk, HubSystem, HubTools })
        {
            if (hub.IsChecked == true) return hub;
        }
        return HubOverview;
    }

    private bool HandleEscapeKey()
    {
        if (InstPop != null && InstPop.IsOpen)
        {
            InstPop.IsOpen = false;
            return true;
        }

        if (Keyboard.FocusedElement is DependencyObject focused)
        {
            // Close open ContextMenu if focus is inside one
            if (FindAncestor<ContextMenu>(focused) is ContextMenu cm && cm.IsOpen)
            {
                cm.IsOpen = false;
                return true;
            }

            // Clear active editable TextBox if it has text
            if (focused is TextBox tb && !tb.IsReadOnly && tb.Text.Length > 0)
            {
                tb.Text = "";
                return true;
            }

            // From header bar, move focus down into active page content
            if (IsDescendantOf(focused, SideBar))
            {
                if (FocusZone(KeyboardZone.Content)) return true;
            }
        }

        // Navigate back if history exists
        if (_history.Count > 0)
        {
            GoBack();
            return true;
        }

        // Otherwise move focus to active hub tab
        var activeHub = ActiveHubButton();
        if (activeHub != null && !activeHub.IsKeyboardFocusWithin)
        {
            activeHub.Focus();
            return true;
        }
        return false;
    }

    private static bool HandleEnterActivation(DependencyObject? focused)
    {
        if (focused == null) return false;
        if (focused is TextBoxBase or PasswordBox or ComboBox or ComboBoxItem or ListBoxItem or MenuItem) return false;

        if (focused is RadioButton rb && rb.IsEnabled)
        {
            rb.IsChecked = true;
            rb.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, rb));
            return true;
        }

        if (focused is CheckBox cb && cb.IsEnabled)
        {
            cb.IsChecked = cb.IsChecked != true;
            return true;
        }

        if (focused is ToggleButton tb && tb.IsEnabled)
        {
            if (FindAncestor<Expander>(tb) is Expander exp)
            {
                exp.IsExpanded = !exp.IsExpanded;
                return true;
            }
            tb.IsChecked = tb.IsChecked != true;
            return true;
        }

        if (focused is Expander directExp && directExp.IsEnabled)
        {
            directExp.IsExpanded = !directExp.IsExpanded;
            return true;
        }

        return false;
    }

    private bool HandleVerticalArrowNavigation(bool down)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        if (IsNativeArrowControl(focused)) return false;

        // From top header bar, Down moves directly into SubNav (if visible) or page content
        if (focused != null && IsDescendantOf(focused, SideBar))
        {
            if (!down) return false;
            if (HubSubNav.Visibility == Visibility.Visible && FocusZone(KeyboardZone.SubNav))
                return true;
            return FocusZone(KeyboardZone.Content);
        }

        DependencyObject? scope = null;
        if (focused != null && IsDescendantOf(focused, HubSubNav))
            scope = HubSubNav;
        else
            scope = ActiveVisiblePage();

        if (scope == null) return false;

        var items = CollectFocusableElements(scope);
        if (items.Count == 0) return false;

        int curIdx = -1;
        if (focused is FrameworkElement fe)
        {
            curIdx = items.IndexOf(fe);
            if (curIdx < 0)
            {
                for (var d = VisualTreeHelper.GetParent(fe); d != null && d != scope; d = VisualTreeHelper.GetParent(d))
                {
                    if (d is FrameworkElement anc)
                    {
                        curIdx = items.IndexOf(anc);
                        if (curIdx >= 0) break;
                    }
                }
            }
        }

        int nextIdx;
        if (curIdx < 0)
            nextIdx = down ? 0 : items.Count - 1;
        else
            nextIdx = Math.Clamp(curIdx + (down ? 1 : -1), 0, items.Count - 1);

        if (nextIdx == curIdx) return true;
        var target = items[nextIdx];
        target.BringIntoView();
        target.Focus();
        return true;
    }

    private bool HandleScrollKey(Key key)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        if (IsNativeScrollControl(focused)) return false;

        ScrollViewer? sv = null;
        if (focused != null)
            sv = FindScrollableAncestor(focused);
        sv ??= FindPrimaryScrollViewer(ActiveVisiblePage());
        if (sv == null) return false;

        switch (key)
        {
            case Key.PageDown: sv.PageDown(); return true;
            case Key.PageUp: sv.PageUp(); return true;
            case Key.Home: sv.ScrollToTop(); return true;
            case Key.End: sv.ScrollToBottom(); return true;
            default: return false;
        }
    }

    private static bool IsNativeArrowControl(DependencyObject? d)
    {
        for (var cur = d; cur != null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is TextBoxBase or PasswordBox or Slider or ComboBox or ComboBoxItem
                or ListBox or ListBoxItem or MenuBase or MenuItem or TreeView or DataGrid)
                return true;
        }
        return false;
    }

    private static bool IsNativeScrollControl(DependencyObject? d)
    {
        for (var cur = d; cur != null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is TextBoxBase or PasswordBox or Slider or ComboBox or ListBox or MenuBase or TreeView or DataGrid)
                return true;
        }
        return false;
    }

    private FrameworkElement? ActiveVisiblePage()
    {
        var host = PageHome.Parent as Panel;
        if (host != null)
        {
            foreach (UIElement child in host.Children)
            {
                if (child is FrameworkElement fe && fe.Visibility == Visibility.Visible)
                    return fe;
            }
        }
        return PageHome;
    }

    private static bool FocusFirstIn(DependencyObject root)
    {
        var items = CollectFocusableElements(root);
        if (items.Count == 0) return false;
        items[0].BringIntoView();
        return items[0].Focus();
    }

    private static List<FrameworkElement> CollectFocusableElements(DependencyObject root)
    {
        var result = new List<FrameworkElement>();
        WalkFocusable(root, result);
        return result;
    }

    private static void WalkFocusable(DependencyObject node, List<FrameworkElement> result)
    {
        if (node is UIElement ui && (!ui.IsVisible || !ui.IsEnabled)) return;

        if (node is FrameworkElement fe && fe.Focusable && IsKeyboardNavTarget(fe))
        {
            result.Add(fe);
            // Do not descend into composite controls whose internal template parts shouldn't be separate stops
            if (fe is ButtonBase or TextBoxBase or PasswordBox or Slider or ComboBox or ListBox)
                return;
        }

        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            WalkFocusable(child, result);
        }
    }

    private static bool IsKeyboardNavTarget(FrameworkElement fe)
    {
        if (fe is ScrollViewer or PageShell or Window or Panel or ContentPresenter or ItemsPresenter)
            return false;
        if (fe is Control c && !c.IsTabStop)
            return false;
        if (fe is ButtonBase or TextBoxBase or PasswordBox or Slider or ComboBox or ListBox)
            return true;
        if (fe is Border)
            return true;
        return false;
    }

    private static ScrollViewer? FindScrollableAncestor(DependencyObject start)
    {
        for (var cur = VisualTreeHelper.GetParent(start); cur != null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is ScrollViewer sv && sv.IsVisible && sv.ScrollableHeight > 0.5)
                return sv;
        }
        return null;
    }

    private static ScrollViewer? FindPrimaryScrollViewer(DependencyObject? root)
    {
        if (root == null) return null;
        ScrollViewer? fallback = null;
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (cur is UIElement ui && !ui.IsVisible) continue;
            if (cur is ScrollViewer sv)
            {
                if (sv.ScrollableHeight > 0.5) return sv;
                fallback ??= sv;
            }
            int count = VisualTreeHelper.GetChildrenCount(cur);
            for (int i = 0; i < count; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(cur, i));
        }
        return fallback;
    }

    private static T? FindAncestor<T>(DependencyObject? start) where T : DependencyObject
    {
        for (var cur = start; cur != null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is T hit) return hit;
        }
        return null;
    }

    private static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
    {
        for (var cur = node; cur != null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (ReferenceEquals(cur, ancestor)) return true;
        }
        return false;
    }
}
