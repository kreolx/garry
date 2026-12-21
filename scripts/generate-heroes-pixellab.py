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
ASSET_VERSION = "v2"
QUALITY = """Render as high-quality hand-crafted retro pixel art: refined readable silhouette, expressive face, 32–48 colors, deliberate clusters, crisp dark pixel outlines, detailed cloth folds, hair, hands and footwear, subtle shaded highlights and no antialiasing. Exactly one character per frame, no duplicate copies, no grid, no contact sheet. Keep identical size, proportions, center and baseline in every view and frame. Transparent background, full character visible, no ground, no scenery, no cast shadow, no text, no UI, no border. No photorealism, smooth gradients, extra limbs, changing accessories, camera rotation, perspective changes, cropping or frame-to-frame scale changes."""
HEROES = {
    "female": "Create one adult witch game heroine with a friendly determined face, long auburn hair visible beneath the hat, a simple floor-length navy wizard robe, one midnight-blue pointed wizard hat, plain dark boots and one slim brown rowan wand held in her right hand. Keep the robe and hat shapes simple so they can be separated into equipment layers.",
    "male": "Create one adult wizard game hero with a friendly determined face, short brown hair visible beneath the hat, a simple floor-length navy wizard robe, one midnight-blue pointed wizard hat, plain dark boots and one slim brown rowan wand held in his right hand. Keep the robe and hat shapes simple so they can be separated into equipment layers.",
}
MOTIONS = {
    "idle": "Stand upright and breathe gently, holding the wand low in the right hand. Keep both feet planted and the hat stable.",
    "walk": "Walk forward with a natural steady gait, arms swinging subtly while the right hand keeps hold of the wand. Keep the hat and robe stable.",
    "attack": "Raise the right-hand wand, aim forward and make one precise spell-casting flick, then recover. Keep the left hand and feet readable.",
    "death": "Collapse forward onto the ground, release the wand beside the body and remain motionless face down.",
    "broom": "Fly in a fixed seated riding pose astride one simple wooden broom. The broom shaft passes directly beneath the pelvis and between the bent legs, points exactly toward the travel direction, and its bristles trail behind the rider. Keep the hips on the shaft, knees bent, torso leaning slightly forward, one hand gripping the shaft in front and the other holding the wand. Never stand, walk, sit beside the broom or hold it sideways. Make an eight-frame seamless hover loop with only restrained vertical bobbing; keep the rider, broom, center, scale and camera stable in every frame and direction.",
    "broom_vertical": "Fly in a fixed seated riding pose astride one wooden broom. In the south view show the rider front-on; in the north view show the rider from behind. In both views keep the broom strictly vertical on screen, directly beneath the pelvis and between both bent legs. For south, point the front handle to the bottom and bristles to the top; for north, point the front handle to the top and bristles to the bottom. Never place the broom horizontally or diagonally, never stand and never sit beside it. Make an eight-frame seamless hover loop with restrained vertical bobbing and a stable rider, broom, center, scale and camera.",
}
BROOM_DIRECTION_PROMPTS = {
    "south": "Front-on rider flying toward the camera. Keep the broom strictly vertical on screen beneath the pelvis and between both bent legs, front handle toward the bottom edge and bristles toward the top edge. No horizontal or diagonal broom.",
    "west": "Left-facing rider in profile. Keep the broom strictly horizontal beneath the pelvis, front handle toward the left edge and bristles toward the right edge.",
    "east": "Right-facing rider in profile. Keep the broom strictly horizontal beneath the pelvis, front handle toward the right edge and bristles toward the left edge.",
    "north": "Rear-view rider flying away from the camera. Keep the broom strictly vertical on screen beneath the pelvis, front handle toward the top edge and bristles toward the bottom edge.",
    "south-west": "Front-left rider. Keep the broom beneath the pelvis, front handle toward the lower-left and bristles toward the upper-right.",
    "north-west": "Rear-left rider. Keep the broom beneath the pelvis, front handle toward the upper-left and bristles toward the lower-right.",
    "north-east": "Rear-right rider. Keep the broom beneath the pelvis, front handle toward the upper-right and bristles toward the lower-left.",
    "south-east": "Front-right rider. Keep the broom beneath the pelvis, front handle toward the lower-right and bristles toward the upper-left.",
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


def raw_directory(gender):
    return ROOT / "assets/hero" / f"pixellab-{ASSET_VERSION}-{gender}"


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
        "animation_name": "broom" if action == "broom_vertical" else action,
        "description": prompt,
        "action_description": MOTIONS[action],
        "mode": "v3" if action.startswith("broom") else "skeleton-v3",
        "directions": directions,
        "frame_count": 8,
        "color_image": {"base64": reference, "format": "png"},
        "force_colors": False,
        "enhance_prompt": False,
    }
    if action.startswith("broom"):
        payload["keep_first_frame"] = False
        payload["direction_prompts"] = BROOM_DIRECTION_PROMPTS
    if group_id:
        payload["animation_group_id"] = group_id
    return payload


def queue_animations(base_id, prompt, reference, state, state_path, token, action_names=ACTIONS, direction_names=DIRECTIONS):
    actions = state.setdefault("actions", {})
    for action in action_names:
        entry = actions.get(action)
        if entry and entry.get("job_ids"):
            continue
        response = gen.api_request("/characters/animations", token, animation_payload(
            base_id, prompt, action, reference, list(direction_names),
        ))
        actions[action] = {"group_id": response["animation_group_id"], "job_ids": response["background_job_ids"]}
        save_state(state_path, state)
        print(f"queued {action}: {len(response['background_job_ids'])} jobs", flush=True)
    for action in action_names:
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
        missing = [direction for direction in direction_names if direction not in ready]
        if missing:
            response = gen.api_request("/characters/animations", token, animation_payload(
                base_id, prompt, action, reference, missing, entry["group_id"],
            ))
            entry["job_ids"].extend(response["background_job_ids"])
            save_state(state_path, state)
            print(f"recovering {action}: {missing}", flush=True)
    gen.wait_jobs([job for action in action_names for job in actions[action]["job_ids"]], token)


def dress_animations(base_id, state, state_path, token, action_names=ACTIONS):
    equipment = wait_equipment(base_id, token)
    items = equipment_items(equipment)
    worn = [item_id(item) for item in items if item.get("worn", item.get("is_worn", True))]
    worn = [value for value in worn if value]
    for action in action_names:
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
    gen.wait_jobs([state["actions"][action]["dress_job_id"] for action in action_names], token)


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


def keep_primary_component(image):
    alpha = image.getchannel("A")
    pixels = alpha.load()
    remaining = {
        (x, y)
        for y in range(image.height)
        for x in range(image.width)
        if pixels[x, y]
    }
    components = []
    while remaining:
        seed = remaining.pop()
        component = [seed]
        stack = [seed]
        while stack:
            x, y = stack.pop()
            for dy in (-1, 0, 1):
                for dx in (-1, 0, 1):
                    point = (x + dx, y + dy)
                    if point in remaining:
                        remaining.remove(point)
                        component.append(point)
                        stack.append(point)
        components.append(component)
    if not components:
        return image
    primary = max(components, key=len)
    mask = Image.new("L", image.size, 0)
    mask_pixels = mask.load()
    for point in primary:
        mask_pixels[point] = 255
    result = image.copy()
    result.putalpha(ImageChops.multiply(alpha, mask))
    return result


def process_equipment(gender, action_names=ACTIONS):
    raw_dir = raw_directory(gender)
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
    animations = {animation["animation_group_id"]: animation for animation in outfit["animations"]}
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

    colour_maps = {}
    fallback_frames = {}
    shared_broom_equipment = {}

    def fallback_item_frame(item, animation, direction, index, framing, path):
        cache_key = (item["item_id"], animation["animation_group_id"], direction, index)
        if cache_key in fallback_frames:
            return fallback_frames[cache_key].copy()
        if direction not in ("south", "north") or animation["animation_group_id"] != state.get("actions", {}).get("broom_vertical", {}).get("group_id"):
            raise RuntimeError(f"Missing equipment frame: {path}")
        if item["item_id"] in state["brooms"].values() and gender == "female":
            if "male" not in shared_broom_equipment:
                shared_dir = raw_directory("male")
                shared_state = json.loads((shared_dir / "pixellab-jobs.json").read_text(encoding="utf-8"))
                shared_outfit = json.loads((shared_dir / "equipment/outfit.json").read_text(encoding="utf-8"))
                shared_broom_equipment["male"] = (shared_dir, shared_state, shared_outfit)
            shared_dir, shared_state, shared_outfit = shared_broom_equipment["male"]
            variant = next(name for name, item_id in state["brooms"].items() if item_id == item["item_id"])
            shared_id = shared_state["brooms"][variant]
            shared_item = next(entry for entry in shared_outfit["items"] if entry["item_id"] == shared_id)
            shared_animation = next(entry for entry in shared_outfit["animations"] if entry["animation_group_id"] == shared_state["actions"]["broom_vertical"]["group_id"])
            shared_path = shared_dir / "equipment" / shared_item["folder"] / "animations" / shared_animation["folder"] / direction / f"frame_{index:03d}.png"
            if shared_path.exists():
                shared_framing = shared_animation.get("framing", {}).get(direction, {"dx": 0, "dy": 0})
                result = frame(shared_path, shared_framing)
                fallback_frames[cache_key] = result.copy()
                print(f"shared PixelLab broom {variant}/{direction}/{index}", flush=True)
                return result
        if item["item_id"] in state["brooms"].values():
            source_id = state["brooms"]["phoenix"]
        elif item["item_id"] in state["wands"].values():
            source_id = state["wands"]["rowan"]
        else:
            raise RuntimeError(f"No local colour fallback for {path}")
        if item["item_id"] == source_id:
            raise RuntimeError(f"Missing colour fallback source: {path}")
        source_item = item_by_id[source_id]
        map_key = (source_id, item["item_id"])
        if map_key not in colour_maps:
            horizontal = animations[state["actions"]["broom"]["group_id"]]
            counts = {}
            for side in ("west", "east"):
                side_framing = horizontal.get("framing", {}).get(side, {"dx": 0, "dy": 0})
                for frame_index in range(8):
                    source_path = equipment_dir / source_item["folder"] / "animations" / horizontal["folder"] / side / f"frame_{frame_index:03d}.png"
                    target_path = equipment_dir / item["folder"] / "animations" / horizontal["folder"] / side / f"frame_{frame_index:03d}.png"
                    source = frame(source_path, side_framing)
                    target = frame(target_path, side_framing)
                    for source_pixel, target_pixel in zip(source.getdata(), target.getdata()):
                        if source_pixel[3] and target_pixel[3]:
                            key = source_pixel[:3]
                            counts.setdefault(key, {}).setdefault(target_pixel[:3], 0)
                            counts[key][target_pixel[:3]] += 1
            colour_maps[map_key] = {
                source_colour: max(targets, key=targets.get)
                for source_colour, targets in counts.items()
            }
        colour_map = colour_maps[map_key]
        source_path = equipment_dir / source_item["folder"] / "animations" / animation["folder"] / direction / f"frame_{index:03d}.png"
        result = frame(source_path, framing)
        pixels = list(result.getdata())
        for pixel_index, pixel in enumerate(pixels):
            if not pixel[3]:
                continue
            colour = pixel[:3]
            if colour not in colour_map:
                colour = min(colour_map, key=lambda candidate: sum((a - b) ** 2 for a, b in zip(candidate, colour)))
            mapped = colour_map[colour]
            pixels[pixel_index] = (*mapped, pixel[3])
        result.putdata(pixels)
        fallback_frames[cache_key] = result.copy()
        print(f"local colour fallback {gender}/{item['name']}/{direction}/{index}", flush=True)
        return result

    def item_frame(item, animation, direction, index, framing):
        path = equipment_dir / item["folder"] / "animations" / animation["folder"] / direction / f"frame_{index:03d}.png"
        if not path.exists():
            return fallback_item_frame(item, animation, direction, index, framing, path)
        return frame(path, framing)

    def normalize_broom(result, game_direction, variant):
        if game_direction in ("down", "up"):
            alpha = result.getchannel("A")
            rows = [any(alpha.getpixel((x, y)) for x in range(96)) for y in range(96)]
            gaps = []
            for y in range(24, 72):
                if rows[y] or not any(rows[:y]) or not any(rows[y + 1:]):
                    continue
                end = y
                while end + 1 < 72 and not rows[end + 1]:
                    end += 1
                if end - y + 1 >= 2:
                    gaps.append((y, end))
            if gaps:
                start, end = min(gaps, key=lambda gap: abs((gap[0] + gap[1]) / 2 - 48))
                pixels = alpha.load()
                for y in range(96):
                    for x in range(96):
                        if (game_direction == "down" and y > end) or (game_direction == "up" and y < start):
                            pixels[x, y] = 0
                result.putalpha(alpha)
        current_box = result.getchannel("A").getbbox()
        if not current_box:
            return result
        current_w = current_box[2] - current_box[0]
        current_h = current_box[3] - current_box[1]
        horizontal = game_direction in ("left", "right")
        if variant != "phoenix" and ((horizontal and current_h > current_w * 0.75) or (not horizontal and current_w > current_h * 0.75)):
            angle = 90 if game_direction in ("left", "down") else -90
            result = result.rotate(angle, resample=Image.Resampling.NEAREST, center=(48, 48))
            current_box = result.getchannel("A").getbbox()
        dx = round(48 - (current_box[0] + current_box[2]) / 2)
        dy = round(48 - (current_box[1] + current_box[3]) / 2)
        aligned = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
        aligned.paste(result, (dx, dy), result)
        return aligned

    for action in action_names:
        base_animation = animations[state["actions"][action]["group_id"]]
        for direction, game_direction in game_directions.items():
            animation = base_animation
            if action == "broom" and direction in ("south", "north") and state.get("actions", {}).get("broom_vertical", {}).get("group_id"):
                animation = animations[state["actions"]["broom_vertical"]["group_id"]]
            if animation["directions"][direction]["frames"] != 8:
                raise RuntimeError(f"Expected 8 frames for {gender}/{action}/{direction}")
            framing = animation.get("framing", {}).get(direction, {"dx": 0, "dy": 0})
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
                    mask_broom_ids = state["brooms"].values()
                    broom_mask = Image.new("L", (96, 96), 0)
                    for broom_id in mask_broom_ids:
                        broom = item_frame(item_by_id[broom_id], animation, direction, index, framing)
                        mask = broom.getchannel("A").filter(ImageFilter.MaxFilter(3))
                        broom_mask = ImageChops.lighter(broom_mask, mask)
                    if gender == "female" and direction in ("south", "north"):
                        horizontal = animations[state["actions"]["broom"]["group_id"]]
                        for side in ("west", "east"):
                            side_framing = horizontal.get("framing", {}).get(side, {"dx": 0, "dy": 0})
                            for broom_id in mask_broom_ids:
                                broom = item_frame(item_by_id[broom_id], horizontal, side, index, side_framing)
                                mask = broom.getchannel("A").filter(ImageFilter.MaxFilter(3))
                                broom_mask = ImageChops.lighter(broom_mask, mask)
                    base.putalpha(ImageChops.subtract(base.getchannel("A"), broom_mask))
                    base = keep_primary_component(base)
                base_frames.append(base)
                after = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
                for item in fixed_after:
                    item_image = item_frame(item, animation, direction, index, framing)
                    if item["slot"] == "hair" and action in ("idle", "broom"):
                        item_image = keep_primary_component(item_image)
                    after.alpha_composite(item_image)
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
                            if layer_name == "broom":
                                result = normalize_broom(result, game_direction, variant)
                        frames.append(result)
                    if layer_name == "wand" and action == "death" and not frames[-1].getchannel("A").getbbox() and frames[-2].getchannel("A").getbbox():
                        frames[-1] = frames[-2].copy()
                    if action == "broom":
                        source_frame = state.get("broom_frame_choices", {}).get(direction, 4)
                        if layer_name == "broom":
                            source_frame = state.get("broom_variant_frame_choices", {}).get(direction, {}).get(variant, source_frame)
                        key_pose = frames[source_frame]
                        hover_offsets = (0, 0, -1, -1, 0, 0, 1, 1)
                        frames = []
                        for offset in hover_offsets:
                            hovered = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
                            hovered.paste(key_pose, (0, offset), key_pose)
                            frames.append(hovered)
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
    raw_dir = raw_directory(gender)
    state_path = raw_dir / "pixellab-jobs.json"
    state = json.loads(state_path.read_text(encoding="utf-8")) if state_path.exists() else {}
    prompt = f"{HEROES[gender]}\n\n{QUALITY}"
    state["prompt"] = prompt
    state["asset_version"] = ASSET_VERSION
    state["quality"] = "pro"
    if not state.get("source_character_id"):
        response = gen.api_request("/create-character-pro", token, {
            "description": prompt,
            "image_size": {"width": 96, "height": 96},
            "method": "create_with_style",
            "view": "low top-down",
            "template_id": "mannequin",
            "style_description": "Premium hand-crafted 16-bit RPG pixel art, refined anatomical proportions, expressive face, crisp clusters and detailed clothing. Match the supplied character description exactly.",
            "target_palette": {"max_colors": 48},
            "no_background": True,
        })
        state["source_character_id"] = response["character_id"]
        state["source_job_id"] = response["background_job_id"]
        save_state(state_path, state)
        print(f"{gender} source: {response['character_id']}", flush=True)
    gen.wait_jobs([state["source_job_id"]], token)
    source_detail = gen.api_request(f"/characters/{state['source_character_id']}", token)
    for direction, game_direction in gen.DIRECTIONS.items():
        url = source_detail["rotation_urls"][direction]
        if url:
            gen.download(url, raw_dir / f"source-{game_direction}.png")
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
    reference = base64.b64encode((raw_dir / "source-down.png").read_bytes()).decode("ascii")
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
    parser.add_argument("--actions", nargs="+", choices=ACTIONS, default=ACTIONS)
    args = parser.parse_args()
    token = os.environ.get("PIXELLAB_API_KEY")
    if not args.process_only and not token:
        raise SystemExit("PIXELLAB_API_KEY is required")
    for gender in args.genders:
        print(f"Generating {gender}", flush=True)
        if args.process_only:
            process_equipment(gender, args.actions)
        else:
            generate(gender, token)


if __name__ == "__main__":
    main()
