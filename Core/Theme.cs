// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Merno.Core;

/// <summary>
/// Темы оформления. Базовая палитра — Themes/Dark.xaml (бирюзовая). Другие темы получаются перекраской её цветов:
/// нейтральные (фон, панели, линии, текст) берут оттенок темы, акцентные бирюзовые — цвет акцента темы.
/// Цвета состояний (зелёный «готово», жёлтый «совет», красный «ошибка») не меняются — их смысл важнее красоты.
/// Тема применяется при запуске, до создания окна; при смене на ходу палитра подменяется и окно пересоздаётся
/// в том же процессе (MainWindow.Look.cs: ApplyThemeLive) — без перезапуска программы.
/// </summary>
/// <summary>Exact Material 3 RGB palette overrides for base colors from Themes/Dark.xaml.</summary>
public sealed record ThemePalette(
    Color Side,
    Color Bg,
    Color Panel,
    Color Hover,
    Color Surface2,
    Color Line,
    Color Text,
    Color Sub,
    Color Accent,
    Color AccentBright,
    Color AccentDeep,
    Color OnAccent,
    Color ProgressTrack)
{
    public bool TryMap(uint rgb, byte alpha, out Color result)
    {
        Color? mapped = rgb switch
        {
            0x0F1314 => Side,
            0x14191B => Bg,
            0x1A2124 => Panel,
            0x243034 => Hover,
            0x1D2629 => Surface2,
            0x2B3538 => Line,
            0xE7EDEB => Text,
            0xA8B5B2 => Sub,
            0x5CB8A7 => Accent,
            0xA9EFE4 => AccentBright,
            0x347F73 => AccentDeep,
            0x0B1715 => OnAccent,
            0x223032 => ProgressTrack,
            _ => null
        };
        if (mapped is { } m)
        {
            result = Color.FromArgb(alpha, m.R, m.G, m.B);
            return true;
        }
        result = default;
        return false;
    }
}

public sealed class Theme
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Hint { get; init; } = "";
    /// <summary>Оттенок нейтральных цветов (0–360) или null — оставить как есть.</summary>
    public double? NeutralHue { get; init; }
    /// <summary>Насыщенность нейтральных цветов, множитель (0 — чистый серый).</summary>
    public double NeutralSat { get; init; } = 1;
    /// <summary>Яркость тёмных цветов (фон, панели), множитель. Меньше 1 — темнее.</summary>
    public double NeutralDark { get; init; } = 1;
    /// <summary>Оттенок акцента (0–360) или null — бирюзовый.</summary>
    public double? AccentHue { get; init; }
    public double AccentSat { get; init; } = 1;
    /// <summary>Добавка к яркости акцента (−0.2…+0.2).</summary>
    public double AccentLight { get; init; }
    /// <summary>Exact palette override mapped from Themes/Dark.xaml; null keeps HSL recoloring.</summary>
    public ThemePalette? Palette { get; init; }
    /// <summary>Adds a soft accent glow effect on Primary buttons.</summary>
    public bool GlowAccent { get; init; }

    public bool IsBase => Id == "teal";
    public bool IsNewYear => Id == "newyear";

    static Color Rgb(uint v) => Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);

    public static readonly Theme[] All =
    {
        new()
        {
            Id = "teal", Name = "Бирюзовая", Hint = "Глубокий сине-графитовый фон, яркая бирюза",
            Palette = new(
                Side: Rgb(0x0B1218), Bg: Rgb(0x111A22), Panel: Rgb(0x152029), Hover: Rgb(0x1D2A35),
                Surface2: Rgb(0x18232C), Line: Rgb(0x2C3E4A), Text: Rgb(0xE1EEF4), Sub: Rgb(0xBCD0DA),
                Accent: Rgb(0x7FE3E0), AccentBright: Rgb(0xB8F4F2), AccentDeep: Rgb(0x3FD0D4),
                OnAccent: Rgb(0x002D2F), ProgressTrack: Rgb(0x1D2A35)),
        },
        new()
        {
            Id = "black", Name = "Чёрная", Hint = "Чистый тёмный фон для OLED и контрастный белый акцент",
            NeutralSat = 0, NeutralDark = 0.55,
            Palette = new(
                Side: Rgb(0x0E0E0E), Bg: Rgb(0x141414), Panel: Rgb(0x1E1E1E), Hover: Rgb(0x2A2A2A),
                Surface2: Rgb(0x222222), Line: Rgb(0x3A3A3A), Text: Rgb(0xFFFFFF), Sub: Rgb(0xE0E0E0),
                Accent: Rgb(0xFFFFFF), AccentBright: Rgb(0xFFFFFF), AccentDeep: Rgb(0xC8C8C8),
                OnAccent: Rgb(0x0E0E0E), ProgressTrack: Rgb(0x2A2A2A)),
        },
        new()
        {
            Id = "graphite", Name = "Графит", Hint = "Холодный стальной графит и ледяной голубой акцент",
            NeutralSat = 0, AccentSat = 0, AccentLight = 0.12,
            Palette = new(
                Side: Rgb(0x13171A), Bg: Rgb(0x191E22), Panel: Rgb(0x1F2428), Hover: Rgb(0x292E32),
                Surface2: Rgb(0x23292D), Line: Rgb(0x3A4147), Text: Rgb(0xE6EBEF), Sub: Rgb(0xC9CDD1),
                Accent: Rgb(0xC7DBF0), AccentBright: Rgb(0xE2EEFA), AccentDeep: Rgb(0x94B4D4),
                OnAccent: Rgb(0x10283E), ProgressTrack: Rgb(0x262C31)),
        },
        new()
        {
            Id = "ocean", Name = "Синяя ночь", Hint = "Ночной фон и неоново-голубой акцент",
            NeutralHue = 215, NeutralSat = 1.25, AccentHue = 210, AccentSat = 1.1, AccentLight = 0.03,
            GlowAccent = true,
            Palette = new(
                Side: Rgb(0x0B0B10), Bg: Rgb(0x121218), Panel: Rgb(0x17171F), Hover: Rgb(0x20202A),
                Surface2: Rgb(0x1B1B24), Line: Rgb(0x313140), Text: Rgb(0xECEBF5), Sub: Rgb(0xC6C4D6),
                Accent: Rgb(0x9EE7FF), AccentBright: Rgb(0xCEF3FF), AccentDeep: Rgb(0x5FD8FF),
                OnAccent: Rgb(0x002838), ProgressTrack: Rgb(0x20202A)),
        },
        new()
        {
            Id = "lavender", Name = "Лаванда", Hint = "Тёмно-фиолетовый фон и сиреневый акцент",
            NeutralHue = 258, NeutralSat = 1.1, AccentHue = 262, AccentSat = 0.95, AccentLight = 0.11,
            Palette = new(
                Side: Rgb(0x141218), Bg: Rgb(0x1D1B20), Panel: Rgb(0x211F26), Hover: Rgb(0x2B2930),
                Surface2: Rgb(0x26232B), Line: Rgb(0x3E3A46), Text: Rgb(0xE6E0E9), Sub: Rgb(0xCAC4D0),
                Accent: Rgb(0xD0BCFF), AccentBright: Rgb(0xEAE0FF), AccentDeep: Rgb(0xB190FF),
                OnAccent: Rgb(0x220A32), ProgressTrack: Rgb(0x2B2930)),
        },
        new()
        {
            Id = "plasma", Name = "Плазма", Hint = "Глубокий тёмный фон, яркий фиолетовый акцент",
            NeutralHue = 258, NeutralSat = 1.1, AccentHue = 262, AccentSat = 0.95, AccentLight = 0.11,
            GlowAccent = true,
            Palette = new(
                Side: Rgb(0x0C0A16), Bg: Rgb(0x13101F), Panel: Rgb(0x181427), Hover: Rgb(0x211C34),
                Surface2: Rgb(0x1C182D), Line: Rgb(0x332B4D), Text: Rgb(0xECE8FF), Sub: Rgb(0xC9C2E6),
                Accent: Rgb(0xB9A4FF), AccentBright: Rgb(0xDAD0FF), AccentDeep: Rgb(0x8F6BFF),
                OnAccent: Rgb(0x1D0B4F), ProgressTrack: Rgb(0x211C34)),
        },
        new()
        {
            Id = "sakura", Name = "Сакура", Hint = "Тёплый винно-тёмный фон и нежно-розовый акцент",
            NeutralHue = 335, NeutralSat = 0.9, AccentHue = 340, AccentSat = 1.0, AccentLight = 0.06,
            GlowAccent = true,
            Palette = new(
                Side: Rgb(0x191113), Bg: Rgb(0x221A1D), Panel: Rgb(0x272023), Hover: Rgb(0x322A2D),
                Surface2: Rgb(0x2B2326), Line: Rgb(0x46393E), Text: Rgb(0xF0DEE5), Sub: Rgb(0xD6C2C8),
                Accent: Rgb(0xFFB0C8), AccentBright: Rgb(0xFFD4E2), AccentDeep: Rgb(0xFF8FB3),
                OnAccent: Rgb(0x5E0029), ProgressTrack: Rgb(0x322A2D)),
        },
        new() { Id = "peach", Name = "Персик", Hint = "Глубокий чёрный фон, мягкий персиковый акцент", NeutralSat = 0, NeutralDark = 0.58, AccentHue = 22, AccentSat = 1.40, AccentLight = 0.13 },
        new() { Id = "newyear", Name = "Новогодняя", Hint = "Морозная ночь, ледяной акцент и сугробы", NeutralHue = 214, NeutralSat = 2.30, NeutralDark = 0.88, AccentHue = 206, AccentSat = 1.45, AccentLight = 0.22, GlowAccent = true },
    };

    public static Theme Get(string id) => All.FirstOrDefault(t => t.Id == id) ?? All[0];

    // цвета состояний — не трогаем
    static readonly HashSet<uint> Keep = new() { 0x7DC48E, 0xDDB866, 0xE58376 };

    /// <summary>Перекраска одного цвета палитры в эту тему.</summary>
    public Color Map(Color c)
    {
        uint rgb = (uint)(c.R << 16 | c.G << 8 | c.B);
        if (Keep.Contains(rgb)) return c;
        if (Palette != null && Palette.TryMap(rgb, c.A, out var exact)) return exact;
        if (IsBase) return c;
        var (h, s, l) = ToHsl(c);
        bool accent = s >= 0.3 && h >= 150 && h <= 190;
        if (accent)
        {
            if (AccentHue.HasValue) h = AccentHue.Value;
            s = Math.Clamp(s * AccentSat, 0, 1);
            l = Math.Clamp(l + (l > 0.3 ? AccentLight : 0), 0, 1);
        }
        else if (s < 0.3)
        {
            if (NeutralHue.HasValue) h = NeutralHue.Value;
            s = Math.Clamp(s * NeutralSat, 0, 1);
            if (l < 0.45) l *= NeutralDark;
        }
        else return c;
        var r = FromHsl(h, s, l);
        return Color.FromArgb(c.A, r.R, r.G, r.B);
    }

    internal static readonly Regex Hex = new(@"#(?<a>[0-9A-Fa-f]{2})?(?<rgb>[0-9A-Fa-f]{6})(?![0-9A-Fa-f])", RegexOptions.Compiled);

    /// <summary>Перекрашивает все цвета #RRGGBB / #AARRGGBB в тексте XAML.</summary>
    public string MapXaml(string xaml) => Hex.Replace(xaml, m =>
    {
        byte a = m.Groups["a"].Success ? Convert.ToByte(m.Groups["a"].Value, 16) : (byte)255;
        uint rgb = Convert.ToUInt32(m.Groups["rgb"].Value, 16);
        var c = Map(Color.FromArgb(a, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        return m.Groups["a"].Success ? $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    });

    private const string BaseThemePackUri = "pack://application:,,,/Merno;component/Themes/Teal.xaml";

    /// <summary>Подменяет палитру приложения на выбранную тему. Вызывать до создания главного окна.
    /// live — смена темы на ходу: базовую палитру тоже подставляем заново (при запуске она уже стоит).</summary>
    public static bool Apply(Application app, string id, bool live = false)
    {
        var t = Get(id);
        var merged = app.Resources.MergedDictionaries;
        if (t.IsBase && !live && merged.Count > 0) return true;
        try
        {
            ResourceDictionary dict;
            if (t.IsBase)
            {
                dict = new ResourceDictionary { Source = new Uri(BaseThemePackUri, UriKind.Absolute) };
            }
            else
            {
                using var st = typeof(Theme).Assembly.GetManifestResourceStream("theme.xaml");
                if (st == null) return false;
                using var rd = new StreamReader(st);
                dict = (ResourceDictionary)XamlReader.Parse(t.MapXaml(rd.ReadToEnd()));
                if (dict["AccentColor"] is Color accentColor)
                {
                    var accentDeepColor = dict["AccentDeepColor"] is Color c ? c : accentColor;
                    var grad = new LinearGradientBrush(accentColor, accentDeepColor, new Point(0, 0), new Point(0, 1));
                    grad.Freeze();
                    dict["AccentGrad"] = grad;

                    if (t.GlowAccent)
                    {
                        var glow = new DropShadowEffect
                        {
                            Color = accentColor,
                            BlurRadius = 14,
                            ShadowDepth = 0,
                            Opacity = 0.38
                        };
                        glow.Freeze();
                        dict["PrimaryGlow"] = glow;
                    }
                    else
                    {
                        dict["PrimaryGlow"] = null;
                    }
                }
                else
                {
                    dict["PrimaryGlow"] = null;
                }
            }
            if (merged.Count > 0) merged[0] = dict; else merged.Add(dict);
            return true;
        }
        catch (Exception ex) { Log.Warn("Тема оформления не применилась: " + ex.Message); return false; }
    }

    /// <summary>Значок в цветах темы: каждый пиксель — через Map, как пиксельный баннер (значок нарисован его палитрой);
    /// луна и блики (светлее 80%) остаются белыми.</summary>
    public BitmapSource? Logo(BitmapSource? src)
    {
        if (IsBase || IsNewYear || src == null) return src;
        var b = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = b.PixelWidth, h = b.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        b.CopyPixels(px, stride, 0);
        for (int i = 0; i < px.Length; i += 4)
        {
            if (px[i + 3] == 0) continue;
            var src0 = Color.FromRgb(px[i + 2], px[i + 1], px[i]);
            if (ToHsl(src0).L > 0.8) continue;   // луна и блики остаются светлыми
            var c = Map(src0);
            px[i] = c.B; px[i + 1] = c.G; px[i + 2] = c.R;
        }
        var res = BitmapSource.Create(w, h, b.DpiX, b.DpiY, PixelFormats.Bgra32, null, px, stride);
        res.Freeze();
        return res;
    }

    // ---------- HSL ----------
    static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), l = (max + min) / 2, h = 0, s = 0;
        if (max - min > 1e-9)
        {
            double d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h *= 60;
        }
        return (h, s, l);
    }

    static Color FromHsl(double h, double s, double l)
    {
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        double F(double t)
        {
            t = (t % 1 + 1) % 1;
            return t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
        }
        double hh = h / 360;
        byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return s < 1e-9 ? Color.FromRgb(B(l), B(l), B(l)) : Color.FromRgb(B(F(hh + 1.0 / 3)), B(F(hh)), B(F(hh - 1.0 / 3)));
    }
}
