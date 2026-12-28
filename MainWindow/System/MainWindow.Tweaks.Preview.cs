// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Merno.Core;
using Merno.UI;

namespace Merno;

public partial class MainWindow
{
    private bool? _tweakWorkbenchStacked;
    private string? _previewTweakId;
    private string? _hoverCandidateId;
    private bool _previewAfter = true;
    private bool _previewModeGuard;
    private DispatcherTimer? _previewHoverTimer;
    private Action<bool, bool>? _currentSceneApplyState;
    private TextBlock? _stageFooterCaption;
    private Border? _stageFooterBadge;
    private TextBlock? _stageFooterBadgeText;
    private TweakPreviewSpec? _currentPreviewSpec;
    private readonly Dictionary<string, Border> _tweakRowBars = new(StringComparer.Ordinal);
    private readonly Dictionary<(Color Color, byte Alpha), SolidColorBrush> _previewTintCache = new();

    private static readonly IEasingFunction PreviewEase = new CubicEase { EasingMode = EasingMode.EaseOut };

    private void InitTweaksPreview()
    {
        PageTweaks.SideHidden = true;
        TweakWorkbenchGrid.SizeChanged += (_, e) => ApplyTweaksWorkbenchLayout(e.NewSize.Width);
        PageTweaks.ModeChanged += _ => ApplyTweaksWorkbenchLayout(TweakWorkbenchGrid.ActualWidth);
        PageTweaks.IsVisibleChanged += (_, _) =>
        {
            if (!PageTweaks.IsVisible)
            {
                CancelTweakHoverTimer();
            }
            else
            {
                ApplyTweaksWorkbenchLayout(TweakWorkbenchGrid.ActualWidth);
            }
        };
        Closed += (_, _) =>
        {
            CancelTweakHoverTimer();
        };

        TweakPreviewBtnBefore.Checked += (_, _) =>
        {
            if (_previewModeGuard) return;
            SetTweakPreviewPhase(after: false, animate: true);
        };
        TweakPreviewBtnAfter.Checked += (_, _) =>
        {
            if (_previewModeGuard) return;
            SetTweakPreviewPhase(after: true, animate: true);
        };
    }

    /// <summary>Переключает рабочую зону страницы «Настройки Windows» между 2 колонками и стеком при ширине меньше 860 px.</summary>
    private void ApplyTweaksWorkbenchLayout(double width)
    {
        if (width <= 0) return;
        bool stacked = width < 860;
        if (_tweakWorkbenchStacked != stacked)
        {
            _tweakWorkbenchStacked = stacked;
            if (stacked)
            {
                TweakSplitColLeft.Width = new GridLength(1, GridUnitType.Star);
                TweakSplitColGap.Width = new GridLength(0);
                TweakSplitter.Visibility = Visibility.Collapsed;
                TweakSplitColRight.Width = new GridLength(0);
                TweakSplitColRight.MinWidth = 0;
                TweakSplitRowTop.Height = GridLength.Auto;
                TweakSplitRowGap.Height = new GridLength(16);
                TweakSplitRowBottom.Height = GridLength.Auto;
                Grid.SetRow(TweakInspectorCard, 2);
                Grid.SetColumn(TweakInspectorCard, 0);
                TweakScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                TweakInspectorScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            }
            else
            {
                TweakSplitColLeft.Width = new GridLength(1.1, GridUnitType.Star);
                TweakSplitColGap.Width = new GridLength(18);
                TweakSplitter.Visibility = Visibility.Visible;
                TweakSplitColRight.Width = new GridLength(0.9, GridUnitType.Star);
                TweakSplitColRight.MinWidth = 400;
                TweakSplitRowTop.Height = new GridLength(1, GridUnitType.Star);
                TweakSplitRowGap.Height = new GridLength(0);
                TweakSplitRowBottom.Height = new GridLength(0);
                Grid.SetRow(TweakInspectorCard, 0);
                Grid.SetColumn(TweakInspectorCard, 2);
                TweakScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                TweakInspectorScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
        }

        TweakWorkbenchScroll.VerticalScrollBarVisibility = stacked && PageTweaks.Mode != ShellMode.Narrow
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;
    }

    private void OnTweakRowMouseEnter(string tweakId)
    {
        if (string.Equals(_previewTweakId, tweakId, StringComparison.Ordinal))
        {
            CancelTweakHoverTimer();
            return;
        }
        _hoverCandidateId = tweakId;
        if (_previewHoverTimer == null)
        {
            _previewHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
            _previewHoverTimer.Tick += (_, _) =>
            {
                _previewHoverTimer.Stop();
                var target = _hoverCandidateId;
                _hoverCandidateId = null;
                if (target != null && PageTweaks.IsVisible)
                    ShowTweakPreview(target, preferAfter: null, animate: true);
            };
        }
        _previewHoverTimer.Stop();
        _previewHoverTimer.Start();
    }

    private void OnTweakRowMouseLeave(string tweakId)
    {
        if (string.Equals(_hoverCandidateId, tweakId, StringComparison.Ordinal))
            CancelTweakHoverTimer();
    }

    private void CancelTweakHoverTimer()
    {
        _hoverCandidateId = null;
        _previewHoverTimer?.Stop();
    }

    private void OnTweakRowToggled(string tweakId, bool targetAfter)
    {
        CancelTweakHoverTimer();
        ShowTweakPreview(tweakId, preferAfter: targetAfter, animate: true);
    }

    private void PinTweakPreview(string tweakId, bool showAfter)
    {
        CancelTweakHoverTimer();
        ShowTweakPreview(tweakId, preferAfter: showAfter, animate: true);
    }

    private void SyncTweakPreviewAfterBuild()
    {
        if (_previewTweakId != null && _tweakRows.TryGetValue(_previewTweakId, out var cur) && cur.Visibility == Visibility.Visible)
        {
            ShowTweakPreview(_previewTweakId, preferAfter: _previewAfter, animate: false);
            return;
        }

        var firstVisible = FindFirstVisibleTweakId();
        if (firstVisible != null)
            ShowTweakPreview(firstVisible, preferAfter: null, animate: false);
        else
            RenderEmptyTweakPreview();
    }

    private void SyncTweakPreviewAfterFilter()
    {
        if (_previewTweakId != null && _tweakRows.TryGetValue(_previewTweakId, out var cur) && cur.Visibility == Visibility.Visible)
        {
            RefreshTweakPreviewMeta();
            return;
        }

        var firstVisible = FindFirstVisibleTweakId();
        if (firstVisible != null)
            ShowTweakPreview(firstVisible, preferAfter: null, animate: false);
        else
            RenderEmptyTweakPreview();
    }

    private string? FindFirstVisibleTweakId()
    {
        foreach (var cat in Catalog.Categories)
        {
            foreach (var t in _tweaks)
            {
                if (t.Cat != cat) continue;
                if (_tweakRows.TryGetValue(t.Id, out var row) && row.Visibility == Visibility.Visible)
                    return t.Id;
            }
        }
        return null;
    }

    private void RenderEmptyTweakPreview()
    {
        HighlightPreviewRow(null);
        _previewTweakId = null;
        _currentPreviewSpec = null;
        _currentSceneApplyState = null;

        TweakPreviewTitle.Text = "Настройка не выбрана";
        TweakPreviewSceneGlyph.Text = "\uE721";
        TweakPreviewSceneTitle.Text = "Предпросмотр";
        TweakPreviewChips.Children.Clear();
        TweakPreviewDiff.Text = "По текущему фильтру настройки не найдены.";
        TweakPreviewDetails.Text = "Сбросьте поиск или выберите другой фильтр, чтобы увидеть интерактивный предпросмотр.";
        SetPreviewStatePill("Нет совпадений", "Sub", tinted: false);

        TweakPreviewCanvas.Children.Clear();
        TweakPreviewCanvas.Children.Add(new TextBlock
        {
            Text = "Наведите на любую настройку в списке слева",
            Foreground = B("Sub"),
            FontSize = 12,
            Opacity = 0.78,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
    }

    private void ShowTweakPreview(string tweakId, bool? preferAfter, bool animate)
    {
        var tweak = _tweaks.FirstOrDefault(x => x.Id == tweakId);
        if (tweak == null) return;

        bool sameTweak = string.Equals(_previewTweakId, tweakId, StringComparison.Ordinal);
        _previewTweakId = tweakId;
        HighlightPreviewRow(tweakId);

        var spec = TweakPreviewCatalog.Get(tweakId);
        _currentPreviewSpec = spec;

        bool after;
        if (preferAfter.HasValue)
        {
            after = preferAfter.Value;
        }
        else if (_tweakChecks.TryGetValue(tweakId, out var cb))
        {
            bool applied = TweakOn(tweakId);
            bool pendingOff = applied && _tweakSel.Contains(tweakId) && cb.IsChecked != true;
            after = !pendingOff;
        }
        else
        {
            after = true;
        }

        TweakPreviewSceneGlyph.Text = spec.SceneGlyph;
        TweakPreviewSceneTitle.Text = spec.SceneTitle;
        TweakPreviewTitle.Text = tweak.Name;
        TweakPreviewDiff.Text = spec.SummaryDiff;

        RefreshTweakPreviewMeta();

        if (!sameTweak || _currentSceneApplyState == null)
            MountTweakScene(spec);

        SetTweakPreviewPhase(after, animate: animate && sameTweak);
    }

    private void RefreshTweakPreviewMeta()
    {
        if (_previewTweakId == null) return;
        var tweak = _tweaks.FirstOrDefault(x => x.Id == _previewTweakId);
        if (tweak == null) return;

        bool ok = !_state.TryGetValue(tweak.Id, out var st) || st.ok;
        bool applied = st.applied;
        bool pending = _tweakSel.Contains(tweak.Id);

        if (!ok)
            SetPreviewStatePill("Не подходит", "Sub", tinted: false);
        else if (pending && !applied)
            SetPreviewStatePill("Будет включено", "Accent", tinted: true);
        else if (pending && applied)
            SetPreviewStatePill("Будет выключено", "Warn", tinted: true);
        else if (applied)
            SetPreviewStatePill("Включено", "Ok", tinted: true);
        else
            SetPreviewStatePill("Выключено", "Sub", tinted: false);

        TweakPreviewChips.Children.Clear();
        TweakPreviewChips.Children.Add(PreviewMetaChip(tweak.Cat, "Sub"));
        if (tweak.Risk == 1) TweakPreviewChips.Children.Add(PreviewMetaChip("Осторожно", "Warn"));
        else if (tweak.Risk == 2) TweakPreviewChips.Children.Add(PreviewMetaChip("Высокий риск", "Bad"));
        if (tweak.Reboot) TweakPreviewChips.Children.Add(PreviewMetaChip("Перезагрузка", "Accent"));
        if (!tweak.CanRevert) TweakPreviewChips.Children.Add(PreviewMetaChip("Без отката", "Warn"));

        var detailParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(tweak.Desc)) detailParts.Add(Typo.Nbsp(tweak.Desc)!);
        if (!string.IsNullOrWhiteSpace(tweak.Hint) && !string.Equals(tweak.Hint, tweak.Desc, StringComparison.Ordinal))
            detailParts.Add(Typo.Nbsp(tweak.Hint)!);
        if (tweak.Reboot) detailParts.Add("Потребуется перезагрузка Windows.");
        if (!tweak.CanRevert) detailParts.Add("Отменить кнопкой отката нельзя.");
        if (!ok) detailParts.Add("Не подходит этому компьютеру в текущей версии или редакции Windows.");

        TweakPreviewDetails.Text = string.Join(" ", detailParts);
        TweakPreviewDetails.Visibility = detailParts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetPreviewStatePill(string text, string brushKey, bool tinted)
    {
        var fg = B(brushKey);
        TweakPreviewStateText.Text = text;
        TweakPreviewStateText.Foreground = fg;
        TweakPreviewStatePill.Background = tinted ? TintBrush(brushKey, 0x24) : B("Panel");
        TweakPreviewStatePill.BorderBrush = tinted ? TintBrush(brushKey, 0x88) : B("Line");
    }

    private Border PreviewMetaChip(string text, string brushKey)
    {
        bool neutral = brushKey == "Sub";
        return new Border
        {
            Background = neutral ? B("Panel") : TintBrush(brushKey, 0x24),
            BorderBrush = neutral ? B("Line") : TintBrush(brushKey, 0x66),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B(brushKey)
            }
        };
    }

    private void HighlightPreviewRow(string? activeId)
    {
        foreach (var (id, elem) in _tweakRows)
        {
            if (elem is not Border row) continue;
            bool isActive = activeId != null && string.Equals(id, activeId, StringComparison.Ordinal);
            if (isActive)
                row.Background = B("CardHover");
            else
                row.ClearValue(Border.BackgroundProperty);

            if (_tweakRowBars.TryGetValue(id, out var bar))
                bar.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SetTweakPreviewPhase(bool after, bool animate)
    {
        _previewAfter = after;
        _previewModeGuard = true;
        try
        {
            TweakPreviewBtnBefore.IsChecked = !after;
            TweakPreviewBtnAfter.IsChecked = after;
        }
        finally
        {
            _previewModeGuard = false;
        }

        if (_currentPreviewSpec != null && _stageFooterCaption != null && _stageFooterBadge != null && _stageFooterBadgeText != null)
        {
            _stageFooterBadgeText.Text = after ? "ПОСЛЕ" : "ДО";
            _stageFooterBadgeText.Foreground = after ? B("Accent") : B("Sub");
            _stageFooterBadge.Background = after ? B("AccentSoft") : B("Panel");
            _stageFooterBadge.BorderBrush = after ? TintBrush("Accent", 0x80) : B("Line");
            _stageFooterCaption.Text = after ? _currentPreviewSpec.AfterLabel : _currentPreviewSpec.BeforeLabel;
        }

        _currentSceneApplyState?.Invoke(after, animate);
    }

    private void MountTweakScene(TweakPreviewSpec spec)
    {
        TweakPreviewCanvas.Children.Clear();

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var (sceneElement, applyState) = spec.SceneKind switch
        {
            TweakPreviewSceneKind.Taskbar => BuildTaskbarScene(spec.TweakId),
            TweakPreviewSceneKind.Explorer => BuildExplorerScene(spec.TweakId),
            TweakPreviewSceneKind.WindowVisual => BuildWindowVisualScene(spec.TweakId),
            TweakPreviewSceneKind.DesktopAndStart => BuildDesktopAndStartScene(spec.TweakId),
            TweakPreviewSceneKind.InputAndGaming => BuildInputAndGamingScene(spec.TweakId),
            TweakPreviewSceneKind.PowerAndDisk => BuildPowerAndDiskScene(spec.TweakId),
            TweakPreviewSceneKind.Services => BuildServicesScene(spec.TweakId),
            TweakPreviewSceneKind.PrivacyAndNetwork => BuildPrivacyAndNetworkScene(spec.TweakId),
            TweakPreviewSceneKind.Updates => BuildUpdatesScene(spec.TweakId),
            TweakPreviewSceneKind.Security => BuildSecurityScene(spec.TweakId),
            _ => BuildWindowVisualScene(spec.TweakId)
        };

        Grid.SetRow(sceneElement, 0);
        layout.Children.Add(sceneElement);

        // Компактная подпись текущего состояния («ДО» / «ПОСЛЕ») в нижней полоске сцены
        _stageFooterBadgeText = new TextBlock
        {
            Text = "ПОСЛЕ",
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Accent")
        };
        _stageFooterBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _stageFooterBadgeText
        };
        _stageFooterCaption = new TextBlock
        {
            FontSize = 11,
            Foreground = B("Sub"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var footerDp = new DockPanel();
        DockPanel.SetDock(_stageFooterBadge, Dock.Left);
        footerDp.Children.Add(_stageFooterBadge);
        footerDp.Children.Add(_stageFooterCaption);

        var footerBar = new Border
        {
            Background = TintBrush("Side", 0xDC),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(10, 5, 10, 5),
            Child = footerDp
        };
        Grid.SetRow(footerBar, 1);
        layout.Children.Add(footerBar);

        TweakPreviewCanvas.Children.Add(layout);
        _currentSceneApplyState = applyState;
    }

    // ==================== ВСПОМОГАТЕЛЬНЫЕ ЭЛЕМЕНТЫ СЦЕН ====================

    private SolidColorBrush TintBrush(string key, byte alpha)
    {
        var color = B(key) is SolidColorBrush sb ? sb.Color : Colors.Gray;
        if (_previewTintCache.TryGetValue((color, alpha), out var cached)) return cached;
        var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
        brush.Freeze();
        _previewTintCache[(color, alpha)] = brush;
        return brush;
    }

    private TextBlock SceneGlyph(string glyph, double size, Brush fg, double opacity = 1.0) =>
        new()
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = size,
            Foreground = fg,
            Opacity = opacity,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

    private Border ScenePill(string text, string brushKey, double fontSize = 10.5, bool solidBorder = false) =>
        new()
        {
            Background = TintBrush(brushKey, 0x26),
            BorderBrush = TintBrush(brushKey, solidBorder ? (byte)0xB0 : (byte)0x66),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                FontWeight = FontWeights.SemiBold,
                Foreground = B(brushKey)
            }
        };

    private Border MiniWindow(string title, string glyph, UIElement body, Brush? bg = null, Brush? headerBg = null, Brush? borderBrush = null, Brush? titleFg = null, CornerRadius? corner = null)
    {
        var chrome = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.55 };
        var fg = titleFg ?? B("Sub");
        chrome.Children.Add(new TextBlock { Text = "\uE921", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 7.5, Foreground = fg, Margin = new Thickness(0, 0, 6, 0) });
        chrome.Children.Add(new TextBlock { Text = "\uE922", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 7.5, Foreground = fg, Margin = new Thickness(0, 0, 6, 0) });
        chrome.Children.Add(new TextBlock { Text = "\uE8BB", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 7.5, Foreground = fg });

        var headerDp = new DockPanel();
        DockPanel.SetDock(chrome, Dock.Right);
        headerDp.Children.Add(chrome);

        var leftHead = new Grid { VerticalAlignment = VerticalAlignment.Center };
        leftHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        leftHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var headGlyph = new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 10.5,
            Foreground = titleFg ?? B("Accent"),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(headGlyph, 0);
        leftHead.Children.Add(headGlyph);
        var headTitle = new TextBlock
        {
            Text = title,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = fg,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(headTitle, 1);
        leftHead.Children.Add(headTitle);
        headerDp.Children.Add(leftHead);

        var header = new Border
        {
            Background = headerBg ?? B("Surface2"),
            BorderBrush = borderBrush ?? B("Line"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 4.5, 8, 4.5),
            Child = headerDp
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(header, 0);
        Grid.SetRow(body, 1);
        root.Children.Add(header);
        root.Children.Add(body);

        return new Border
        {
            Background = bg ?? B("Panel"),
            BorderBrush = borderBrush ?? B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = corner ?? new CornerRadius(7),
            ClipToBounds = true,
            SnapsToDevicePixels = true,
            Child = root
        };
    }

    private static void AnimDouble(IAnimatable target, DependencyProperty property, double to, bool animate, int ms = 260)
    {
        if (!animate)
        {
            target.BeginAnimation(property, null);
            ((DependencyObject)target).SetValue(property, to);
            return;
        }
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = PreviewEase
        };
        target.BeginAnimation(property, anim, HandoffBehavior.SnapshotAndReplace);
    }

    private Border TaskbarIconTile(string glyph, Brush fg, bool active = false, string? badge = null)
    {
        var g = new Grid { Width = 20, Height = 20 };
        g.Children.Add(SceneGlyph(glyph, 11.5, fg));
        if (active)
        {
            g.Children.Add(new Border
            {
                Width = 9,
                Height = 2.5,
                CornerRadius = new CornerRadius(1.5),
                Background = B("Accent"),
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        if (badge != null)
        {
            g.Children.Add(new TextBlock
            {
                Text = badge,
                FontSize = 7,
                Foreground = B("Accent"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top
            });
        }
        return new Border
        {
            Background = active ? B("Surface2") : Brushes.Transparent,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(1.5),
            Margin = new Thickness(1.5, 0, 1.5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = g
        };
    }

}
