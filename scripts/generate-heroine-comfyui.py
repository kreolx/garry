#!/usr/bin/env python3
import argparse
import json
import time
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "assets/hero/comfyui-female"
SOURCE = ROOT / "assets/hero/airfail-female/sheets-source"
DIRECTIONS = {
    "down": ("south", "front view, facing toward the camera"),
    "left": ("west", "left side view, facing left in profile"),
    "right": ("east", "right side view, facing right in profile"),
    "up": ("north", "rear view, facing away from the camera, back visible"),
}
ACTIONS = ("idle", "walk", "attack", "death", "broom")
FRAME_RATES = {"idle": 7, "walk": 10, "attack": 12, "death": 7, "broom": 8}
SOURCE_GRIDS = {
    "idle": {"south": (4, 2), "east": (4, 2), "north": (4, 2)},
    "walk": {"south": (5, 2), "east": (5, 2), "north": (6, 2)},
    "attack": {"south": (5, 2), "east": (5, 2), "north": (5, 2)},
    "death": {"south": (4, 2), "east": (5, 2), "north": (5, 2)},
    "broom": {"south": (4, 2), "east": (4, 3), "north": (4, 2)},
}
NEGATIVE = (
    "photorealistic, 3d render, smooth vector art, blurry, antialiasing, text, logo, watermark, "
    "multiple characters, duplicate, sprite sheet, cropped, extra limbs, extra head, deformed hands, "
    "scenery, floor, cast shadow, gradient background, frame, border"
)


def workflow(direction, seed, reference_name):
    prompt = (
        "Pixel Art, PixArFK, one adult woman witch, full body game sprite, friendly determined face, "
        "long auburn hair, midnight-blue pointed wizard hat, floor-length navy robe with pale blue trim, "
        f"dark boots, slim brown rowan wand in her right hand, {DIRECTIONS[direction][1]}, "
        "low top-down RPG view, centered, entire character visible, crisp dark pixel outlines, "
        "16-bit pixel art, deliberate pixel clusters, limited 32 color palette, no antialiasing, "
        "pure solid black background, no ground, no shadow"
    )
    return {
        "1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": "sd_xl_base_1.0.safetensors"}},
        "2": {"class_type": "LoraLoader", "inputs": {
            "model": ["1", 0], "clip": ["1", 1],
            "lora_name": "pixel-art-xl.safetensors",
            "strength_model": 0.8, "strength_clip": 0.8,
        }},
        "3": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 1], "text": prompt}},
        "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 1], "text": NEGATIVE}},
        "5": {"class_type": "LoadImage", "inputs": {"image": reference_name}},
        "9": {"class_type": "VAEEncode", "inputs": {"pixels": ["5", 0], "vae": ["1", 2]}},
        "6": {"class_type": "KSampler", "inputs": {
            "model": ["2", 0], "positive": ["3", 0], "negative": ["4", 0], "latent_image": ["9", 0],
            "seed": seed, "steps": 30, "cfg": 7.0, "sampler_name": "dpmpp_2m",
            "scheduler": "karras", "denoise": 0.55,
        }},
        "7": {"class_type": "VAEDecode", "inputs": {"samples": ["6", 0], "vae": ["1", 2]}},
        "8": {"class_type": "SaveImage", "inputs": {"images": ["7", 0], "filename_prefix": "pixelart/heroine-sdxl"}},
    }


def request_json(url, payload=None):
    data = json.dumps(payload).encode("utf-8") if payload is not None else None
    request = urllib.request.Request(url, data=data, headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(request, timeout=60) as response:
        return json.load(response)


def upload_image(base_url, path):
    boundary = "----Hogsmeade" + uuid.uuid4().hex
    body = bytearray()
    content_type = "image/png" if path.suffix.lower() == ".png" else "image/jpeg"
    body.extend(f"--{boundary}\r\nContent-Disposition: form-data; name=\"image\"; filename=\"{path.name}\"\r\nContent-Type: {content_type}\r\n\r\n".encode("utf-8"))
    body.extend(path.read_bytes())
    body.extend(f"\r\n--{boundary}\r\nContent-Disposition: form-data; name=\"overwrite\"\r\n\r\ntrue\r\n--{boundary}--\r\n".encode("utf-8"))
    request = urllib.request.Request(f"{base_url}/upload/image", data=bytes(body), headers={"Content-Type": f"multipart/form-data; boundary={boundary}"})
    with urllib.request.urlopen(request, timeout=60) as response:
        return json.load(response)["name"]


def generate_image(base_url, direction, seed, reference_name):
    prompt_id = request_json(f"{base_url}/prompt", {
        "prompt": workflow(direction, seed, reference_name), "client_id": str(uuid.uuid4()),
    })["prompt_id"]
    deadline = time.monotonic() + 600
    while time.monotonic() < deadline:
        history = request_json(f"{base_url}/history/{prompt_id}")
        if prompt_id in history:
            entry = history[prompt_id]
            status = entry.get("status", {})
            if status.get("status_str") == "error":
                raise RuntimeError(f"ComfyUI generation failed: {json.dumps(status, ensure_ascii=False)}")
            images = [image for output in entry.get("outputs", {}).values() for image in output.get("images", [])]
            if images:
                image = images[0]
                query = urllib.parse.urlencode({
                    "filename": image["filename"], "subfolder": image.get("subfolder", ""),
                    "type": image.get("type", "output"),
                })
                with urllib.request.urlopen(f"{base_url}/view?{query}", timeout=60) as response:
                    return response.read()
        time.sleep(1)
    raise TimeoutError(f"ComfyUI generation timed out for {direction}")


def transparent_dark(image):
    result = image.convert("RGBA")
    pixels = []
    for red, green, blue, _ in result.getdata():
        brightness = max(red, green, blue)
        alpha = 0 if brightness <= 18 else 255 if brightness >= 40 else round((brightness - 18) * 255 / 22)
        pixels.append((red, green, blue, alpha))
    result.putdata(pixels)
    return result


def grid_boxes(columns, rows):
    return [
        (
            round(column * 1024 / columns), round(row * 1024 / rows),
            round((column + 1) * 1024 / columns), round((row + 1) * 1024 / rows),
        )
        for row in range(rows) for column in range(columns)
    ]


def make_frame(content, scale):
    box = content.getchannel("A").getbbox()
    if box is None:
        raise RuntimeError("Empty pose")
    content = content.crop(box)
    frame_scale = min(scale, 88 / content.width, 80 / content.height)
    size = (max(1, round(content.width * frame_scale)), max(1, round(content.height * frame_scale)))
    content = content.resize(size, Image.Resampling.LANCZOS)
    alpha = content.getchannel("A")
    content = content.convert("RGB").quantize(colors=48, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE).convert("RGBA")
    content.putalpha(alpha.point(lambda value: 255 if value >= 96 else 0))
    frame = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
    frame.alpha_composite(content, (round(48 - content.width / 2), 82 - content.height))
    return frame


def save_animation(frames, sheet_path, gif_path, frame_rate):
    sheet_path.parent.mkdir(parents=True, exist_ok=True)
    sheet = Image.new("RGBA", (768, 96), (0, 0, 0, 0))
    for index, frame in enumerate(frames):
        sheet.alpha_composite(frame, (index * 96, 0))
    sheet.save(sheet_path)
    duration = round(1000 / frame_rate)
    frames[0].save(gif_path, save_all=True, append_images=frames[1:], duration=duration, loop=0, disposal=2, transparency=0)


def prepare_animations(source_dir, output_dir):
    for action in ACTIONS:
        for direction, (source_direction, _) in DIRECTIONS.items():
            if direction == "left":
                source_direction = "east"
            source_path = source_dir / action / f"{source_direction}.jpg"
            source = Image.open(source_path).convert("RGB")
            if source.size != (1024, 1024):
                raise RuntimeError(f"Unexpected source size {source.size}: {source_path}")
            transparent = transparent_dark(source)
            boxes = grid_boxes(*SOURCE_GRIDS[action][source_direction])
            if len(boxes) > 8:
                boxes = [boxes[round(index * (len(boxes) - 1) / 7)] for index in range(8)]
            contents = [transparent.crop(box) for box in boxes]
            first_box = contents[0].getchannel("A").getbbox()
            scale = 60 / (first_box[3] - first_box[1])
            frames = [make_frame(content, scale) for content in contents]
            if direction == "left":
                frames = [frame.transpose(Image.Transpose.FLIP_LEFT_RIGHT) for frame in frames]
            base = output_dir / "animations" / action / direction
            frame_dir = base / "frames"
            frame_dir.mkdir(parents=True, exist_ok=True)
            for index, frame in enumerate(frames):
                frame.save(frame_dir / f"frame_{index:03d}.png")
            save_animation(frames, base / "sheet.png", base / "animation.gif", FRAME_RATES[action])
            game_path = output_dir / "game" / direction / f"{action}.png"
            game_path.parent.mkdir(parents=True, exist_ok=True)
            Image.open(base / "sheet.png").save(game_path)
            if action == "idle":
                image_path = output_dir / "images" / f"{direction}.png"
                image_path.parent.mkdir(parents=True, exist_ok=True)
                frames[0].save(image_path)
            print(f"prepared {action}/{direction}", flush=True)
    preview = Image.new("RGBA", (384, 96), (0, 0, 0, 0))
    for index, direction in enumerate(DIRECTIONS):
        with Image.open(output_dir / "images" / f"{direction}.png") as image:
            preview.alpha_composite(image.convert("RGBA"), (index * 96, 0))
    preview.resize((1536, 384), Image.Resampling.NEAREST).save(output_dir / "preview.png")


def generate_portraits(base_url, output_dir, directions):
    raw_dir = output_dir / "raw"
    raw_dir.mkdir(parents=True, exist_ok=True)
    reference_dir = output_dir / "references"
    reference_dir.mkdir(parents=True, exist_ok=True)
    for index, direction in enumerate(directions):
        reference_path = reference_dir / f"{direction}.png"
        with Image.open(output_dir / "images" / f"{direction}.png") as image:
            image.resize((1024, 1024), Image.Resampling.NEAREST).save(reference_path)
        reference_name = upload_image(base_url, reference_path)
        raw_path = raw_dir / f"{direction}.png"
        raw_path.write_bytes(generate_image(base_url, direction, 741203 + index * 97, reference_name))
        source = Image.open(raw_path)
        content = transparent_dark(source)
        box = content.getchannel("A").getbbox()
        if box is None:
            raise RuntimeError(f"ComfyUI returned an empty image for {direction}")
        frame = make_frame(content, 64 / (box[3] - box[1]))
        image_path = output_dir / "images" / f"comfyui-{direction}.png"
        image_path.parent.mkdir(parents=True, exist_ok=True)
        frame.save(image_path)
        print(f"generated {direction}", flush=True)
    available = [direction for direction in DIRECTIONS if (output_dir / "images" / f"comfyui-{direction}.png").exists()]
    preview = Image.new("RGBA", (96 * len(available), 96), (0, 0, 0, 0))
    for index, direction in enumerate(available):
        with Image.open(output_dir / "images" / f"comfyui-{direction}.png") as image:
            preview.alpha_composite(image.convert("RGBA"), (index * 96, 0))
    preview.resize((preview.width * 4, 384), Image.Resampling.NEAREST).save(output_dir / "preview-comfyui.png")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--url", default="http://127.0.0.1:8188")
    parser.add_argument("--source", type=Path, default=SOURCE)
    parser.add_argument("--output", type=Path, default=OUTPUT)
    parser.add_argument("--prepare-only", action="store_true")
    parser.add_argument("--generate-only", action="store_true")
    parser.add_argument("--directions", nargs="+", choices=DIRECTIONS, default=list(DIRECTIONS))
    args = parser.parse_args()
    if not args.generate_only:
        prepare_animations(args.source, args.output)
    if not args.prepare_only:
        generate_portraits(args.url.rstrip("/"), args.output, args.directions)


if __name__ == "__main__":
    main()
