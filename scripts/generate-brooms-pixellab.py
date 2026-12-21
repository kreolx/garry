#!/usr/bin/env python3
import argparse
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
    raw_dir = hero.raw_directory(gender)
    state_path = raw_dir / "pixellab-jobs.json"
    state = json.loads(state_path.read_text(encoding="utf-8"))
    state.setdefault("broom_animation_version", 2)
    hero.save_state(state_path, state)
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


def dress_flight_variants(gender, state, state_path, token, action, state_key):
    base_id = state["base_character_id"]
    group_id = state["actions"][action]["group_id"]
    item_ids = []
    for variants in (state["robes"], state["hats"], state["wands"], state["brooms"]):
        for item_id in variants.values():
            if item_id not in item_ids:
                item_ids.append(item_id)
    dress_jobs = state.setdefault(state_key, {})
    for item_id in item_ids:
        if dress_jobs.get(item_id):
            continue
        try:
            response = gen.api_request(
                f"/characters/{base_id}/equipment/animations/{group_id}",
                token,
                {"item_ids": [item_id]},
            )
        except RuntimeError as error:
            if "HTTP 409" not in str(error) or "already on" not in str(error):
                raise
            dress_jobs[item_id] = "already-on"
            hero.save_state(state_path, state)
            print(f"flight already dressed {gender}/{item_id}", flush=True)
            continue
        job_id = response.get("background_job_id") or response.get("job_id")
        if not job_id and response.get("background_job_ids"):
            job_id = response["background_job_ids"][0]
        if not job_id:
            raise RuntimeError(f"No flight dress job for {gender}/{item_id}: {json.dumps(response)}")
        dress_jobs[item_id] = job_id
        hero.save_state(state_path, state)
        print(f"dressing flight {gender}/{item_id}: {job_id}", flush=True)
    gen.wait_jobs([job for job in dress_jobs.values() if job != "already-on"], token)


def regenerate_flight(gender, token):
    raw_dir = hero.raw_directory(gender)
    state_path = raw_dir / "pixellab-jobs.json"
    state = json.loads(state_path.read_text(encoding="utf-8"))
    if state.get("broom_animation_version") != 2:
        previous = state.get("actions", {}).get("broom")
        if previous and not state.get("broom_action_v1"):
            state["broom_action_v1"] = previous
        state["actions"]["broom"] = {}
        state["broom_animation_version"] = 2
        state.pop("broom_dress_jobs", None)
        state.pop("broom_variant_dress_jobs", None)
        hero.save_state(state_path, state)

    base_id = state["base_character_id"]
    reference = base64.b64encode((raw_dir / "source-down.png").read_bytes()).decode("ascii")
    hero.queue_animations(
        base_id, state["prompt"], reference, state, state_path, token, action_names=("broom",),
    )
    hero.dress_animations(base_id, state, state_path, token, action_names=("broom",))

    dress_flight_variants(gender, state, state_path, token, "broom", "broom_variant_dress_jobs")

    shutil.rmtree(raw_dir / "equipment", ignore_errors=True)
    hero.export_equipment(base_id, raw_dir, token)
    hero.process_equipment(gender)
    hero.save_state(state_path, state)
    print(f"{gender} flight animation regenerated", flush=True)


def regenerate_vertical(gender, token):
    raw_dir = hero.raw_directory(gender)
    state_path = raw_dir / "pixellab-jobs.json"
    state = json.loads(state_path.read_text(encoding="utf-8"))
    base_id = state["base_character_id"]
    state["actions"].pop("broom_south", None)
    state["actions"].setdefault("broom_vertical", {})
    side_frame = 5 if gender == "female" else 6
    frame_choices = state.setdefault("broom_frame_choices", {})
    frame_choices.setdefault("west", side_frame)
    frame_choices.setdefault("east", side_frame)
    frame_choices.setdefault("south", 4)
    frame_choices.setdefault("north", 6)
    if gender == "male":
        south_choices = state.setdefault("broom_variant_frame_choices", {}).setdefault("south", {})
        south_choices.setdefault("frost", 3)
        south_choices.setdefault("emerald", 3)
        state["broom_variant_frame_choices"].setdefault("north", {}).setdefault("frost", 3)
    hero.save_state(state_path, state)
    reference = base64.b64encode((raw_dir / "source-down.png").read_bytes()).decode("ascii")
    hero.queue_animations(
        base_id,
        state["prompt"],
        reference,
        state,
        state_path,
        token,
        action_names=("broom_vertical",),
        direction_names=("south", "north"),
    )
    hero.dress_animations(base_id, state, state_path, token, action_names=("broom_vertical",))
    dress_flight_variants(gender, state, state_path, token, "broom_vertical", "broom_vertical_variant_dress_jobs")
    shutil.rmtree(raw_dir / "equipment", ignore_errors=True)
    hero.export_equipment(base_id, raw_dir, token)
    hero.process_equipment(gender)
    hero.save_state(state_path, state)
    print(f"{gender} vertical flight animation regenerated", flush=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("genders", nargs="*", choices=("female", "male"))
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--regenerate-animation", action="store_true")
    mode.add_argument("--regenerate-vertical", action="store_true")
    args = parser.parse_args()
    token = os.environ.get("PIXELLAB_API_KEY")
    if not token:
        raise SystemExit("PIXELLAB_API_KEY is required")
    genders = args.genders or ["female", "male"]
    if not args.regenerate_animation and not args.regenerate_vertical:
        generate_icons(token)
    for gender in genders:
        if args.regenerate_animation:
            print(f"Regenerating {gender} flight", flush=True)
            regenerate_flight(gender, token)
        elif args.regenerate_vertical:
            print(f"Regenerating {gender} vertical flight", flush=True)
            regenerate_vertical(gender, token)
        else:
            print(f"Generating {gender} brooms", flush=True)
            generate_gender(gender, token)


if __name__ == "__main__":
    main()
