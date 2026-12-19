#!/usr/bin/env python3
import base64
import importlib.util
import json
import os
import shutil
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("hero_pixellab", ROOT / "scripts/generate-heroes-pixellab.py")
hero = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(hero)
gen = hero.gen

BROOMS = {
    "oak": {
        "item_id": "broom_oak",
        "name": "Дубовый странник",
        "description": "one simple flying broom with a straight warm oak handle, broad golden straw bristles and one dark leather band",
        "price": 40,
    },
    "frost": {
        "item_id": "broom_frost",
        "name": "Морозная стрела",
        "description": "one slender flying broom with a pale silver handle, icy cyan crystal bristles and two small frost-blue bands",
        "price": 75,
    },
    "emerald": {
        "item_id": "broom_emerald",
        "name": "Изумрудный вихрь",
        "description": "one elegant flying broom with a deep emerald polished handle, leaf-shaped green bristles and one muted gold band",
        "price": 100,
    },
    "nocturne": {
        "item_id": "broom_nocturne",
        "name": "Полуночная комета",
        "description": "one magical flying broom with a slightly crooked black-violet handle, indigo bristles and one small silver crescent ornament",
        "price": 140,
    },
    "phoenix": {
        "item_id": "broom_phoenix",
        "name": "Огненный хвост",
        "description": "one dramatic flying broom with a curved crimson handle, orange-gold feather-shaped bristles and a dark copper band",
        "price": 200,
    },
}


def generate_icons(token):
    for key, broom in BROOMS.items():
        path = ROOT / "client/public/icons/brooms" / f"{broom['item_id']}.png"
        if path.exists():
            continue
        prompt = f"Create a single game shop icon of {broom['description']}. Show the complete broom diagonally from lower left to upper right, centered and large within the frame. Deliberately simple retro pixel art, chunky silhouette, 12–16 colors, dark pixel outline, flat color clusters, transparent background, no rider, no scenery, no ground, no shadow, no text, no border, no duplicate brooms."
        response = gen.api_request("/create-image-pixen", token, {
            "description": prompt,
            "image_size": {"width": 64, "height": 64},
            "no_background": True,
            "outline": "single color black outline",
            "detail": "low detail",
            "enhance_prompt": False,
        })
        encoded = response["image"]["base64"]
        if "," in encoded:
            encoded = encoded.split(",", 1)[1]
        content = base64.b64decode(encoded)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(content)
        raw_path = ROOT / "assets/hero/brooms/icons" / path.name
        raw_path.parent.mkdir(parents=True, exist_ok=True)
        raw_path.write_bytes(content)
        print(f"icon {path}", flush=True)


def generate_gender(gender, token):
    raw_dir = ROOT / "assets/hero" / f"pixellab-{gender}"
    state_path = raw_dir / "pixellab-jobs.json"
    state = json.loads(state_path.read_text(encoding="utf-8"))
    base_id = state["base_character_id"]
    brooms = state.setdefault("brooms", {})
    jobs = state.setdefault("broom_generation_jobs", {})
    for key, broom in BROOMS.items():
        if brooms.get(key):
            continue
        response = gen.api_request(f"/characters/{base_id}/equipment/items", token, {
            "slot": "back",
            "description": broom["description"],
            "name": broom["name"],
            "use_palette": False,
        })
        job_id = response.get("background_job_id") or response.get("job_id")
        jobs[key] = job_id
        hero.save_state(state_path, state)
        gen.wait_jobs([job_id], token)
        equipment = hero.wait_equipment(base_id, token)
        item = next((item for item in hero.equipment_items(equipment) if item.get("name") == broom["name"]), None)
        item_id = response.get("item_id") or (hero.item_id(item) if item else None)
        if not item_id:
            raise RuntimeError(f"Cannot resolve {gender}/{key} item: {json.dumps(response)}")
        brooms[key] = item_id
        hero.save_state(state_path, state)
        print(f"{gender}/{key}: {item_id}", flush=True)
    dress_jobs = state.setdefault("broom_dress_jobs", {})
    group_id = state["actions"]["broom"]["group_id"]
    for key, item_id in brooms.items():
        if dress_jobs.get(key):
            continue
        response = gen.api_request(
            f"/characters/{base_id}/equipment/animations/{group_id}",
            token,
            {"item_ids": [item_id]},
        )
        dress_jobs[key] = response.get("background_job_id") or response.get("job_id")
        hero.save_state(state_path, state)
    gen.wait_jobs(list(dress_jobs.values()), token)
    shutil.rmtree(raw_dir / "equipment", ignore_errors=True)
    hero.export_equipment(base_id, raw_dir, token)
    hero.process_equipment(gender)
    hero.save_state(state_path, state)
    print(f"{gender} brooms exported", flush=True)


def main():
    token = os.environ.get("PIXELLAB_API_KEY")
    if not token:
        raise SystemExit("PIXELLAB_API_KEY is required")
    generate_icons(token)
    for gender in ("female", "male"):
        print(f"Generating {gender} brooms", flush=True)
        generate_gender(gender, token)


if __name__ == "__main__":
    main()
