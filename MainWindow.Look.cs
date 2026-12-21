// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Merno.Core;

namespace Merno;

/// <summary>
/// «Настройки → Внешний вид»: выбор темы оформления. Тема перекрашивает палитру и значок (Core/Theme.cs)
/// и включается сразу: окно пересоздаётся в том же процессе (ApplyThemeLive). Перезапуск — только запасной путь.
/// </summary>
public partial class MainWindow
{
    private Theme ActiveTheme => Theme.Get(_activeThemeId ??= (_settingsLoaded ? _settings.Theme : AppSettings.Load().Theme));
    private string? _activeThemeId;

    /// <summary>Значки на выбор (Настройки → Внешний вид): id, название, описание, файл. Первый — базовый, он же у exe.</summary>
    private static readonly (string Id, string Name, string Hint, string File)[] Icons =
    {
        ("smooth", "Плавный", "Сглаженный логотип", "logo.png"),
        ("pixel", "Пиксельный", "Чёткий пиксель-арт", "logo-pixel.png"),
        ("tangerine", "Мандаринка", "Новогодний значок", "logo-tangerine.png"),
    };

    /// <summary>Выбранный значок; неизвестное значение — базовый.</summary>
    /// Значок рисуется в конструкторе окна раньше, чем загружены настройки (там пока new AppSettings() со значением по умолчанию):
    /// без этой проверки после смены темы новое окно брало плавный значок, хотя выбран пиксельный.
    private string LogoId
    {
        get
        {
            string id = _settingsLoaded ? _settings.Logo : AppSettings.Load().Logo;
            return Icons.Any(i => i.Id == id) ? id : Icons[0].Id;
        }
    }
    private bool _settingsLoaded;

    private static BitmapSource? LoadLogo(string file)
    {
        try { var b = new BitmapImage(new Uri("pack://application:,,,/Assets/" + file)); b.Freeze(); return b; }
        catch { return null; }
    }

    /// <summary>Выбранный значок до перекраски под тему.</summary>
    private BitmapSource? BaseLogo() => LoadLogo(Icons.First(i => i.Id == LogoId).File);

    /// <summary>Значок нужно рисовать самим: тема не базовая или выбран не тот значок, что у exe.</summary>
    private bool CustomLogo => !ActiveTheme.IsBase || LogoId != Icons[0].Id;

    /// <summary>Выбранный значок в цветах темы.</summary>
    private BitmapSource? CurrentLogo()
    {
        var b = BaseLogo();
        return (ActiveTheme.IsBase || LogoId == "tangerine") ? b : ActiveTheme.Logo(b);
    }

    /// <summary>Значок в цветах темы: в меню, в «Настройках» и на панели задач.</summary>
    private void ApplyThemeLogo()
    {
        SetLogos();
        InitAppSnow();
        BtnLookRestart.Click += (_, _) => RestartMerno();
    }

    private static readonly Brush[] SnowFadeBrushes = CreateFadeBrushes(240, 250, 255, maxAlpha: 228);
    private static readonly Brush[] SnowGlowBrushes = CreateFadeBrushes(175, 224, 255, maxAlpha: 84);
    private static readonly Pen[] SnowCrystalPens = CreateFadePens(232, 246, 255, maxAlpha: 196, thickness: 0.95);
    private static readonly Pen FrostRimePen = CreateFrostRimePen();
    private static readonly Brush FrostCornerLeftBrush = CreateFrostCornerBrush(new Point(0, 0));
    private static readonly Brush FrostCornerRightBrush = CreateFrostCornerBrush(new Point(1, 0));
    private static readonly DrawingImage CrystalSprite = CreateCrystalSprite();
    private static readonly DrawingImage FluffySprite = CreateFluffySprite();

    private static Brush[] CreateFadeBrushes(byte r, byte g, byte b, byte maxAlpha = 224)
    {
        var arr = new Brush[8];
        for (int i = 0; i < arr.Length; i++)
        {
            byte a = (byte)(12 + (maxAlpha - 12) * i / (arr.Length - 1));
            var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            arr[i] = br;
        }
        return arr;
    }

    private static Pen[] CreateFadePens(byte r, byte g, byte b, byte maxAlpha, double thickness)
    {
        var arr = new Pen[8];
        for (int i = 0; i < arr.Length; i++)
        {
            byte a = (byte)(14 + (maxAlpha - 14) * i / (arr.Length - 1));
            var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            var pen = new Pen(br, thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            pen.Freeze();
            arr[i] = pen;
        }
        return arr;
    }

    private static Pen CreateFrostRimePen()
    {
        var br = new SolidColorBrush(Color.FromArgb(26, 214, 238, 255));
        br.Freeze();
        var pen = new Pen(br, 1.1)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        return pen;
    }

    private static Brush CreateFrostCornerBrush(Point origin)
    {
        var grad = new RadialGradientBrush
        {
            Center = origin,
            GradientOrigin = origin,
            RadiusX = 1.0,
            RadiusY = 1.0
        };
        grad.GradientStops.Add(new GradientStop(Color.FromArgb(34, 198, 232, 255), 0.0));
        grad.GradientStops.Add(new GradientStop(Color.FromArgb(14, 174, 218, 248), 0.45));
        grad.GradientStops.Add(new GradientStop(Color.FromArgb(0, 174, 218, 248), 1.0));
        grad.Freeze();
        return grad;
    }

    private static DrawingImage CreateFluffySprite()
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawEllipse(SnowGlowBrushes[4], null, new Point(0, 0), 2.15, 2.15);
            dc.DrawEllipse(SnowFadeBrushes[6], null, new Point(0, 0), 1.0, 1.0);
        }
        group.Freeze();
        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }

    private static DrawingImage CreateCrystalSprite()
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawEllipse(SnowGlowBrushes[4], null, new Point(0, 0), 9.5, 9.5);
            DrawCrystal(dc, SnowCrystalPens[6], new Point(0, 0), 5.6, 0, withBranches: true);
        }
        group.Freeze();
        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }

    private static void DrawCrystal(DrawingContext dc, Pen pen, Point center, double r, double angle, bool withBranches)
    {
        for (int arm = 0; arm < 3; arm++)
        {
            double a = angle + arm * (Math.PI / 3.0);
            double dx = Math.Cos(a) * r;
            double dy = Math.Sin(a) * r;
            dc.DrawLine(pen, new Point(center.X - dx, center.Y - dy), new Point(center.X + dx, center.Y + dy));

            if (withBranches)
            {
                double bx = Math.Cos(a) * r * 0.58;
                double by = Math.Sin(a) * r * 0.58;
                double bl = r * 0.30;
                double a1 = a + 0.65;
                double a2 = a - 0.65;
                double s1x = Math.Cos(a1) * bl;
                double s1y = Math.Sin(a1) * bl;
                double s2x = Math.Cos(a2) * bl;
                double s2y = Math.Sin(a2) * bl;

                dc.DrawLine(pen, new Point(center.X + bx, center.Y + by), new Point(center.X + bx + s1x, center.Y + by + s1y));
                dc.DrawLine(pen, new Point(center.X + bx, center.Y + by), new Point(center.X + bx + s2x, center.Y + by + s2y));
                dc.DrawLine(pen, new Point(center.X - bx, center.Y - by), new Point(center.X - bx - s1x, center.Y - by - s1y));
                dc.DrawLine(pen, new Point(center.X - bx, center.Y - by), new Point(center.X - bx - s2x, center.Y - by - s2y));
            }
        }
    }

    private struct AppSnowFlake
    {
        public TranslateTransform Tx;
        public RotateTransform? Rot;
        public double XRatio;
        public double Y;
        public double SpeedY;
        public double DriftPhase;
        public double DriftFreq;
        public double DriftAmp;
        public double SpinSpeed;
        public double WindFactor;
    }

    private System.Windows.Threading.DispatcherTimer? _appSnowTimer;
    private long _appSnowLastTs;
    private double _appSnowWindTime;
    private int _appSnowRespawnSeed = 17;
    private int _appSnowBurstSeed;
    private FrostCornerOverlay? _frostCornerOverlay;
    private SnowBurstOverlay? _snowBurstOverlay;
    private readonly List<AppSnowFlake> _appSnow = new(44);
    private bool _appSnowClickHooked;

    private static double SnowHash01(int seed)
    {
        uint h = (uint)(seed * 73856093 ^ 0x9E3779B9);
        h ^= h >> 13;
        h *= 1274126177u;
        return (h & 0xFFFF) / 65535.0;
    }

    private void InitAppSnow()
    {
        if (AppSnowLayer == null) return;
        StopAppSnowRendering();
        _appSnow.Clear();
        _frostCornerOverlay = null;
        _snowBurstOverlay = null;
        AppSnowLayer.Children.Clear();

        if (!_appSnowClickHooked)
        {
            _appSnowClickHooked = true;
            AddHandler(PreviewMouseLeftButtonDownEvent, new System.Windows.Input.MouseButtonEventHandler(OnWindowMouseDownSnowBurst), handledEventsToo: true);
            EventManager.RegisterClassHandler(typeof(Button), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnButtonLoadedSnowCap));
            AppSnowLayer.SizeChanged += OnAppSnowLayerSizeChanged;
            Closed += (_, _) => StopAppSnowRendering();
        }

        if (!ActiveTheme.IsNewYear)
        {
            AppSnowLayer.Visibility = Visibility.Collapsed;
            return;
        }

        AppSnowLayer.Visibility = Visibility.Visible;
        double initW = Math.Max(0, AppSnowLayer.ActualWidth);
        double initH = Math.Max(0, AppSnowLayer.ActualHeight);

        // Static cached frost corners — rendered once (never redrawn on tick)
        _frostCornerOverlay = new FrostCornerOverlay
        {
            Width = initW,
            Height = initH
        };
        AppSnowLayer.Children.Add(_frostCornerOverlay);

        // 3-layer retained snowfall: 18 far + 16 mid + 10 near (6 fluffy + 4 crystals) = 44 flakes
        // Moves via TranslateTransform/RotateTransform only — zero OnRender/InvalidateVisual per frame
        for (int i = 0; i < 44; i++)
        {
            double r1 = SnowHash01(i * 17 + 3);
            double r2 = SnowHash01(i * 31 + 11);
            double r3 = SnowHash01(i * 53 + 29);

            var tx = new TranslateTransform(0, -16);
            RotateTransform? rot = null;
            FrameworkElement el;
            double speedY, driftFreq, driftAmp, windFactor, spinSpeed = 0;

            if (i < 18)
            {
                double sz = 1.9 + r3 * 1.0;
                el = new System.Windows.Shapes.Ellipse
                {
                    Width = sz,
                    Height = sz,
                    Fill = SnowFadeBrushes[(r1 > 0.55) ? 2 : 1],
                    RenderTransform = tx,
                    IsHitTestVisible = false
                };
                speedY = 14.0 + r2 * 8.0;
                driftFreq = 0.65 + r1 * 0.35;
                driftAmp = 4.0 + r3 * 5.0;
                windFactor = 0.25;
            }
            else if (i < 34)
            {
                bool glow = (i % 2 == 0);
                double sz = glow ? (6.4 + r3 * 2.2) : (2.9 + r3 * 1.4);
                el = glow
                    ? new Image
                    {
                        Width = sz,
                        Height = sz,
                        Source = FluffySprite,
                        Opacity = 0.62 + r2 * 0.22,
                        RenderTransform = tx,
                        IsHitTestVisible = false
                    }
                    : new System.Windows.Shapes.Ellipse
                    {
                        Width = sz,
                        Height = sz,
                        Fill = SnowFadeBrushes[(r2 > 0.45) ? 4 : 3],
                        RenderTransform = tx,
                        IsHitTestVisible = false
                    };
                speedY = 26.0 + r2 * 12.0;
                driftFreq = 0.9 + r1 * 0.4;
                driftAmp = 7.0 + r3 * 8.0;
                windFactor = 0.6;
            }
            else
            {
                bool crystal = (i >= 40);
                if (crystal)
                {
                    double sz = 14.0 + r3 * 4.5;
                    rot = new RotateTransform(r2 * 360.0);
                    var grp = new TransformGroup();
                    grp.Children.Add(rot);
                    grp.Children.Add(tx);
                    el = new Image
                    {
                        Width = sz,
                        Height = sz,
                        Source = CrystalSprite,
                        Opacity = 0.72 + r1 * 0.22,
                        RenderTransformOrigin = new Point(0.5, 0.5),
                        RenderTransform = grp,
                        IsHitTestVisible = false
                    };
                    speedY = 32.0 + r2 * 14.0;
                    driftFreq = 0.75 + r1 * 0.35;
                    driftAmp = 10.0 + r3 * 9.0;
                    windFactor = 0.85;
                    spinSpeed = (i % 2 == 0 ? 1.0 : -1.0) * (18.0 + r1 * 20.0);
                }
                else
                {
                    double sz = 9.5 + r3 * 3.5;
                    el = new Image
                    {
                        Width = sz,
                        Height = sz,
                        Source = FluffySprite,
                        Opacity = 0.78 + r1 * 0.18,
                        RenderTransform = tx,
                        IsHitTestVisible = false
                    };
                    speedY = 40.0 + r2 * 16.0;
                    driftFreq = 1.05 + r1 * 0.45;
                    driftAmp = 11.0 + r3 * 10.0;
                    windFactor = 1.0;
                }
            }

            AppSnowLayer.Children.Add(el);
            _appSnow.Add(new AppSnowFlake
            {
                Tx = tx,
                Rot = rot,
                XRatio = r1,
                Y = -20.0 + r2 * Math.Max(700.0, initH),
                SpeedY = speedY,
                DriftPhase = r3 * Math.PI * 2.0,
                DriftFreq = driftFreq,
                DriftAmp = driftAmp,
                SpinSpeed = spinSpeed,
                WindFactor = windFactor
            });
        }

        // Click burst overlay — idle zero-cost when no particles are active
        _snowBurstOverlay = new SnowBurstOverlay
        {
            Width = initW,
            Height = initH
        };
        AppSnowLayer.Children.Add(_snowBurstOverlay);

        _appSnowLastTs = System.Diagnostics.Stopwatch.GetTimestamp();
        // Background priority (below Input) so mouse/keyboard stay instantly responsive
        _appSnowTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(33) // ~30 FPS, плавно и без нагрузки на UI
        };
        _appSnowTimer.Tick += OnAppSnowTick;
        _appSnowTimer.Start();
    }

    private void OnAppSnowLayerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = Math.Max(0, e.NewSize.Width);
        double h = Math.Max(0, e.NewSize.Height);
        if (_frostCornerOverlay != null)
        {
            _frostCornerOverlay.Width = w;
            _frostCornerOverlay.Height = h;
            _frostCornerOverlay.InvalidateVisual();
        }
        if (_snowBurstOverlay != null)
        {
            _snowBurstOverlay.Width = w;
            _snowBurstOverlay.Height = h;
        }
    }

    private void StopAppSnowRendering()
    {
        _appSnowTimer?.Stop();
        _appSnowTimer = null;
    }

    private void OnAppSnowTick(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized || AppSnowLayer == null ||
            AppSnowLayer.ActualWidth <= 0 || AppSnowLayer.ActualHeight <= 0) return;

        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double dt = Math.Min(0.05, (now - _appSnowLastTs) / (double)System.Diagnostics.Stopwatch.Frequency);
        _appSnowLastTs = now;
        if (dt <= 0) return;

        double w = AppSnowLayer.ActualWidth;
        double h = AppSnowLayer.ActualHeight;
        double invW = 1.0 / w;

        _appSnowWindTime += dt;
        double wind = Math.Sin(_appSnowWindTime * 0.33) * 14.0 + Math.Sin(_appSnowWindTime * 0.87 + 1.4) * 6.5;

        for (int i = 0; i < _appSnow.Count; i++)
        {
            var f = _appSnow[i];
            f.Y += f.SpeedY * dt;
            f.DriftPhase += dt * f.DriftFreq;
            f.XRatio += wind * f.WindFactor * dt * invW;
            if (f.XRatio > 1.04) f.XRatio -= 1.08;
            else if (f.XRatio < -0.04) f.XRatio += 1.08;

            if (f.Y > h + 16.0)
            {
                f.Y = -16.0;
                f.XRatio = SnowHash01(++_appSnowRespawnSeed + i * 13);
            }

            f.Tx.X = f.XRatio * w + Math.Sin(f.DriftPhase) * f.DriftAmp;
            f.Tx.Y = f.Y;
            if (f.Rot != null)
                f.Rot.Angle = (f.Rot.Angle + f.SpinSpeed * dt) % 360.0;

            _appSnow[i] = f;
        }

        _snowBurstOverlay?.Step(dt, wind);
    }

    private void OnWindowMouseDownSnowBurst(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (!ActiveTheme.IsNewYear || _easterPlaying || _snowBurstOverlay == null || AppSnowLayer == null || AppSnowLayer.Visibility != Visibility.Visible) return;

        Point origin = e.GetPosition(AppSnowLayer);
        if (origin.X < 0 || origin.Y < 0 || origin.X > AppSnowLayer.ActualWidth || origin.Y > AppSnowLayer.ActualHeight) return;

        _snowBurstOverlay.Spawn(origin.X, origin.Y, ++_appSnowBurstSeed);
    }

    private sealed class FrostCornerOverlay : FrameworkElement
    {
        private double _cachedW;
        private double _cachedH;
        private StreamGeometry? _leftGeom;
        private StreamGeometry? _rightGeom;

        public FrostCornerOverlay()
        {
            IsHitTestVisible = false;
            CacheMode = new BitmapCache();
        }

        private static StreamGeometry BuildCornerFrost(double originX, double dirX, double fw, double fh)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                AddTendril(ctx, originX, 0, originX + dirX * fw * 0.50, fh * 0.16, originX + dirX * fw * 0.22, fh * 0.04);
                AddTendril(ctx, originX + dirX * fw * 0.18, fh * 0.06, originX + dirX * fw * 0.29, fh * 0.22, originX + dirX * fw * 0.21, fh * 0.15);
                AddTendril(ctx, originX, 0, originX + dirX * fw * 0.24, fh * 0.42, originX + dirX * fw * 0.08, fh * 0.22);
                AddTendril(ctx, originX + dirX * fw * 0.09, fh * 0.20, originX + dirX * fw * 0.21, fh * 0.31, originX + dirX * fw * 0.14, fh * 0.27);
                AddTendril(ctx, originX, fh * 0.12, originX + dirX * fw * 0.12, fh * 0.52, originX + dirX * fw * 0.03, fh * 0.34);
            }
            g.Freeze();
            return g;
        }

        private static void AddTendril(StreamGeometryContext ctx, double x0, double y0, double x1, double y1, double cx, double cy)
        {
            ctx.BeginFigure(new Point(x0, y0), false, false);
            ctx.QuadraticBezierTo(new Point(cx, cy), new Point(x1, y1), true, false);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = RenderSize.Width;
            double h = RenderSize.Height;
            if (w <= 0 || h <= 0) return;

            double fw = Math.Min(340.0, w * 0.40);
            double fh = Math.Min(195.0, h * 0.32);
            if (_leftGeom == null || Math.Abs(_cachedW - w) > 1.0 || Math.Abs(_cachedH - h) > 1.0)
            {
                _cachedW = w;
                _cachedH = h;
                _leftGeom = BuildCornerFrost(0, 1, fw, fh);
                _rightGeom = BuildCornerFrost(w, -1, fw, fh);
            }

            dc.DrawRectangle(FrostCornerLeftBrush, null, new Rect(0, 0, fw, fh));
            dc.DrawRectangle(FrostCornerRightBrush, null, new Rect(w - fw, 0, fw, fh));
            if (_leftGeom != null) dc.DrawGeometry(null, FrostRimePen, _leftGeom);
            if (_rightGeom != null) dc.DrawGeometry(null, FrostRimePen, _rightGeom);
        }
    }

    private sealed class SnowBurstOverlay : FrameworkElement
    {
        private struct Particle
        {
            public bool Active;
            public byte Kind; // 0 = dust, 1 = fluffy glow, 2 = mini crystal
            public double X, Y, Vx, Vy, Size, Age, Life, Phase, Angle, Spin;
        }

        private readonly Particle[] _pool = new Particle[48];
        private int _cursor;
        private bool _hasActive;

        public SnowBurstOverlay()
        {
            IsHitTestVisible = false;
        }

        public void Spawn(double x, double y, int seed)
        {
            _hasActive = true;
            const int count = 10;
            double baseAngle = (seed * 0.73) % (Math.PI * 2.0);
            for (int i = 0; i < count; i++)
            {
                uint h = (uint)(seed * 73856093 ^ i * 19349663 ^ 0x9E3779B9);
                h ^= h >> 13;
                h *= 1274126177u;
                double r1 = (h & 0xFFFF) / 65535.0;
                double r2 = ((h >> 16) & 0xFFFF) / 65535.0;

                double angle = baseAngle + (i * (Math.PI * 2.0 / count)) + (r1 - 0.5) * 0.46;
                double speed = 22.0 + r2 * 40.0;
                double spawnRadius = 1.5 + r1 * 4.0;
                byte kind = (byte)(i % 4 == 0 ? 2 : (i % 3 == 0 ? 1 : 0));

                _pool[_cursor] = new Particle
                {
                    Active = true,
                    Kind = kind,
                    X = x + Math.Cos(angle) * spawnRadius,
                    Y = y + Math.Sin(angle) * spawnRadius,
                    Vx = Math.Cos(angle) * speed,
                    Vy = Math.Sin(angle) * speed - (15.0 + r1 * 18.0),
                    Size = kind == 2 ? (3.0 + r2 * 1.2) : (kind == 1 ? (2.0 + r2 * 0.9) : (1.1 + r2 * 0.7)),
                    Age = 0,
                    Life = (kind == 2 ? 0.62 : 0.48) + r1 * 0.30,
                    Phase = r2 * Math.PI * 2.0,
                    Angle = r1 * Math.PI * 2.0,
                    Spin = (i % 2 == 0 ? 1.0 : -1.0) * (1.2 + r2 * 1.4)
                };
                _cursor = (_cursor + 1) % _pool.Length;
            }
            InvalidateVisual();
        }

        public void Step(double dt, double wind)
        {
            if (!_hasActive) return;
            bool any = false;
            double drag = Math.Max(0.0, 1.0 - 2.6 * dt);
            for (int i = 0; i < _pool.Length; i++)
            {
                ref var p = ref _pool[i];
                if (!p.Active) continue;
                p.Age += dt;
                if (p.Age >= p.Life)
                {
                    p.Active = false;
                    continue;
                }
                any = true;
                p.Vx *= drag;
                p.Vy = Math.Min(72.0, p.Vy + (p.Kind == 2 ? 78.0 : 102.0) * dt);
                p.X += (p.Vx + wind * 0.25 + Math.Sin(p.Age * 7.2 + p.Phase) * 11.0) * dt;
                p.Y += p.Vy * dt;
                if (p.Kind == 2) p.Angle += p.Spin * dt;
            }
            _hasActive = any;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (!_hasActive) return;
            for (int i = 0; i < _pool.Length; i++)
            {
                ref readonly var p = ref _pool[i];
                if (!p.Active) continue;
                double progress = p.Age / p.Life;
                double fade = 1.0 - progress * progress;
                int level = Math.Clamp((int)(fade * 7.99), 0, 7);
                double r = p.Size * (1.0 - progress * 0.28);
                var pt = new Point(p.X, p.Y);

                if (p.Kind == 2)
                {
                    dc.DrawEllipse(SnowGlowBrushes[Math.Max(0, level - 2)], null, pt, r * 1.55, r * 1.55);
                    DrawCrystal(dc, SnowCrystalPens[level], pt, r, p.Angle, withBranches: false);
                }
                else
                {
                    if (p.Kind == 1)
                        dc.DrawEllipse(SnowGlowBrushes[level], null, pt, r * 1.9, r * 1.9);
                    dc.DrawEllipse(SnowFadeBrushes[level], null, pt, r, r);
                }
            }
        }
    }

    private void OnButtonLoadedSnowCap(object sender, RoutedEventArgs e)
    {
        if (!ActiveTheme.IsNewYear || sender is not Button btn || !btn.IsVisible) return;
        if (!btn.IsDescendantOf(this)) return;
        if (btn.Content is not string txt || txt is not ("Установить" or "Удалить" or "Начать настройку")) return;

        var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(btn);
        if (layer == null) return;
        var existing = layer.GetAdorners(btn);
        if (existing != null && existing.OfType<SnowCapAdorner>().Any()) return;
        layer.Add(new SnowCapAdorner(btn));
    }

    private sealed class SnowCapAdorner : System.Windows.Documents.Adorner
    {
        private static readonly Brush SnowBrush = CreateSnowBrush();
        private double _cachedW;
        private StreamGeometry? _cachedGeom;

        private static Brush CreateSnowBrush()
        {
            var b = new LinearGradientBrush(
                Color.FromArgb(238, 248, 252, 255),
                Color.FromArgb(215, 200, 232, 250),
                new Point(0, 0),
                new Point(0, 1));
            b.Freeze();
            return b;
        }

        public SnowCapAdorner(UIElement adornedElement) : base(adornedElement)
        {
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = AdornedElement.RenderSize.Width;
            if (w < 36) return;

            if (_cachedGeom == null || Math.Abs(_cachedW - w) > 0.5)
            {
                _cachedW = w;
                var geom = new StreamGeometry();
                using (var ctx = geom.Open())
                {
                    ctx.BeginFigure(new Point(3, 1.5), true, true);
                    ctx.QuadraticBezierTo(new Point(6, 0), new Point(12, 0), true, false);
                    ctx.LineTo(new Point(w - 12, 0), true, false);
                    ctx.QuadraticBezierTo(new Point(w - 6, 0), new Point(w - 3, 1.5), true, false);
                    ctx.BezierTo(
                        new Point(w * 0.72, 3.8),
                        new Point(w * 0.42, 1.8),
                        new Point(w * 0.22, 3.2),
                        true, false);
                    ctx.QuadraticBezierTo(new Point(w * 0.1, 3.6), new Point(3, 1.5), true, false);
                }
                geom.Freeze();
                _cachedGeom = geom;
            }
            dc.DrawGeometry(SnowBrush, null, _cachedGeom);
        }
    }

    private bool _easterPlaying;
    private int _easterLogoClicks;
    private long _easterLastClickTs;

    private bool OnNewYearLogoClick()
    {
        if (_easterPlaying) return true;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_easterLastClickTs != 0 && (now - _easterLastClickTs) / (double)System.Diagnostics.Stopwatch.Frequency > 3.0)
            _easterLogoClicks = 0;

        _easterLastClickTs = now;
        _easterLogoClicks++;
        if (_easterLogoClicks < 5)
        {
            if (_easterLogoClicks >= 3)
                SetStatus($"Ещё {5 - _easterLogoClicks}…");
            return false;
        }

        _easterLogoClicks = 0;
        TriggerNewYearSnowballEasterEgg();
        return true;
    }

    private void TriggerNewYearSnowballEasterEgg()
    {
        if (_easterPlaying || Content is not Grid rootGrid) return;
        var sheet = LoadLogo("easter-snowball.png");
        if (sheet == null) return;

        _easterPlaying = true;
        const int frameCount = 27;
        const int frameSize = 128;

        var overlay = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(95, 6, 12, 20)),
            IsHitTestVisible = true,
            Opacity = 0
        };
        Grid.SetRow(overlay, 0);
        Grid.SetRowSpan(overlay, Math.Max(1, rootGrid.RowDefinitions.Count));
        Panel.SetZIndex(overlay, 9999);

        var scaleTx = new ScaleTransform(0.75, 0.75);
        var img = new Image
        {
            Width = 220,
            Height = 220,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = scaleTx,
            Source = new CroppedBitmap(sheet, new Int32Rect(0, 0, frameSize, frameSize))
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
        overlay.Children.Add(img);
        rootGrid.Children.Add(overlay);

        var easeOut = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        overlay.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        scaleTx.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(0.75, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = easeOut });
        scaleTx.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0.75, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = easeOut });

        int frame = 0;
        double baseLeft = Left;
        var prevRootTransform = rootGrid.RenderTransform;
        var shakeTx = new TranslateTransform(0, 0);
        if (prevRootTransform == null || prevRootTransform == Transform.Identity)
        {
            rootGrid.RenderTransform = shakeTx;
        }
        else
        {
            var group = new TransformGroup();
            group.Children.Add(prevRootTransform);
            group.Children.Add(shakeTx);
            rootGrid.RenderTransform = group;
        }

        void SetShake(double dx, double dy)
        {
            shakeTx.X = dx;
            shakeTx.Y = dy;
            if (WindowState == WindowState.Normal)
                Left = baseLeft + dx * 0.6;
        }

        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(68)
        };
        timer.Tick += (_, _) =>
        {
            frame++;
            if (frame < frameCount)
            {
                img.Source = new CroppedBitmap(sheet, new Int32Rect(frame * frameSize, 0, frameSize, frameSize));
                // Заметная затухающая встряска экрана при попадании снежка (работает и в развёрнутом окне)
                switch (frame)
                {
                    case 18: SetShake(-14, 7); break;
                    case 19: SetShake(14, -7); break;
                    case 20: SetShake(-10, -5); break;
                    case 21: SetShake(10, 5); break;
                    case 22: SetShake(-5, 2); break;
                    case 23: SetShake(0, 0); break;
                }
                return;
            }

            timer.Stop();
            SetShake(0, 0);
            rootGrid.RenderTransform = prevRootTransform;
            App.ForceExit = true;
            Application.Current.Shutdown();
        };
        Closed += (_, _) => timer.Stop();
        timer.Start();
    }

    private void SetLogos()
    {
        bool custom = CustomLogo;
        var logo = custom ? CurrentLogo() : LoadLogo("logo.png");
        if (logo == null) return;
        SideLogo.Source = logo;
        if (custom) Icon = logo; else Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico"));
    }

    /// <summary>Сменить значок сразу, без перезапуска: меню, «Настройки», панель задач и трей.</summary>
    private void ChooseIcon(string id)
    {
        if (LogoId == id) { SetStatus("Этот значок уже выбран"); return; }
        _settings.Logo = id; _settings.Save();
        try { SetLogos(); } catch (Exception ex) { Log.Skip("Значок: " + ex.Message); }
        try { if (_tray != null) { var (icon, owns) = LoadTrayIcon(); _tray.SetIcon(icon, owns); } } catch (Exception ex) { Log.Skip("Значок трея: " + ex.Message); }
        BuildIconChoice();
        SetStatus($"Значок: {Icons.First(i => i.Id == id).Name.ToLowerInvariant()}");
    }

    /// <summary>Компактный бейдж выбранного варианта («✓ Выбрана» / «✓ Выбран»).</summary>
    private Border SelectedBadge(string label)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock
        {
            Text = "\uE73E",
            FontFamily = (FontFamily)FindResource("Icons"),
            Foreground = B("Accent"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 4, 0)
        });
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Accent"),
            VerticalAlignment = VerticalAlignment.Center
        });
        return new Border
        {
            Background = B("AccentSoft"),
            BorderBrush = B("Accent"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
            Child = row
        };
    }

    /// <summary>Плитки выбора значка под темами с мини-заголовком окна.</summary>
    private void BuildIconChoice()
    {
        LookIcons.Children.Clear();
        string chosen = LogoId;
        foreach (var (id, name, hint, file) in Icons)
        {
            var src = LoadLogo(file);
            if (src != null && !ActiveTheme.IsBase && id != "tangerine") src = ActiveTheme.Logo(src);

            // Миниатюрная полоска заголовка окна: [значок] Merno  ─ □ ×
            var bar = new Border
            {
                Height = 46,
                CornerRadius = new CornerRadius(6),
                Background = B("Side"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 0, 10, 0),
                SnapsToDevicePixels = true
            };
            var barDock = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var winBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.45 };
            foreach (var g in new[] { "\uE921", "\uE922", "\uE8BB" })
                winBtns.Children.Add(new TextBlock
                {
                    Text = g,
                    FontFamily = (FontFamily)FindResource("Icons"),
                    FontSize = 8.5,
                    Foreground = B("Sub"),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            DockPanel.SetDock(winBtns, Dock.Right);
            barDock.Children.Add(winBtns);

            var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var img = new Image { Source = src, Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            brand.Children.Add(img);
            brand.Children.Add(new TextBlock
            {
                Text = "Merno",
                FontFamily = (FontFamily)FindResource("Display"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                Margin = new Thickness(9, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            barDock.Children.Add(brand);
            bar.Child = barDock;

            var sp = new StackPanel();
            sp.Children.Add(bar);

            var title = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            if (id == chosen)
            {
                var badge = SelectedBadge("Выбран");
                DockPanel.SetDock(badge, Dock.Right);
                title.Children.Add(badge);
            }
            title.Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(title);
            sp.Children.Add(new TextBlock { Text = hint, Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 3, 0, 0) });

            var tile = new Button
            {
                Style = (Style)FindResource("QuickTile"),
                Content = sp,
                Width = 228,
                Margin = new Thickness(0, 0, 14, 12),
                Padding = new Thickness(12),
                VerticalContentAlignment = VerticalAlignment.Top,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            if (id == chosen) tile.BorderBrush = B("Accent");
            var cid = id;
            tile.Click += (_, _) => ChooseIcon(cid);
            LookIcons.Children.Add(tile);
        }
    }

    /// <summary>Значок в трее в цветах темы (IntPtr.Zero — тема базовая, берём обычный app.ico).</summary>
    private IntPtr ThemedTrayIcon()
    {
        if (!CustomLogo) return IntPtr.Zero;
        try
        {
            var src = CurrentLogo();
            if (src == null) return IntPtr.Zero;
            return TrayIcon.CreateIconFromBitmap(src, TrayIcon.SmallIconWidth, TrayIcon.SmallIconHeight);
        }
        catch (Exception ex) { Log.Skip("Значок трея в цветах темы: " + ex.Message); return IntPtr.Zero; }
    }

    private void BuildLook()
    {
        LookList.Children.Clear();
        var chosen = _settings?.Theme ?? ActiveTheme.Id;
        var classicLogo = LoadLogo(LogoId == "pixel" ? "logo-pixel.png" : "logo.png");
        var tangerineLogo = LoadLogo("logo-tangerine.png");
        foreach (var t in Theme.All)
        {
            SolidColorBrush P(string hex)
            {
                var c = (Color)ColorConverter.ConvertFromString(hex);
                var b = new SolidColorBrush(t.Map(c));
                b.Freeze();
                return b;
            }

            var cBg = P("#14191B");
            var cSide = P("#0F1314");
            var cPanel = P("#1A2124");
            var cLine = P("#2B3538");
            var cText = P("#E7EDEB");
            var cSub = P("#A8B5B2");
            var cAccent = P("#5CB8A7");
            var cOk = P("#7DC48E");

            // Миниатюра реального интерфейса Merno: верхняя навигация с подчёркиванием + рабочее полотно и правый инспектор
            var mock = new Border
            {
                Height = 114,
                CornerRadius = new CornerRadius(7),
                Background = cBg,
                ClipToBounds = true,
                BorderBrush = cLine,
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true
            };
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Верхняя полоска навигации
            var topBar = new Border
            {
                Background = cSide,
                BorderBrush = cLine,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 0, 8, 0),
                SnapsToDevicePixels = true
            };
            var topDock = new DockPanel();
            var searchPill = new Border
            {
                Width = 28,
                Height = 12,
                CornerRadius = new CornerRadius(3),
                Background = cPanel,
                BorderBrush = cLine,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(3, 0, 0, 0)
            };
            searchPill.Child = new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Background = cSub, Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(searchPill, Dock.Right);
            topDock.Children.Add(searchPill);

            var topLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Stretch };
            var logo = new Image { Source = t.IsNewYear ? tangerineLogo : t.Logo(classicLogo), Width = 11, Height = 11, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
            topLeft.Children.Add(logo);
            topLeft.Children.Add(new Border { Width = 18, Height = 3.5, CornerRadius = new CornerRadius(1.5), Background = cText, Margin = new Thickness(5, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center });

            // Активная вкладка с 2px акцентным подчёркиванием
            var activeTab = new Grid { Width = 28, VerticalAlignment = VerticalAlignment.Stretch };
            activeTab.Children.Add(new Border { Width = 22, Height = 3, CornerRadius = new CornerRadius(1.5), Background = cText, VerticalAlignment = VerticalAlignment.Center });
            activeTab.Children.Add(new Border { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(1), Background = cAccent });
            topLeft.Children.Add(activeTab);
            topLeft.Children.Add(new Border { Width = 20, Height = 3, CornerRadius = new CornerRadius(1.5), Background = cSub, Opacity = 0.5, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            topLeft.Children.Add(new Border { Width = 24, Height = 3, CornerRadius = new CornerRadius(1.5), Background = cSub, Opacity = 0.5, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            topDock.Children.Add(topLeft);
            topBar.Child = topDock;
            Grid.SetRow(topBar, 0);
            root.Children.Add(topBar);

            // Разделённое тело: левое полотно + правый инспектор
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });

            var canvas = new StackPanel { Margin = new Thickness(9, 8, 9, 8) };
            canvas.Children.Add(new Border { Height = 5.5, Width = 54, CornerRadius = new CornerRadius(2.5), Background = cText, HorizontalAlignment = HorizontalAlignment.Left });
            canvas.Children.Add(new Border { Height = 3, Width = 84, CornerRadius = new CornerRadius(1.5), Background = cSub, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8) });

            // Единая панель с двумя строками через 1px линию
            var table = new Border { Background = cPanel, BorderBrush = cLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), SnapsToDevicePixels = true };
            var rows = new StackPanel();

            var row1 = new Border { BorderBrush = cLine, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 5, 6, 5), SnapsToDevicePixels = true };
            var r1Dock = new DockPanel();
            var r1Dot = new Border { Width = 4.5, Height = 4.5, CornerRadius = new CornerRadius(2.25), Background = cAccent, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(r1Dot, Dock.Left);
            var r1Btn = new Border { Width = 18, Height = 6, CornerRadius = new CornerRadius(2), Background = cAccent, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(r1Btn, Dock.Right);
            r1Dock.Children.Add(r1Dot);
            r1Dock.Children.Add(r1Btn);
            r1Dock.Children.Add(new Border { Height = 3.5, Width = 46, CornerRadius = new CornerRadius(1.5), Background = cText, Opacity = 0.9, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
            row1.Child = r1Dock;
            rows.Children.Add(row1);

            var row2 = new Border { Padding = new Thickness(6, 5, 6, 5) };
            var r2Dock = new DockPanel();
            var r2Dot = new Border { Width = 4.5, Height = 4.5, CornerRadius = new CornerRadius(2.25), Background = cOk, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(r2Dot, Dock.Left);
            var r2Val = new Border { Width = 14, Height = 3.5, CornerRadius = new CornerRadius(1.5), Background = cOk, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(r2Val, Dock.Right);
            r2Dock.Children.Add(r2Dot);
            r2Dock.Children.Add(r2Val);
            r2Dock.Children.Add(new Border { Height = 3.5, Width = 54, CornerRadius = new CornerRadius(1.5), Background = cText, Opacity = 0.85, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
            row2.Child = r2Dock;
            rows.Children.Add(row2);

            table.Child = rows;
            canvas.Children.Add(table);
            body.Children.Add(canvas);

            // Правый инспектор с двумя мини-шкалами
            var rail = new Border
            {
                Background = cSide,
                BorderBrush = cLine,
                BorderThickness = new Thickness(1, 0, 0, 0),
                Padding = new Thickness(7, 8, 7, 8),
                SnapsToDevicePixels = true
            };
            var railStack = new StackPanel();
            railStack.Children.Add(new Border { Height = 2.5, Width = 28, CornerRadius = new CornerRadius(1), Background = cSub, Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) });

            void AddMiniBar(double labelW, double fillW, Brush fillBrush, double topMargin)
            {
                railStack.Children.Add(new Border { Height = 3, Width = labelW, CornerRadius = new CornerRadius(1.5), Background = cText, Opacity = 0.85, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, topMargin, 0, 3) });
                var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = cLine };
                track.Child = new Border { Width = fillW, Height = 4, CornerRadius = new CornerRadius(2), Background = fillBrush, HorizontalAlignment = HorizontalAlignment.Left };
                railStack.Children.Add(track);
            }
            AddMiniBar(36, 40, cAccent, 0);
            AddMiniBar(30, 28, cOk, 6);
            railStack.Children.Add(new Border { Height = 1, Background = cLine, Margin = new Thickness(0, 7, 0, 6), SnapsToDevicePixels = true });
            railStack.Children.Add(new Border { Height = 11, CornerRadius = new CornerRadius(3), Background = cPanel, BorderBrush = cLine, BorderThickness = new Thickness(1) });
            rail.Child = railStack;
            Grid.SetColumn(rail, 1);
            body.Children.Add(rail);

            Grid.SetRow(body, 1);
            root.Children.Add(body);
            mock.Child = root;

            var sp = new StackPanel();
            sp.Children.Add(mock);

            var title = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            if (t.Id == chosen)
            {
                var badge = SelectedBadge("Выбрана");
                DockPanel.SetDock(badge, Dock.Right);
                title.Children.Add(badge);
            }
            title.Children.Add(new TextBlock { Text = t.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(title);
            sp.Children.Add(new TextBlock { Text = Typo.Nbsp(t.Hint), Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0), MinHeight = 32, TextWrapping = TextWrapping.Wrap });

            // 4 аккуратных цветовых образца палитры: Bg, Panel, Accent, Ok
            var swatches = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            foreach (var (brush, tip) in new (Brush, string)[] { (cBg, "Фон"), (cPanel, "Панели"), (cAccent, "Акцент"), (cOk, "Статус") })
                swatches.Children.Add(new Border
                {
                    Width = 12,
                    Height = 12,
                    CornerRadius = new CornerRadius(6),
                    Background = brush,
                    BorderBrush = cLine,
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 6, 0),
                    ToolTip = tip
                });
            sp.Children.Add(swatches);

            var tile = new Button
            {
                Style = (Style)FindResource("QuickTile"),
                Content = sp,
                Width = 252,
                Margin = new Thickness(0, 0, 14, 14),
                Padding = new Thickness(12),
                VerticalContentAlignment = VerticalAlignment.Top,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            if (t.Id == chosen) tile.BorderBrush = B("Accent");
            var id = t.Id;
            tile.Click += (_, _) => ChooseTheme(id);
            LookList.Children.Add(tile);
        }
        LookRestart.Visibility = chosen != ActiveTheme.Id ? Visibility.Visible : Visibility.Collapsed;
        BuildIconChoice();
    }

    private void ChooseTheme(string id)
    {
        if (id == ActiveTheme.Id) { SetStatus("Это текущая тема"); return; }
        if (_busy || _externalJobActive) { EnqueueOrRun($"Смена темы: {Theme.Get(id).Name}", () => { ChooseTheme(id); return Task.CompletedTask; }, "look:theme"); return; }
        // смена темы пересоздаёт окно: новое не знало бы о фоновой установке и не показало бы её ход
        if (BlockedByWinInstall("Смените тему")) return;
        _settings.Theme = id;
        if (id == "newyear") _settings.Logo = "tangerine";
        else if (_settings.Logo == "tangerine") _settings.Logo = "smooth";
        _settings.Save();
        if (!ApplyThemeLive(id))
        {
            // не вышло на ходу — остаётся старый способ: перезапуск
            BuildLook();
            SetStatus($"Тема «{Theme.Get(id).Name}» включится после перезапуска");
        }
    }

    /// <summary>Открыть «Настройки → Внешний вид» сразу после загрузки (новое окно после смены темы).</summary>
    internal bool OpenLookOnStart;
    /// <summary>Окно закрывается из-за смены темы — не спрашивать про трей и не завершать программу.</summary>
    private bool _themeSwap;

    /// <summary>Смена темы без перезапуска: подменяем палитру и пересоздаём окно в том же процессе.
    /// Все цвета в разметке подставляются один раз при создании окна, поэтому старое окно перекрасить нельзя — только создать новое.</summary>
    private bool ApplyThemeLive(string id)
    {
        if (ShotDir != null) return false;
        if (!Theme.Apply(Application.Current, id, live: true)) return false;
        try
        {
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            var w = new MainWindow { OpenLookOnStart = true, WindowStartupLocation = WindowStartupLocation.Manual };
            if (!bounds.IsEmpty && bounds.Width > 100) { w.Left = bounds.Left; w.Top = bounds.Top; w.Width = bounds.Width; w.Height = bounds.Height; }
            w.WindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            Application.Current.MainWindow = w;   // ShutdownMode=OnMainWindowClose: закрытие старого окна не завершит программу
            w.Show();
            Log.Write($"Тема оформления: «{Theme.Get(id).Name}» (без перезапуска)");
            _themeSwap = true;
            Close();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Смена темы на ходу: " + ex.Message);
            Application.Current.MainWindow = this;
            return false;
        }
    }

    /// <summary>Перезапуск Merno: новая копия дождётся, пока закроется эта (Program.cs, --restart &lt;pid&gt;).</summary>
    private void RestartMerno()
    {
        if (HasPendingOrActiveTasks) { SetStatus("Сначала дождитесь завершения текущих и отложенных задач"); return; }
        if (BlockedByWinInstall("Перезапустите Merno")) return;
        try
        {
            string? exe = Elevation.TryGetTrustedLauncher();
            if (exe == null)
            {
                if (App.IsAdmin)
                {
                    SetStatus("Перезапуск от администратора доступен только для установленного Merno. Закройте и откройте Merno сами.");
                    return;
                }
                exe = Environment.ProcessPath;
            }
            if (string.IsNullOrEmpty(exe)) { SetStatus("Не удалось определить путь Merno."); return; }
            var psi = new System.Diagnostics.ProcessStartInfo(exe, $"--restart {Environment.ProcessId}") { UseShellExecute = true };
            if (App.IsAdmin) psi.Verb = "runas";
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex) { Log.Warn("Перезапуск: " + ex.Message); SetStatus("Не удалось перезапустить. Закройте и откройте Merno сами."); return; }
        App.ForceExit = true;
        Application.Current.Shutdown();
    }
}
