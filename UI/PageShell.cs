// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Merno;

/// <summary>
/// ScrollViewer с полосой «Auto» при каждой раскладке меряет содержимое дважды: сначала без полосы, потом с ней.
/// На длинных списках это половина всей работы при растягивании окна и сворачивании меню.
/// Если список заведомо длиннее двух экранов, полоса будет видна при любой ширине — ставим её «всегда видна»
/// (вид тот же, мерка одна). Короче двух экранов — «Auto».
/// </summary>
internal static class ScrollOnce
{
    public static void Attach(ScrollViewer sv)
    {
        if (sv.VerticalScrollBarVisibility != ScrollBarVisibility.Auto) return;
        bool ours = false;
        sv.ScrollChanged += (_, e) =>
        {
            if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0 && e.ViewportWidthChange == 0) return;
            bool longList = sv.ViewportHeight > 0 && sv.ExtentHeight > sv.ViewportHeight * 2;
            if (!ours && longList && sv.VerticalScrollBarVisibility == ScrollBarVisibility.Auto && sv.ComputedVerticalScrollBarVisibility == Visibility.Visible)
            { ours = true; sv.VerticalScrollBarVisibility = ScrollBarVisibility.Visible; }
            else if (ours && !longList && sv.VerticalScrollBarVisibility == ScrollBarVisibility.Visible)
            { ours = false; sv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
        };
    }
}

/// <summary>Часть страницы в каркасе.</summary>
public enum ShellPart { None, Header, Toolbar, Main, Side }

/// <summary>Режим ширины: узко (окно у минимальной ширины), обычно, широко (2K/4K).</summary>
public enum ShellMode { Narrow, Normal, Wide }

/// <summary>
/// Общий каркас страницы: открытое рабочее полотно слева (шапка, панель инструментов, основная колонка)
/// и полноразмерный правый инспектор во всю высоту, единый с «Главной».
/// Дети объявляются прямо в MainWindow.xaml (имена остаются видны FindName) и помечаются PageShell.Part.
///
/// Ширина содержимого:
///   узко  &lt; 760  — правый инспектор уходит под основную колонку с верхней границей, страница прокручивается целиком;
///   обычно 760–1439 — инспектор справа во всю высоту: 300 (&lt;960) или 336 (960–1439);
///   широко ≥ 1440 — инспектор 368; на сверхшироких (&gt;2000) левое полотно мягко ограничивается без тёмных «островков».
/// Scrolling=true — основная и боковая колонки прокручиваются независимо (шапка стоит на месте);
/// false — страница целиком внутри внешнего ScrollViewer (например, «Настройки»), инспектор тянется на всю высоту.
/// </summary>
public class PageShell : Grid
{
    public const double NarrowBelow = 760, CompactBelow = 960, WideFrom = 1440, MaxContent = 1600;

    public static readonly DependencyProperty PartProperty =
        DependencyProperty.RegisterAttached("Part", typeof(ShellPart), typeof(PageShell), new PropertyMetadata(ShellPart.None));
    public static ShellPart GetPart(UIElement e) => (ShellPart)e.GetValue(PartProperty);
    public static void SetPart(UIElement e, ShellPart v) => e.SetValue(PartProperty, v);

    public bool Scrolling { get; set; } = true;
    public bool Resizable { get; set; } = true;

    private bool _sideHidden;
    /// <summary>Спрятать правый инспектор (например, вкладки «Внешний вид» и «Связь» в «Настройках») — основная колонка во всю ширину.</summary>
    public bool SideHidden
    {
        get => _sideHidden;
        set
        {
            if (_sideHidden == value) return;
            _sideHidden = value;
            if (_railHost != null) _railHost.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            Relayout();
        }
    }

    public ShellMode Mode { get; private set; } = ShellMode.Normal;
    public event Action<ShellMode>? ModeChanged;

    private readonly ColumnDefinition _main = new() { Width = new GridLength(1, GridUnitType.Star) };
    private readonly ColumnDefinition _splitterCol = new() { Width = GridLength.Auto };
    private readonly ColumnDefinition _side = new() { Width = new GridLength(336) };
    private readonly RowDefinition _rTop = new() { Height = new GridLength(1, GridUnitType.Star) };
    private readonly RowDefinition _rUnder = new() { Height = GridLength.Auto };
    private readonly RowDefinition _rBody = new();
    private FrameworkElement? _host;
    private bool _built;
    internal bool IsBuilt => _built;
    internal int BuildCount { get; private set; }
    internal Visibility? RailHostVisibility => _railHost?.Visibility;
    internal bool IsWholePageScrolling => _whole;
    internal ScrollBarVisibility? OuterScrollVisibility => _sv?.VerticalScrollBarVisibility;
    internal GridLength BodyRowHeight => _rBody.Height;
    internal GridLength TopRowHeight => _rTop.Height;

    // У страниц со своей прокруткой раскладка живёт во внутренней сетке _g внутри _sv.
    // Обычно _sv не прокручивает (колонки прокручиваются сами); в узком окне прокручивает всю страницу целиком —
    // чтобы не было двух маленьких окошек с отдельными полосами прокрутки.
    private ScrollViewer? _sv;
    private Grid? _g;
    private Grid? _leftHost;
    private Border? _railHost;
    private GridSplitter? _splitter;
    private ScrollViewer? _sideSv;
    private Grid L => _g ?? this;
    private bool _whole;
    private double? _userSideWidth;

    public PageShell()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Loaded += (_, _) => { if (IsVisible) EnsureBuiltAndLayout(); };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) return;
            if (!_built) EnsureBuiltAndLayout();
            else if (_dirty) Relayout();
        };
    }

    private void EnsureBuiltAndLayout()
    {
        Build();
        Attach();
        Relayout();
    }

    private void Build()
    {
        if (_built) return;
        _built = true;
        BuildCount++;

        var kids = Children.OfType<UIElement>().ToList();
        Children.Clear();

        if (Scrolling)
        {
            _g = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
            _sv = new ScrollViewer
            {
                Content = _g,
                Focusable = false,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            // вложенные списки забирают колесо себе — в режиме «целиком» крутим всю страницу
            _sv.PreviewMouseWheel += (_, e) =>
            {
                if (!_whole) return;
                _sv.ScrollToVerticalOffset(_sv.VerticalOffset - e.Delta * 0.4);
                e.Handled = true;
            };
            Children.Add(_sv);
        }

        var sideKids = new List<UIElement>();
        var leftKids = new List<UIElement>();
        foreach (var k in kids)
        {
            if (GetPart(k) == ShellPart.Side) sideKids.Add(k);
            else leftKids.Add(k);
        }

        // Левое рабочее полотно: шапка, инструменты, основная колонка (исходные XAML Margin детей сохраняются)
        _leftHost = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        _leftHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // шапка
        _leftHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // инструменты
        _rBody.Height = Scrolling ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        _leftHost.RowDefinitions.Add(_rBody);                                            // основное
        foreach (var c in leftKids)
        {
            if (c is ScrollViewer sv) ScrollOnce.Attach(sv);
            else if (c is Panel panel)
            {
                foreach (var childSv in panel.Children.OfType<ScrollViewer>())
                    ScrollOnce.Attach(childSv);
            }
            switch (GetPart(c))
            {
                case ShellPart.Header: SetRow(c, 0); break;
                case ShellPart.Toolbar: SetRow(c, 1); break;
                case ShellPart.Main: SetRow(c, 2); break;
            }
            _leftHost.Children.Add(c);
        }

        // Правый инспектор во всю высоту: единый контейнер с фоном Side и тонкой 1px границей Line
        if (sideKids.Count > 0)
        {
            UIElement sideContent;
            if (sideKids.Count == 1)
            {
                sideContent = sideKids[0];
            }
            else
            {
                var stack = new StackPanel();
                foreach (var s in sideKids) stack.Children.Add(s);
                sideContent = stack;
            }

            if (Scrolling)
            {
                if (sideContent is ScrollViewer existingSv)
                {
                    ScrollOnce.Attach(existingSv);
                    if (existingSv.Padding == default) existingSv.Padding = new Thickness(0, 0, 8, 0);
                    _sideSv = existingSv;
                }
                else
                {
                    _sideSv = new ScrollViewer
                    {
                        Content = sideContent,
                        Focusable = false,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Padding = new Thickness(0, 0, 8, 0)
                    };
                    ScrollOnce.Attach(_sideSv);
                    sideContent = _sideSv;
                }
            }

            _railHost = new Border
            {
                Child = sideContent,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                BorderThickness = new Thickness(1, 0, 0, 0),
                Padding = new Thickness(20, 20, 20, 24),
                Visibility = _sideHidden ? Visibility.Collapsed : Visibility.Visible
            };
            _railHost.SetResourceReference(Border.BackgroundProperty, "Side");
            _railHost.SetResourceReference(Border.BorderBrushProperty, "Line");
        }

        var g = L;
        g.ColumnDefinitions.Clear();
        g.RowDefinitions.Clear();
        g.ColumnDefinitions.Add(_main);
        g.ColumnDefinitions.Add(_splitterCol);
        g.ColumnDefinitions.Add(_side);
        g.RowDefinitions.Add(_rTop);
        g.RowDefinitions.Add(_rUnder);

        SetRow(_leftHost, 0);
        SetColumn(_leftHost, 0);
        g.Children.Add(_leftHost);

        if (_railHost != null)
        {
            SetRow(_railHost, 0);
            SetColumn(_railHost, 2);
            g.Children.Add(_railHost);

            if (Resizable)
            {
                _splitter = new GridSplitter
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Width = 8,
                    Margin = new Thickness(0),
                    ResizeDirection = GridResizeDirection.Columns,
                    ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                    ShowsPreview = false,
                    Cursor = Cursors.SizeWE,
                    Visibility = _sideHidden ? Visibility.Collapsed : Visibility.Visible,
                    ToolTip = "Потяни, чтобы изменить ширину панели (двойной клик сбросит)"
                };
                if (TryFindResource("PanelSplitter") is Style splitterStyle)
                    _splitter.Style = splitterStyle;
                _splitter.DragStarted += (_, _) => _splitterDragging = true;
                _splitter.DragDelta += (_, _) =>
                {
                    if (_side.Width.IsAbsolute)
                    {
                        _userSideWidth = _side.Width.Value;
                        _lastSideW = _userSideWidth.Value;
                    }
                };
                _splitter.DragCompleted += (_, _) =>
                {
                    _splitterDragging = false;
                    if (_side.Width.IsAbsolute)
                    {
                        _userSideWidth = _side.Width.Value;
                        _lastSideW = _userSideWidth.Value;
                    }
                };
                _splitter.MouseDoubleClick += (_, _) =>
                {
                    _userSideWidth = null;
                    _lastSideW = double.NaN;
                    Relayout();
                };
                SetRow(_splitter, 0);
                SetColumn(_splitter, 1);
                Panel.SetZIndex(_splitter, 100);
                g.Children.Add(_splitter);
            }
        }
    }

    /// <summary>Ширину берём у родителя, чтобы реагировать на изменение окна.</summary>
    private void Attach()
    {
        if (_host != null) return;
        _host = Parent as FrameworkElement;
        if (_host != null) _host.SizeChanged += (_, e) => { if (e.WidthChanged) Relayout(); };
    }

    private bool _dirty;
    private bool _splitterDragging;
    private ShellMode? _lastMode;
    private bool? _lastCompact, _lastNoSide, _lastWhole;
    private double _lastPadX = double.NaN, _lastSideW = double.NaN;

    private void Relayout()
    {
        if (!_built || _host == null || _leftHost == null || _splitterDragging) return;
        // Скрытая страница не перекладывается: иначе при растягивании окна все уже открытые
        // разделы вставали бы в очередь раскладки WPF и мерились заново.
        // Переложим, когда страницу покажут.
        if (!IsVisible) { _dirty = true; return; }
        _dirty = false;
        double total = _host.ActualWidth;
        if (_host is ScrollViewer) total -= 14;   // место под полосу прокрутки
        if (total <= 0) return;

        bool noSide = _sideHidden || _railHost == null;
        var mode = total < NarrowBelow && !noSide ? ShellMode.Narrow : total < WideFrom ? ShellMode.Normal : ShellMode.Wide;
        bool compact = total < CompactBelow;
        bool narrow = mode == ShellMode.Narrow;
        bool whole = narrow && !noSide && _sv != null;

        double minSide = 240;
        double maxSide = Math.Max(minSide, Math.Min(560, total - 380));
        double defaultSideW = mode == ShellMode.Wide ? 368 : compact ? 300 : 336;
        double sideW = _userSideWidth.HasValue ? Math.Clamp(_userSideWidth.Value, minSide, maxSide) : defaultSideW;
        double effectiveSideW = narrow || noSide ? 0 : sideW;

        double padX = compact ? 20 : 32;
        double leftAvail = narrow || noSide ? total : Math.Max(0, total - sideW);
        if (total > 2000)
        {
            double cap = noSide ? MaxContent : 1840;
            if (leftAvail - padX * 2 > cap)
                padX = Math.Floor((leftAvail - cap) / 2);
        }

        bool modeChanged = _lastMode != mode;
        bool compactChanged = _lastCompact != compact;
        bool noSideChanged = _lastNoSide != noSide;
        bool wholeChanged = _lastWhole != whole;
        bool padXChanged = _lastPadX != padX;
        bool sideWChanged = _lastSideW != effectiveSideW;

        if (!modeChanged && !compactChanged && !noSideChanged && !wholeChanged && !padXChanged && !sideWChanged)
            return;

        _whole = whole;
        if (wholeChanged)
        {
            if (_sv != null)
            {
                _sv.VerticalScrollBarVisibility = _whole ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
                if (!_whole) _sv.ScrollToVerticalOffset(0);
            }
            _rBody.Height = !Scrolling || _whole ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            if (_sideSv != null)
            {
                if (_whole) _sideSv.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                else if (_sideSv.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled) _sideSv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
        }

        if (modeChanged || noSideChanged)
        {
            _rTop.Height = narrow && !noSide ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            _rUnder.Height = narrow && !noSide ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        }

        if (narrow || noSide)
        {
            _main.MinWidth = 0;
            _side.MinWidth = 0;
            _side.MaxWidth = double.PositiveInfinity;
            if (_splitter != null) _splitter.Visibility = Visibility.Collapsed;
        }
        else
        {
            _main.MinWidth = Math.Min(360, Math.Max(220, total - minSide));
            _side.MinWidth = minSide;
            _side.MaxWidth = maxSide;
            if (_splitter != null) _splitter.Visibility = Visibility.Visible;
        }

        if (sideWChanged)
            _side.Width = new GridLength(effectiveSideW);

        if (padXChanged || compactChanged || wholeChanged)
        {
            double padTop = compact ? 16 : 20;
            double padBottom = Scrolling && !_whole ? 0 : 24;
            _leftHost.Margin = new Thickness(padX, padTop, padX, padBottom);
        }

        if (_railHost != null)
        {
            if (noSideChanged)
                _railHost.Visibility = noSide ? Visibility.Collapsed : Visibility.Visible;
            if (!noSide)
            {
                if (modeChanged || noSideChanged)
                {
                    if (narrow)
                    {
                        SetRow(_railHost, 1);
                        SetColumn(_railHost, 0);
                        SetColumnSpan(_railHost, 3);
                        _railHost.BorderThickness = new Thickness(0, 1, 0, 0);
                    }
                    else
                    {
                        SetRow(_railHost, 0);
                        SetColumn(_railHost, 2);
                        SetColumnSpan(_railHost, 1);
                        _railHost.BorderThickness = new Thickness(1, 0, 0, 0);
                    }
                }
                if (narrow)
                {
                    if (padXChanged || modeChanged || noSideChanged)
                        _railHost.Padding = new Thickness(padX, 20, padX, 24);
                }
                else
                {
                    if (compactChanged || modeChanged || noSideChanged)
                    {
                        double rPad = _sideSv != null ? (compact ? 8 : 12) : (compact ? 16 : 20);
                        _railHost.Padding = compact ? new Thickness(16, 18, rPad, 20) : new Thickness(20, 20, rPad, 24);
                    }
                }
            }
        }

        _lastMode = mode;
        _lastCompact = compact;
        _lastNoSide = noSide;
        _lastWhole = whole;
        _lastPadX = padX;
        _lastSideW = effectiveSideW;

        if (mode != Mode) { Mode = mode; ModeChanged?.Invoke(mode); }
    }
}
