"""Tạo đủ các ảnh logo mà gói MSIX / Microsoft Store cần, từ logo "Lõi sáng" (make_logo.render).

python make_store_assets.py <thư mục ra>
"""
import sys
from functools import lru_cache
from pathlib import Path

from PIL import Image

sys.path.insert(0, str(Path(__file__).parent))
from make_logo import render  # noqa: E402

SCALES = [100, 125, 150, 200, 400]


@lru_cache(maxsize=None)
def logo(size: int) -> Image.Image:
    return render(size).convert("RGBA")


def tile(w: int, h: int, frac: float) -> Image.Image:
    """Logo nằm giữa nền trong suốt, cạnh logo = frac * cạnh ngắn."""
    canvas = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    s = max(8, round(min(w, h) * frac))
    canvas.alpha_composite(logo(s), ((w - s) // 2, (h - s) // 2))
    return canvas


def main() -> None:
    out = Path(sys.argv[1] if len(sys.argv) > 1 else "store-assets")
    out.mkdir(parents=True, exist_ok=True)
    made = 0

    def save(img: Image.Image, name: str) -> None:
        nonlocal made
        img.save(out / name, optimize=True)
        made += 1

    # (tên, rộng, cao, tỉ lệ logo trong ô)
    specs = [
        ("StoreLogo", 50, 50, 1.0),
        ("Square44x44Logo", 44, 44, 1.0),
        ("Square150x150Logo", 150, 150, 0.66),
        ("Wide310x150Logo", 310, 150, 0.66),
        ("SmallTile", 71, 71, 0.75),
        ("LargeTile", 310, 310, 0.6),
        ("SplashScreen", 620, 300, 0.6),
    ]
    for name, w, h, frac in specs:
        for sc in SCALES:
            W, H = round(w * sc / 100), round(h * sc / 100)
            save(tile(W, H, frac), f"{name}.scale-{sc}.png")
    # Biểu tượng thanh tác vụ / Start: các cỡ đích, có bản "unplated" (không nền).
    for t in [16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256]:
        img = logo(t)
        save(img, f"Square44x44Logo.targetsize-{t}.png")
        save(img, f"Square44x44Logo.targetsize-{t}_altform-unplated.png")
        save(img, f"Square44x44Logo.targetsize-{t}_altform-lightunplated.png")
    print(f"done: {made} files -> {out}")


if __name__ == "__main__":
    main()
