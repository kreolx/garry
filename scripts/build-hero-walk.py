"""Builds the hero walk sheets: a pronounced 8-frame step for both genders.

Every layer (base, robe, hat, wand) goes through the same warp, so any mix of
equipment stays aligned. The first frame of the original sheets is the pose
source; boots and legs are drawn into the base layer, underneath the robe.
Originals are read from git, so running the script again is always safe.

  uv run --with pillow python scripts/build-hero-walk.py [--out DIR]
"""
import argparse
import io
import subprocess
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

from PIL import Image, ImageDraw

REPO = Path(__file__).resolve().parent.parent
HERO = "client/public/hero"
SOURCE_REF = "71172242"  # last commit with the original walk sheets
SIZE, FRAMES = 96, 8
WAIST = 60
HEM_RAISE = 6  # robe is this much shorter while walking, so the legs show

HEM = {
    "female": {"down": 86, "up": 85, "left": 86, "right": 86},
    "male": {"down": 86, "up": 84, "left": 84, "right": 84},
}
SOLE = {"female": 93, "male": 92}
CENTER = {
    "female": {"down": 49, "up": 50, "left": 48, "right": 48},
    "male": {"down": 49, "up": 50, "left": 48, "right": 49},
}
FOOT_SPREAD = 8

# o outline, f fill, h highlight, s sole, l leg
PALETTES = {
    "female": {"o": (20, 16, 60), "f": (66, 60, 116), "h": (112, 104, 168), "s": (38, 30, 52), "l": (48, 40, 84)},
    "male": {"o": (14, 8, 30), "f": (62, 42, 58), "h": (112, 80, 84), "s": (30, 20, 30), "l": (34, 28, 62)},
}

SIDE_FLAT = [
    ".ooooooo.....",
    ".offhhfo.....",
    ".offfhfo.....",
    ".offfffooo...",
    ".offfffhhfoo.",
    "offfffffffffo",
    "osssssssssss" + "o",
    ".oooooooooooo",
]
SIDE_HEEL = [
    "..oooooo.....",
    ".offhhfo..oo.",
    ".offfhfoooffo",
    ".offffffhhffo",
    "offffffffffso",
    "offfffffsssoo",
    "ossssssooo...",
    ".oooooo......",
]
SIDE_TOE = [
    "..oooo.......",
    ".offhhoo.....",
    "offfffhfoo...",
    "osffffffhfo..",
    ".osfffffffoo.",
    "..osffffffffo",
    "...oossffffso",
    ".....oooooooo",
]
FRONT = [
    ".ooooooo.",
    ".offhhfo.",
    ".offfhfo.",
    ".offfffo.",
    "offhhhffo",
    "offfhfffo",
    "offfffffo",
    "osssssss" + "o",
    ".ooooooo.",
]
FRONT_LIFTED = [
    ".ooooooo.",
    ".offhhfo.",
    "offfhfffo",
    "offhhhffo",
    "offfhfffo",
    "offfffffo",
    ".ooooooo.",
]
BACK = [
    ".ooooooo.",
    ".offhhfo.",
    ".offfhfo.",
    ".offfffo.",
    ".offfffo.",
    ".offfffo.",
    "offfffffo",
    "osssssss" + "o",
    ".ooooooo.",
]
BACK_LIFTED = [  # the sole faces the viewer
    ".ooooooo.",
    ".offhhfo.",
    ".offfffo.",
    "offfffffo",
    "osshhssso",
    "osshhssso",
    "ossssssso",
    ".osssso..",
    "..oooo...",
]

# One foot over the cycle; the other foot runs half a cycle later.
# Side view: forward offset, lift, sprite.
SIDE_STEP = [
    (13, 0, SIDE_HEEL), (7, 0, SIDE_FLAT), (1, 0, SIDE_FLAT), (-6, 0, SIDE_FLAT),
    (-13, 0, SIDE_TOE), (-10, 5, SIDE_TOE), (1, 7, SIDE_TOE), (10, 5, SIDE_HEEL),
]
# Front view: vertical offset on screen, lifted?
DOWN_STEP = [(2, 0), (1, 0), (0, 0), (-1, 0), (-2, 0), (-5, 1), (-6, 1), (-2, 1)]
UP_STEP = [(-3, 0), (-2, 0), (-1, 0), (0, 0), (1, 0), (-2, 1), (-5, 1), (-5, 0)]
HEM_LIFT = [0, 0, 0, 0, 0, 3, 5, 3]
BOB = [1, 2, 0, -1]
STRIDE = [1.0, 0.6, 0.1, 0.5]
SWAY = [0, 1, 2, 1, 0, -1, -2, -1]


def load(gender, layer, direction):
    path = f"{HERO}/{gender}/{layer}/{direction}/walk.png"
    data = subprocess.run(["git", "show", f"{SOURCE_REF}:{path}"], cwd=REPO, check=True, capture_output=True).stdout
    return Image.open(io.BytesIO(data)).convert("RGBA").crop((0, 0, SIZE, SIZE))


def shade(palette, factor):
    return {key: tuple(int(c * factor) for c in value) for key, value in palette.items()}


def stamp(image, rows, x, bottom, palette, mirror):
    """Draws a sprite centred on x with its last row on `bottom`."""
    left, top = x - len(rows[0]) // 2, bottom - len(rows) + 1
    for dy, row in enumerate(rows):
        for dx, key in enumerate(reversed(row) if mirror else row):
            if key != "." and 0 <= left + dx < SIZE and 0 <= top + dy < SIZE:
                image.putpixel((left + dx, top + dy), palette[key] + (255,))


def leg(image, hip, ankle, palette):
    draw = ImageDraw.Draw(image)
    draw.line([hip, ankle], fill=palette["o"] + (255,), width=7)
    draw.line([hip, ankle], fill=palette["l"] + (255,), width=5)


def feet(gender, direction, frame):
    """Both legs with boots, drawn far leg first."""
    image = Image.new("RGBA", (SIZE, SIZE))
    palette, sole, cx = PALETTES[gender], SOLE[gender], CENTER[gender][direction]
    other = (frame + FRAMES // 2) % FRAMES
    if direction in ("left", "right"):
        sign = 1 if direction == "right" else -1
        for index, tint in ((other, 0.72), (frame, 1.0)):
            offset, lift, rows = SIDE_STEP[index]
            x, bottom = cx + sign * offset, sole - lift - (1 if tint < 1 else 0)
            colors = shade(palette, tint)
            # The shaft sits behind the middle of the boot.
            shaft = x - sign * (4 if rows is SIDE_TOE else 2)
            leg(image, (cx + sign * offset // 4, 70), (shaft, bottom - 7), colors)
            stamp(image, rows, x, bottom, colors, sign < 0)
        return image
    steps = DOWN_STEP if direction == "down" else UP_STEP
    grounded, lifted = (FRONT, FRONT_LIFTED) if direction == "down" else (BACK, BACK_LIFTED)
    pair = sorted(((steps[frame], -1), (steps[other], 1)), key=lambda item: item[0][0])
    for (dy, up), side in pair:
        x, bottom = cx + side * FOOT_SPREAD, sole - 1 + dy
        rows = lifted if up else grounded
        leg(image, (x, 70), (x, bottom - len(rows) + 2), palette)
        stamp(image, rows, x, bottom, palette, side > 0)
    return image


def warp(source, gender, direction, frame, cut_hem, drop_boots=False):
    hem, cx = HEM[gender][direction], CENTER[gender][direction]
    side_view = direction in ("left", "right")
    forward = 1 if direction == "right" else -1
    other = (frame + FRAMES // 2) % FRAMES
    bob = BOB[frame % 4]
    sway = 0 if side_view else -SWAY[frame]
    stride = STRIDE[frame % 4]
    target = Image.new("RGBA", (SIZE, SIZE))
    src, dst = source.load(), target.load()
    for y in range(SIZE):
        for x in range(SIZE):
            by, bx = y - bob, x - sway
            if by > WAIST:
                if side_view:
                    ahead = min(1, max(0, (bx - cx) * forward / 14))
                    lift = max(HEM_LIFT[frame], HEM_LIFT[other]) * 0.8 * ahead
                    spread, swing = 0.34 * stride, 0
                else:
                    index = frame if bx < cx else other
                    lift = HEM_LIFT[index] * min(1, abs(bx - cx) / 5)
                    spread, swing = 0.06, sway * 0.8
                t = (by - WAIST) / (hem - HEM_RAISE - lift - WAIST)
                if cut_hem and t > 1:
                    continue
                bx = round(cx + (bx - cx + swing * t) / (1 + spread * t))
                by = round(WAIST + t * (hem - WAIST))
            if drop_boots and by > hem - 6:
                continue  # the standing boots; feet() draws the walking ones
            if 0 <= bx < SIZE and 0 <= by < SIZE:
                dst[x, y] = src[bx, by]
    return target


def build(gender, layer, direction):
    source = load(gender, layer, direction)
    sheet = Image.new("RGBA", (SIZE * FRAMES, SIZE))
    # The hat sheets also hold pixels of the robe outline and, below it, the standing boots.
    cut_hem = not layer.startswith("wand")
    for frame in range(FRAMES):
        body = warp(source, gender, direction, frame, cut_hem, layer == "base")
        if layer == "base":
            body = Image.alpha_composite(feet(gender, direction, frame), body)
        sheet.paste(body, (frame * SIZE, 0))
    return sheet


def write(job):
    path, gender, layer, direction = job
    path.parent.mkdir(parents=True, exist_ok=True)
    build(gender, layer, direction).save(path, optimize=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=Path, default=REPO / HERO)
    out = parser.parse_args().out
    jobs = []
    for gender in ("female", "male"):
        root = REPO / HERO / gender
        layers = ["base"] + [f"{kind}/{path.name}" for kind in ("robe", "hat", "wand")
                             for path in sorted((root / kind).iterdir()) if path.is_dir()]
        jobs += [(out / gender / layer / direction / "walk.png", gender, layer, direction)
                 for layer in layers for direction in ("left", "right", "up", "down")]
    with ProcessPoolExecutor(max_workers=4) as pool:
        list(pool.map(write, jobs))


if __name__ == "__main__":
    main()
