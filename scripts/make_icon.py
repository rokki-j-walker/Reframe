"""Build Assets/reframe.ico (and reframe.png preview) from the rendered source.

Run via scripts/make_icon.ps1 (it extracts the title-bar glyph, renders
Assets/reframe-source.png and then calls this script).

The icon IS the in-app title-bar glyph (MaterialDesign PackIcon Kind="Wallpaper",
AppPrimaryBrush #7AA7FF on the dark window background) - see MainWindow.xaml.

Output: Assets/reframe.ico with the same frame set the old icon had
(16/24/32/48/64/128/256) plus Assets/reframe.png (256) for previews.
"""

from __future__ import annotations

from pathlib import Path

from PIL import Image

SIZES = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]


def main() -> None:
    assets = Path(__file__).resolve().parent.parent / "Assets"
    source = assets / "reframe-source.png"
    if not source.exists():
        raise SystemExit(
            f"{source} not found - run scripts/make_icon.ps1 to render it"
        )

    icon = Image.open(source).convert("RGBA")
    if icon.size != (512, 512):
        raise SystemExit(f"unexpected source size {icon.size}, want 512x512")

    # Pillow resizes the base image for every requested .ico frame.
    icon.save(
        assets / "reframe.ico",
        format="ICO",
        sizes=SIZES,
    )
    icon.resize((256, 256), Image.LANCZOS).save(assets / "reframe.png")

    # Pillow has no stable public API for ICO frames - read the ICONDIR
    # header instead (6 bytes: reserved, type, count).
    with open(assets / "reframe.ico", "rb") as fh:
        header = fh.read(6)
    frames = int.from_bytes(header[4:6], "little")
    print(f"written: {assets / 'reframe.ico'} frames={frames}")


if __name__ == "__main__":
    main()
