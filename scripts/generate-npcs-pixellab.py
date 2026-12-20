#!/usr/bin/env python3
import argparse
import base64
import importlib.util
import io
import json
import os
import urllib.request
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("hero_pixellab", ROOT / "scripts/generate-heroes-pixellab.py")
hero = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(hero)
gen = hero.gen

DIRECTIONS = {"south": "down", "west": "left", "east": "right", "north": "up"}
PROFESSORS = {
    "aline-frost": "Create one middle-aged witch professor with a calm face, silver-streaked dark-blue hair in a low bun, a deep teal floor-length robe with a high collar and one silver brooch, a pointed teal hat, plain dark boots and one slim ebony wand in her right hand.",
    "mira-thorn": "Create one elderly witch professor with a wrinkled warm face, curly short gray hair, small round glasses, a burgundy floor-length robe, a wide-brim plum hat, plain dark boots and one slim hawthorn wand in her right hand.",
    "selene-ash": "Create one adult witch professor with a composed face, a straight black bob haircut, a charcoal-violet floor-length robe with one muted silver moon clasp, a tall dark-violet hat, plain dark boots and one slim pale willow wand in her right hand.",
    "rowan-reeve": "Create one adult witch professor with a friendly face, one long auburn braid, a forest-green floor-length robe with a simple brown leather belt, a pointed forest hat, plain dark boots and one slim rowan wand in her right hand.",
    "elara-gold": "Create one adult witch professor with a gentle face, long golden-blonde hair, a royal-blue floor-length robe, a midnight-blue pointed hat with one muted gold band, plain dark boots and one slim willow wand in her right hand.",
    "bramble-oak": "Create one elderly wizard professor with a bald head, white hair at the sides, a long neat white beard, a warm-brown floor-length robe, a wide-brim brown hat, plain dark boots and one slim oak wand in his right hand.",
    "cedric-flint": "Create one middle-aged wizard professor with a square jaw, short black hair, a trimmed black beard, a deep-crimson floor-length robe, a black pointed hat, plain dark boots and one slim dark yew wand in his right hand.",
    "osric-night": "Create one older wizard professor with a severe thoughtful face, long straight silver hair, a midnight-navy floor-length robe, a tall midnight hat, plain dark boots and one slim black wand in his right hand.",
    "felix-emerald": "Create one young adult wizard professor with a friendly energetic face, messy chestnut hair, an emerald-green floor-length robe, a pointed green hat, plain dark boots and one slim holly wand in his right hand.",
    "martin-snow": "Create one middle-aged wizard professor with a kind face, short blond hair and a neat blond moustache, a slate-gray floor-length robe with one pale-blue scarf, a gray pointed hat, plain dark boots and one slim elder wand in his right hand.",
}
STYLE_DESCRIPTION = "Match only the native 96x96 pixel scale, chunky readable silhouettes, dark pixel outlines, restrained colors, low-detail flat shading and low top-down player perspective. Do not copy the reference faces, hairstyles, outfits or identities."


def image_bytes(entry):
    if isinstance(entry, str):
        if entry.startswith("http://") or entry.startswith("https://"):
            request = urllib.request.Request(entry, headers={"User-Agent": "Mozilla/5.0"})
            with urllib.request.urlopen(request, timeout=180) as response:
                return response.read()
        encoded = entry
    elif isinstance(entry, dict):
        url = entry.get("url") or entry.get("image_url") or entry.get("download_url")
        if url:
            return image_bytes(url)
        nested = entry.get("image")
        if isinstance(nested, (dict, str)):
            return image_bytes(nested)
        encoded = entry.get("base64") or entry.get("data")
    else:
        return None
    if not isinstance(encoded, str):
        return None
    if "," in encoded:
        encoded = encoded.split(",", 1)[1]
    return base64.b64decode(encoded)


def generated_images(job):
    response = job.get("last_response") or {}
    for key in ("images", "results", "output", "image"):
        value = response.get(key)
        if isinstance(value, list):
            images = [image_bytes(entry) for entry in value]
            images = [content for content in images if content]
            if images:
                return images
        elif value:
            content = image_bytes(value)
            if content:
                return [content]
    content = image_bytes(response)
    if content:
        return [content]
    raise RuntimeError(f"No generated image in PixelLab job {job.get('id')}; fields: {list(response)}")


def create_source(raw_dir, prompt, state, state_path, token):
    source_path = raw_dir / "source-down.png"
    if source_path.exists():
        return
    if not state.get("style_job_id"):
        references = []
        for gender in ("female", "male"):
            path = ROOT / "assets/hero" / f"pixellab-{gender}" / "source-down.png"
            references.append({
                "image": {"base64": base64.b64encode(path.read_bytes()).decode("ascii"), "format": "png"},
                "width": 96,
                "height": 96,
            })
        response = gen.api_request("/generate-with-style-v2", token, {
            "description": f"{prompt}\n\nShow one complete professor standing upright, front-on and south-facing, with the whole body and wand visible and a small transparent margin. Exactly one character, transparent background, no ground, no shadow, no text, no duplicate copies.\n\n{hero.QUALITY}",
            "style_description": STYLE_DESCRIPTION,
            "style_images": references,
            "no_background": True,
            "seed": state["seed"],
        })
        state["style_job_id"] = response["background_job_id"]
        hero.save_state(state_path, state)
        print(f"style {raw_dir.name}: {state['style_job_id']}", flush=True)
    gen.wait_jobs([state["style_job_id"]], token)
    job = gen.api_request(f"/background-jobs/{state['style_job_id']}", token)
    images = generated_images(job)
    for index, content in enumerate(images):
        candidate_path = raw_dir / f"candidate-{index:02d}.png"
        candidate_path.write_bytes(content)
        with Image.open(io.BytesIO(content)) as image:
            if image.width != 96 or image.height != 96:
                raise RuntimeError(f"Expected 96x96 source for {raw_dir.name}, got {image.size}")
    source_path.write_bytes(images[0])
    print(f"source {raw_dir.name}: {len(images)} candidate(s)", flush=True)


def generate(slug, token):
    raw_dir = ROOT / "assets/npc" / f"pixellab-{slug}"
    game_dir = ROOT / "client/public/npc" / slug
    state_path = raw_dir / "pixellab-jobs.json"
    state = json.loads(state_path.read_text(encoding="utf-8")) if state_path.exists() else {}
    if state.get("completed"):
        print(f"{slug}: already completed", flush=True)
        return
    state["seed"] = state.get("seed", 4100 + list(PROFESSORS).index(slug) * 97)
    prompt = f"{PROFESSORS[slug]}\n\n{hero.QUALITY}"
    state["prompt"] = prompt
    hero.save_state(state_path, state)
    create_source(raw_dir, prompt, state, state_path, token)

    if not state.get("character_id"):
        reference = base64.b64encode((raw_dir / "source-down.png").read_bytes()).decode("ascii")
        response = gen.api_request("/create-character-v3", token, {
            "description": prompt,
            "name": f"hogsmeade-professor-{slug}",
            "reference_image": {"base64": reference, "format": "png"},
            "n_directions": 4,
            "view": "low top-down",
            "template_id": "mannequin",
            "no_background": True,
            "enhance_prompt": False,
        })
        state["character_id"] = response["character_id"]
        state["create_job_id"] = response["background_job_id"]
        hero.save_state(state_path, state)
        print(f"{slug}: character {state['character_id']}", flush=True)
    gen.wait_jobs([state["create_job_id"]], token)
    character_id = state["character_id"]
    detail = gen.api_request(f"/characters/{character_id}", token)
    for direction, game_direction in DIRECTIONS.items():
        url = detail.get("rotation_urls", {}).get(direction)
        if not url:
            raise RuntimeError(f"Missing {slug}/{direction} rotation")
        gen.download(url, raw_dir / game_direction / "base.png")

    reference = base64.b64encode((raw_dir / "source-down.png").read_bytes()).decode("ascii")
    hero.queue_animations(
        character_id, prompt, reference, state, state_path, token, action_names=("idle",),
    )
    detail = gen.api_request(f"/characters/{character_id}", token)
    groups = {group.get("animation_group_id"): group for group in detail.get("animations", [])}
    group = groups.get(state["actions"]["idle"]["group_id"])
    if not group:
        raise RuntimeError(f"Animation group missing for {slug}/idle")
    by_direction = {direction["direction"]: direction for direction in group["directions"]}
    for direction, game_direction in DIRECTIONS.items():
        animation = by_direction.get(direction)
        if not animation or len(animation.get("frames", [])) != 8:
            raise RuntimeError(f"Expected 8 frames for {slug}/idle/{direction}")
        downloaded = []
        normalized = []
        for index, url in enumerate(animation["frames"]):
            downloaded_path = raw_dir / game_direction / f"idle-source-{index:02d}.png"
            normalized_path = raw_dir / game_direction / f"idle-{index:02d}.png"
            gen.download(url, downloaded_path)
            downloaded.append(downloaded_path)
            normalized.append(normalized_path)
        gen.normalize_frames(downloaded, normalized)
        gen.make_sheet(normalized, raw_dir / game_direction / "idle-sheet.png")
        gen.make_sheet(normalized, game_dir / game_direction / "idle.png")
        print(f"saved {slug}/{game_direction}/idle", flush=True)
    state["completed"] = True
    hero.save_state(state_path, state)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("professors", nargs="*", choices=list(PROFESSORS))
    parser.add_argument("--workers", type=int, default=1, choices=range(1, 5))
    args = parser.parse_args()
    token = os.environ.get("PIXELLAB_API_KEY")
    if not token:
        raise SystemExit("PIXELLAB_API_KEY is required")
    slugs = args.professors or list(PROFESSORS)
    if args.workers == 1:
        for slug in slugs:
            print(f"Generating professor {slug}", flush=True)
            generate(slug, token)
        return
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        futures = {pool.submit(generate, slug, token): slug for slug in slugs}
        for future in as_completed(futures):
            future.result()


if __name__ == "__main__":
    main()
