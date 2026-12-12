"""Generates the multi-resolution Ray2RCS application icon (icon.ico).

Depicts a leveled CAD coordinate frame (X/Y/Z axes + squared crop box) containing
LiDAR point cloud dots on a deep slate rounded tile.
"""
import math
import os
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "icon.ico")


def render_base(size: int = 512) -> Image.Image:
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    pad = int(size * 0.05)
    rad = int(size * 0.20)
    # Dark slate background tile with subtle cyan border
    d.rounded_rectangle(
        [pad, pad, size - pad, size - pad],
        radius=rad,
        fill=(18, 24, 34, 255),
        outline=(56, 189, 248, 230),
        width=max(2, int(size * 0.028)),
    )

    # Isometric cube projection helpers
    cx, cy = size * 0.50, size * 0.54
    r = size * 0.30

    def iso(nx: float, ny: float, nz: float):
        # nx, ny in [-1, 1], nz in [-1, 1]
        ang = math.radians(30)
        sx = cx + (nx - ny) * math.cos(ang) * r * 0.92
        sy = cy + (nx + ny) * math.sin(ang) * r * 0.92 - nz * r * 0.85
        return (sx, sy)

    # Back wireframe edges (subtle slate)
    back_color = (71, 85, 105, 180)
    w_thin = max(2, int(size * 0.018))
    p000 = iso(-1, -1, -0.7)
    p100 = iso(1, -1, -0.7)
    p010 = iso(-1, 1, -0.7)
    p110 = iso(1, 1, -0.7)
    p001 = iso(-1, -1, 0.85)
    p101 = iso(1, -1, 0.85)
    p011 = iso(-1, 1, 0.85)
    p111 = iso(1, 1, 0.85)

    for a, b in [(p000, p100), (p000, p010), (p000, p001)]:
        d.line([a, b], fill=back_color, width=w_thin)

    # LiDAR point cloud cluster inside the squared bounding box
    pts = [
        (-0.65, -0.65, -0.45, (56, 189, 248)),
        (-0.20, -0.70, -0.35, (56, 189, 248)),
        (0.35, -0.68, -0.25, (34, 211, 238)),
        (0.72, -0.55, -0.10, (52, 211, 153)),
        (-0.70, -0.15, -0.15, (56, 189, 248)),
        (-0.15, -0.10, 0.05, (96, 165, 250)),
        (0.35, -0.12, 0.20, (52, 211, 153)),
        (0.70, 0.15, 0.30, (167, 243, 208)),
        (-0.62, 0.45, 0.15, (96, 165, 250)),
        (-0.10, 0.55, 0.35, (56, 189, 248)),
        (0.42, 0.52, 0.52, (250, 204, 21)),
        (-0.35, 0.15, 0.58, (250, 204, 21)),
        (0.10, -0.35, 0.48, (52, 211, 153)),
    ]
    dot_r = size * 0.033
    for nx, ny, nz, rgb in pts:
        px, py = iso(nx, ny, nz)
        d.ellipse([px - dot_r, py - dot_r, px + dot_r, py + dot_r], fill=(*rgb, 245))

    # Front squared CAD crop box edges (amber / cyan)
    box_color = (250, 204, 21, 235)
    w_box = max(3, int(size * 0.024))
    front_edges = [
        (p001, p101), (p001, p011), (p101, p111), (p011, p111),
        (p100, p101), (p010, p011), (p110, p111),
    ]
    for a, b in front_edges:
        d.line([a, b], fill=box_color, width=w_box)

    # Coordinate triad at lower-left positive origin corner (p010 -> X red, Y green, Z cyan)
    w_axis = max(4, int(size * 0.034))
    origin = p010
    d.line([origin, p110], fill=(248, 113, 113, 255), width=w_axis)   # +X
    d.line([origin, p000], fill=(74, 222, 128, 255), width=w_axis)    # +Y
    d.line([origin, p011], fill=(56, 189, 248, 255), width=w_axis)    # +Z (Up)
    orad = size * 0.038
    d.ellipse([origin[0] - orad, origin[1] - orad, origin[0] + orad, origin[1] + orad], fill=(255, 255, 255, 255))

    return img


def main():
    base = render_base(512)
    sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]
    frames = [base.resize(s, Image.Resampling.LANCZOS) for s in sizes]
    frames[-1].save(OUT, format="ICO", sizes=sizes, append_images=frames[:-1])
    print("Wrote icon:", OUT)


if __name__ == "__main__":
    main()
