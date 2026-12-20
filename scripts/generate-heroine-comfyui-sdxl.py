#!/usr/bin/env python3
import argparse
import importlib.util
import json
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("heroine_comfyui", ROOT / "scripts/generate-heroine-comfyui.py")
comfy = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(comfy)

OUTPUT = ROOT / "assets/hero/comfyui-sdxl-female"
PORTRAIT_REFERENCES = ROOT / "assets/hero/comfyui-female/raw"
ANIMATION_REFERENCES = ROOT / "assets/hero/airfail-female/frames"
DIRECTIONS = {
    "down": ("south", "front view, facing toward the camera"),
    "left": ("west", "strict left side view, facing left in profile"),
    "right": ("east", "strict right side view, facing right in profile"),
    "up": ("north", "strict rear view, facing away from the camera, back visible, face hidden"),
}
ACTIONS = {
    "idle": "standing idle with restrained breathing",
    "walk": "walking with a natural alternating gait",
    "attack": "casting a precise spell with the right-hand wand",
    "death": "collapsing and lying motionless on the ground",
    "broom": "sitting astride a flying broom with bent knees and feet off the ground",
}
FRAME_RATES = {"idle": 7, "walk": 10, "attack": 12, "death": 7, "broom": 8}
FRAME_CHOICES = {
    ("idle", "left"): (0, 3, 4, 7, 4, 3, 0, 4),
}
MIRROR_SOURCE = {
    ("death", "left"): "right",
}
NEGATIVE = (
    "photorealistic, 3d render, smooth vector art, blurry, antialiasing, text, logo, watermark, emblem, "
    "multiple characters, duplicate, sprite sheet, cropped, extra limbs, extra head, extra fingers, deformed hands, "
    "scenery, floor, cast shadow, gradient background, frame, border, grid lines, blood, gore"
)


def workflow(direction, action, seed, reference_name, denoise):
    pose = ACTIONS[action] if action else "standing in a neutral heroic pose"
    prompt = (
        "Pixel Art, PixArFK, one adult woman witch, full body RPG game sprite, friendly determined face, "
        "long auburn hair, midnight-blue pointed wizard hat without any emblem, floor-length navy robe with pale blue trim, "
        f"dark boots, slim brown rowan wand in her right hand, {DIRECTIONS[direction][1]}, {pose}. "
        "Preserve the exact character identity, body pose, silhouette, proportions, camera angle and object placement from the input image. "
        "Low top-down RPG view, centered, entire character visible, crisp dark pixel outlines, expressive but clean facial features, "
        "high-quality hand-crafted 16-bit pixel art, deliberate pixel clusters, limited 32 color palette, no antialiasing, "
        "pure solid black background, no ground, no shadow"
    )
    return {
        "1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": "sd_xl_base_1.0.safetensors"}},
        "2": {"class_type": "LoraLoader", "inputs": {
            "model": ["1", 0], "clip": ["1", 1],
            "lora_name": "pixel-art-xl.safetensors",
            "strength_model": 0.85, "strength_clip": 0.85,
        }},
        "3": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 1], "text": prompt}},
        "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 1], "text": NEGATIVE}},
        "5": {"class_type": "LoadImage", "inputs": {"image": reference_name}},
        "9": {"class_type": "VAEEncode", "inputs": {"pixels": ["5", 0], "vae": ["1", 2]}},
        "6": {"class_type": "KSampler", "inputs": {
            "model": ["2", 0], "positive": ["3", 0], "negative": ["4", 0], "latent_image": ["9", 0],
            "seed": seed, "steps": 40, "cfg": 6.5, "sampler_name": "dpmpp_2m",
            "scheduler": "karras", "denoise": denoise,
        }},
        "7": {"class_type": "VAEDecode", "inputs": {"samples": ["6", 0], "vae": ["1", 2]}},
        "8": {"class_type": "SaveImage", "inputs": {"images": ["7", 0], "filename_prefix": "pixelart/heroine-sdxl-final"}},
    }


def request_json(url, payload=None, attempt=0):
    try:
        return comfy.request_json(url, payload)
    except (urllib.error.URLError, TimeoutError, OSError) as error:
        if attempt >= 20:
            raise RuntimeError(f"ComfyUI request failed after retries: {error}") from error
        delay = min(30, 3 * (attempt + 1))
        print(f"ComfyUI unavailable; retry in {delay}s", flush=True)
        time.sleep(delay)
        return request_json(url, payload, attempt + 1)


def generate(base_url, graph):
    prompt_id = request_json(f"{base_url}/prompt", {
        "prompt": graph, "client_id": str(uuid.uuid4()),
    })["prompt_id"]
    deadline = time.monotonic() + 900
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
    raise TimeoutError("ComfyUI generation timed out")


def upload_reference(base_url, source, target):
    target.parent.mkdir(parents=True, exist_ok=True)
    with Image.open(source) as image:
        if image.width >= 256:
            image.resize((1024, 1024), Image.Resampling.LANCZOS).save(target)
        else:
            image.resize((1024, 1024), Image.Resampling.NEAREST).save(target)
    return comfy.upload_image(base_url, target)


def generate_portrait(base_url, direction, direction_index):
    output_path = OUTPUT / "raw/images" / f"{direction}.png"
    if output_path.exists():
        print(f"skip portrait {direction}", flush=True)
        return
    reference = OUTPUT / "references/clean-up.png" if direction == "up" else PORTRAIT_REFERENCES / f"{direction}.png"
    reference_name = upload_reference(base_url, reference, OUTPUT / "references/images" / f"{direction}.png")
    seed = 941203 + direction_index * 97
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_bytes(generate(base_url, workflow(direction, None, seed, reference_name, 0.42)))
    print(f"generated portrait {direction}", flush=True)


def generate_animation_frame(base_url, action, direction, action_index, direction_index, frame_index):
    output_path = OUTPUT / "raw/animations" / action / direction / f"frame_{frame_index:03d}.png"
    if output_path.exists():
        print(f"skip {action}/{direction}/{frame_index}", flush=True)
        return
    source_direction = DIRECTIONS[direction][0]
    reference = ANIMATION_REFERENCES / action / source_direction / f"frame_{frame_index:03d}.png"
    reference_name = upload_reference(
        base_url, reference,
        OUTPUT / "references/animations" / action / direction / f"frame_{frame_index:03d}.png",
    )
    seed = 851003 + direction_index * 10000 + action_index * 100
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_bytes(generate(base_url, workflow(direction, action, seed, reference_name, 0.34)))
    print(f"generated {action}/{direction}/{frame_index}", flush=True)


def process_portrait(direction):
    raw_path = OUTPUT / "raw/images" / f"{direction}.png"
    with Image.open(raw_path) as raw:
        content = comfy.transparent_dark(raw)
        box = content.getchannel("A").getbbox()
        if box is None:
            raise RuntimeError(f"Empty portrait: {raw_path}")
        frame = comfy.make_frame(content, 64 / (box[3] - box[1]))
    output_path = OUTPUT / "images" / f"{direction}.png"
    output_path.parent.mkdir(parents=True, exist_ok=True)
    frame.save(output_path)


def process_animation(action, direction):
    frames = []
    first_scale = None
    source_direction = MIRROR_SOURCE.get((action, direction), direction)
    for index in range(8):
        raw_path = OUTPUT / "raw/animations" / action / source_direction / f"frame_{index:03d}.png"
        with Image.open(raw_path) as raw:
            content = comfy.transparent_dark(raw)
            box = content.getchannel("A").getbbox()
            if box is None:
                raise RuntimeError(f"Empty frame: {raw_path}")
            if first_scale is None:
                first_scale = 60 / (box[3] - box[1])
            frame = comfy.make_frame(content, first_scale)
            if source_direction != direction:
                frame = frame.transpose(Image.Transpose.FLIP_LEFT_RIGHT)
            frames.append(frame)
    if (action, direction) in FRAME_CHOICES:
        frames = [frames[index] for index in FRAME_CHOICES[(action, direction)]]
    base = OUTPUT / "animations" / action / direction
    base.mkdir(parents=True, exist_ok=True)
    for index, frame in enumerate(frames):
        frame.save(base / f"frame_{index:03d}.png")
    comfy.save_animation(frames, base / "sheet.png", base / "animation.gif", FRAME_RATES[action])
    game_dir = OUTPUT / "game" / direction
    game_dir.mkdir(parents=True, exist_ok=True)
    Image.open(base / "sheet.png").save(game_dir / f"{action}.png")
    print(f"processed {action}/{direction}", flush=True)


def make_preview():
    if all((OUTPUT / "animations" / action / direction / "sheet.png").exists() for action in ACTIONS for direction in DIRECTIONS):
        preview = Image.new("RGBA", (384, 480), (0, 0, 0, 0))
        preview_frames = {"idle": 0, "walk": 2, "attack": 4, "death": 7, "broom": 4}
        for row, action in enumerate(ACTIONS):
            for column, direction in enumerate(DIRECTIONS):
                with Image.open(OUTPUT / "animations" / action / direction / "sheet.png") as sheet:
                    index = preview_frames[action]
                    frame = sheet.crop((index * 96, 0, (index + 1) * 96, 96)).convert("RGBA")
                    preview.alpha_composite(frame, (column * 96, row * 96))
        preview.save(OUTPUT / "preview.png")
    portrait_preview = Image.new("RGBA", (384, 96), (0, 0, 0, 0))
    for column, direction in enumerate(DIRECTIONS):
        with Image.open(OUTPUT / "images" / f"{direction}.png") as image:
            portrait_preview.alpha_composite(image.convert("RGBA"), (column * 96, 0))
    portrait_preview.resize((1536, 384), Image.Resampling.NEAREST).save(OUTPUT / "preview-images.png")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--url", default="http://127.0.0.1:8188")
    parser.add_argument("--portraits-only", action="store_true")
    parser.add_argument("--animations-only", action="store_true")
    parser.add_argument("--process-only", action="store_true")
    parser.add_argument("--actions", nargs="+", choices=ACTIONS, default=list(ACTIONS))
    parser.add_argument("--directions", nargs="+", choices=DIRECTIONS, default=list(DIRECTIONS))
    parser.add_argument("--frames", nargs="+", type=int, choices=range(8), default=list(range(8)))
    args = parser.parse_args()
    base_url = args.url.rstrip("/")
    if not args.process_only:
        if not args.animations_only:
            for direction_index, direction in enumerate(DIRECTIONS):
                if direction in args.directions:
                    generate_portrait(base_url, direction, direction_index)
                    process_portrait(direction)
        if not args.portraits_only:
            for action_index, action in enumerate(ACTIONS):
                if action not in args.actions:
                    continue
                for direction_index, direction in enumerate(DIRECTIONS):
                    if direction not in args.directions:
                        continue
                    for frame_index in args.frames:
                        generate_animation_frame(base_url, action, direction, action_index, direction_index, frame_index)
    for direction in args.directions:
        if (OUTPUT / "raw/images" / f"{direction}.png").exists():
            process_portrait(direction)
    for action in args.actions:
        for direction in args.directions:
            if all((OUTPUT / "raw/animations" / action / direction / f"frame_{index:03d}.png").exists() for index in range(8)):
                process_animation(action, direction)
    if all((OUTPUT / "images" / f"{direction}.png").exists() for direction in DIRECTIONS):
        make_preview()


if __name__ == "__main__":
    main()
