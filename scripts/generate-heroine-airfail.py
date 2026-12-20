#!/usr/bin/env python3
import argparse
import json
import os
import time
import urllib.error
import urllib.request
import uuid
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
API = "https://api.air.fail/public/image/grok_image"
RAW_DIR = ROOT / "assets/hero/airfail-female"
DIRECTIONS = {
    "south": "facing south toward the camera",
    "west": "facing west in left profile",
    "east": "facing east in right profile",
    "north": "facing north away from the camera in a strict rear view, showing only the back of her hat and auburn hair; her face is completely hidden and she never turns toward the camera or into profile",
}
ACTIONS = {
    "idle": "Stand upright with both feet planted and breathe gently. Keep the wand low and the hat stable.",
    "walk": "Walk forward with a natural steady gait, alternating legs and arms while keeping the wand in her right hand.",
    "attack": "Raise the right-hand wand, aim forward, make one precise spell-casting flick, then recover.",
    "death": "Collapse forward onto the ground, release the wand beside the body and remain motionless face down.",
    "broom": "Fly while visibly SITTING ASTRIDE one wooden broom, never standing and never sitting beside it. Her pelvis rests directly on the broom shaft between her bent legs, both knees are bent at roughly ninety degrees and both feet are off the ground. One hand grips the shaft in front and the other holds the wand. The broom must pass directly beneath her crotch, not lie at her feet. Show only restrained vertical hover bobbing with a stable rider and broom.",
}
QUALITY = "Preserve exactly the same adult witch heroine from the reference: friendly determined face, long auburn hair, midnight-blue pointed wizard hat, floor-length navy robe, dark boots and slim brown rowan wand. High-quality hand-crafted 16-bit pixel art, refined readable details, crisp dark pixel outlines, deliberate pixel clusters and consistent colours. Exactly one character per cell, full body visible, identical character size, proportions, centre and baseline in every cell. Pure solid black background, no transparency checkerboard, no ground, no scenery, no cast shadow, no text, no UI, no borders, no grid lines, no duplicate character inside a cell, no extra limbs, no changing accessories."


def request_image(reference, prompt, output, attempt=0):
    output.parent.mkdir(parents=True, exist_ok=True)
    boundary = "----Hogsmeade" + uuid.uuid4().hex
    fields = {
        "content": prompt,
        "info": json.dumps({"aspect_ratio": "1:1", "quantity": 1}),
    }
    body = bytearray()
    for name, value in fields.items():
        body.extend(f'--{boundary}\r\nContent-Disposition: form-data; name="{name}"\r\n\r\n{value}\r\n'.encode("utf-8"))
    body.extend(
        f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{reference.name}"\r\nContent-Type: image/jpeg\r\n\r\n'.encode("utf-8")
    )
    body.extend(reference.read_bytes())
    body.extend(f"\r\n--{boundary}--\r\n".encode("utf-8"))
    request = urllib.request.Request(API, data=bytes(body), headers={
        "Authorization": os.environ["AIRFAIL_API_KEY"],
        "Content-Type": f"multipart/form-data; boundary={boundary}",
    })
    try:
        with urllib.request.urlopen(request, timeout=180) as response:
            result = json.load(response)
        url = result[0]["file"]
        with urllib.request.urlopen(url, timeout=180) as response:
            output.write_bytes(response.read())
        output.with_suffix(".json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
        print(f"generated {output}", flush=True)
    except (urllib.error.URLError, TimeoutError, OSError, KeyError, IndexError, TypeError) as error:
        if attempt >= 5:
            raise RuntimeError(f"air.fail generation failed for {output}: {error}") from error
        delay = 5 * (attempt + 1)
        print(f"request failed; retry in {delay}s: {error}", flush=True)
        time.sleep(delay)
        return request_image(reference, prompt, output, attempt + 1)


def transparent_cell(source, box):
    cell = source.crop(box).convert("RGBA")
    samples = []
    for x, y in ((2, 2), (cell.width - 3, 2), (2, cell.height - 3), (cell.width - 3, cell.height - 3)):
        samples.append(cell.getpixel((x, y))[:3])
    background = tuple(sorted(sample[channel] for sample in samples)[len(samples) // 2] for channel in range(3))
    pixels = []
    for red, green, blue, _ in cell.getdata():
        distance = max(abs(red - background[0]), abs(green - background[1]), abs(blue - background[2]))
        alpha = 0 if distance <= 18 else 255 if distance >= 48 else round((distance - 18) * 255 / 30)
        pixels.append((red, green, blue, alpha))
    cell.putdata(pixels)
    return cell


def process_sheet(action, direction):
    source_path = RAW_DIR / "sheets-source" / action / f"{direction}.jpg"
    source = Image.open(source_path).convert("RGB")
    if source.size != (1024, 1024):
        raise RuntimeError(f"Unexpected source size {source.size}: {source_path}")
    transparent = transparent_cell(source, (0, 0, 1024, 1024))
    alpha = transparent.getchannel("A")
    content_columns = [x for x in range(1024) if min(abs(x - boundary) for boundary in (0, 256, 512, 768, 1023)) > 5]
    occupied = [sum(1 for x in content_columns if alpha.getpixel((x, y)) > 32) > 4 for y in range(1024)]
    bands = []
    for y, present in enumerate(occupied):
        if present and (y == 0 or not occupied[y - 1]):
            bands.append([y, y])
        elif present:
            bands[-1][1] = y
    bands = [band for band in bands if band[1] - band[0] + 1 >= 32]
    merged_bands = []
    index = 0
    while index < len(bands):
        band = bands[index]
        if index + 1 < len(bands) and band[1] - band[0] + 1 < 128 and bands[index + 1][0] - band[1] <= 32:
            merged_bands.append([band[0], bands[index + 1][1]])
            index += 2
        else:
            merged_bands.append(band)
            index += 1
    bands = merged_bands
    if len(bands) < 2:
        raise RuntimeError(f"Cannot detect sprite rows: {source_path}")
    boundaries = [0]
    for previous, current in zip(bands, bands[1:]):
        boundaries.append((previous[1] + current[0]) // 2)
    boundaries.append(1024)
    cells = []
    for row in range(len(bands)):
        for column in range(4):
            cell = transparent_cell(source, (column * 256 + 5, boundaries[row] + 5, (column + 1) * 256 - 5, boundaries[row + 1] - 5))
            if direction in ("west", "east") and action != "broom":
                cell = cell.transpose(Image.Transpose.FLIP_LEFT_RIGHT)
            cells.append(cell)
    if len(cells) > 8:
        indices = [round(index * (len(cells) - 1) / 7) for index in range(8)]
        cells = [cells[index] for index in indices]
    if len(cells) != 8:
        raise RuntimeError(f"Expected at least eight poses, found {len(cells)}: {source_path}")
    for cell in cells:
        alpha = cell.getchannel("A")
        for y in list(range(12)) + list(range(cell.height - 12, cell.height)):
            if sum(1 for x in range(cell.width) if alpha.getpixel((x, y))) > cell.width * 0.55:
                for x in range(cell.width):
                    alpha.putpixel((x, y), 0)
        for x in list(range(12)) + list(range(cell.width - 12, cell.width)):
            if sum(1 for y in range(cell.height) if alpha.getpixel((x, y))) > cell.height * 0.55:
                for y in range(cell.height):
                    alpha.putpixel((x, y), 0)
        cell.putalpha(alpha)
    boxes = [cell.getchannel("A").getbbox() for cell in cells]
    if any(box is None for box in boxes):
        raise RuntimeError(f"Empty animation cell: {source_path}")
    first_height = boxes[0][3] - boxes[0][1]
    scale = 60 / first_height
    frames = []
    for cell, box in zip(cells, boxes):
        content = cell.crop(box)
        frame_scale = min(scale, 88 / content.width, 80 / content.height)
        size = (max(1, round(content.width * frame_scale)), max(1, round(content.height * frame_scale)))
        content = content.resize(size, Image.Resampling.NEAREST)
        frame = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
        frame.alpha_composite(content, (round(48 - content.width / 2), 82 - content.height))
        frames.append(frame)
    sheet = Image.new("RGBA", (768, 96), (0, 0, 0, 0))
    frame_dir = RAW_DIR / "frames" / action / direction
    frame_dir.mkdir(parents=True, exist_ok=True)
    for index, frame in enumerate(frames):
        sheet.alpha_composite(frame, (index * 96, 0))
        frame.save(frame_dir / f"frame_{index:03d}.png")
    sprite_dir = RAW_DIR / "sprites" / action
    sprite_dir.mkdir(parents=True, exist_ok=True)
    sheet.save(sprite_dir / f"{direction}.png")
    duration = round(1000 / {"idle": 7, "walk": 10, "attack": 12, "death": 7, "broom": 8}[action])
    frames[0].save(
        sprite_dir / f"{direction}.gif",
        save_all=True,
        append_images=frames[1:],
        duration=duration,
        loop=0,
        disposal=2,
        transparency=0,
    )
    image_dir = RAW_DIR / "images"
    image_dir.mkdir(parents=True, exist_ok=True)
    if action == "idle":
        frames[0].save(image_dir / f"{direction}.png")
    print(f"processed {action}/{direction}", flush=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--reference", type=Path, default=RAW_DIR / "base.jpg")
    parser.add_argument("--action", choices=ACTIONS, default="walk")
    parser.add_argument("--direction", choices=DIRECTIONS, default="south")
    parser.add_argument("--all-actions", action="store_true")
    parser.add_argument("--process-only", action="store_true")
    parser.add_argument("--force", action="store_true")
    args = parser.parse_args()
    if args.process_only:
        for action in ACTIONS:
            for direction in DIRECTIONS:
                process_sheet(action, direction)
        preview = Image.new("RGBA", (384, 480), (0, 0, 0, 0))
        preview_frames = {"idle": 0, "walk": 2, "attack": 4, "death": 7, "broom": 4}
        for row, action in enumerate(ACTIONS):
            for column, direction in enumerate(DIRECTIONS):
                sheet = Image.open(RAW_DIR / "sprites" / action / f"{direction}.png").convert("RGBA")
                index = preview_frames[action]
                frame = sheet.crop((index * 96, 0, (index + 1) * 96, 96))
                preview.alpha_composite(frame, (column * 96, row * 96))
        preview.save(RAW_DIR / "preview.png")
        return
    if not os.environ.get("AIRFAIL_API_KEY"):
        raise SystemExit("AIRFAIL_API_KEY is required")
    for action in ACTIONS if args.all_actions else (args.action,):
        output = RAW_DIR / "sheets-source" / action / f"{args.direction}.jpg"
        if output.exists() and not args.force:
            print(f"skip existing {output}", flush=True)
            continue
        orientation = ""
        if action == "broom":
            orientation = {
                "south": " Keep the broom vertical on screen with bristles above the rider and the front handle below her.",
                "north": " Keep the broom vertical on screen with the front handle above the rider and bristles below her.",
                "west": " Keep the broom horizontal with the front handle pointing left and bristles trailing right.",
                "east": " Keep the broom horizontal with the front handle pointing right and bristles trailing left.",
            }[args.direction]
        prompt = (
            f"Create one animation sprite sheet with exactly eight poses arranged in exactly four equal columns and two equal rows, read left to right, top row then bottom row. "
            f"The heroine is {DIRECTIONS[args.direction]}. {ACTIONS[action]}{orientation} "
            f"Show successive motion phases from frame 1 to frame 8 and make the motion readable. {QUALITY}"
        )
        request_image(args.reference, prompt, output)


if __name__ == "__main__":
    main()
