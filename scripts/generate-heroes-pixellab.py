#!/usr/bin/env python3
import argparse
import base64
import importlib.util
import json
import os
import time
import urllib.request
import zipfile
from pathlib import Path

from PIL import Image, ImageChops, ImageFilter

ROOT = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("enemy_pixellab", ROOT / "scripts/generate-enemies-pixellab.py")
gen = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(gen)

DIRECTIONS = ("south", "west", "east", "north")
ACTIONS = ("idle", "walk", "attack", "death", "broom")
QUALITY = """Render as deliberately simple retro pixel art matching the supplied thorn wolf style reference: chunky readable silhouette, 12–16 colors, large flat color clusters, dark pixel outlines, sparse rough detail and no antialiasing. Exactly one character per frame, no duplicate copies, no grid, no contact sheet. Keep identical size, proportions, center and baseline in every view and frame. Transparent background, full character visible, no ground, no scenery, no cast shadow, no text, no UI, no border. No photorealism, gradients, tiny ornamentation, extra limbs, changing accessories, camera rotation, perspective changes, cropping or frame-to-frame scale changes."""
HEROES = {
    "female": "Create one adult witch game heroine with a friendly determined face, long auburn hair visible beneath the hat, a simple floor-length navy wizard robe, one midnight-blue pointed wizard hat, plain dark boots and one slim brown rowan wand held in her right hand. Keep the robe and hat shapes simple so they can be separated into equipment layers.",
    "male": "Create one adult wizard game hero with a friendly determined face, short brown hair visible beneath the hat, a simple floor-length navy wizard robe, one midnight-blue pointed wizard hat, plain dark boots and one slim brown rowan wand held in his right hand. Keep the robe and hat shapes simple so they can be separated into equipment layers.",
}
MOTIONS = {
    "idle": "Stand upright and breathe gently, holding the wand low in the right hand. Keep both feet planted and the hat stable.",
    "walk": "Walk forward with a natural steady gait, arms swinging subtly while the right hand keeps hold of the wand. Keep the hat and robe stable.",
    "attack": "Raise the right-hand wand, aim forward and make one precise spell-casting flick, then recover. Keep the left hand and feet readable.",
    "death": "Collapse forward onto the ground, release the wand beside the body and remain motionless face down.",
    "broom": "Fly while seated securely on one simple wooden broom angled forward, legs bent to one side, one hand holding the broom and the other holding the wand. Hover with restrained bobbing and keep the broom beneath the body.",
}
ROBES = {
    "navy": None,
    "festive_burgundy": "#7f1d2d",
    "emerald": "#1f4d3a",
    "plum": "#4c2a5c",
    "midnight_snow": "#1e293b",
}
HATS = {
    "midnight": None,
    "burgundy": "#631624",
    "forest": "#173d2d",
    "plum": "#3b1f4a",
    "snow": "#cbd5e1",
}
WANDS = {
    "rowan": None,
    "willow": "#b9a47c",
    "holly": "#5b321d",
    "yew": "#3f2721",
    "elder": "#d6c6a1",
}


def save_state(path, state):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(state, indent=2, ensure_ascii=False), encoding="utf-8")
    temporary.replace(path)


def item_id(item):
    return item.get("id") or item.get("item_id")


def equipment_items(equipment):
    items = equipment.get("items", equipment.get("equipment", []))
    if isinstance(items, dict):
        items = list(items.values())
    return items


def get_equipment(character_id, token):
    return gen.api_request(f"/characters/{character_id}/equipment", token)


def wait_equipment(character_id, token):
    for _ in range(180):
        try:
            equipment = get_equipment(character_id, token)
            items = equipment_items(equipment)
            pending = [item for item in items if item.get("status") in ("pending", "processing", "generating")]
            if items and not pending:
                return equipment
        except RuntimeError as error:
            if "HTTP 409" not in str(error) and "HTTP 423" not in str(error) and "HTTP 404" not in str(error):
                raise
        time.sleep(10)
    raise RuntimeError(f"Equipment did not become ready for {character_id}")


def find_item(items, slot, text):
    for item in items:
        if item.get("slot") == slot:
            return item
    for item in items:
        searchable = f"{item.get('name', '')} {item.get('description', '')}".lower()
        if text in searchable:
            return item
    raise RuntimeError(f"Cannot find {slot}/{text} in {json.dumps(items, ensure_ascii=False)}")


def animation_payload(base_id, prompt, action, reference, directions, group_id=None):
    payload = {
        "character_id": base_id,
        "animation_name": action,
        "description": prompt,
        "action_description": MOTIONS[action],
        "mode": "skeleton-v3",
        "directions": directions,
        "frame_count": 8,
        "color_image": {"base64": reference, "format": "png"},
        "force_colors": False,
        "enhance_prompt": False,
    }
    if group_id:
        payload["animation_group_id"] = group_id
    return payload


def queue_animations(base_id, prompt, reference, state, state_path, token):
    actions = state.setdefault("actions", {})
    for action in ACTIONS:
        entry = actions.get(action)
        if entry and entry.get("job_ids"):
            continue
        response = gen.api_request("/characters/animations", token, animation_payload(
            base_id, prompt, action, reference, list(DIRECTIONS),
        ))
        actions[action] = {"group_id": response["animation_group_id"], "job_ids": response["background_job_ids"]}
        save_state(state_path, state)
        print(f"queued {action}: {len(response['background_job_ids'])} jobs", flush=True)
    for action in ACTIONS:
        entry = actions[action]
        gen.wait_jobs(entry["job_ids"], token)
        detail = gen.api_request(f"/characters/{base_id}", token)
        groups = {group.get("animation_group_id"): group for group in detail.get("animations", [])}
        group = groups.get(entry["group_id"])
        ready = {
            direction["direction"]
            for direction in (group or {}).get("directions", [])
            if len(direction.get("frames", [])) == 8
        } if group else set()
        missing = [direction for direction in DIRECTIONS if direction not in ready]
        if missing:
            response = gen.api_request("/characters/animations", token, animation_payload(
                base_id, prompt, action, reference, missing, entry["group_id"],
            ))
            entry["job_ids"].extend(response["background_job_ids"])
            save_state(state_path, state)
            print(f"recovering {action}: {missing}", flush=True)
    gen.wait_jobs([job for entry in actions.values() for job in entry["job_ids"]], token)


def dress_animations(base_id, state, state_path, token):
    equipment = wait_equipment(base_id, token)
    items = equipment_items(equipment)
    worn = [item_id(item) for item in items if item.get("worn", item.get("is_worn", True))]
    worn = [value for value in worn if value]
    for action in ACTIONS:
        entry = state["actions"][action]
        if entry.get("dress_job_id"):
            continue
        response = gen.api_request(
            f"/characters/{base_id}/equipment/animations/{entry['group_id']}",
            token,
            {"item_ids": worn},
        )
        job = response.get("background_job_id") or response.get("job_id")
        if not job and response.get("background_job_ids"):
            job = response["background_job_ids"][0]
        if not job:
            raise RuntimeError(f"No dress job in {json.dumps(response, ensure_ascii=False)}")
        entry["dress_job_id"] = job
        save_state(state_path, state)
        print(f"dressing {action}: {job}", flush=True)
    gen.wait_jobs([state["actions"][action]["dress_job_id"] for action in ACTIONS], token)


def recolour(base_id, original_id, variants, state_key, state, state_path, token):
    result = state.setdefault(state_key, {})
    for name, colour in variants.items():
        if colour is None:
            result[name] = original_id
            continue
        if result.get(name):
            continue
        response = gen.api_request(
            f"/characters/{base_id}/equipment/items/{original_id}/recolour",
            token,
            {"colour": colour},
        )
        new_id = response.get("item_id") or response.get("new_item_id") or response.get("id")
        if not new_id and isinstance(response.get("item"), dict):
            new_id = item_id(response["item"])
        if not new_id:
            raise RuntimeError(f"No recoloured item id in {json.dumps(response, ensure_ascii=False)}")
        result[name] = new_id
        save_state(state_path, state)
        print(f"recoloured {state_key}/{name}: {new_id}", flush=True)


def export_equipment(base_id, raw_dir, token):
    path = raw_dir / "equipment.zip"
    request = urllib.request.Request(
        f"{gen.API}/characters/{base_id}/equipment/export",
        headers={"Authorization": f"Bearer {token}", "User-Agent": "Mozilla/5.0"},
    )
    with urllib.request.urlopen(request, timeout=300) as response:
        path.write_bytes(response.read())
    with zipfile.ZipFile(path) as archive:
        archive.extractall(raw_dir / "equipment")
    print(f"exported {path}", flush=True)


def process_equipment(gender):
    raw_dir = ROOT / "assets/hero" / f"pixellab-{gender}"
    equipment_dir = raw_dir / "equipment"
    state = json.loads((raw_dir / "pixellab-jobs.json").read_text(encoding="utf-8"))
    outfit = json.loads((equipment_dir / "outfit.json").read_text(encoding="utf-8"))
    item_by_id = {item["item_id"]: item for item in outfit["items"]}
    broom_ids = set(state.get("brooms", {}).values())
    fixed_items = [
        item for item in outfit["items"]
        if item["slot"] not in ("top", "head", "held") and item["item_id"] not in broom_ids
    ]
    top_index = outfit["draw_order"].index("top")
    fixed_before = [item for item in fixed_items if outfit["draw_order"].index(item["slot"]) < top_index]
    fixed_after = [item for item in fixed_items if outfit["draw_order"].index(item["slot"]) > top_index]
    animations = {animation["name"]: animation for animation in outfit["animations"]}
    game_directions = {"south": "down", "west": "left", "east": "right", "north": "up"}
    variants = [("base", "base", {"base": None})]
    variants.append(("robe", "robes", state["robes"]))
    variants.append(("hat", "hats", state["hats"]))
    variants.append(("wand", "wands", state["wands"]))
    if state.get("brooms"):
        variants.append(("broom", "brooms", state["brooms"]))

    def frame(path, framing):
        with Image.open(path) as source:
            image = source.convert("RGBA")
            left = framing["dx"]
            top = framing["dy"]
            return image.crop((left, top, left + 96, top + 96))

    def item_frame(item, animation, direction, index, framing):
        path = equipment_dir / item["folder"] / "animations" / animation["folder"] / direction / f"frame_{index:03d}.png"
        return frame(path, framing)

    for action in ACTIONS:
        animation = animations[action]
        for direction, game_direction in game_directions.items():
            if animation["directions"][direction]["frames"] != 8:
                raise RuntimeError(f"Expected 8 frames for {gender}/{action}/{direction}")
            framing = animation["framing"][direction]
            base_frames = []
            fixed_after_frames = []
            for index in range(8):
                layers = [frame(
                    equipment_dir / "bare" / "animations" / animation["folder"] / direction / f"frame_{index:03d}.png",
                    framing,
                )]
                layers.extend(item_frame(item, animation, direction, index, framing) for item in fixed_before)
                base = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
                for layer in layers:
                    base.alpha_composite(layer)
                wand = item_frame(item_by_id[state["wands"]["rowan"]], animation, direction, index, framing)
                wand_mask = wand.getchannel("A").filter(ImageFilter.MaxFilter(3))
                base.putalpha(ImageChops.subtract(base.getchannel("A"), wand_mask))
                if action == "broom" and state.get("brooms", {}).get("oak"):
                    broom = item_frame(item_by_id[state["brooms"]["oak"]], animation, direction, index, framing)
                    broom_mask = broom.getchannel("A").filter(ImageFilter.MaxFilter(3))
                    base.putalpha(ImageChops.subtract(base.getchannel("A"), broom_mask))
                base_frames.append(base)
                after = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
                for item in fixed_after:
                    after.alpha_composite(item_frame(item, animation, direction, index, framing))
                fixed_after_frames.append(after)

            for layer_name, state_key, layer_variants in variants:
                if layer_name == "broom" and action != "broom":
                    continue
                for variant, variable_id in layer_variants.items():
                    frames = []
                    for index in range(8):
                        if layer_name == "base":
                            result = base_frames[index]
                        else:
                            result = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
                            item = item_by_id[variable_id]
                            result.alpha_composite(item_frame(item, animation, direction, index, framing))
                            if layer_name == "robe":
                                result.alpha_composite(fixed_after_frames[index])
                            if gender == "male" and action == "walk" and direction == "west":
                                source_wand = item_frame(item_by_id[state["wands"]["rowan"]], animation, direction, index, framing)
                                if layer_name == "wand":
                                    lower_alpha = source_wand.getchannel("A").copy()
                                    for y in range(48):
                                        for x in range(96):
                                            lower_alpha.putpixel((x, y), 0)
                                    result.putalpha(lower_alpha)
                                elif layer_name == "robe":
                                    upper_alpha = source_wand.getchannel("A")
                                    for y in range(48, 96):
                                        for x in range(96):
                                            upper_alpha.putpixel((x, y), 0)
                                    upper_alpha = upper_alpha.filter(ImageFilter.MaxFilter(3))
                                    result.putalpha(ImageChops.subtract(result.getchannel("A"), upper_alpha))
                                    cleaned_alpha = result.getchannel("A")
                                    for y in range(20, 43):
                                        for x in range(40, 78):
                                            cleaned_alpha.putpixel((x, y), 0)
                                    result.putalpha(cleaned_alpha)
                            if layer_name == "broom":
                                oak = item_frame(item_by_id[state["brooms"]["oak"]], animation, direction, index, framing)
                                if variant != "oak":
                                    current_box = result.getchannel("A").getbbox()
                                    oak_box = oak.getchannel("A").getbbox()
                                    if current_box and oak_box:
                                        current_w = current_box[2] - current_box[0]
                                        current_h = current_box[3] - current_box[1]
                                        oak_w = oak_box[2] - oak_box[0]
                                        oak_h = oak_box[3] - oak_box[1]
                                        if current_h > current_w * 1.3 and oak_w > oak_h * 1.3:
                                            angle = 90 if game_direction == "left" else -90
                                            result = result.rotate(angle, resample=Image.Resampling.NEAREST, center=(48, 48))
                                        current_box = result.getchannel("A").getbbox()
                                        dx = round((oak_box[0] + oak_box[2] - current_box[0] - current_box[2]) / 2)
                                        dy = round((oak_box[1] + oak_box[3] - current_box[1] - current_box[3]) / 2)
                                        aligned = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
                                        aligned.paste(result, (dx, dy), result)
                                        result = aligned
                        frames.append(result)
                    layer_path = "base" if layer_name == "base" else f"{layer_name}/{variant}"
                    raw_sheet = raw_dir / "sheets" / layer_path / game_direction / f"{action}-sheet.png"
                    game_sheet = ROOT / "client/public/hero" / gender / layer_path / game_direction / f"{action}.png"
                    frame_paths = frames_to_files(frames, raw_dir / "frames" / layer_path / game_direction / action)
                    gen.make_sheet(frame_paths, raw_sheet)
                    gen.make_sheet(frame_paths, game_sheet)
                    print(f"built {gender}/{layer_path}/{game_direction}/{action}", flush=True)


def frames_to_files(frames, directory):
    directory.mkdir(parents=True, exist_ok=True)
    paths = []
    for index, image in enumerate(frames):
        path = directory / f"frame_{index:03d}.png"
        image.save(path)
        paths.append(path)
    return paths


def generate(gender, token):
    raw_dir = ROOT / "assets/hero" / f"pixellab-{gender}"
    state_path = raw_dir / "pixellab-jobs.json"
    state = json.loads(state_path.read_text(encoding="utf-8")) if state_path.exists() else {}
    prompt = f"{HEROES[gender]}\n\n{QUALITY}"
    state["prompt"] = prompt
    if not state.get("source_character_id"):
        response = gen.api_request("/create-character-v3", token, {
            "description": prompt,
            "name": f"hogsmeade-{gender}-source",
            "image_size": {"width": 96, "height": 96},
            "view": "low top-down",
            "template_id": "mannequin",
            "no_background": True,
            "outline": "single color black outline",
            "detail": "low detail",
            "enhance_prompt": False,
        })
        state["source_character_id"] = response["character_id"]
        state["source_job_id"] = response["background_job_id"]
        save_state(state_path, state)
        print(f"{gender} source: {response['character_id']}", flush=True)
    gen.wait_jobs([state["source_job_id"]], token)
    if not state.get("base_character_id"):
        response = gen.api_request("/create-character-state", token, {
            "character_id": state["source_character_id"],
            "paperdoll_base": True,
            "state_name": "paperdoll",
            "no_background": True,
        })
        state["base_character_id"] = response["character_id"]
        state["paperdoll_job_id"] = response["background_job_id"]
        save_state(state_path, state)
        print(f"{gender} paperdoll: {response['character_id']}", flush=True)
    gen.wait_jobs([state["paperdoll_job_id"]], token)
    base_id = state["base_character_id"]
    equipment = wait_equipment(base_id, token)
    items = equipment_items(equipment)
    print(f"{gender} equipment: {json.dumps(equipment, ensure_ascii=False)}", flush=True)
    defaults = state.setdefault("default_items", {})
    if not defaults.get("robe"):
        defaults["robe"] = item_id(find_item(items, "top", "robe"))
    if not defaults.get("hat"):
        defaults["hat"] = item_id(find_item(items, "head", "hat"))
    if not defaults.get("wand"):
        defaults["wand"] = item_id(find_item(items, "held", "wand"))
    save_state(state_path, state)
    reference = base64.b64encode((ROOT / "assets/enemy/pixellab-wolf-v2/left/idle-00.png").read_bytes()).decode("ascii")
    queue_animations(base_id, prompt, reference, state, state_path, token)
    dress_animations(base_id, state, state_path, token)
    recolour(base_id, defaults["robe"], ROBES, "robes", state, state_path, token)
    recolour(base_id, defaults["hat"], HATS, "hats", state, state_path, token)
    recolour(base_id, defaults["wand"], WANDS, "wands", state, state_path, token)
    export_equipment(base_id, raw_dir, token)
    process_equipment(gender)
    state["completed"] = True
    save_state(state_path, state)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("genders", nargs="+", choices=("female", "male"))
    parser.add_argument("--process-only", action="store_true")
    args = parser.parse_args()
    token = os.environ.get("PIXELLAB_API_KEY")
    if not args.process_only and not token:
        raise SystemExit("PIXELLAB_API_KEY is required")
    for gender in args.genders:
        print(f"Generating {gender}", flush=True)
        if args.process_only:
            process_equipment(gender)
        else:
            generate(gender, token)


if __name__ == "__main__":
    main()
