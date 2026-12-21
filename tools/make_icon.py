"""Generates the Folio application icon (assets/folio.png and assets/folio.ico).

Usage: py tools/make_icon.py
Requires: Pillow (developer machine only).
"""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "assets"
ASSETS.mkdir(exist_ok=True)

S = 1024  # master size


def lerp(a, b, t):
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(len(a)))


def gradient(size, c0, c1, diagonal=True):
    img = Image.new("RGB", (size, size))
    px = img.load()
    for y in range(size):
        for x in range(size):
            t = (x + y) / (2 * (size - 1)) if diagonal else y / (size - 1)
            px[x, y] = lerp(c0, c1, t)
    return img


def rounded_mask(size, box, radius):
    m = Image.new("L", (size, size), 0)
    d = ImageDraw.Draw(m)
    d.rounded_rectangle(box, radius=radius, fill=255)
    return m


def make_master():
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

    # --- rounded square background with a blue -> indigo gradient
    margin = int(S * 0.045)
    radius = int(S * 0.225)
    bg_box = (margin, margin, S - margin, S - margin)
    bg = gradient(S, (59, 130, 246), (67, 56, 202)).convert("RGBA")
    # soft diagonal sheen top-left
    sheen = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    sd = ImageDraw.Draw(sheen)
    sd.ellipse((-S * 0.25, -S * 0.35, S * 0.75, S * 0.55), fill=(125, 211, 252, 115))
    sheen = sheen.filter(ImageFilter.GaussianBlur(S * 0.09))
    bg = Image.alpha_composite(bg, sheen)
    mask = rounded_mask(S, bg_box, radius)
    img.paste(bg, (0, 0), mask)

    # subtle inner border highlight
    border = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    bd = ImageDraw.Draw(border)
    bd.rounded_rectangle(bg_box, radius=radius, outline=(255, 255, 255, 70), width=max(4, S // 128))
    img = Image.alpha_composite(img, border)

    # --- white document with a folded corner
    px0, py0 = int(S * 0.285), int(S * 0.195)
    px1, py1 = int(S * 0.715), int(S * 0.805)
    fold = int(S * 0.165)
    rad = int(S * 0.055)
    page = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    pd = ImageDraw.Draw(page)
    # shadow under the page
    shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    shd = ImageDraw.Draw(shadow)
    shd.rounded_rectangle((px0, py0 + int(S * 0.02), px1, py1 + int(S * 0.03)), radius=rad, fill=(15, 23, 42, 110))
    shadow = shadow.filter(ImageFilter.GaussianBlur(S * 0.028))
    img = Image.alpha_composite(img, shadow)

    # page silhouette: rounded body with cut corner
    pd.rounded_rectangle((px0, py0, px1, py1), radius=rad, fill=(255, 255, 255, 255))
    # cut the top-right corner
    pd.polygon([(px1 - fold, py0 - 2), (px1 + 2, py0 - 2), (px1 + 2, py0 + fold)], fill=(0, 0, 0, 0))
    img = Image.alpha_composite(img, page)

    # the fold flap
    flap = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    fd = ImageDraw.Draw(flap)
    fd.polygon(
        [(px1 - fold, py0), (px1 - fold, py0 + fold - rad // 2), (px1, py0 + fold)],
        fill=(191, 219, 254, 255),
    )
    fd.ellipse((px1 - fold - rad // 2, py0 + fold - rad, px1 - fold + rad // 2, py0 + fold), fill=(191, 219, 254, 255))
    fd.ellipse((px1 - fold - rad // 2, py0 + fold - rad // 2, px1 - fold + rad // 2, py0 + fold + rad // 2), fill=(255, 255, 255, 255))
    # soften: repaint the flap region as a clean triangle with rounded inner corner
    flap = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    fd = ImageDraw.Draw(flap)
    fd.polygon([(px1 - fold, py0), (px1 - fold, py0 + fold), (px1, py0 + fold)], fill=(219, 234, 254, 255))
    fd.polygon([(px1 - fold + int(S * 0.012), py0 + int(S * 0.004)), (px1 - fold + int(S * 0.012), py0 + fold - int(S * 0.02)), (px1 - int(S * 0.02), py0 + fold - int(S * 0.012))], fill=(147, 197, 253, 255))
    img = Image.alpha_composite(img, flap)

    # --- text lines on the page
    lines = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ld = ImageDraw.Draw(lines)
    lx0, lx1 = px0 + int(S * 0.062), px1 - int(S * 0.062)
    line_h = int(S * 0.038)
    ys = [int(S * 0.455), int(S * 0.545), int(S * 0.635)]
    widths = [1.0, 0.82, 0.60]
    for y, w in zip(ys, widths):
        ld.rounded_rectangle((lx0, y, lx0 + (lx1 - lx0) * w, y + line_h), radius=line_h // 2, fill=(59, 130, 246, 255))
    # small accent "read" pill at the last line
    y = ys[-1]
    ld.rounded_rectangle((lx0, y, lx0 + int((lx1 - lx0) * 0.22), y + line_h), radius=line_h // 2, fill=(99, 102, 241, 255))
    # second segment of the last line
    ld.rounded_rectangle((lx0 + int((lx1 - lx0) * 0.30), y, lx1, y + line_h), radius=line_h // 2, fill=(147, 197, 253, 255))
    img = Image.alpha_composite(img, lines)

    return img


def main():
    master = make_master()
    master.save(ASSETS / "folio.png", "PNG")
    master.save(ASSETS / "folio-256.png", "PNG")

    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    frames = []
    for s in sizes:
        # Pillow resizes RGBA with premultiplied alpha since 9.x
        frames.append(master.resize((s, s), Image.LANCZOS))
    frames[-1].save(ASSETS / "folio.ico", format="ICO", sizes=[(s, s) for s in sizes], append_images=frames[:-1])
    print("icon written:", (ASSETS / "folio.ico").stat().st_size, "bytes; png:", (ASSETS / "folio.png").stat().st_size)


if __name__ == "__main__":
    main()
