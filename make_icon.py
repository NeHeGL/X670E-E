#!/usr/bin/env python3
"""Generate Assets/icon.png and Assets/icon.ico for X670E-E (motherboard / CPU socket)."""

from __future__ import annotations

from pathlib import Path

from PIL import Image, ImageDraw

SIZE = 1024
BG = (22, 26, 32, 255)
PCB = (24, 70, 60, 255)
TRACE = (60, 160, 130, 255)
SOCKET = (40, 44, 52, 255)
CHIP = (196, 200, 208, 255)
CHIP_DARK = (150, 154, 164, 255)
ACCENT = (230, 70, 50, 255)
PIN = (220, 180, 90, 255)


def draw_icon(size: int = SIZE) -> Image.Image:
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    s = size / 1024
    pad = int(size * 0.06)
    d.rounded_rectangle([pad, pad, size - pad, size - pad], radius=int(size * 0.19), fill=PCB)

    # traces
    w = int(18 * s)
    for y in (200, 330, 700, 830):
        d.line([(110 * s, y * s), (260 * s, y * s), (310 * s, (y + (60 if y < 512 else -60)) * s)], fill=TRACE, width=w)
        d.line([(914 * s, y * s), (764 * s, y * s), (714 * s, (y + (60 if y < 512 else -60)) * s)], fill=TRACE, width=w)
    for x in (380, 512, 644):
        d.line([(x * s, 110 * s), (x * s, 250 * s)], fill=TRACE, width=w)
        d.line([(x * s, 914 * s), (x * s, 774 * s)], fill=TRACE, width=w)
    for x, y in [(110, 200), (110, 330), (110, 700), (110, 830), (914, 200), (914, 330), (914, 700), (914, 830),
                 (380, 110), (512, 110), (644, 110), (380, 914), (512, 914), (644, 914)]:
        r = 22 * s
        d.ellipse([x * s - r, y * s - r, x * s + r, y * s + r], fill=PIN)

    # socket + pins
    d.rounded_rectangle([int(270 * s), int(270 * s), int(754 * s), int(754 * s)], radius=int(30 * s), fill=SOCKET)
    for i in range(10):
        for j in range(10):
            if 2 <= i <= 7 and 2 <= j <= 7:
                continue
            x, y = 305 + i * 46, 305 + j * 46
            d.rectangle([x * s, y * s, (x + 16) * s, (y + 16) * s], fill=PIN)

    # heat spreader
    d.rounded_rectangle([int(390 * s), int(390 * s), int(634 * s), int(634 * s)], radius=int(24 * s), fill=CHIP)
    d.rounded_rectangle([int(420 * s), int(420 * s), int(604 * s), int(604 * s)], radius=int(16 * s), outline=CHIP_DARK, width=int(8 * s))
    d.polygon([(400 * s, 400 * s), (460 * s, 400 * s), (400 * s, 460 * s)], fill=ACCENT)
    return img


def main() -> None:
    out = Path(__file__).resolve().parent / "Assets"
    out.mkdir(exist_ok=True)
    big = draw_icon()
    big.resize((256, 256), Image.LANCZOS).save(out / "icon.png")
    big.save(out / "icon.ico", sizes=[(s, s) for s in (16, 24, 32, 48, 64, 128, 256)])
    print("wrote Assets/icon.png, Assets/icon.ico")


if __name__ == "__main__":
    main()
