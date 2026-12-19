"""Vẽ logo "Lõi sáng" của trình duyệt HD và xuất hd.ico (16-256) cùng các ảnh PNG.

Một tia sáng lao vòng quanh lõi sáng ở giữa, trên nền tròn đêm sâu; đầu tia rực sáng,
đuôi mờ dần, vài vệt sao bay qua. Ở cỡ 16-32 px vòng được vẽ dày hơn, bỏ chi tiết nhỏ.

Chạy: python make_logo.py <thư_mục_ra>
"""
import io
import math
import struct
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageFilter

TILT = math.radians(-24)


def lerp(a, b, t):
    return a + (b - a) * t


def hexc(h):
    h = h.lstrip("#")
    return np.array([int(h[i:i + 2], 16) / 255 for i in (0, 2, 4)], dtype=np.float32)


def gradient(stops, t):
    """Màu tại t (0..1) trên dải nhiều điểm màu [(vị_trí, màu)]."""
    for (p0, c0), (p1, c1) in zip(stops, stops[1:]):
        if t <= p1:
            k = 0 if p1 == p0 else (t - p0) / (p1 - p0)
            return lerp(c0, c1, k)
    return stops[-1][1]


class Canvas:
    """Ảnh RGBA số thực (đã nhân sẵn alpha), toạ độ chuẩn hoá: tâm (0,0), bán kính 1."""

    def __init__(self, px):
        self.px = px
        self.rgb = np.zeros((px, px, 3), np.float32)
        self.a = np.zeros((px, px), np.float32)
        c = (np.arange(px, dtype=np.float32) + 0.5) / px * 2 - 1
        self.x, self.y = np.meshgrid(c, c)

    def to_px(self, v):
        return (v + 1) / 2 * self.px

    def over(self, rgb, a, box=None):
        """Phủ lớp màu rgb (HxWx3, chưa nhân alpha) với độ phủ a lên ảnh."""
        if box is None:
            sl = (slice(None), slice(None))
        else:
            sl = (slice(box[1], box[3]), slice(box[0], box[2]))
        a = np.clip(a, 0, 1)
        self.rgb[sl] = rgb * a[..., None] + self.rgb[sl] * (1 - a[..., None])
        self.a[sl] = a + self.a[sl] * (1 - a)

    def add(self, rgb, a):
        """Cộng ánh sáng (phát sáng), không che."""
        self.rgb += rgb * a[..., None]
        self.a = np.clip(self.a + a, 0, 1)

    def disc(self, cx, cy, r, color, alpha=1.0):
        """Chấm tròn khử răng cưa, chỉ tính trong khung bao quanh."""
        aa = 1.5 / self.px * 2
        x0 = max(int(self.to_px(cx - r - aa)) - 1, 0)
        x1 = min(int(self.to_px(cx + r + aa)) + 2, self.px)
        y0 = max(int(self.to_px(cy - r - aa)) - 1, 0)
        y1 = min(int(self.to_px(cy + r + aa)) + 2, self.px)
        if x1 <= x0 or y1 <= y0:
            return
        xs, ys = self.x[y0:y1, x0:x1], self.y[y0:y1, x0:x1]
        d = np.sqrt((xs - cx) ** 2 + (ys - cy) ** 2)
        a = np.clip((r - d) / aa + 0.5, 0, 1) * alpha
        rgb = np.broadcast_to(color, a.shape + (3,))
        self.over(rgb, a, (x0, y0, x1, y1))

    def image(self):
        a = np.clip(self.a, 0, 1)
        rgb = np.where(a[..., None] > 1e-6, self.rgb / np.maximum(a[..., None], 1e-6), 0)
        out = np.dstack([np.clip(rgb, 0, 1), a])
        return Image.fromarray((out * 255 + 0.5).astype(np.uint8), "RGBA")


def blur_layer(canvas_px, draw, radius_px):
    """Vẽ một lớp riêng rồi làm nhoè (để tạo quầng sáng)."""
    layer = Canvas(canvas_px)
    draw(layer)
    img = layer.image().filter(ImageFilter.GaussianBlur(radius_px))
    arr = np.asarray(img).astype(np.float32) / 255
    return arr[..., :3], arr[..., 3]


def orbit_point(theta, rx, ry):
    x, y = rx * math.cos(theta), ry * math.sin(theta)
    c, s = math.cos(TILT), math.sin(TILT)
    return x * c - y * s, x * s + y * c


def render(size):
    small = size <= 32
    tiny = size <= 20
    ss = 8 if size <= 64 else 4
    px = size * ss
    cv = Canvas(px)
    r2 = cv.x ** 2 + cv.y ** 2
    rr = np.sqrt(r2)

    # 1. Nền tròn đêm sâu: dải xanh đen nhiều lớp, sáng nhẹ lệch phía trên trái.
    R = 0.98 if small else 0.96
    aa = 2.0 / px * 2
    disc_a = np.clip((R - rr) / aa + 0.5, 0, 1)
    d_off = np.sqrt((cv.x + 0.25) ** 2 + (cv.y + 0.3) ** 2) / 1.5
    bg_stops = [(0.0, hexc("#22357f")), (0.35, hexc("#111c52")),
                (0.75, hexc("#080e2e")), (1.0, hexc("#03061a"))]
    t = np.clip(d_off, 0, 1)
    bg = np.zeros((px, px, 3), np.float32)
    for (p0, c0), (p1, c1) in zip(bg_stops, bg_stops[1:]):
        m = (t >= p0) & (t <= p1)
        k = ((t - p0) / (p1 - p0))[m][:, None]
        bg[m] = c0 + (c1 - c0) * k
    cv.over(bg, disc_a)
    if not small:
        # Viền trong mảnh, sáng dần về phía trên: tạo chiều sâu như mặt kính.
        rim = np.clip(1 - np.abs(rr - (R - 0.025)) / 0.018, 0, 1)
        rim *= np.clip(0.55 - cv.y * 0.45, 0.05, 1) * 0.55
        cv.add(np.broadcast_to(hexc("#4c6cff"), rim.shape + (3,)), rim * disc_a)

    # 2. Vệt sao bay qua (chỉ ở cỡ lớn).
    if size >= 48:
        streaks = [(-0.62, -0.38, 0.30), (0.40, -0.70, 0.22), (0.58, 0.48, 0.26),
                   (-0.35, 0.66, 0.18), (0.70, -0.12, 0.14)]
        ang = math.radians(205)
        for sx, sy, ln in streaks:
            n = 40
            for i in range(n):
                k = i / (n - 1)
                x = sx + math.cos(ang) * ln * (1 - k)
                y = sy + math.sin(ang) * ln * (1 - k)
                w = lerp(0.002, 0.009, k)
                col = lerp(hexc("#5f7dff"), hexc("#e9f6ff"), k)
                cv.disc(x, y, w, col, alpha=lerp(0.0, 0.85, k ** 1.6))

    # Quỹ đạo của tia sáng: elip nghiêng, đuôi ở sau lõi, đầu ở trước.
    rx, ry = (0.66, 0.66) if tiny else ((0.64, 0.50) if small else (0.68, 0.42))
    sweep = math.radians(300 if small else 290)
    end = math.radians(4 if small else -6)
    start = end - sweep
    n = 900 if not small else 500
    w0, w1 = (0.06, 0.15) if tiny else ((0.035, 0.12) if small else (0.005, 0.055))
    ray_stops = [(0.0, hexc("#5b2cff")), (0.35, hexc("#2f6bff")),
                 (0.7, hexc("#2fd8ff")), (0.92, hexc("#bff6ff")), (1.0, hexc("#ffffff"))]

    def ray_samples():
        for i in range(n):
            k = i / (n - 1)
            th = start + sweep * k
            x, y = orbit_point(th, rx, ry)
            behind = math.sin(th) < 0  # nửa trên của elip nằm sau lõi
            a = (k ** (0.9 if small else 1.7)) * (0.95 if small else 1.0)
            if small:
                a = max(a, 0.35)
            yield k, x, y, behind, lerp(w0, w1, k ** 1.3), gradient(ray_stops, k), a

    def draw_ray(layer, which, width_mul=1.0, alpha_mul=1.0):
        for k, x, y, behind, w, col, a in ray_samples():
            if which == "back" and not behind or which == "front" and behind:
                continue
            layer.disc(x, y, w * width_mul, col, a * alpha_mul)

    def glow(which, radius, width_mul, alpha_mul):
        rgb, a = blur_layer(px, lambda L: draw_ray(L, which, width_mul, alpha_mul), radius)
        cv.add(rgb, a)

    # 3a. Nửa tia ở phía sau lõi.
    if not small:
        glow("back", px * 0.03, 2.2, 0.45)
    draw_ray(cv, "back", alpha_mul=0.9)

    # 4. Lõi sáng: quầng xanh, khối cầu trắng xanh, chấm sáng phản chiếu.
    core_r = 0.24 if tiny else (0.21 if small else 0.16)
    halo = np.exp(-r2 / (2 * (core_r * (1.6 if small else 2.1)) ** 2))
    cv.add(np.broadcast_to(hexc("#2a8cff"), halo.shape + (3,)), halo * (0.55 if small else 0.7))
    sphere_a = np.clip((core_r - rr) / aa + 0.5, 0, 1)
    tc = np.clip(np.sqrt((cv.x + core_r * 0.3) ** 2 + (cv.y + core_r * 0.35) ** 2) / (core_r * 1.3), 0, 1)
    core_stops = [(0.0, hexc("#ffffff")), (0.35, hexc("#d9fbff")),
                  (0.7, hexc("#5fdcff")), (1.0, hexc("#1f6bff"))]
    core = np.zeros((px, px, 3), np.float32)
    for (p0, c0), (p1, c1) in zip(core_stops, core_stops[1:]):
        m = (tc >= p0) & (tc <= p1)
        k = ((tc - p0) / (p1 - p0))[m][:, None]
        core[m] = c0 + (c1 - c0) * k
    cv.over(core, sphere_a)
    if not small:
        inner = np.exp(-((cv.x + 0.04) ** 2 + (cv.y + 0.05) ** 2) / (2 * 0.035 ** 2))
        cv.add(np.broadcast_to(hexc("#ffffff"), inner.shape + (3,)), inner * 0.6)

    # 3b. Nửa tia phía trước lõi, có quầng sáng.
    if not small:
        glow("front", px * 0.035, 2.4, 0.55)
    draw_ray(cv, "front")

    # 5. Đầu tia rực sáng: quầng lớn và tia chữ thập.
    hx, hy = orbit_point(end, rx, ry)
    dh = np.sqrt((cv.x - hx) ** 2 + (cv.y - hy) ** 2)
    bloom_r = 0.13 if small else 0.10
    bloom = np.exp(-(dh ** 2) / (2 * bloom_r ** 2))
    cv.add(np.broadcast_to(hexc("#7fe8ff"), bloom.shape + (3,)), bloom * (0.65 if small else 0.8))
    hot = np.exp(-(dh ** 2) / (2 * (bloom_r * (0.33 if small else 0.24)) ** 2))
    cv.add(np.broadcast_to(hexc("#ffffff"), hot.shape + (3,)), hot)
    if size >= 48:
        for ang, ln in ((0, 0.26), (math.pi / 2, 0.2)):
            ux, uy = math.cos(ang + TILT), math.sin(ang + TILT)
            along = (cv.x - hx) * ux + (cv.y - hy) * uy
            across = -(cv.x - hx) * uy + (cv.y - hy) * ux
            flare = np.exp(-(across ** 2) / (2 * 0.006 ** 2)) * np.clip(1 - np.abs(along) / ln, 0, 1) ** 2
            cv.add(np.broadcast_to(hexc("#e8fbff"), flare.shape + (3,)), flare * 0.85)

    # Ánh sáng không tràn ra ngoài đĩa nền.
    cv.rgb *= disc_a[..., None]
    cv.a = np.minimum(cv.a, disc_a)
    img = cv.image()
    return img.resize((size, size), Image.LANCZOS)


def write_ico(path, images):
    """ICO với mỗi cỡ một ảnh PNG riêng (Windows Vista trở lên đọc được)."""
    blobs = []
    for im in images:
        b = io.BytesIO()
        im.save(b, "PNG", optimize=True)
        blobs.append(b.getvalue())
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries = b""
    for im, blob in zip(images, blobs):
        w = im.width if im.width < 256 else 0
        entries += struct.pack("<BBBBHHII", w, w, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
    Path(path).write_bytes(header + entries + b"".join(blobs))


def main():
    out = Path(sys.argv[1] if len(sys.argv) > 1 else ".")
    out.mkdir(parents=True, exist_ok=True)
    sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
    images = [render(s) for s in sizes]
    write_ico(out / "hd.ico", images)
    for im in images:
        if im.width in (32, 64, 256):
            im.save(out / f"logo-{im.width}.png")
    render(512).save(out / "logo-512.png")
    # Bảng xem trước mọi cỡ trên nền tối và nền sáng.
    sheet = Image.new("RGBA", (sum(sizes) + 12 * len(sizes) + 12, 2 * 256 + 36), (32, 32, 36, 255))
    light = Image.new("RGBA", (sheet.width, 256 + 12), (240, 240, 244, 255))
    sheet.paste(light, (0, 256 + 24))
    x = 12
    for im in images:
        sheet.alpha_composite(im, (x, 12))
        sheet.alpha_composite(im, (x, 256 + 30))
        x += im.width + 12
    sheet.save(out / "logo-preview.png")
    print("done:", out / "hd.ico")


if __name__ == "__main__":
    main()
