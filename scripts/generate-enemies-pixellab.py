#!/usr/bin/env python3
import argparse
import base64
import json
import os
import re
import time
import urllib.error
import urllib.request
from dataclasses import dataclass
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
API = "https://api.pixellab.ai/v2"
DIRECTIONS = {"south": "down", "west": "left", "east": "right", "north": "up"}
ACTIONS = ("idle", "walk", "attack", "death")


@dataclass(frozen=True)
class Creature:
    slug: str
    heading: str
    template: str
    attack: str
    death: str
    movement: str = "Walk with a grounded deliberate gait on all existing limbs."
    idle: str = "Idle in place with restrained breathing and a stable silhouette."


CREATURES = (
    Creature("stoneback-boar", "Каменноспинный кабан", "dog", "Lower the head and ram forward with both tusks.", "Collapse onto the belly, tuck all four legs beneath the body and remain motionless."),
    Creature("webweaver-spider", "Паук-тенетник", "dog", "Strike forward with the mandibles and emit one short web strand while keeping exactly eight legs.", "Fold all eight legs inward around the body and remain motionless.", "Scuttle with exactly eight jointed legs and a low stable abdomen."),
    Creature("forest-pixie-swarm", "Рой лесных пикси", "mannequin", "Dart the complete five-pixie formation forward together and return.", "Scatter exactly five fading leaf shapes and disappear.", "Hover and drift as one cohesive five-pixie diamond formation.", "Pulse gently in a tight five-pixie diamond formation."),
    Creature("marsh-wisp", "Болотный огонёк", "mannequin", "Shoot one small cyan flame forward without growing limbs.", "Break into a few dim square pixels and disappear.", "Float and drift without legs or ground contact.", "Pulse gently as a compact cyan flame with two short trailing ribbons."),
    Creature("mushroom-herbalist", "Грибной знахарь", "mannequin", "Release two blocky spore clouds from the cap while holding the staff.", "Droop the cap over the collapsed body and remain motionless."),
    Creature("treant-root-grabber", "Древень-корнехват", "mannequin", "Send two blunt roots forward from the feet while the trunk stays planted.", "Split the trunk into a few large pieces and remain motionless."),
    Creature("forest-troll-boulderer", "Лесной тролль-валуномет", "mannequin", "Lift the existing boulder overhead and throw it with both feet planted.", "Fall to the ground, drop the boulder beside the body and remain motionless."),
    Creature("animated-knight-armor", "Оживлённые рыцарские доспехи", "mannequin", "Make one wide sword sweep followed by a shield recoil.", "Separate into a helmet, breastplate and several large plate pieces and remain motionless."),
    Creature("ruined-tower-ghost", "Призрак разрушенной башни", "mannequin", "Reach forward with both spectral hands.", "Dissolve the robe from bottom to top into a few square wisps and disappear.", "Float and drift with a torn tapering lower body and no legs.", "Hover gently with a stable hood and no legs."),
    Creature("winged-gargoyle", "Крылатая гаргулья", "dog", "Pounce forward with claws extended and both bat wings spread.", "Fold both wings, break off one horn beside the collapsed body and remain motionless.", "Move on four grounded claws with two large bat wings and a short tail."),
    Creature("cursed-rat-swarm", "Рой проклятых крыс", "dog", "Make the front rats lunge and bite while exactly seven rats remain distinct.", "Scatter a few tail and dust pixels and disappear.", "Crawl as a tight wedge of exactly seven distinct four-pawed rats.", "Crawl in place as a tight wedge of exactly seven distinct rats."),
    Creature("skeletal-warlock", "Костяной чародей", "mannequin", "Raise the staff and release one angular green bolt.", "Drop the staff and leave a separate skull beside the collapsed robe."),
    Creature("portrait-sentinel", "Портрет-дозорный", "mannequin", "Flash both painted eyes and thrust the painted sword outward while remaining inside the frame.", "Tear the canvas into three large ragged sections while leaving the frame visible.", "Shift subtly inside the rectangular frame without becoming a free-standing human.", "Remain a flat rectangular framed portrait with a faint eye pulse."),
    Creature("marauder-crossbowman", "Мародёр с арбалетом", "mannequin", "Raise and fire the compact crossbow with one brief pale bolt.", "Drop the crossbow beside the fallen cloaked body and remain motionless."),
    Creature("echo-devourer", "Пожиратель эха", "mannequin", "Open a bright violet vertical mouth in the torso and emit one square sound wave.", "Collapse into a flat shadow puddle as exactly three runes vanish."),
    Creature("cursed-forest-heart", "Сердце Проклятого Бора", "mannequin", "Slam roots and both branch arms downward while the crimson heart pulses.", "Extinguish the heart and split the stump into several large chunks.", "Move slowly on thick spreading roots while keeping all three root seals visible."),
    Creature("web-thicket-mother", "Мать Паутинной Чащи", "dog", "Strike with the front legs and release a broad web fan while keeping exactly eight legs.", "Curl all eight legs beneath the cracked abdomen and remain motionless.", "Crawl heavily on exactly eight thick segmented legs."),
    Creature("unbending-castellan", "Несгибаемый Кастелян", "mannequin", "Slam the tower shield and make one horizontal sword sweep with both chains trailing.", "Scatter the large armor pieces around the dim cyan core and remain motionless."),
    Creature("empty-halls-king", "Король Пустых Залов", "mannequin", "Raise the scepter and release three large angular soul shards.", "Drop the broken crown as the robe dissolves upward into square wisps and disappears.", "Float with a torn floor-length robe, broken crown and scepter."),
    Creature("citadel-chimera", "Трёхглавый Страж Разрушенной Цитадели", "lion", "Make a short synchronized strike with the lion, wyvern and goat heads while all four paws stay grounded.", "Collapse all four legs and lay all three necks on the ground.", "Walk on all four paws with exactly three heads, one pair of wings and one heavy tail."),
)


def read_prompts():
    text = (ROOT / "docs/enemies.md").read_text(encoding="utf-8")
    quality = re.search(r"\*\*Общий блок качества.*?```text\n(.*?)\n```", text, re.S).group(1)
    result = {}
    for creature in CREATURES:
        match = re.search(rf"### {re.escape(creature.heading)}\n\n```text\n(.*?)\n```", text, re.S)
        if not match:
            raise RuntimeError(f"Prompt not found: {creature.heading}")
        result[creature.slug] = f"{match.group(1)}\n\n{quality}"
    return result


def api_request(path, token, payload=None, attempt=0):
    headers = {"Authorization": f"Bearer {token}"}
    data = None
    if payload is not None:
        data = json.dumps(payload).encode("utf-8")
        headers["Content-Type"] = "application/json"
    request = urllib.request.Request(API + path, data=data, headers=headers)
    try:
        with urllib.request.urlopen(request, timeout=180) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        body = error.read().decode("utf-8", errors="replace")
        if (error.code == 429 or error.code >= 500) and attempt < 8:
            delay = min(90, 5 * (2 ** attempt))
            print(f"HTTP {error.code}; retry in {delay}s: {path}", flush=True)
            time.sleep(delay)
            return api_request(path, token, payload, attempt + 1)
        raise RuntimeError(f"PixelLab HTTP {error.code} {path}: {body}") from error
    except (urllib.error.URLError, TimeoutError, OSError) as error:
        if attempt >= 8:
            raise RuntimeError(f"PixelLab network error {path}: {error}") from error
        delay = min(60, 5 * (attempt + 1))
        print(f"Network error; retry in {delay}s: {path}", flush=True)
        time.sleep(delay)
        return api_request(path, token, payload, attempt + 1)


def wait_jobs(job_ids, token):
    pending = set(job_ids)
    while pending:
        for job_id in list(pending):
            job = api_request(f"/background-jobs/{job_id}", token)
            status = job["status"]
            if status == "completed":
                pending.remove(job_id)
                print(f"completed {job_id}; {len(pending)} pending", flush=True)
            elif status == "failed":
                raise RuntimeError(f"PixelLab job {job_id} failed: {json.dumps(job.get('last_response'), ensure_ascii=False)}")
        if pending:
            print(f"waiting for {len(pending)} PixelLab jobs", flush=True)
            time.sleep(10)


def download(url, path, attempt=0):
    path.parent.mkdir(parents=True, exist_ok=True)
    request = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
    try:
        with urllib.request.urlopen(request, timeout=180) as response:
            path.write_bytes(response.read())
    except (urllib.error.URLError, TimeoutError, OSError) as error:
        if attempt >= 6:
            raise RuntimeError(f"Download failed {url}: {error}") from error
        delay = min(45, 4 * (attempt + 1))
        print(f"Download retry in {delay}s: {path}", flush=True)
        time.sleep(delay)
        return download(url, path, attempt + 1)


def normalize_frames(paths, output_paths):
    images = [Image.open(path).convert("RGBA") for path in paths]
    if not images or any(image.getchannel("A").getbbox() is None for image in images):
        raise RuntimeError(f"Empty animation frame: {paths}")

    def measure(frames):
        anchor_box = frames[0].getchannel("A").getbbox()
        anchor_x = (anchor_box[0] + anchor_box[2]) / 2
        anchor_y = (anchor_box[1] + anchor_box[3]) / 2
        boxes = []
        for image in frames:
            box = image.getchannel("A").getbbox()
            boxes.append((box[0] - anchor_x, box[1] - anchor_y, box[2] - anchor_x, box[3] - anchor_y))
        union = (
            min(box[0] for box in boxes),
            min(box[1] for box in boxes),
            max(box[2] for box in boxes),
            max(box[3] for box in boxes),
        )
        return anchor_x, anchor_y, union

    anchor_x, anchor_y, union = measure(images)
    width = union[2] - union[0]
    height = union[3] - union[1]
    if width > 96 or height > 96:
        factor = min(96 / width, 96 / height)
        images = [
            image.resize((max(1, round(image.width * factor)), max(1, round(image.height * factor))), Image.Resampling.NEAREST)
            for image in images
        ]
        anchor_x, anchor_y, union = measure(images)
        print(f"Uniform fit to 96x96 for {paths[0]}: {factor:.3f}", flush=True)
    center_x = anchor_x + (union[0] + union[2]) / 2
    center_y = anchor_y + (union[1] + union[3]) / 2
    for image, output_path in zip(images, output_paths):
        left = round(center_x - 48)
        top = round(center_y - 48)
        frame = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
        crop = image.crop((left, top, left + 96, top + 96))
        frame.alpha_composite(crop)
        output_path.parent.mkdir(parents=True, exist_ok=True)
        frame.save(output_path)


def make_sheet(frame_paths, sheet_path):
    sheet = Image.new("RGBA", (96 * 8, 96), (0, 0, 0, 0))
    for index, path in enumerate(frame_paths):
        with Image.open(path) as frame:
            sheet.alpha_composite(frame.convert("RGBA"), (index * 96, 0))
    sheet_path.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(sheet_path)


def save_state(path, state):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(state, indent=2, ensure_ascii=False), encoding="utf-8")
    temporary.replace(path)


def animation_payload(creature, prompt, action, motion, character_id, reference, directions, group_id=None):
    payload = {
        "character_id": character_id,
        "animation_name": action,
        "description": prompt,
        "action_description": motion,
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


def generate(creature, prompt, token):
    raw_dir = ROOT / "assets/enemy" / f"pixellab-{creature.slug}"
    game_dir = ROOT / "client/public/enemies" / creature.slug
    state_path = raw_dir / "pixellab-jobs.json"
    state = json.loads(state_path.read_text(encoding="utf-8")) if state_path.exists() else {}
    if state.get("completed"):
        print(f"{creature.slug}: already completed", flush=True)
        return
    state["prompt"] = prompt
    if not state.get("character_id"):
        response = api_request("/create-character-v3", token, {
            "description": prompt,
            "name": creature.slug,
            "image_size": {"width": 96, "height": 96},
            "view": "low top-down",
            "template_id": creature.template,
            "no_background": True,
            "outline": "single color black outline",
            "detail": "low detail",
            "enhance_prompt": False,
        })
        state["character_id"] = response["character_id"]
        state["create_job_id"] = response["background_job_id"]
        save_state(state_path, state)
        print(f"{creature.slug}: character {state['character_id']}", flush=True)
    wait_jobs([state["create_job_id"]], token)
    character_id = state["character_id"]
    detail = api_request(f"/characters/{character_id}", token)
    if detail.get("status") != "completed":
        raise RuntimeError(f"Character {character_id} is {detail.get('status')}")
    for direction, game_direction in DIRECTIONS.items():
        url = detail["rotation_urls"][direction]
        if url:
            download(url, raw_dir / game_direction / "base.png")
    reference = base64.b64encode((ROOT / "assets/enemy/pixellab-wolf-v2/left/idle-00.png").read_bytes()).decode("ascii")
    actions = state.setdefault("actions", {})
    motion = {"idle": creature.idle, "walk": creature.movement, "attack": creature.attack, "death": creature.death}
    for action in ACTIONS:
        entry = actions.get(action)
        if entry and entry.get("job_ids"):
            continue
        response = api_request("/characters/animations", token, animation_payload(
            creature, prompt, action, motion[action], character_id, reference, list(DIRECTIONS),
        ))
        actions[action] = {"group_id": response["animation_group_id"], "job_ids": response["background_job_ids"]}
        save_state(state_path, state)
        print(f"{creature.slug}: queued {action}, {len(response['background_job_ids'])} jobs", flush=True)
    for action in ACTIONS:
        entry = actions[action]
        wait_jobs(entry["job_ids"], token)
        detail = api_request(f"/characters/{character_id}", token)
        groups = {group.get("animation_group_id"): group for group in detail["animations"]}
        group = groups.get(entry["group_id"])
        ready_directions = {
            direction["direction"]
            for direction in (group or {}).get("directions", [])
            if len(direction.get("frames", [])) == 8
        } if group else set()
        missing = [direction for direction in DIRECTIONS if direction not in ready_directions]
        if missing:
            response = api_request("/characters/animations", token, animation_payload(
                creature, prompt, action, motion[action], character_id, reference, missing, entry["group_id"],
            ))
            entry["job_ids"].extend(response["background_job_ids"])
            save_state(state_path, state)
            print(f"{creature.slug}: recovering {action} directions {missing}", flush=True)
    wait_jobs([job_id for entry in actions.values() for job_id in entry["job_ids"]], token)
    detail = api_request(f"/characters/{character_id}", token)
    groups = {group.get("animation_group_id"): group for group in detail["animations"]}
    for action in ACTIONS:
        group = groups.get(actions[action]["group_id"])
        if not group:
            raise RuntimeError(f"Animation group missing for {creature.slug}/{action}")
        by_direction = {direction["direction"]: direction for direction in group["directions"]}
        for direction, game_direction in DIRECTIONS.items():
            animation = by_direction.get(direction)
            if not animation or len(animation["frames"]) != 8:
                raise RuntimeError(f"Expected 8 frames for {creature.slug}/{action}/{direction}: {animation}")
            downloaded = []
            normalized = []
            for index, url in enumerate(animation["frames"]):
                downloaded_path = raw_dir / game_direction / f"{action}-source-{index:02d}.png"
                normalized_path = raw_dir / game_direction / f"{action}-{index:02d}.png"
                download(url, downloaded_path)
                downloaded.append(downloaded_path)
                normalized.append(normalized_path)
            normalize_frames(downloaded, normalized)
            make_sheet(normalized, raw_dir / game_direction / f"{action}-sheet.png")
            make_sheet(normalized, game_dir / game_direction / f"{action}.png")
            print(f"saved {creature.slug}/{game_direction}/{action}", flush=True)
    state["completed"] = True
    save_state(state_path, state)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("creatures", nargs="+", choices=[creature.slug for creature in CREATURES])
    args = parser.parse_args()
    token = os.environ.get("PIXELLAB_API_KEY")
    if not token:
        raise SystemExit("PIXELLAB_API_KEY is required")
    prompts = read_prompts()
    by_slug = {creature.slug: creature for creature in CREATURES}
    for slug in args.creatures:
        print(f"Generating {slug}", flush=True)
        generate(by_slug[slug], prompts[slug], token)


if __name__ == "__main__":
    main()
