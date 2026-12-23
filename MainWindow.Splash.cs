// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Merno.Core;

namespace Merno;

/// <summary>
/// Live Moon-on-Water startup splash screen: uses the theme-recolored artwork (Assets/splash-moon.png)
/// with code-driven water ripples, breathing crescent moon glow, twinkling stars, a 500 ms minimum floor,
/// and an X-style expanding center-reveal exit. Automatically skipped in --shot mode.
/// </summary>
public partial class MainWindow
{
    private const int SplashSceneW = 1024;
    private const int SplashSceneH = 576;
    private const double SplashMoonCenterX = 511.5;
    private const double SplashMoonCenterY = 167.0;
    private const int SplashWaterTop = 438;
    private const int SplashWaterW = 512;
    private const int SplashWaterH = 69; // covers y = 438..576 at crisp 2x pixel scale
    private const double MinSplashDurationMs = 500.0;
    private const double SplashExitDurationMs = 400.0;
    private const int SplashWaterTickMs = 90; // ~11.1 FPS

    // Real star coordinates from Assets/splash-moon.png dark sky + twinkle timing
    private static readonly (double X, double Y, double Size, double PeriodSec, double DelayMs)[] SplashStarSpecs =
    {
        (896, 33, 3.6, 2.3, 120),
        (319, 88, 4.0, 1.9, 450),
        (750, 90, 4.2, 2.6, 50),
        (122, 127, 4.0, 2.1, 700),
        (289, 158, 3.4, 1.7, 300),
        (148, 186, 3.2, 2.5, 900),
        (800, 197, 3.6, 2.0, 560),
        (922, 220, 3.4, 2.4, 240),
    };

    private Grid? _splashRoot;
    private Grid? _splashSceneHost;
    private ScaleTransform? _splashSceneScale;
    private TranslateTransform? _splashSceneTranslate;
    private ScaleTransform? _splashRootScale;
    private EllipseGeometry? _splashExitHole;
    private Image? _splashWaterImg;
    private WriteableBitmap? _splashWaterBitmap;
    private byte[]? _splashWaterPixels;
    private byte[]? _splashFrozenBasePixels;
    private DispatcherTimer? _splashWaterTimer;
    private DispatcherTimer? _splashDelayTimer;
    private EventHandler? _splashSantaRenderHandler;
    private Canvas? _splashSantaRoot;
    private TranslateTransform? _splashSantaTx;
    private RotateTransform? _splashSantaRot;
    private ScaleTransform? _splashSantaScale;
    private RotateTransform? _splashSantaBodyRot;
    private RotateTransform? _splashSantaArmRot;
    private RotateTransform? _splashSantaHatRot;
    private readonly List<(Canvas Deer, RotateTransform BodyRot, RotateTransform FrontL, RotateTransform FrontR, RotateTransform BackL, RotateTransform BackR, double BaseY, double PhaseOffset)> _splashReindeer = new();
    private readonly List<(Ellipse Dot, double Age, double Life, double Vx, double Vy)> _splashSparkles = new();
    private long _splashSantaStartTs;
    private long _splashSantaLastTs;
    private Ellipse? _splashMoonGlow;
    private ScaleTransform? _splashMoonGlowScale;
    private Ellipse? _splashMoonCoreGlow;
    private List<Ellipse>? _splashStars;
    private StackPanel? _splashTitleRow;
    private TextBlock? _splashStatus;
    private TranslateTransform? _splashStatusTx;

    private Color _splashReflColor;
    private Color _splashAccentColor;
    private Color _splashRippleColor;
    private Color _splashRippleHiColor;
    private int _splashWaterPhase;
    private long _splashShownTimestamp;
    private bool _splashDismissRequested;
    private bool _splashExitStarted;
    private bool _splashClosedHooked;

    private bool IsNewYearSplash => ActiveTheme.IsNewYear;

    private void ShowStartupSplash()
    {
        if (ShotDir != null || _splashRoot != null || Content is not Grid rootGrid) return;

        _splashDismissRequested = false;
        _splashExitStarted = false;
        _splashWaterPhase = 0;
        _splashShownTimestamp = Stopwatch.GetTimestamp();

        if (!_splashClosedHooked)
        {
            _splashClosedHooked = true;
            Closed += (_, _) => CleanupSplash();
        }

        // Cache theme-mapped colors for water ripples, moon glow, and stars
        _splashAccentColor = GetThemeColor("AccentColor", "#5CB8A7");
        _splashReflColor = SplashPal("#D6ECE7");
        _splashRippleColor = SplashPal("#3E5654");
        _splashRippleHiColor = SplashPal("#5E7F7C");
        Color starColor = SplashPal("#E4F3EF");
        Color moonCoreColor = SplashMix(_splashAccentColor, Colors.White, 0.55);

        // 1024x576 scene host scaled uniformly from center so moon & water align at any window size
        _splashSceneScale = new ScaleTransform(1, 1);
        _splashSceneTranslate = new TranslateTransform(0, 0);
        var sceneTransforms = new TransformGroup();
        sceneTransforms.Children.Add(_splashSceneScale);
        sceneTransforms.Children.Add(_splashSceneTranslate);

        _splashSceneHost = new Grid
        {
            Width = SplashSceneW,
            Height = SplashSceneH,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = sceneTransforms,
            IsHitTestVisible = false
        };

        var artwork = LoadThemeSplashArtwork();
        if (artwork != null)
        {
            var bgImage = new Image
            {
                Source = artwork,
                Width = SplashSceneW,
                Height = SplashSceneH,
                Stretch = Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(bgImage, BitmapScalingMode.HighQuality);
            _splashSceneHost.Children.Add(bgImage);
        }

        // Animated overlay canvas in exact 1024x576 scene coordinates
        var fxCanvas = new Canvas
        {
            Width = SplashSceneW,
            Height = SplashSceneH,
            IsHitTestVisible = false
        };

        // 1) Shimmering horizontal water ripples (or frozen ice in New Year mode) over the bottom ~24% band
        _splashWaterPixels = new byte[SplashWaterW * SplashWaterH * 4];
        _splashWaterBitmap = new WriteableBitmap(SplashWaterW, SplashWaterH, 96, 96, PixelFormats.Pbgra32, null);
        RenderSplashWaterFrame();
        _splashWaterImg = new Image
        {
            Source = _splashWaterBitmap,
            Width = SplashSceneW,
            Height = SplashSceneH - SplashWaterTop,
            Stretch = Stretch.Fill
        };
        RenderOptions.SetBitmapScalingMode(_splashWaterImg, BitmapScalingMode.NearestNeighbor);
        Canvas.SetLeft(_splashWaterImg, 0);
        Canvas.SetTop(_splashWaterImg, SplashWaterTop);
        fxCanvas.Children.Add(_splashWaterImg);

        if (IsNewYearSplash)
        {
            AddSplashSantaSleigh(fxCanvas);
            AddSplashSnow(fxCanvas);
        }

        // 2) Gentle breathing glow centered on the crescent moon
        _splashMoonGlowScale = new ScaleTransform(1, 1);
        var outerGlowBrush = new RadialGradientBrush
        {
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(72, _splashAccentColor.R, _splashAccentColor.G, _splashAccentColor.B), 0.0),
                new(Color.FromArgb(26, _splashAccentColor.R, _splashAccentColor.G, _splashAccentColor.B), 0.48),
                new(Color.FromArgb(0, _splashAccentColor.R, _splashAccentColor.G, _splashAccentColor.B), 1.0)
            }
        };
        outerGlowBrush.Freeze();

        const double outerGlowSize = 264;
        _splashMoonGlow = new Ellipse
        {
            Width = outerGlowSize,
            Height = outerGlowSize,
            Fill = outerGlowBrush,
            Opacity = 0.45,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _splashMoonGlowScale
        };
        Canvas.SetLeft(_splashMoonGlow, SplashMoonCenterX - outerGlowSize / 2);
        Canvas.SetTop(_splashMoonGlow, SplashMoonCenterY - outerGlowSize / 2);
        fxCanvas.Children.Add(_splashMoonGlow);

        var innerGlowBrush = new RadialGradientBrush
        {
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(56, moonCoreColor.R, moonCoreColor.G, moonCoreColor.B), 0.0),
                new(Color.FromArgb(0, moonCoreColor.R, moonCoreColor.G, moonCoreColor.B), 1.0)
            }
        };
        innerGlowBrush.Freeze();

        const double innerGlowSize = 112;
        _splashMoonCoreGlow = new Ellipse
        {
            Width = innerGlowSize,
            Height = innerGlowSize,
            Fill = innerGlowBrush,
            Opacity = 0.35
        };
        Canvas.SetLeft(_splashMoonCoreGlow, SplashMoonCenterX - innerGlowSize / 2);
        Canvas.SetTop(_splashMoonCoreGlow, SplashMoonCenterY - innerGlowSize / 2);
        fxCanvas.Children.Add(_splashMoonCoreGlow);

        // 3) 8 tiny stars softly twinkling in the dark sky
        var starBrush = new RadialGradientBrush
        {
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(230, starColor.R, starColor.G, starColor.B), 0.0),
                new(Color.FromArgb(90, starColor.R, starColor.G, starColor.B), 0.45),
                new(Color.FromArgb(0, starColor.R, starColor.G, starColor.B), 1.0)
            }
        };
        starBrush.Freeze();

        _splashStars = new List<Ellipse>(SplashStarSpecs.Length);
        foreach (var (sx, sy, size, _, _) in SplashStarSpecs)
        {
            var star = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = starBrush,
                Opacity = 0.25
            };
            Canvas.SetLeft(star, sx - size / 2);
            Canvas.SetTop(star, sy - size / 2);
            fxCanvas.Children.Add(star);
            _splashStars.Add(star);
        }

        _splashSceneHost.Children.Add(fxCanvas);

        // Foreground typography layer (stays crisp at native DPI, positioned cleanly below the moon & above the water)
        var overlayGrid = new Grid { IsHitTestVisible = false };
        overlayGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48, GridUnitType.Star) });
        overlayGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28, GridUnitType.Star) });
        overlayGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24, GridUnitType.Star) });

        var textShadow = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 12,
            ShadowDepth = 0,
            Opacity = 0.72
        };
        textShadow.Freeze();

        var titleTx = new TranslateTransform(0, 6);
        _splashTitleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = 0,
            RenderTransform = titleTx
        };
        _splashTitleRow.Children.Add(new TextBlock
        {
            Text = "Merno",
            FontFamily = (FontFamily)FindResource("Display"),
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            VerticalAlignment = VerticalAlignment.Center,
            Effect = textShadow
        });
        _splashTitleRow.Children.Add(new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(10, 3, 0, 0),
            Opacity = 0.92,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
            Child = new TextBlock
            {
                Text = App.Version,
                FontFamily = (FontFamily)FindResource("MonoFont"),
                FontSize = 11,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center
            }
        });

        _splashStatusTx = new TranslateTransform(0, 5);
        _splashStatus = new TextBlock
        {
            Text = "Подготовка Merno…",
            FontSize = 12.5,
            Foreground = B("Sub"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
            Opacity = 0,
            RenderTransform = _splashStatusTx,
            Effect = textShadow
        };

        var brandingStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        brandingStack.Children.Add(_splashTitleRow);
        if (IsNewYearSplash)
        {
            var nyBrush = new SolidColorBrush(Color.FromRgb(245, 214, 148));
            nyBrush.Freeze();
            var nyText = new TextBlock
            {
                Text = "Встречайте 2027 вместе с нами ✨",
                FontSize = 14.5,
                FontWeight = FontWeights.Medium,
                Foreground = nyBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 2),
                Opacity = 0,
                Effect = textShadow
            };
            nyText.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.96, TimeSpan.FromMilliseconds(380))
            {
                BeginTime = TimeSpan.FromMilliseconds(140),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            brandingStack.Children.Add(nyText);
        }
        brandingStack.Children.Add(_splashStatus);
        Grid.SetRow(brandingStack, 1);
        overlayGrid.Children.Add(brandingStack);

        // Host inside a Canvas so WPF never applies a pre-transform layout clip at smaller window sizes
        var sceneViewport = new Canvas { IsHitTestVisible = false };
        sceneViewport.Children.Add(_splashSceneHost);

        _splashRootScale = new ScaleTransform(1, 1);
        _splashRoot = new Grid
        {
            Background = B("Bg"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ClipToBounds = true,
            IsHitTestVisible = true,
            Opacity = 1,
            RenderTransformOrigin = new Point(0.5, 0.30),
            RenderTransform = _splashRootScale
        };
        _splashRoot.Children.Add(sceneViewport);
        _splashRoot.Children.Add(overlayGrid);
        _splashRoot.SizeChanged += (_, e) => LayoutSplashScene(e.NewSize.Width, e.NewSize.Height);

        LayoutSplashScene(
            double.IsNaN(Width) || Width <= 0 ? 1100 : Width,
            double.IsNaN(Height) || Height <= 0 ? 700 : Height);

        Grid.SetRow(_splashRoot, 0);
        Grid.SetRowSpan(_splashRoot, Math.Max(1, rootGrid.RowDefinitions.Count));
        Panel.SetZIndex(_splashRoot, 9999);
        rootGrid.Children.Add(_splashRoot);

        // Start lightweight animations
        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sineEase = new SineEase { EasingMode = EasingMode.EaseInOut };

        _splashTitleRow.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = easeOut });
        titleTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = easeOut });

        _splashStatus.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.92, TimeSpan.FromMilliseconds(240)) { BeginTime = TimeSpan.FromMilliseconds(80), EasingFunction = easeOut });
        _splashStatusTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5, 0, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(80), EasingFunction = easeOut });

        var glowTime = TimeSpan.FromMilliseconds(2600);
        _splashMoonGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(0.40, 0.92, glowTime)
        {
            EasingFunction = sineEase,
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        });
        _splashMoonGlowScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.07, glowTime)
        {
            EasingFunction = sineEase,
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        });
        _splashMoonGlowScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.07, glowTime)
        {
            EasingFunction = sineEase,
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        });
        _splashMoonCoreGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(0.30, 0.85, glowTime)
        {
            EasingFunction = sineEase,
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        });

        for (int i = 0; i < _splashStars.Count; i++)
        {
            var (_, _, _, periodSec, delayMs) = SplashStarSpecs[i];
            _splashStars[i].BeginAnimation(OpacityProperty, new DoubleAnimation(0.18, 0.90, TimeSpan.FromSeconds(periodSec))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                EasingFunction = sineEase,
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            });
        }

        _splashWaterTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(SplashWaterTickMs)
        };
        _splashWaterTimer.Tick += (_, _) =>
        {
            _splashWaterPhase = (_splashWaterPhase + 1) % 360;
            RenderSplashWaterFrame();
        };
        _splashWaterTimer.Start();
    }

    private void LayoutSplashScene(double width, double height)
    {
        if (_splashSceneScale == null || _splashSceneTranslate == null || width <= 0 || height <= 0) return;
        double scale = Math.Max(width / SplashSceneW, height / SplashSceneH);
        _splashSceneScale.ScaleX = scale;
        _splashSceneScale.ScaleY = scale;
        _splashSceneTranslate.X = width * 0.5 - SplashSceneW * 0.5;
        _splashSceneTranslate.Y = height * 0.5 - SplashSceneH * 0.5;
    }

    private void UpdateSplashStatus(string text)
    {
        if (_splashDismissRequested || _splashStatus == null || string.IsNullOrWhiteSpace(text)) return;
        _splashStatus.Text = text;
    }

    private void DismissStartupSplash()
    {
        if (_splashDismissRequested || _splashRoot == null) return;
        _splashDismissRequested = true;

        double elapsedMs = (Stopwatch.GetTimestamp() - _splashShownTimestamp) * 1000.0 / Stopwatch.Frequency;
        double minMs = IsNewYearSplash ? 2800.0 : MinSplashDurationMs;
        double remainingMs = Math.Max(0.0, minMs - elapsedMs);

        if (remainingMs <= 12.0)
        {
            RunSplashExitAnimation();
            return;
        }

        _splashDelayTimer = new DispatcherTimer(DispatcherPriority.Send)
        {
            Interval = TimeSpan.FromMilliseconds(remainingMs)
        };
        _splashDelayTimer.Tick += (_, _) =>
        {
            _splashDelayTimer?.Stop();
            _splashDelayTimer = null;
            RunSplashExitAnimation();
        };
        _splashDelayTimer.Start();
    }

    private void RunSplashExitAnimation()
    {
        if (_splashExitStarted || _splashRoot == null) return;
        _splashExitStarted = true;

        var root = _splashRoot;
        root.IsHitTestVisible = false;

        double w = root.ActualWidth > 0 ? root.ActualWidth : (double.IsNaN(Width) || Width <= 0 ? 1100 : Width);
        double h = root.ActualHeight > 0 ? root.ActualHeight : (double.IsNaN(Height) || Height <= 0 ? 700 : Height);

        // Anchor the circular reveal right on the crescent moon's current screen position
        double scale = _splashSceneScale?.ScaleX ?? Math.Max(w / SplashSceneW, h / SplashSceneH);
        double cx = w * 0.5 + (SplashMoonCenterX - SplashSceneW * 0.5) * scale;
        double cy = h * 0.5 + (SplashMoonCenterY - SplashSceneH * 0.5) * scale;

        root.RenderTransformOrigin = new Point(Math.Clamp(cx / w, 0, 1), Math.Clamp(cy / h, 0, 1));

        double dx = Math.Max(cx, w - cx);
        double dy = Math.Max(cy, h - cy);
        double maxRadius = Math.Sqrt(dx * dx + dy * dy) + 16.0;

        var outerRect = new RectangleGeometry(new Rect(-200, -200, w + 400, h + 400));
        _splashExitHole = new EllipseGeometry(new Point(cx, cy), 0, 0);
        root.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, outerRect, _splashExitHole);

        var revealEase = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var exitDur = TimeSpan.FromMilliseconds(SplashExitDurationMs);

        var rxAnim = new DoubleAnimation(0, maxRadius, exitDur) { EasingFunction = revealEase };
        var ryAnim = new DoubleAnimation(0, maxRadius, exitDur) { EasingFunction = revealEase };
        rxAnim.Completed += (_, _) => CleanupSplash();

        _splashExitHole.BeginAnimation(EllipseGeometry.RadiusXProperty, rxAnim);
        _splashExitHole.BeginAnimation(EllipseGeometry.RadiusYProperty, ryAnim);

        if (_splashRootScale != null)
        {
            var zoomEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            _splashRootScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, 1.07, exitDur) { EasingFunction = zoomEase });
            _splashRootScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 1.07, exitDur) { EasingFunction = zoomEase });
        }

        // Feather outer edge opacity smoothly in the second half of the reveal
        root.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(200))
        {
            BeginTime = TimeSpan.FromMilliseconds(SplashExitDurationMs - 200),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        });
    }

    private void CleanupSplash()
    {
        _splashDelayTimer?.Stop();
        _splashDelayTimer = null;

        _splashWaterTimer?.Stop();
        _splashWaterTimer = null;

        if (_splashSantaRenderHandler != null)
        {
            CompositionTarget.Rendering -= _splashSantaRenderHandler;
            _splashSantaRenderHandler = null;
        }
        _splashReindeer.Clear();
        _splashSparkles.Clear();
        _splashSantaRoot = null;
        _splashSantaTx = null;
        _splashSantaRot = null;
        _splashSantaScale = null;
        _splashSantaBodyRot = null;
        _splashSantaArmRot = null;
        _splashSantaHatRot = null;

        _splashExitHole?.BeginAnimation(EllipseGeometry.RadiusXProperty, null);
        _splashExitHole?.BeginAnimation(EllipseGeometry.RadiusYProperty, null);

        _splashRootScale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _splashRootScale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        _splashMoonGlow?.BeginAnimation(OpacityProperty, null);
        _splashMoonGlowScale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _splashMoonGlowScale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _splashMoonCoreGlow?.BeginAnimation(OpacityProperty, null);

        _splashTitleRow?.BeginAnimation(OpacityProperty, null);
        _splashStatus?.BeginAnimation(OpacityProperty, null);
        _splashStatusTx?.BeginAnimation(TranslateTransform.YProperty, null);

        if (_splashStars != null)
        {
            foreach (var star in _splashStars) star.BeginAnimation(OpacityProperty, null);
            _splashStars.Clear();
            _splashStars = null;
        }

        if (_splashRoot != null)
        {
            _splashRoot.BeginAnimation(OpacityProperty, null);
            _splashRoot.Clip = null;
            _splashRoot.RenderTransform = null;
            if (Content is Grid host) host.Children.Remove(_splashRoot);
            _splashRoot = null;
        }

        _splashSceneHost = null;
        _splashSceneScale = null;
        _splashSceneTranslate = null;
        _splashRootScale = null;
        _splashExitHole = null;
        _splashWaterImg = null;
        _splashWaterBitmap = null;
        _splashWaterPixels = null;
        _splashFrozenBasePixels = null;
        _splashMoonGlow = null;
        _splashMoonGlowScale = null;
        _splashMoonCoreGlow = null;
        _splashTitleRow = null;
        _splashStatus = null;
        _splashStatusTx = null;

        if (IsLoaded && IsVisible)
        {
            if (_tourPendingAfterSplash)
            {
                _tourPendingAfterSplash = false;
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => StartTour(0)));
            }
            else
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(ShowPendingWhatsNew));
            }
        }
    }

    // ---------------------------------------------------------------- theme artwork & ripples

    private Color GetThemeColor(string key, string fallbackHex) =>
        TryFindResource(key) is Color c ? c : SplashPal(fallbackHex);

    private Color SplashPal(string hex) => ActiveTheme.Map((Color)ColorConverter.ConvertFromString(hex));

    private static Color SplashMix(Color a, Color b, double t) => Color.FromArgb(
        255,
        (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t),
        (byte)(a.B + (b.B - a.B) * t));

    private BitmapSource? LoadThemeSplashArtwork()
    {
        try
        {
            var src = new BitmapImage(new Uri("pack://application:,,,/Assets/splash-moon.png"));
            src.Freeze();
            if (ActiveTheme.IsBase) return src;

            var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            bgra.CopyPixels(px, stride, 0);

            var cache = new Dictionary<uint, Color>(256);
            var theme = ActiveTheme;

            for (int i = 0; i < px.Length; i += 4)
            {
                if (px[i + 3] == 0) continue;
                byte r = px[i + 2], g = px[i + 1], b = px[i];
                uint key = ((uint)r << 16) | ((uint)g << 8) | b;
                if (!cache.TryGetValue(key, out Color mapped))
                {
                    var orig = Color.FromRgb(r, g, b);
                    mapped = theme.Map(orig);

                    // Dark blue-teal sky/water pixels (s ~0.30..0.38, h ~191..208) fall just outside Theme.Map's
                    // teal accent window; soften saturation slightly into neutral range so every theme recolors cleanly.
                    if (mapped == orig)
                    {
                        byte mx = Math.Max(r, Math.Max(g, b));
                        byte mn = Math.Min(r, Math.Min(g, b));
                        if (mx < 95 && b >= r)
                        {
                            double avg = (mx + mn) * 0.5;
                            var neutralized = Color.FromRgb(
                                (byte)Math.Round(avg + (r - avg) * 0.70),
                                (byte)Math.Round(avg + (g - avg) * 0.70),
                                (byte)Math.Round(avg + (b - avg) * 0.70));
                            mapped = theme.Map(neutralized);
                        }
                    }

                    cache[key] = mapped;
                }

                px[i] = mapped.B;
                px[i + 1] = mapped.G;
                px[i + 2] = mapped.R;
            }

            var recolored = BitmapSource.Create(w, h, bgra.DpiX, bgra.DpiY, PixelFormats.Bgra32, null, px, stride);
            recolored.Freeze();
            return recolored;
        }
        catch (Exception ex)
        {
            Log.Skip("Заставка: " + ex.Message);
            return null;
        }
    }

    private void RenderSplashWaterFrame()
    {
        if (_splashWaterBitmap == null || _splashWaterPixels == null) return;
        if (IsNewYearSplash)
        {
            RenderSplashFrozenWaterFrame();
            return;
        }

        var px = _splashWaterPixels;
        Array.Clear(px, 0, px.Length);

        const int moonCenterX = SplashWaterW / 2; // 256 -> 512 in 1024px artwork
        double ph = _splashWaterPhase * (Math.PI * 2.0 / 60.0);

        // Shimmering horizontal highlights across the centered moonlit reflection column
        for (int y = 1; y < 54; y += 2)
        {
            double depth = y / 54.0;
            double sway = Math.Sin(ph + y * 0.38) * (2.2 + depth * 2.8);
            double breath = 0.72 + 0.34 * Math.Sin(ph * 1.5 + y * 0.58);
            double halfW = (28.0 - depth * 19.0) * breath;
            int x0 = moonCenterX + (int)Math.Round(sway - halfW);
            int x1 = moonCenterX + (int)Math.Round(sway + halfW);
            double rowAlpha = (0.30 - depth * 0.22) * (0.65 + 0.35 * Math.Cos(ph * 2.0 + y * 0.45));

            if (((y / 2) + (int)Math.Floor(Math.Sin(ph + y * 0.5) + 1.5)) % 2 == 0)
            {
                for (int x = x0; x <= x1; x++)
                {
                    double edge = 1.0 - Math.Abs(x - (moonCenterX + sway)) / Math.Max(1.0, halfW);
                    double a = rowAlpha * Math.Clamp(edge * 1.35, 0.12, 1.0);
                    Color c = edge > 0.7 ? _splashReflColor : _splashAccentColor;
                    PutSplashWaterPixel(px, x, y, c, a);
                }
            }
        }

        // Subtle drifting horizontal ripples across the wider dark water surface
        for (int i = 0; i < 22; i++)
        {
            int y = 4 + (i * 7 + 3) % (SplashWaterH - 6);
            double speed = (y / (double)SplashWaterH) * 0.65 + 0.35;
            int dir = i % 2 == 0 ? 1 : -1;
            int baseX = (i * 93 + 37) % SplashWaterW;
            int xStart = ((baseX + dir * (int)Math.Round(Math.Sin(ph * 0.5 + i * 0.85) * 9.0 * speed)) % SplashWaterW + SplashWaterW) % SplashWaterW;
            int len = 7 + (i % 9);
            double a = (0.26 - (y / (double)SplashWaterH) * 0.15) * (0.65 + 0.35 * Math.Sin(ph + i * 1.4));
            Color c = (i + _splashWaterPhase / 4) % 5 == 0 ? _splashRippleHiColor : _splashRippleColor;

            for (int k = 0; k < len; k++)
            {
                int xx = (xStart + k) % SplashWaterW;
                if (Math.Abs(xx - moonCenterX) < 32) continue;
                double tip = (k == 0 || k == len - 1) ? 0.55 : 1.0;
                PutSplashWaterPixel(px, xx, y, c, a * tip);
            }
        }

        // Delicate horizontal glints along the distant horizon reflection
        for (int i = 0; i < 4; i++)
        {
            int gx = 224 + i * 21 + (int)Math.Round(Math.Sin(ph + i * 1.1) * 3);
            double ga = 0.18 + 0.24 * Math.Max(0, Math.Sin(ph * 1.4 + i * 1.7));
            PutSplashWaterPixel(px, gx, 1, _splashReflColor, ga * 0.6);
            PutSplashWaterPixel(px, gx + 1, 1, _splashReflColor, ga);
            PutSplashWaterPixel(px, gx + 2, 1, _splashReflColor, ga * 0.6);
        }

        _splashWaterBitmap.WritePixels(new Int32Rect(0, 0, SplashWaterW, SplashWaterH), px, SplashWaterW * 4, 0);
    }

    private static void PutSplashWaterPixel(byte[] px, int x, int y, Color c, double alpha)
    {
        if (x < 0 || y < 0 || x >= SplashWaterW || y >= SplashWaterH || alpha <= 0.01) return;
        double a = Math.Clamp(alpha, 0, 1);
        int i = (y * SplashWaterW + x) * 4;
        px[i] = (byte)(c.B * a);
        px[i + 1] = (byte)(c.G * a);
        px[i + 2] = (byte)(c.R * a);
        px[i + 3] = (byte)(255 * a);
    }

    private void AddSplashSantaSleigh(Canvas fxCanvas)
    {
        var silBrush = new SolidColorBrush(Color.FromRgb(12, 20, 32));
        var rimBrush = new SolidColorBrush(Color.FromArgb(175, 224, 242, 255));
        var goldBrush = new SolidColorBrush(Color.FromArgb(225, 244, 204, 114));
        var harnessBrush = new SolidColorBrush(Color.FromArgb(215, 214, 58, 58));
        var furBrush = new SolidColorBrush(Color.FromArgb(230, 240, 246, 255));
        var sackBrush = new SolidColorBrush(Color.FromRgb(22, 34, 52));
        var reinsBrush = new SolidColorBrush(Color.FromArgb(190, 240, 214, 150));
        var noseCoreBrush = new SolidColorBrush(Color.FromRgb(255, 64, 64));
        var noseGlowBrush = new RadialGradientBrush(
            Color.FromArgb(210, 255, 70, 70),
            Color.FromArgb(0, 255, 40, 40));
        var lanternGlowBrush = new RadialGradientBrush(
            Color.FromArgb(220, 255, 226, 130),
            Color.FromArgb(0, 255, 190, 60));

        silBrush.Freeze();
        rimBrush.Freeze();
        goldBrush.Freeze();
        harnessBrush.Freeze();
        furBrush.Freeze();
        sackBrush.Freeze();
        reinsBrush.Freeze();
        noseCoreBrush.Freeze();
        noseGlowBrush.Freeze();
        lanternGlowBrush.Freeze();

        _splashSantaTx = new TranslateTransform(-260, 260);
        _splashSantaRot = new RotateTransform(-14, 140, 38);
        _splashSantaScale = new ScaleTransform(1.05, 1.05, 140, 38);
        var tg = new TransformGroup();
        tg.Children.Add(_splashSantaScale);
        tg.Children.Add(_splashSantaRot);
        tg.Children.Add(_splashSantaTx);

        _splashSantaRoot = new Canvas
        {
            Width = 290,
            Height = 76,
            IsHitTestVisible = false,
            RenderTransform = tg,
            Opacity = 0.97
        };

        // 1) Изящные полозья с золотым завитком и резной корпус саней
        var runners = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 4,56 C 22,63 54,61 72,53 C 78,50 81,44 77,41 C 74,39 71,42 73,45 M 18,57 L 22,50 M 54,56 L 57,49"),
            Stroke = goldBrush,
            StrokeThickness = 2.0,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        _splashSantaRoot.Children.Add(runners);

        var sleighBody = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(
                "M 11,50 C 8,38 11,30 18,28 C 23,27 26,31 30,35 C 37,39 48,39 58,34 C 63,31 68,32 70,36 C 71,42 66,49 58,50 Z"),
            Fill = silBrush,
            Stroke = goldBrush,
            StrokeThickness = 1.25,
            StrokeLineJoin = PenLineJoin.Round
        };
        _splashSantaRoot.Children.Add(sleighBody);

        // Мешок с подарками и коробки за спиной Санты
        var sack = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 16,33 C 12,22 19,14 29,17 C 34,19 35,27 32,34 Z M 22,17 L 27,11 L 34,15 L 31,21 Z"),
            Fill = sackBrush,
            Stroke = rimBrush,
            StrokeThickness = 0.9,
            StrokeLineJoin = PenLineJoin.Round
        };
        _splashSantaRoot.Children.Add(sack);

        // Санта: отдельный анимированный корпус + согнутая рука с варежкой + развевающийся колпак
        _splashSantaBodyRot = new RotateTransform(0, 40, 35);
        var santaGroup = new Canvas { RenderTransform = _splashSantaBodyRot };

        var santaTorso = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(
                "M 32,36 C 32,25 38,19 44,20 C 49,21 52,28 50,36 Z " + // шуба
                "M 39,20 C 38,14 43,10 47,12 C 50,14 50,18 46,21 Z"),  // голова
            Fill = silBrush,
            Stroke = rimBrush,
            StrokeThickness = 0.9,
            StrokeLineJoin = PenLineJoin.Round
        };
        santaGroup.Children.Add(santaTorso);

        // Развевающийся колпак с помпоном
        _splashSantaHatRot = new RotateTransform(0, 41, 12);
        var hatCanvas = new Canvas { RenderTransform = _splashSantaHatRot };
        var hat = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 37,13 C 35,9 39,5 45,6 C 41,9 38,11 33,12 Z"),
            Fill = harnessBrush,
            Stroke = rimBrush,
            StrokeThickness = 0.7
        };
        hatCanvas.Children.Add(hat);
        var pompon = new Ellipse { Width = 4.2, Height = 4.2, Fill = furBrush };
        Canvas.SetLeft(pompon, 30.5);
        Canvas.SetTop(pompon, 9.8);
        hatCanvas.Children.Add(pompon);
        santaGroup.Children.Add(hatCanvas);

        var beard = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 43,16 C 46,16 49,18 47,22 C 44,23 42,20 43,16 Z"),
            Fill = furBrush
        };
        santaGroup.Children.Add(beard);

        // Согнутая в локте анимированная рука Санты с меховой манжетой и варежкой, держащая вожжи
        _splashSantaArmRot = new RotateTransform(0, 45, 24);
        var armCanvas = new Canvas { RenderTransform = _splashSantaArmRot };
        var arm = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 45,24 Q 51,28 57,26"),
            Stroke = harnessBrush,
            StrokeThickness = 3.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        armCanvas.Children.Add(arm);
        var cuff = new Ellipse { Width = 3.6, Height = 3.6, Fill = furBrush };
        Canvas.SetLeft(cuff, 54.5);
        Canvas.SetTop(cuff, 24.3);
        armCanvas.Children.Add(cuff);
        var mitten = new Ellipse { Width = 4.4, Height = 3.8, Fill = silBrush, Stroke = rimBrush, StrokeThickness = 0.7 };
        Canvas.SetLeft(mitten, 56.8);
        Canvas.SetTop(mitten, 24.1);
        armCanvas.Children.Add(mitten);
        santaGroup.Children.Add(armCanvas);

        _splashSantaRoot.Children.Add(santaGroup);

        // Сияющий золотой фонарик на носу саней
        var lanternHalo = new Ellipse { Width = 18, Height = 18, Fill = lanternGlowBrush };
        Canvas.SetLeft(lanternHalo, 60);
        Canvas.SetTop(lanternHalo, 24);
        _splashSantaRoot.Children.Add(lanternHalo);
        var lanternDot = new Ellipse { Width = 4.5, Height = 4.5, Fill = goldBrush };
        Canvas.SetLeft(lanternDot, 66.8);
        Canvas.SetTop(lanternDot, 30.8);
        _splashSantaRoot.Children.Add(lanternDot);

        // 2) Ровные золотистые вожжи: от руки Санты (58,27) к сбруе вожака и нижняя тяга от саней (68,36) по линии хомутов (ниже голов!)
        var reins = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 58,27 Q 160,36 267,33 M 68,36 L 267,33"),
            Stroke = reinsBrush,
            StrokeThickness = 1.0,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        _splashSantaRoot.Children.Add(reins);

        // 3) Четыре благородных оленя: выровнены по линии упряжи, без пересечения голов вожжами
        _splashReindeer.Clear();
        (double x, double y, double phase, bool rudolph)[] deerSpecs =
        {
            (96,  22, 0.0, false),
            (144, 20, 1.1, false),
            (192, 18, 2.2, false),
            (238, 16, 3.3, true)
        };

        foreach (var (dx, dy, phase, rudolph) in deerSpecs)
        {
            var bodyRot = new RotateTransform(0, 22, 19);
            var deerCanvas = new Canvas { Width = 54, Height = 44, RenderTransform = bodyRot };
            Canvas.SetLeft(deerCanvas, dx);
            Canvas.SetTop(deerCanvas, dy);

            // 4 раздельные ноги с анатомическим сгибом суставов и сдвигом фазы (левая/правая)
            var backLRot = new RotateTransform(0, 11, 21);
            var backL = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 11,21 L 7,28 L 2,34"),
                Stroke = silBrush,
                StrokeThickness = 2.1,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = backLRot
            };
            deerCanvas.Children.Add(backL);

            var backRRot = new RotateTransform(0, 14, 21);
            var backR = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 14,21 L 11,28 L 7,35"),
                Stroke = silBrush,
                StrokeThickness = 2.0,
                Opacity = 0.85,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = backRRot
            };
            deerCanvas.Children.Add(backR);

            var frontLRot = new RotateTransform(0, 28, 20);
            var frontL = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 28,20 L 34,25 L 38,31"),
                Stroke = silBrush,
                StrokeThickness = 2.0,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = frontLRot
            };
            deerCanvas.Children.Add(frontL);

            var frontRRot = new RotateTransform(0, 30, 20);
            var frontR = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 30,20 L 36,24 L 41,28"),
                Stroke = silBrush,
                StrokeThickness = 1.9,
                Opacity = 0.85,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = frontRRot
            };
            deerCanvas.Children.Add(frontR);

            // Благородный силуэт оленя: грудь, спина, круп, шея, мордочка и хвостик
            var body = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(
                    "M 6,19 C 8,14 14,14 20,15 C 24,15 27,14 29,12 C 31,9 33,6 35,5 C 38,4 41,5 43,7 C 44,9 42,11 39,11 C 36,13 34,18 31,21 C 28,24 23,24 18,23 C 13,23 9,23 7,21 L 4,18 Z " +
                    "M 34,7 L 31,4 L 35,6 Z"),
                Fill = silBrush,
                Stroke = rimBrush,
                StrokeThickness = 0.85,
                StrokeLineJoin = PenLineJoin.Round
            };
            deerCanvas.Children.Add(body);

            // Ветвистые оленьи рога
            var antlers = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(
                    "M 35,6 C 33,2 30,0 28,-1 M 32,2 L 29,2 M 33,3 L 32,-1 " +
                    "M 37,6 C 38,2 41,0 44,-1 M 39,2 L 43,1 M 38,3 L 39,-2"),
                Stroke = goldBrush,
                StrokeThickness = 1.05,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            deerCanvas.Children.Add(antlers);

            // Красная сбруя на груди/шее с золотым бубенцом (ровно на линии упряжи)
            var harness = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 27,19 Q 30,16 33,12"),
                Stroke = harnessBrush,
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            deerCanvas.Children.Add(harness);
            var bell = new Ellipse { Width = 3.2, Height = 3.2, Fill = goldBrush };
            Canvas.SetLeft(bell, 28.5);
            Canvas.SetTop(bell, 16.0);
            deerCanvas.Children.Add(bell);

            // Красный носик (у вожака Рудольфа — яркое красное свечение!)
            if (rudolph)
            {
                var halo = new Ellipse { Width = 14, Height = 14, Fill = noseGlowBrush };
                Canvas.SetLeft(halo, 36.5);
                Canvas.SetTop(halo, 1.5);
                deerCanvas.Children.Add(halo);
            }
            var nose = new Ellipse
            {
                Width = rudolph ? 4.8 : 3.4,
                Height = rudolph ? 4.8 : 3.4,
                Fill = noseCoreBrush
            };
            Canvas.SetLeft(nose, rudolph ? 41.1 : 41.6);
            Canvas.SetTop(nose, rudolph ? 6.1 : 6.7);
            deerCanvas.Children.Add(nose);

            _splashReindeer.Add((deerCanvas, bodyRot, frontLRot, frontRRot, backLRot, backRRot, dy, phase));
            _splashSantaRoot.Children.Add(deerCanvas);
        }

        fxCanvas.Children.Add(_splashSantaRoot);

        // Пул волшебных искр для шлейфа за санями
        _splashSparkles.Clear();
        var sparkBrush = new SolidColorBrush(Color.FromRgb(255, 232, 168));
        sparkBrush.Freeze();
        for (int i = 0; i < 24; i++)
        {
            var dot = new Ellipse
            {
                Width = 2.6 + (i % 3) * 0.9,
                Height = 2.6 + (i % 3) * 0.9,
                Fill = sparkBrush,
                Opacity = 0
            };
            fxCanvas.Children.Add(dot);
            _splashSparkles.Add((dot, 99.0, 0.7, 0, 0));
        }

        _splashSantaStartTs = Stopwatch.GetTimestamp();
        _splashSantaLastTs = _splashSantaStartTs;
        int sparkIdx = 0;
        double sparkAccum = 0.0;
        if (_splashSantaRenderHandler != null)
        {
            CompositionTarget.Rendering -= _splashSantaRenderHandler;
            _splashSantaRenderHandler = null;
        }
        _splashSantaRenderHandler = (_, _) =>
        {
            if (_splashSantaRoot == null || _splashSantaTx == null || _splashSantaRot == null || _splashSantaScale == null) return;

            long nowTs = Stopwatch.GetTimestamp();
            double dt = Math.Clamp((nowTs - _splashSantaLastTs) / (double)Stopwatch.Frequency, 0.0, 0.05);
            _splashSantaLastTs = nowTs;
            double sec = (nowTs - _splashSantaStartTs) / (double)Stopwatch.Frequency;
            const double cycleSec = 5.8;
            double t = (sec % cycleSec) / cycleSec;
            double u = 1.0 - t;

            // Cubic Bezier flight arc: offscreen left (-260) -> across the moon -> offscreen right (+1280)
            const double p0x = -260, p0y = 260;
            const double p1x = 240, p1y = 148;
            const double p2x = 760, p2y = 104;
            const double p3x = 1280, p3y = 185;

            double x = u * u * u * p0x + 3 * u * u * t * p1x + 3 * u * t * t * p2x + t * t * t * p3x;
            double y = u * u * u * p0y + 3 * u * u * t * p1y + 3 * u * t * t * p2y + t * t * t * p3y;

            // Bezier tangent is used only to orient the sparkle trail behind the runners
            double dx = 3 * u * u * (p1x - p0x) + 6 * u * t * (p2x - p1x) + 3 * t * t * (p3x - p2x);
            double dy = 3 * u * u * (p1y - p0y) + 6 * u * t * (p2y - p1y) + 3 * t * t * (p3y - p2y);
            double flightAngle = Math.Atan2(dy, dx) * (180.0 / Math.PI);

            _splashSantaTx.X = x - 110;
            _splashSantaTx.Y = y - 34;
            _splashSantaRot.Angle = ComputeSantaSleighTiltAngle(sec);
            double sc = 1.10 - 0.30 * t;
            _splashSantaScale.ScaleX = sc;
            _splashSantaScale.ScaleY = sc;

            // Subtle Santa body, reins arm, and hat motion
            double gallop = sec * 8.2;
            if (_splashSantaBodyRot != null) _splashSantaBodyRot.Angle = Math.Sin(gallop * 0.5) * 3.5;
            if (_splashSantaArmRot != null) _splashSantaArmRot.Angle = -8.0 + Math.Sin(gallop * 0.65) * 14.0;
            if (_splashSantaHatRot != null) _splashSantaHatRot.Angle = Math.Sin(gallop * 1.15) * 9.0;

            // Organic reindeer gallop: torso pitch + 4 phase-shifted legs
            foreach (var (deer, bodyRot, fl, fr, bl, br, baseY, ph) in _splashReindeer)
            {
                double p = gallop + ph;
                bodyRot.Angle = Math.Sin(p - 0.4) * 8.5;
                fl.Angle = -10.0 + Math.Sin(p) * 30.0;
                fr.Angle = -10.0 + Math.Sin(p + 0.55) * 30.0;
                bl.Angle = 10.0 - Math.Sin(p + 0.25) * 28.0;
                br.Angle = 10.0 - Math.Sin(p + 0.80) * 28.0;
                Canvas.SetTop(deer, baseY + Math.Cos(p) * 3.2);
            }

            // Frame-rate-independent magic sparkle trail behind the sleigh runners
            sparkAccum += dt;
            const double sparkInterval = 0.052;
            if (sparkAccum >= sparkInterval)
            {
                sparkAccum %= sparkInterval;
                var (dot, _, _, _, _) = _splashSparkles[sparkIdx];
                double rad = flightAngle * Math.PI / 180.0;
                double tailX = x - Math.Cos(rad) * 88 * sc;
                double tailY = y - Math.Sin(rad) * 88 * sc + ((sparkIdx % 5) - 2) * 3.2;
                Canvas.SetLeft(dot, tailX);
                Canvas.SetTop(dot, tailY);
                _splashSparkles[sparkIdx] = (dot, 0.0, 0.85, -14.0 - (sparkIdx % 3) * 6.0, 10.0 + (sparkIdx % 4) * 4.5);
                sparkIdx = (sparkIdx + 1) % _splashSparkles.Count;
            }

            for (int i = 0; i < _splashSparkles.Count; i++)
            {
                var sp = _splashSparkles[i];
                if (sp.Age >= sp.Life) continue;
                sp.Age += dt;
                double k = Math.Clamp(1.0 - sp.Age / sp.Life, 0.0, 1.0);
                sp.Dot.Opacity = k * 0.88;
                Canvas.SetLeft(sp.Dot, Canvas.GetLeft(sp.Dot) + sp.Vx * dt);
                Canvas.SetTop(sp.Dot, Canvas.GetTop(sp.Dot) + sp.Vy * dt);
                _splashSparkles[i] = sp;
            }
        };
        CompositionTarget.Rendering += _splashSantaRenderHandler;
    }

    /// <summary>Gentle sleigh bobbing angle in degrees (strictly within ±2° across the entire cycle).</summary>
    internal static double ComputeSantaSleighTiltAngle(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds)) return 0.0;
        return Math.Clamp(Math.Sin(seconds * 2.2) * 1.6, -2.0, 2.0);
    }

    private static void AddSplashSnow(Canvas fxCanvas)
    {
        // Морозная дымка над горизонтом льда
        var mistBrush = new LinearGradientBrush(
            Color.FromArgb(0, 175, 224, 248),
            Color.FromArgb(46, 175, 224, 248),
            new Point(0, 0),
            new Point(0, 1));
        mistBrush.Freeze();
        var mist = new Rectangle { Width = SplashSceneW, Height = 58, Fill = mistBrush, IsHitTestVisible = false };
        Canvas.SetLeft(mist, 0);
        Canvas.SetTop(mist, SplashWaterTop - 44);
        fxCanvas.Children.Add(mist);

        var farSnowBrush = new SolidColorBrush(Color.FromArgb(170, 220, 240, 255));
        var nearSnowBrush = new SolidColorBrush(Color.FromArgb(235, 242, 250, 255));
        farSnowBrush.Freeze();
        nearSnowBrush.Freeze();

        // Многослойный снегопад (дальние мелкие + ближние крупные с лёгким зимним ветром)
        for (int i = 0; i < 52; i++)
        {
            bool near = i % 3 == 0;
            double size = near ? (3.2 + (i % 3) * 0.8) : (1.6 + (i % 3) * 0.45);
            double x = (i * 89 + 17) % SplashSceneW;
            double delayMs = (i * 155) % 2800;
            double durSec = near ? (2.6 + (i % 4) * 0.45) : (4.4 + (i % 5) * 0.65);
            double windDx = near ? (48 + (i % 4) * 14) : (22 + (i % 3) * 8);

            var flake = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = near ? nearSnowBrush : farSnowBrush,
                Opacity = near ? (0.55 + (i % 4) * 0.10) : (0.28 + (i % 4) * 0.08)
            };
            Canvas.SetLeft(flake, x);
            Canvas.SetTop(flake, -12 - (i * 29) % 220);
            fxCanvas.Children.Add(flake);

            flake.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(-14, SplashSceneH + 14, TimeSpan.FromSeconds(durSec))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                RepeatBehavior = RepeatBehavior.Forever
            });
            flake.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(x - 16, x + windDx, TimeSpan.FromSeconds(durSec))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                RepeatBehavior = RepeatBehavior.Forever
            });
        }
    }

    private void RenderSplashFrozenWaterFrame()
    {
        if (_splashWaterBitmap == null || _splashWaterPixels == null) return;

        var px = _splashWaterPixels;
        const int moonCenterX = SplashWaterW / 2;
        Color iceLight = Color.FromRgb(210, 240, 252);
        Color iceMirror = Color.FromRgb(166, 218, 242);

        if (_splashFrozenBasePixels == null)
        {
            _splashFrozenBasePixels = new byte[px.Length];
            Color iceTop = Color.FromRgb(92, 148, 184);
            Color iceMid = Color.FromRgb(48, 88, 122);
            Color iceDeep = Color.FromRgb(24, 48, 72);

            // Полированный ночной лёд с зеркальной лунной дорожкой и снежной позёмкой внизу
            for (int y = 0; y < SplashWaterH; y++)
            {
                double depth = y / (double)(SplashWaterH - 1);
                Color baseIce = depth < 0.45
                    ? SplashMix(iceTop, iceMid, depth / 0.45)
                    : SplashMix(iceMid, iceDeep, (depth - 0.45) / 0.55);
                double baseAlpha = 0.44 - depth * 0.14;

                for (int x = 0; x < SplashWaterW; x++)
                {
                    double halfW = 14.0 + depth * 28.0;
                    double distMoon = Math.Abs(x - moonCenterX) / halfW;
                    double moonGlint = distMoon < 1.0 ? Math.Pow(1.0 - distMoon * distMoon, 1.6) * (0.48 - depth * 0.28) : 0.0;
                    // Горизонтальные полосы полированного льда
                    double streak = (y % 5 == 0) ? 0.04 : 0.0;
                    Color c = moonGlint > 0.02
                        ? SplashMix(baseIce, moonGlint > 0.24 ? iceLight : iceMirror, Math.Min(1.0, moonGlint * 2.1))
                        : baseIce;
                    PutSplashWaterPixel(_splashFrozenBasePixels, x, y, c, baseAlpha + moonGlint + streak);
                }
            }

            // Яркая ледяная кромка у горизонта
            for (int x = 0; x < SplashWaterW; x++)
            {
                double edgeGlint = 0.40 + 0.25 * Math.Max(0, 1.0 - Math.Abs(x - moonCenterX) / 110.0);
                PutSplashWaterPixel(_splashFrozenBasePixels, x, 0, iceLight, edgeGlint);
                PutSplashWaterPixel(_splashFrozenBasePixels, x, 1, iceMirror, edgeGlint * 0.72);
            }

            // Геометрические трещины разлома льда (ломаные линии, статичные в структуре льда)
            (int x0, int y0, int len, int dx, int dy)[] cracks =
            {
                (58, 12, 34, 1, 1), (92, 46, 26, 1, -1),
                (164, 8, 42, 1, 1), (206, 50, 28, -1, 1),
                (310, 10, 38, -1, 1), (348, 22, 32, 1, 1),
                (412, 16, 40, -1, 1), (452, 42, 24, 1, -1)
            };
            foreach (var (cx0, cy0, clen, cdx, cdy) in cracks)
            {
                int cx = cx0, cy = cy0;
                for (int k = 0; k < clen; k++)
                {
                    if (k % 3 == 0) cx += cdx;
                    if (k % 2 == 0) cy += cdy;
                    double a = 0.38 * (1.0 - k / (double)clen);
                    PutSplashWaterPixel(_splashFrozenBasePixels, cx, cy, iceLight, a);
                    PutSplashWaterPixel(_splashFrozenBasePixels, cx + 1, cy, iceMirror, a * 0.55);
                }
            }
        }

        Buffer.BlockCopy(_splashFrozenBasePixels, 0, px, 0, px.Length);
        double sparklePhase = _splashWaterPhase * (Math.PI * 2.0 / 60.0);

        // Кристальное мерцание снежинок и бликов на поверхности льда
        for (int i = 0; i < 24; i++)
        {
            int sx = (i * 67 + 23) % (SplashWaterW - 4);
            int sy = 3 + (i * 13) % (SplashWaterH - 6);
            double twinkle = Math.Max(0, Math.Sin(sparklePhase * 1.4 + i * 1.7));
            if (twinkle > 0.25)
            {
                double a = (twinkle - 0.25) * 0.72;
                PutSplashWaterPixel(px, sx, sy, iceLight, a);
                PutSplashWaterPixel(px, sx + 1, sy, iceMirror, a * 0.6);
                PutSplashWaterPixel(px, sx - 1, sy, iceMirror, a * 0.6);
            }
        }

        _splashWaterBitmap.WritePixels(new Int32Rect(0, 0, SplashWaterW, SplashWaterH), px, SplashWaterW * 4, 0);
    }
}
