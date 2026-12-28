#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (c) 2026 Merno contributors
"""Compose polished showcase screenshots and banner.png from raw Merno --shot PNGs.

Usage:
    python tools/compose-screenshots.py --input obj/shots --output docs/images
"""

from __future__ import annotations

import argparse
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter, ImageFont


REPO_ROOT = Path(__file__).resolve().parent.parent
FONT_SEMIBOLD = REPO_ROOT / "Assets" / "Fonts" / "Onest-SemiBold.ttf"
FONT_MEDIUM = REPO_ROOT / "Assets" / "Fonts" / "Onest-Medium.ttf"
FONT_REGULAR = REPO_ROOT / "Assets" / "Fonts" / "Onest-Regular.ttf"
ICON_PATH = REPO_ROOT / "docs" / "images" / "Merno-icon-1024.png"

SHOT_MAP = {
    "home": "screenshot-home.png",
    "apps": "screenshot-apps.png",
    "clean": "screenshot-clean.png",
    "tweaks": "screenshot-tweaks.png",
}


def make_backdrop(width: int, height: int) -> Image.Image:
    """Create a calm unified dark graphite-teal gradient matching Merno's palette."""
    base = Image.new("RGBA", (width, height), (14, 19, 19, 255))

    # Subtle vertical gradient
    grad = Image.new("RGBA", (1, height))
    px = grad.load()
    for y in range(height):
        t = y / max(1, height - 1)
        r = int(17 - 5 * t)
        g = int(24 - 6 * t)
        b = int(24 - 5 * t)
        px[0, y] = (r, g, b, 255)
    base = grad.resize((width, height), Image.Resampling.BILINEAR)

    # Soft radial teal glows (top-left and bottom-right)
    glow = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    draw = ImageDraw.Draw(glow)
    draw.ellipse(
        (-int(width * 0.18), -int(height * 0.35), int(width * 0.58), int(height * 0.72)),
        fill=(48, 128, 114, 52),
    )
    draw.ellipse(
        (int(width * 0.55), int(height * 0.38), int(width * 1.18), int(height * 1.32)),
        fill=(34, 96, 90, 44),
    )
    glow = glow.filter(ImageFilter.GaussianBlur(radius=int(min(width, height) * 0.22)))
    return Image.alpha_composite(base, glow)


def round_with_border(img: Image.Image, radius: int, border_rgba: tuple[int, int, int, int]) -> Image.Image:
    """Apply smooth anti-aliased rounded corners and a crisp 1px border."""
    w, h = img.size
    ss = 2
    mask_hi = Image.new("L", (w * ss, h * ss), 0)
    md = ImageDraw.Draw(mask_hi)
    md.rounded_rectangle((0, 0, w * ss - 1, h * ss - 1), radius=radius * ss, fill=255)
    mask = mask_hi.resize((w, h), Image.Resampling.LANCZOS)

    out = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    out.paste(img.convert("RGBA"), (0, 0), mask)

    border_hi = Image.new("RGBA", (w * ss, h * ss), (0, 0, 0, 0))
    bd = ImageDraw.Draw(border_hi)
    bd.rounded_rectangle(
        (1, 1, w * ss - 2, h * ss - 2),
        radius=radius * ss,
        outline=border_rgba,
        width=ss,
    )
    border = border_hi.resize((w, h), Image.Resampling.LANCZOS)
    return Image.alpha_composite(out, border)


def draw_shadow(
    canvas: Image.Image,
    x: int,
    y: int,
    w: int,
    h: int,
    radius: int,
    offset_y: int = 18,
    blur: int = 34,
    alpha: int = 155,
) -> Image.Image:
    shadow = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    sd.rounded_rectangle(
        (x, y + offset_y, x + w, y + h + offset_y),
        radius=radius,
        fill=(0, 0, 0, alpha),
    )
    shadow = shadow.filter(ImageFilter.GaussianBlur(radius=blur))
    return Image.alpha_composite(canvas, shadow)


def compose_screenshot(src_path: Path, dst_path: Path) -> None:
    """Wrap a raw HiDPI window screenshot on the unified backdrop with shadow and rounded frame."""
    canvas_w, canvas_h = 1600, 920
    pad_x, pad_y = 64, 52
    radius = 18

    canvas = make_backdrop(canvas_w, canvas_h)
    raw = Image.open(src_path).convert("RGBA")

    max_w = canvas_w - pad_x * 2
    max_h = canvas_h - pad_y * 2
    scale = min(max_w / raw.width, max_h / raw.height)
    win_w = int(round(raw.width * scale))
    win_h = int(round(raw.height * scale))
    win = raw.resize((win_w, win_h), Image.Resampling.LANCZOS)
    win = round_with_border(win, radius=radius, border_rgba=(138, 198, 188, 62))

    x = (canvas_w - win_w) // 2
    y = (canvas_h - win_h) // 2
    canvas = draw_shadow(canvas, x, y, win_w, win_h, radius=radius, offset_y=20, blur=36, alpha=165)
    canvas.alpha_composite(win, (x, y))

    # Optimize output size while preserving crisp text
    canvas.convert("RGB").save(dst_path, format="PNG", optimize=True)
    print(f"wrote {dst_path} ({dst_path.stat().st_size // 1024} KB)")


def draw_pill(draw: ImageDraw.ImageDraw, x: int, y: int, text: str, font: ImageFont.FreeTypeFont) -> int:
    bbox = draw.textbbox((0, 0), text, font=font)
    tw = bbox[2] - bbox[0]
    th = bbox[3] - bbox[1]
    px, py = 22, 12
    pw, ph = tw + px * 2, th + py * 2 + 4
    draw.rounded_rectangle(
        (x, y, x + pw, y + ph),
        radius=ph // 2,
        fill=(25, 42, 40, 210),
        outline=(92, 184, 167, 130),
        width=2,
    )
    draw.text((x + px, y + py - bbox[1]), text, font=font, fill=(214, 240, 235, 255))
    return pw


def compose_banner(home_src: Path, dst_path: Path) -> None:
    """Build banner.png (1920x720) with the Merno logo, copy, and a fresh Overview preview."""
    w, h = 1920, 720
    canvas = make_backdrop(w, h)

    # Right side: fresh Overview window preview cropped gracefully past the right edge
    raw = Image.open(home_src).convert("RGBA")
    preview_h = 600
    scale = preview_h / raw.height
    preview_w = int(round(raw.width * scale))
    preview = raw.resize((preview_w, preview_h), Image.Resampling.LANCZOS)
    preview = round_with_border(preview, radius=20, border_rgba=(138, 198, 188, 72))

    px = 935
    py = 110
    canvas = draw_shadow(canvas, px, py, preview_w, preview_h, radius=20, offset_y=22, blur=42, alpha=175)
    canvas.alpha_composite(preview, (px, py))

    # Subtle outer rounded frame on banner itself for crisp edges on dark and light GitHub themes
    draw = ImageDraw.Draw(canvas)

    # Logo icon + wordmark
    if ICON_PATH.exists():
        icon = Image.open(ICON_PATH).convert("RGBA").resize((138, 138), Image.Resampling.LANCZOS)
        canvas.alpha_composite(icon, (104, 132))

    f_title = ImageFont.truetype(str(FONT_SEMIBOLD), 124)
    f_sub = ImageFont.truetype(str(FONT_MEDIUM), 44)
    f_desc = ImageFont.truetype(str(FONT_REGULAR), 28)
    f_pill = ImageFont.truetype(str(FONT_MEDIUM), 24)

    draw.text((266, 130), "Merno", font=f_title, fill=(242, 248, 247, 255))
    draw.text((108, 326), "Настройка Windows 10 и 11", font=f_sub, fill=(236, 244, 242, 255))
    draw.text((108, 382), "после переустановки", font=f_sub, fill=(236, 244, 242, 255))
    draw.text(
        (108, 456),
        "Для обычных пользователей и игроков, на русском языке",
        font=f_desc,
        fill=(157, 179, 175, 255),
    )

    cx = 108
    cy = 532
    for label in ("Бесплатно", "Без рекламы", "Открытый код"):
        cx += draw_pill(draw, cx, cy, label, f_pill) + 16

    # Round banner corners cleanly
    banner = round_with_border(canvas, radius=24, border_rgba=(138, 198, 188, 34))
    banner.save(dst_path, format="PNG", optimize=True)
    print(f"wrote {dst_path} ({dst_path.stat().st_size // 1024} KB)")


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--input", type=Path, required=True, help="Directory with raw --shot showcase PNGs")
    ap.add_argument("--output", type=Path, default=REPO_ROOT / "docs" / "images", help="Output directory")
    args = ap.parse_args()

    args.output.mkdir(parents=True, exist_ok=True)
    missing = [name for name in SHOT_MAP if not (args.input / f"{name}.png").exists()]
    if missing:
        print(f"Missing raw screenshots in {args.input}: {', '.join(missing)}")
        return 1

    for src_name, dst_name in SHOT_MAP.items():
        compose_screenshot(args.input / f"{src_name}.png", args.output / dst_name)

    compose_banner(args.input / "home.png", args.output / "banner.png")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
