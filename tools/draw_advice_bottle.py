"""Draws art/advice_bottle.png, the card suggestions icon: a hot sauce bottle. The mod's own drawing, so it can be
changed here and redrawn. Needs Pillow: `python tools/draw_advice_bottle.py`."""
from pathlib import Path

from PIL import Image, ImageDraw

OUT = Path(__file__).resolve().parent.parent / "art" / "advice_bottle.png"
HEIGHT, TILT, SS = 128, 18, 4  # pixels tall, degrees leaning right, supersampling


def bez(p0, p1, p2, p3, n=48):
    out = []
    for i in range(n + 1):
        t = i / n
        a, b, c, d = (1 - t) ** 3, 3 * (1 - t) ** 2 * t, 3 * (1 - t) * t * t, t ** 3
        out.append((a * p0[0] + b * p1[0] + c * p2[0] + d * p3[0], a * p0[1] + b * p1[1] + c * p2[1] + d * p3[1]))
    return out


def path(start, segs):
    """A point is a straight line to it; three points are a curve (two handles, then the end)."""
    pts, cur = [start], start
    for s in segs:
        if isinstance(s[0], tuple):
            pts += bez(cur, *s)[1:]
            cur = s[2]
        else:
            pts.append(s)
            cur = s
    return pts


# On a 100 x 200 grid, upright.
OUTLINE = path((37, 6), [(63, 6), (63, 26), (60, 26), (60, 70), ((60, 86), (78, 84), (78, 104)), (78, 184),
                         ((78, 190), (76, 193), (70, 193)), (30, 193), ((24, 193), (22, 190), (22, 184)), (22, 104),
                         ((22, 84), (40, 86), (40, 70)), (40, 26), (37, 26), (37, 6)])
FLAME = path((51, 122), [((54, 135), (68, 141), (66, 157)), ((65, 167), (58, 172), (50, 172)),
                         ((42, 172), (34, 167), (34, 156)), ((34, 148), (40, 145), (41, 137)),
                         ((44, 141), (47, 141), (47, 135)), ((47, 130), (49, 126), (51, 122))])


def draw():
    k = 512 * SS / 200
    size = (int(100 * k), int(200 * k))
    at = lambda pts: [(x * k, y * k) for x, y in pts]  # noqa: E731
    box = lambda x0, y0, x1, y1: (x0 * k, y0 * k, x1 * k, y1 * k)  # noqa: E731

    inside = Image.new("RGBA", size, (0, 0, 0, 0))
    d = ImageDraw.Draw(inside)
    d.rectangle(box(0, 0, 100, 200), fill=(216, 62, 28, 255))               # sauce
    d.rectangle(box(66, 104, 100, 200), fill=(176, 40, 20, 255))            # its shaded side
    d.rectangle(box(30, 0, 70, 64), fill=(246, 194, 28, 255))               # cap and neck band
    d.rectangle(box(54, 0, 70, 64), fill=(214, 160, 16, 255))
    d.rectangle(box(0, 114, 100, 180), fill=(22, 18, 20, 255))              # label
    d.polygon(at(FLAME), fill=(255, 122, 24, 255))
    d.polygon(at([(50 + (x - 50) * 0.5, 168 + (y - 168) * 0.55) for x, y in FLAME]), fill=(255, 214, 64, 255))
    d.rounded_rectangle(box(27, 100, 31, 111), radius=2 * k, fill=(255, 236, 226, 255))   # glints
    d.rounded_rectangle(box(43, 30, 46, 58), radius=1.5 * k, fill=(255, 240, 190, 255))

    mask = Image.new("L", size, 0)
    ImageDraw.Draw(mask).polygon(at(OUTLINE), fill=255)
    im = Image.new("RGBA", size, (0, 0, 0, 0))
    im.paste(inside, (0, 0), mask)
    d = ImageDraw.Draw(im)
    d.line(at([(37, 26), (63, 26)]), fill=(60, 30, 8, 255), width=int(2.5 * k))
    d.line(at(OUTLINE), fill=(40, 16, 10, 255), width=int(5 * k), joint="curve")

    im = im.rotate(-TILT, resample=Image.BICUBIC, expand=True)
    im = im.crop(im.getbbox())
    return im.resize((round(im.width * HEIGHT / im.height), HEIGHT), Image.LANCZOS)


if __name__ == "__main__":
    OUT.parent.mkdir(exist_ok=True)
    draw().save(OUT)
    print("wrote", OUT)
