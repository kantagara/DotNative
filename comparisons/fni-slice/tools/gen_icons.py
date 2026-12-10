#!/usr/bin/env python3
"""Rasterizes FaliNamIgrac's SVG icons and its tab bar shape into PNGs in Shared/Assets, so all
four apps draw the same pixels and none needs an SVG library. macOS only (uses sips).

Usage: python3 comparisons/fni-slice/tools/gen_icons.py
"""
import pathlib, re, subprocess, tempfile

ROOT = pathlib.Path(__file__).resolve().parents[3]
SVG = ROOT / "Samples/FaliNamIgrac/Resources/Assets/svg"
OUT = ROOT / "comparisons/fni-slice/Shared/Assets"
# Foreground of FniTheme (Core/Ui/FniTheme.cs): the tab icons are tinted with it.
INK = {"dark": "#D9D9D9", "light": "#262626"}
SCALE = 3


def render(svg_text, width, height, target):
    with tempfile.NamedTemporaryFile("w", suffix=".svg", delete=False) as f:
        f.write(svg_text)
    target.parent.mkdir(parents=True, exist_ok=True)
    subprocess.run(["sips", "-s", "format", "png", "-z", str(round(height * SCALE)), str(round(width * SCALE)),
                    f.name, "--out", str(target)], check=True, capture_output=True)
    pathlib.Path(f.name).unlink()


# Tab icons (HomeTabBar.cs: 24pt high, games is 24:27 wide), one per theme.
for name, (w, h) in {"home": (24, 24), "games": (24 * 24 / 27, 24), "chat": (24, 24)}.items():
    source = (SVG / f"{name}.svg").read_text()
    for theme, ink in INK.items():
        tinted = re.sub(r'fill="#[0-9A-Fa-f]{6}"', f'fill="{ink}"', source)
        render(tinted, w, h, OUT / f"icons/tab_{name}_{theme}.png")

# "All sports" keeps its own colours (HomeFilters.cs, 20pt).
render((SVG / "all_sports.svg").read_text(), 20, 20, OUT / "icons/all_sports.png")

# Tab bar background (HomeTabBar.cs NavigationShape) at the reference size: 402 x (98 + 34) pt.
W, H, R = 402, 132, 1
center, corner = W / 2, 32 * R
notch = (f"H {center - 52 * R} C {center - 36 * R} 0 {center - 38 * R} {34 * R} {center} {34 * R} "
         f"C {center + 38 * R} {34 * R} {center + 36 * R} 0 {center + 52 * R} 0")
for theme, (fill, stroke) in {"dark": ("#262626", "#4a4a4a"), "light": ("#ffffff", "#e6e8ea")}.items():
    for suffix, top in (("", ""), ("_notch", notch)):
        shape = (f"<svg xmlns='http://www.w3.org/2000/svg' width='{W}' height='{H}' viewBox='0 0 {W} {H}'>"
                 f"<path d='M 0 {H} V {corner} Q 0 0 {corner} 0 {top} H {W - corner} Q {W} 0 {W} {corner} V {H} Z' "
                 f"fill='{fill}' stroke='{stroke}' stroke-width='1'/></svg>")
        render(shape, W, H, OUT / f"images/tab_bar_{theme}{suffix}.png")
print("done")
