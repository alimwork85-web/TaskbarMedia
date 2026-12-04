"""Turns the Blender renders (assets/blender/out, from render.py) into the app's files:
- assets/app-icon.png: the 3D icon at 512, with a soft drop shadow
- TaskbarMedia/app.ico: only its 256 entry is replaced (by that PNG at 256); the 16..128 entries are copied byte for byte
- TaskbarMedia/Art/no-cover-disc.jpg, no-cover-square.jpg: the default covers (opaque, so JPEG keeps them small)
Run: python assets/blender/make_assets.py
"""
import io, struct
from pathlib import Path
from PIL import Image, ImageFilter

ROOT = Path(__file__).resolve().parents[2]
OUT = Path(__file__).resolve().parent / "out"
ICO = ROOT / "TaskbarMedia" / "app.ico"
ART = ROOT / "TaskbarMedia" / "Art"


def shadowed(layer, size):
    """The render keeps the flat icon's footprint (10..246 of 256); the shadow falls in the margin below it."""
    icon = layer.resize((size, size), Image.Resampling.LANCZOS)
    shadow = Image.new("RGBA", (size, size), (60, 8, 34, 0))
    shadow.paste((60, 8, 34, 255), (0, round(size * 0.016)), icon.getchannel("A").point(lambda a: a * 0.5))
    out = shadow.filter(ImageFilter.GaussianBlur(size * 0.014))
    out.alpha_composite(icon)
    return out


def png(im):
    buf = io.BytesIO()
    im.save(buf, "PNG", optimize=True)
    return buf.getvalue()


def ico_entries(data):
    """[(width, entry header bytes 0..12, image bytes)] of an .ico."""
    count = struct.unpack_from("<H", data, 4)[0]
    entries = []
    for i in range(count):
        head = data[6 + 16 * i: 6 + 16 * i + 16]
        size, offset = struct.unpack_from("<II", head, 8)
        entries.append((head[0] or 256, head[:8], data[offset: offset + size]))
    return entries


def write_ico(entries):
    out, offset = [struct.pack("<HHH", 0, 1, len(entries))], 6 + 16 * len(entries)
    for _, head, body in entries:
        out.append(head + struct.pack("<II", len(body), offset))
        offset += len(body)
    return b"".join(out) + b"".join(body for _, _, body in entries)


if __name__ == "__main__":
    big = shadowed(Image.open(OUT / "icon-layer.png").convert("RGBA"), 512)
    big.save(ROOT / "assets" / "app-icon.png", optimize=True)

    old = ico_entries(ICO.read_bytes())
    small = [e for e in old if e[0] < 256]
    entry256 = (256, old[-1][1], png(big.resize((256, 256), Image.Resampling.LANCZOS)))  # same header as before
    ICO.write_bytes(write_ico(small + [entry256]))

    new = ico_entries(ICO.read_bytes())
    assert [e[0] for e in new] == [e[0] for e in old], "same sizes as before"
    assert all(a == b for a, b in zip(small, new)), "16..128 entries unchanged byte for byte"
    assert Image.open(io.BytesIO(new[-1][2])).size == (256, 256)

    ART.mkdir(exist_ok=True)
    for name, size in (("disc", 256), ("square", 320)):
        im = Image.open(OUT / f"cover-{name}.png").convert("RGB").resize((size, size), Image.Resampling.LANCZOS)
        im.save(ART / f"no-cover-{name}.jpg", quality=90, optimize=True)
    print("ok:", [e[0] for e in new], {p.name: p.stat().st_size for p in [ICO, ROOT / "assets" / "app-icon.png", *ART.iterdir()]})
