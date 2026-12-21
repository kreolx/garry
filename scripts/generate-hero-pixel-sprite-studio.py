#!/usr/bin/env python3
import argparse
import io
import json
import shutil
import statistics
import time
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "assets/hero/pixel-sprite-studio-v2-male"
GAME = ROOT / "client/public/hero/male"
DIRECTIONS = ("down", "left", "right", "up")
ACTIONS = ("idle", "walk", "attack", "death", "broom")
FRAME_RATES = {"idle": 7, "walk": 10, "attack": 12, "death": 7, "broom": 8}
CHARACTER = (
    "One adult man wizard, full-body 16-bit RPG game sprite, friendly determined masculine face, clean-shaven, "
    "short chestnut-brown hair with warm reddish highlights visible beneath the hat, "
    "midnight-violet pointed wizard hat with a small old-gold buckle, "
    "floor-length sapphire-navy robe with pale blue trim, charcoal boots, slim chestnut wand in his right hand. "
    "Slim build with subtly broad shoulders and the same overall proportions and scale as a matching female hero. "
    "Front view, facing the camera, standing in a neutral pose with both boots visible. "
    "Low top-down three-quarter RPG camera, entire character visible and centered, stable anatomical proportions, "
    "hand-crafted crisp pixel clusters, clean dark outlines, expressive readable eyes, detailed short hair and cloth folds, "
    "flat limited 48-color palette, no antialiasing, pure solid black background. "
    "Hat is distinctly violet-navy, robe is distinctly blue, hair is rich chestnut brown, wand is dark reddish brown. "
    "Exactly one male character, no beard, no moustache, no long hair, no scenery, no floor, no shadow, "
    "no text, no border, no duplicate, no extra limbs."
)


def request_json(url, payload=None, timeout=120):
    data = json.dumps(payload).encode("utf-8") if payload is not None else None
    request = urllib.request.Request(url, data=data, headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(request, timeout=timeout) as response:
        return json.load(response)


def upload_image(base_url, path):
    boundary = "----Hogsmeade" + uuid.uuid4().hex
    content_type = "video/mp4" if path.suffix.lower() == ".mp4" else "image/png"
    body = bytearray()
    body.extend(
        f'--{boundary}\r\nContent-Disposition: form-data; name="image"; filename="{path.name}"\r\n'
        f'Content-Type: {content_type}\r\n\r\n'.encode("utf-8")
    )
    body.extend(path.read_bytes())
    body.extend(f"\r\n--{boundary}\r\nContent-Disposition: form-data; name=\"overwrite\"\r\n\r\ntrue\r\n--{boundary}--\r\n".encode("utf-8"))
    request = urllib.request.Request(
        f"{base_url}/upload/image", data=bytes(body),
        headers={"Content-Type": f"multipart/form-data; boundary={boundary}"},
    )
    with urllib.request.urlopen(request, timeout=120) as response:
        return json.load(response)["name"]


def execute(base_url, graph, output_kind="images", multiple=False):
    prompt_id = request_json(f"{base_url}/prompt", {
        "prompt": graph, "client_id": str(uuid.uuid4()),
    })["prompt_id"]
    deadline = time.monotonic() + 1800
    while time.monotonic() < deadline:
        history = request_json(f"{base_url}/history/{prompt_id}")
        if prompt_id in history:
            entry = history[prompt_id]
            status = entry.get("status", {})
            if status.get("status_str") == "error":
                raise RuntimeError(json.dumps(status, ensure_ascii=False))
            files = [
                ("videos" if item["filename"].lower().endswith((".mp4", ".webm", ".mov")) else key, item)
                for output in entry.get("outputs", {}).values()
                for key in dict.fromkeys((output_kind, "images", "videos"))
                for item in output.get(key, [])
                if item.get("type", "output") == "output"
            ]
            if files:
                def download(item):
                    query = urllib.parse.urlencode({
                        "filename": item["filename"], "subfolder": item.get("subfolder", ""),
                        "type": item.get("type", "output"),
                    })
                    with urllib.request.urlopen(f"{base_url}/view?{query}", timeout=180) as response:
                        return response.read()
                if multiple:
                    return [(key, download(item)) for key, item in files]
                return download(files[0][1])
        time.sleep(1)
    raise TimeoutError(f"ComfyUI job timed out: {prompt_id}")


def z_workflow(seed):
    return {
        "1": {"class_type": "UNETLoader", "inputs": {"unet_name": "z_image_turbo_int8_convrot.safetensors", "weight_dtype": "default"}},
        "2": {"class_type": "CLIPLoader", "inputs": {"clip_name": "qwen_3_4b_fp8_mixed.safetensors", "type": "lumina2", "device": "default"}},
        "3": {"class_type": "VAELoader", "inputs": {"vae_name": "ae.safetensors"}},
        "4": {"class_type": "LoraLoaderModelOnly", "inputs": {"model": ["1", 0], "lora_name": "pixel_art_style_z_image_turbo.safetensors", "strength_model": 0.5}},
        "5": {"class_type": "LoraLoaderModelOnly", "inputs": {"model": ["4", 0], "lora_name": "[ZImage.Turbo]PixelArt_Redmond.safetensors", "strength_model": 0.4}},
        "6": {"class_type": "ModelSamplingAuraFlow", "inputs": {"model": ["5", 0], "shift": 3, "sampling": "flow"}},
        "7": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 0], "text": "Pixel art style. Pixel Art, PixArFK. " + CHARACTER}},
        "8": {"class_type": "ConditioningZeroOut", "inputs": {"conditioning": ["7", 0]}},
        "9": {"class_type": "EmptySD3LatentImage", "inputs": {"width": 1024, "height": 1024, "batch_size": 1}},
        "10": {"class_type": "KSampler", "inputs": {
            "model": ["6", 0], "positive": ["7", 0], "negative": ["8", 0], "latent_image": ["9", 0],
            "seed": seed, "steps": 8, "cfg": 1, "sampler_name": "res_multistep", "scheduler": "simple", "denoise": 1,
        }},
        "11": {"class_type": "VAEDecode", "inputs": {"samples": ["10", 0], "vae": ["3", 0]}},
        "12": {"class_type": "SaveImage", "inputs": {"images": ["11", 0], "filename_prefix": "pixel-sprite-studio-v2/z-candidate"}},
    }


def pixeldit_workflow(seed):
    return {
        "1": {"class_type": "UNETLoader", "inputs": {"unet_name": "pixeldit_1300m_1024px_bf16.safetensors", "weight_dtype": "default"}},
        "2": {"class_type": "CLIPLoader", "inputs": {"clip_name": "gemma_2_2b_it_elm_bf16.safetensors", "type": "pixeldit", "device": "default"}},
        "3": {"class_type": "VAELoader", "inputs": {"vae_name": "pixel_space"}},
        "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 0], "text": CHARACTER}},
        "5": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 0], "text": "photorealistic, 3d, blurry, antialiasing, white background, scenery, text, cropped, extra limbs, duplicate"}},
        "6": {"class_type": "EmptyChromaRadianceLatentImage", "inputs": {"width": 1024, "height": 1024, "batch_size": 1}},
        "7": {"class_type": "KSampler", "inputs": {
            "model": ["1", 0], "positive": ["4", 0], "negative": ["5", 0], "latent_image": ["6", 0],
            "seed": seed, "steps": 30, "cfg": 4, "sampler_name": "er_sde", "scheduler": "simple", "denoise": 1,
        }},
        "8": {"class_type": "VAEDecode", "inputs": {"samples": ["7", 0], "vae": ["3", 0]}},
        "9": {"class_type": "SaveImage", "inputs": {"images": ["8", 0], "filename_prefix": "pixel-sprite-studio-v2/pixeldit-candidate"}},
    }


def opaque_on_black(image):
    rgba = image.convert("RGBA")
    background = Image.new("RGBA", rgba.size, (0, 0, 0, 255))
    background.alpha_composite(rgba)
    return background


def remove_black(image):
    rgba = opaque_on_black(image)
    result = []
    for red, green, blue, _ in rgba.getdata():
        value = max(red, green, blue)
        alpha = 0 if value <= 16 else 255 if value >= 42 else round((value - 16) * 255 / 26)
        result.append((red, green, blue, alpha))
    rgba.putdata(result)
    return rgba


def remove_alpha_specks(image, minimum=2):
    rgba = image.convert("RGBA")
    alpha = rgba.getchannel("A")
    remaining = {(x, y) for y in range(rgba.height) for x in range(rgba.width) if alpha.getpixel((x, y))}
    removed = set()
    while remaining:
        seed = remaining.pop()
        component = {seed}
        stack = [seed]
        while stack:
            x, y = stack.pop()
            for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                point = (x + dx, y + dy)
                if point in remaining:
                    remaining.remove(point)
                    component.add(point)
                    stack.append(point)
        if len(component) < minimum:
            removed.update(component)
    if removed:
        pixels = alpha.load()
        for x, y in removed:
            pixels[x, y] = 0
        rgba.putalpha(alpha)
    return rgba


def normalized_sprite(image, height=80):
    content = remove_black(image)
    box = content.getchannel("A").getbbox()
    if not box:
        raise RuntimeError("Generated image has no foreground")
    content = content.crop(box)
    scale = min(height / content.height, 88 / content.width)
    size = (max(1, round(content.width * scale)), max(1, round(content.height * scale)))
    content = content.resize(size, Image.Resampling.LANCZOS)
    alpha = content.getchannel("A").point(lambda value: 255 if value >= 112 else 0)
    content = content.convert("RGB").quantize(colors=48, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE).convert("RGBA")
    content.putalpha(alpha)
    content = remove_alpha_specks(content, 3)
    frame = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
    frame.alpha_composite(content, (round(48 - content.width / 2), 88 - content.height))
    return frame


def make_candidate_preview(paths):
    preview = Image.new("RGBA", (192 * len(paths), 440), (18, 24, 32, 255))
    draw = ImageDraw.Draw(preview)
    for index, path in enumerate(paths):
        with Image.open(path) as source:
            sprite = normalized_sprite(source)
            sprite.resize((192, 192), Image.Resampling.NEAREST).save(path.with_suffix(".sprite.png"))
            preview.alpha_composite(sprite.resize((192, 192), Image.Resampling.NEAREST), (index * 192, 32))
            raw = opaque_on_black(source).convert("RGB")
            raw.thumbnail((192, 192), Image.Resampling.LANCZOS)
            preview.paste(raw, (index * 192 + (192 - raw.width) // 2, 240))
        draw.text((index * 192 + 8, 8), path.stem, fill=(240, 240, 240, 255))
    preview.convert("RGB").save(OUTPUT / "candidate-preview.png")


def generate_candidates(base_url):
    raw = OUTPUT / "candidates"
    raw.mkdir(parents=True, exist_ok=True)
    jobs = [
        ("z-741203", z_workflow, 741203),
        ("z-941207", z_workflow, 941207),
        ("z-1047299", z_workflow, 1047299),
        ("z-1510003", z_workflow, 1510003),
        ("z-1940049", z_workflow, 1940049),
        ("z-2718281", z_workflow, 2718281),
        ("pixeldit-741203", pixeldit_workflow, 741203),
        ("pixeldit-941207", pixeldit_workflow, 941207),
    ]
    paths = []
    for name, factory, seed in jobs:
        path = raw / f"{name}.png"
        if not path.exists():
            print(f"Generating candidate {name}", flush=True)
            path.write_bytes(execute(base_url, factory(seed)))
        paths.append(path)
    make_candidate_preview(paths)
    print(OUTPUT / "candidate-preview.png", flush=True)


def qwen_workflow(reference_name, prompt, seed):
    return {
        "1": {"class_type": "UNETLoader", "inputs": {"unet_name": "qwen_image_2.1_turbo_int8_convrot.safetensors", "weight_dtype": "default"}},
        "2": {"class_type": "CLIPLoader", "inputs": {"clip_name": "qwen3vl_8b_w4a8.safetensors", "type": "qwen_image", "device": "default"}},
        "3": {"class_type": "VAELoader", "inputs": {"vae_name": "qwen_image_2.1_vae_bf16.safetensors"}},
        "4": {"class_type": "LoadImage", "inputs": {"image": reference_name}},
        "5": {"class_type": "TextEncodeQwenImage21", "inputs": {
            "clip": ["2", 0], "vae": ["3", 0], "prompt": prompt, "negative_prompt": "",
            "resolution": 1024, "images.image_1": ["4", 0],
        }},
        "6": {"class_type": "QwenImage21Cache", "inputs": {"model": ["1", 0], "device": "cpu", "dtype": "int8"}},
        "7": {"class_type": "RandomNoise", "inputs": {"noise_seed": seed}},
        "8": {"class_type": "KSamplerSelect", "inputs": {"sampler_name": "euler"}},
        "9": {"class_type": "ManualSigmas", "inputs": {"sigmas": "1.0, 0.978453, 0.95418, 0.926626, 0.89508, 0.845148, 0.704534, 0.414568, 0"}},
        "10": {"class_type": "CFGGuider", "inputs": {"model": ["6", 0], "positive": ["5", 0], "negative": ["5", 1], "cfg": 1}},
        "11": {"class_type": "SamplerCustomAdvanced", "inputs": {
            "noise": ["7", 0], "guider": ["10", 0], "sampler": ["8", 0], "sigmas": ["9", 0], "latent_image": ["5", 2],
        }},
        "12": {"class_type": "VAEDecode", "inputs": {"samples": ["11", 0], "vae": ["3", 0]}},
        "13": {"class_type": "SaveImage", "inputs": {"images": ["12", 0], "filename_prefix": "pixel-sprite-studio-v2/qwen-reference"}},
    }


def generate_portraits(base_url, candidate):
    references = OUTPUT / "references"
    references.mkdir(parents=True, exist_ok=True)
    down = references / "down.png"
    if not down.exists():
        source = references / "source-down.png"
        source.write_bytes((OUTPUT / "candidates" / candidate).read_bytes())
        source_name = upload_image(base_url, source)
        prompt = (
            "Edit <image1>: preserve the exact same adult male wizard, his friendly masculine clean-shaven face, "
            "short chestnut-brown hair above the collar, violet-navy pointed hat and gold buckle, blue robe, "
            "boots, chestnut wand, hand-crafted pixel-art style, pose, scale and centered framing. "
            "Replace the entire background with pure solid black #000000 and remove any white sticker outline, "
            "floor, shadow and background halo. Keep the hair short and the character unmistakably male. "
            "Entire character visible, exactly one character, no scenery, no text, no extra limbs."
        )
        print("Generating portrait down", flush=True)
        down.write_bytes(execute(base_url, qwen_workflow(source_name, prompt, 381117)))
    reference_name = upload_image(base_url, down)
    direction_prompts = {
        "right": "strict 90-degree right side profile facing right, exactly one visible eye and one visible ear, nose, torso, shoulders, hat, wand and boots all facing right with no front-facing chest",
        "up": "strict rear view facing away from the camera, face completely hidden, short chestnut-brown hair and back of robe visible",
    }
    direction_seeds = {"right": 2771021, "up": 851980}
    for direction in ("right", "up"):
        path = references / f"{direction}.png"
        if not path.exists():
            prompt = (
                f"Edit <image1>: show the exact same full-body male wizard in {direction_prompts[direction]}. "
                "Preserve his identity, age, masculine clean-shaven face, short chestnut-brown hair, violet-navy pointed hat and gold buckle, "
                "blue floor-length robe, boots, chestnut wand, colors, hand-crafted pixel-art style, scale, "
                "centered framing and pure solid black background. Change only the viewing direction. "
                "Entire character visible, exactly one character, no scenery, no shadow, no extra limbs."
            )
            print(f"Generating portrait {direction}", flush=True)
            path.write_bytes(execute(base_url, qwen_workflow(reference_name, prompt, direction_seeds[direction])))
    with Image.open(references / "right.png") as right:
        right.transpose(Image.Transpose.FLIP_LEFT_RIGHT).save(references / "left.png")
    broom_prompts = {
        "down": "front view, broom vertical beneath him with handle pointing down and bristles up",
        "left": "left side profile, broom horizontal beneath him with handle pointing left and bristles right",
        "right": "strict 90-degree right side profile with one visible eye, broom horizontal beneath him with handle pointing right and bristles left",
        "up": "rear view, broom vertical beneath him with handle pointing up and bristles down",
    }
    broom_seeds = {"down": 991003, "left": 991980, "right": 3991037, "up": 993934}
    for direction in DIRECTIONS:
        path = references / f"broom-{direction}.png"
        source = references / f"{direction}.png"
        source_name = upload_image(base_url, source)
        if not path.exists():
            prompt = (
                "Edit <image1>: the exact same male wizard now sits astride a simple wooden flying broom, "
                "hips directly on the shaft, knees bent and boots off the ground, torso leaning slightly forward, "
                f"one hand holding the shaft and the other his wand. {broom_prompts[direction]}. "
                "Preserve his identity, short hair, clean-shaven face, clothes, colors, pixel-art style, character scale and centered framing. "
                "Pure solid black background, entire rider and broom visible, no scenery, no shadow, no extra limbs."
            )
            print(f"Generating broom portrait {direction}", flush=True)
            path.write_bytes(execute(base_url, qwen_workflow(source_name, prompt, broom_seeds[direction])))
    images = OUTPUT / "images"
    images.mkdir(exist_ok=True)
    preview = Image.new("RGBA", (384, 192), (0, 0, 0, 0))
    for column, direction in enumerate(DIRECTIONS):
        with Image.open(references / f"{direction}.png") as source:
            sprite = normalized_sprite(source)
            sprite.save(images / f"{direction}.png")
            preview.alpha_composite(sprite, (column * 96, 0))
        with Image.open(references / f"broom-{direction}.png") as source:
            sprite = normalized_sprite(source)
            sprite.save(images / f"broom-{direction}.png")
            preview.alpha_composite(sprite, (column * 96, 96))
    preview.resize((1536, 768), Image.Resampling.NEAREST).save(OUTPUT / "portrait-preview.png")


def driver_workflow(image_names, filename, once=False):
    graph = {}
    previous = None
    for index in range(33):
        image_id = f"image_{index}"
        frame_index = min(index, 7) if once else index % 8
        graph[image_id] = {"class_type": "LoadImage", "inputs": {"image": image_names[frame_index]}}
        if previous is None:
            previous = [image_id, 0]
        else:
            batch_id = f"batch_{index}"
            graph[batch_id] = {"class_type": "ImageBatch", "inputs": {"image1": previous, "image2": [image_id, 0]}}
            previous = [batch_id, 0]
    graph["video"] = {"class_type": "CreateVideo", "inputs": {"images": previous, "fps": 16}}
    graph["save"] = {"class_type": "SaveVideo", "inputs": {
        "video": ["video", 0], "filename_prefix": f"pixel-sprite-studio-v2/{filename}", "format": "mp4", "codec": "h264",
    }}
    return graph


def create_drivers(base_url, actions=ACTIONS, directions=DIRECTIONS):
    source = OUTPUT / "driver-source"
    target = OUTPUT / "drivers"
    target.mkdir(exist_ok=True)
    for action in actions:
        for direction in directions:
            output = target / f"{action}-{direction}.mp4"
            if output.exists():
                continue
            names = []
            for index in range(8):
                path = source / action / direction / f"frame_{index:03d}.png"
                upload_path = OUTPUT / "uploads" / f"driver-{action}-{direction}-{index}.png"
                upload_path.parent.mkdir(exist_ok=True)
                if not upload_path.exists():
                    upload_path.write_bytes(path.read_bytes())
                names.append(upload_image(base_url, upload_path))
            print(f"Encoding driver {action}/{direction}", flush=True)
            output.write_bytes(execute(base_url, driver_workflow(names, f"driver-{action}-{direction}", action in ("attack", "death")), "videos"))


def wan_workflow(reference_name, driver_name, action, seed):
    motions = {
        "idle": "stands in place with subtle breathing, planted boots and a stable hat, seamless restrained idle loop",
        "walk": "walks with clear alternating steps and a steady readable game walk cycle, fixed scale and no travel across the frame",
        "attack": "raises his wand, makes one precise spell-casting flick, then recovers to the reference pose",
        "death": "collapses forward onto the ground and remains motionless with the entire body lying flat face down in the final frames, never remains standing, kneeling or sitting, with no blood or gore",
        "broom": "hovers while seated astride the broom with restrained vertical bobbing, stable rider and broom, seamless loop",
    }
    return {
        "1": {"class_type": "UNETLoader", "inputs": {"unet_name": "wan_animate_2_distill_int8_convrot.safetensors", "weight_dtype": "default"}},
        "2": {"class_type": "CLIPLoader", "inputs": {"clip_name": "umt5_xxl_fp8_e4m3fn_scaled.safetensors", "type": "wan", "device": "default"}},
        "3": {"class_type": "VAELoader", "inputs": {"vae_name": "Wan2_1_VAE_bf16.safetensors"}},
        "4": {"class_type": "CLIPVisionLoader", "inputs": {"clip_name": "clip_vision_h.safetensors"}},
        "5": {"class_type": "LoadImage", "inputs": {"image": reference_name}},
        "6": {"class_type": "LoadVideo", "inputs": {"file": driver_name}},
        "7": {"class_type": "GetVideoComponents", "inputs": {"video": ["6", 0]}},
        "8": {"class_type": "CLIPVisionEncode", "inputs": {"clip_vision": ["4", 0], "image": ["5", 0], "crop": "none"}},
        "9": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 0], "text": (
            "The exact adult male wizard from the reference image, short chestnut-brown hair, clean-shaven masculine face, violet-navy pointed hat, "
            f"blue robe and chestnut wand, hand-crafted 16-bit pixel-art game sprite. He {motions[action]}. "
            "Consistent identity, colors and proportions, static camera, pure solid black background."
        )}},
        "10": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 0], "text": "camera movement, zoom, changing background, changing outfit, extra limbs, duplicate character, morphing, flicker, blurry, low quality"}},
        "11": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 0], "text": f"A single character {motions[action]}, fixed camera and fixed scale."}},
        "12": {"class_type": "WanAnimate2ToVideo", "inputs": {
            "positive": ["9", 0], "negative": ["10", 0], "vae": ["3", 0], "reference_image": ["5", 0],
            "pose_video": ["7", 0], "clip_vision_output": ["8", 0], "positive_pose": ["11", 0],
            "width": 384, "height": 384, "length": 33, "batch_size": 1, "video_frame_offset": 0,
            "pose_strength": 1, "pose_start_percent": 0, "pose_end_percent": 1, "reference_image_strength": 1.25,
        }},
        "13": {"class_type": "WanAnimate2Cache", "inputs": {"model": ["1", 0], "device": "cpu", "dtype": "int8"}},
        "14": {"class_type": "ModelSamplingSD3", "inputs": {"model": ["13", 0], "shift": 5}},
        "15": {"class_type": "BasicScheduler", "inputs": {"model": ["14", 0], "scheduler": "simple", "steps": 10, "denoise": 1}},
        "16": {"class_type": "KSamplerSelect", "inputs": {"sampler_name": "lcm"}},
        "17": {"class_type": "SamplerCustom", "inputs": {
            "model": ["14", 0], "add_noise": True, "noise_seed": seed, "cfg": 1,
            "positive": ["12", 0], "negative": ["12", 1], "sampler": ["16", 0], "sigmas": ["15", 0], "latent_image": ["12", 2],
        }},
        "18": {"class_type": "TrimVideoLatent", "inputs": {"samples": ["17", 0], "trim_amount": ["12", 3]}},
        "19": {"class_type": "VAEDecode", "inputs": {"samples": ["18", 0], "vae": ["3", 0]}},
        "20": {"class_type": "CreateVideo", "inputs": {"images": ["19", 0], "fps": 16}},
        "21": {"class_type": "SaveVideo", "inputs": {"video": ["20", 0], "filename_prefix": f"pixel-sprite-studio-v2/{action}", "format": "mp4", "codec": "h264"}},
        "22": {"class_type": "SaveImage", "inputs": {"images": ["19", 0], "filename_prefix": f"pixel-sprite-studio-v2/{action}-frames"}},
    }


def i2v_workflow(reference_name, action, seed):
    prompts = {
        "walk": "walks with clear alternating steps and a steady gait, fixed scale and no travel across the frame",
        "attack": "raises his wand and makes one strong spell attack with a bright white-cyan arc trail, then recovers",
        "death": "collapses forward onto the ground and remains motionless face down, no blood, no gore",
    }
    return {
        "1": {"class_type": "UnetLoaderGGUF", "inputs": {"unet_name": "wan22RemixT2VI2V_i2vHighV21-Q4_K_M.gguf"}},
        "2": {"class_type": "UnetLoaderGGUF", "inputs": {"unet_name": "wan22RemixT2VI2V_i2vLowV21-Q4_K_M.gguf"}},
        "3": {"class_type": "CLIPLoader", "inputs": {"clip_name": "umt5_xxl_fp8_e4m3fn_scaled.safetensors", "type": "wan", "device": "default"}},
        "4": {"class_type": "VAELoader", "inputs": {"vae_name": "wan_2.1_vae.safetensors"}},
        "5": {"class_type": "LoraLoaderModelOnly", "inputs": {"model": ["1", 0], "lora_name": "wan2.2_i2v_lightx2v_4steps_lora_v1_high_noise.safetensors", "strength_model": 1}},
        "6": {"class_type": "LoraLoaderModelOnly", "inputs": {"model": ["2", 0], "lora_name": "wan2.2_i2v_lightx2v_4steps_lora_v1_low_noise.safetensors", "strength_model": 1}},
        "7": {"class_type": "LoraLoaderModelOnly", "inputs": {"model": ["5", 0], "lora_name": "wan2.2_animate_adapter_model.safetensors", "strength_model": 1}},
        "8": {"class_type": "LoraLoaderModelOnly", "inputs": {"model": ["6", 0], "lora_name": "wan2.2_animate_adapter_model.safetensors", "strength_model": 1}},
        "9": {"class_type": "ModelSamplingSD3", "inputs": {"model": ["20", 0] if action == "attack" else ["7", 0], "shift": 5}},
        "10": {"class_type": "ModelSamplingSD3", "inputs": {"model": ["21", 0] if action == "attack" else ["8", 0], "shift": 5}},
        "11": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["3", 0], "text": f"Pixel art game sprite animation of the exact male wizard from the start image. He {prompts[action]}. Static camera, fixed scale, consistent character and clothing, plain solid black background."}},
        "12": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["3", 0], "text": "camera movement, zoom, changing background, changing outfit, extra limbs, duplicate character, morphing, flicker"}},
        "13": {"class_type": "LoadImage", "inputs": {"image": reference_name}},
        "14": {"class_type": "PainterI2V", "inputs": {"positive": ["11", 0], "negative": ["12", 0], "vae": ["4", 0], "start_image": ["13", 0], "width": 384, "height": 384, "length": 33, "batch_size": 1, "motion_amplitude": 1.15}},
        "15": {"class_type": "KSamplerAdvanced", "inputs": {"model": ["9", 0], "positive": ["14", 0], "negative": ["14", 1], "latent_image": ["14", 2], "add_noise": "enable", "noise_seed": seed, "steps": 4, "cfg": 1, "sampler_name": "ddim", "scheduler": "simple", "start_at_step": 0, "end_at_step": 2, "return_with_leftover_noise": "enable"}},
        "16": {"class_type": "KSamplerAdvanced", "inputs": {"model": ["10", 0], "positive": ["14", 0], "negative": ["14", 1], "latent_image": ["15", 0], "add_noise": "disable", "noise_seed": seed, "steps": 4, "cfg": 1, "sampler_name": "ddim", "scheduler": "simple", "start_at_step": 2, "end_at_step": 4, "return_with_leftover_noise": "disable"}},
        "17": {"class_type": "VAEDecode", "inputs": {"samples": ["16", 0], "vae": ["4", 0]}},
        "18": {"class_type": "CreateVideo", "inputs": {"images": ["17", 0], "fps": 16}},
        "19": {"class_type": "SaveVideo", "inputs": {"video": ["18", 0], "filename_prefix": f"pixel-sprite-studio-v2/i2v-{action}", "format": "mp4", "codec": "h264"}},
        "20": {"class_type": "LoraLoaderModelOnly", "inputs": {"model": ["7", 0], "lora_name": "Wan_i14b_Attack_Sprite_Animation_ver3_high_noise.safetensors", "strength_model": 0.8}},
        "21": {"class_type": "LoraLoaderModelOnly", "inputs": {"model": ["8", 0], "lora_name": "Wan_i14b_Attack_Sprite_Animation_ver3_low_noise.safetensors", "strength_model": 0.8}},
        "22": {"class_type": "SaveImage", "inputs": {"images": ["17", 0], "filename_prefix": f"pixel-sprite-studio-v2/i2v-{action}-frames"}},
    }


def generate_i2v(base_url, actions, directions):
    for action_index, action in enumerate(actions):
        for direction_index, direction in enumerate(directions):
            output = OUTPUT / "i2v"
            raw = output / "raw/animations" / action / direction
            if all((raw / f"frame_{index:03d}.png").exists() for index in range(8)):
                continue
            reference = OUTPUT / "references" / f"{direction}.png"
            upload = OUTPUT / "uploads" / f"i2v-{action}-{direction}.png"
            upload.write_bytes(reference.read_bytes())
            reference_name = upload_image(base_url, upload)
            print(f"I2V {action}/{direction}", flush=True)
            outputs = execute(base_url, i2v_workflow(reference_name, action, 771017 + action_index * 10007 + direction_index * 977), "images", multiple=True)
            decoded = [Image.open(io.BytesIO(content)).convert("RGBA") for kind, content in outputs if kind == "images"]
            raw.mkdir(parents=True, exist_ok=True)
            main_raw = OUTPUT / "raw/animations" / action / direction
            main_raw.mkdir(parents=True, exist_ok=True)
            for index in range(8):
                source_index = round(index * (len(decoded) - 1) / 7) if action in ("attack", "death") else index * len(decoded) // 8
                decoded[source_index].save(raw / f"frame_{index:03d}.png")
                decoded[source_index].save(main_raw / f"frame_{index:03d}.png")
            video = next((content for kind, content in outputs if kind == "videos"), None)
            if video:
                (output / "videos").mkdir(parents=True, exist_ok=True)
                (output / "videos" / f"{action}-{direction}.mp4").write_bytes(video)


def generate_animations(base_url, actions, directions):
    for action_index, action in enumerate(ACTIONS):
        if action not in actions:
            continue
        for direction_index, direction in enumerate(DIRECTIONS):
            if direction not in directions:
                continue
            raw = OUTPUT / "raw/animations" / action / direction
            if all((raw / f"frame_{index:03d}.png").exists() for index in range(8)):
                continue
            reference = OUTPUT / "references" / (f"broom-{direction}.png" if action == "broom" else f"{direction}.png")
            reference_upload = OUTPUT / "uploads" / f"reference-{reference.name}"
            reference_upload.write_bytes(reference.read_bytes())
            reference_name = upload_image(base_url, reference_upload)
            driver = OUTPUT / "drivers" / f"{action}-{direction}.mp4"
            driver_name = upload_image(base_url, driver)
            seed = 661003 + action_index * 10007 + direction_index * 977
            if action == "death" and direction == "up":
                seed += 500000
            print(f"Animating {action}/{direction}", flush=True)
            outputs = execute(
                base_url, wan_workflow(reference_name, driver_name, action, seed),
                "images", multiple=True,
            )
            images = [content for kind, content in outputs if kind == "images"]
            if len(images) < 8:
                raise RuntimeError(f"Expected animation frames for {action}/{direction}, got {len(images)}")
            decoded = [Image.open(io.BytesIO(content)).convert("RGBA") for content in images]
            raw.mkdir(parents=True, exist_ok=True)
            for index in range(8):
                source_index = round(index * (len(decoded) - 1) / 7) if action in ("attack", "death") else index * len(decoded) // 8
                decoded[source_index].save(raw / f"frame_{index:03d}.png")
            video = next((content for kind, content in outputs if kind == "videos"), None)
            if video:
                (OUTPUT / "videos").mkdir(exist_ok=True)
                (OUTPUT / "videos" / f"{action}-{direction}.mp4").write_bytes(video)


def rembg_workflow(image_names):
    graph = {}
    previous = None
    for index, name in enumerate(image_names):
        image_id = f"image_{index}"
        graph[image_id] = {"class_type": "LoadImage", "inputs": {"image": name}}
        if previous is None:
            previous = [image_id, 0]
        else:
            batch_id = f"batch_{index}"
            graph[batch_id] = {"class_type": "ImageBatch", "inputs": {"image1": previous, "image2": [image_id, 0]}}
            previous = [batch_id, 0]
    graph["model"] = {"class_type": "LoadRembgByBiRefNetModel", "inputs": {"model": "General-reso_512.safetensors", "device": "CPU", "use_weight": False, "dtype": "float32"}}
    graph["remove"] = {"class_type": "RembgByBiRefNet", "inputs": {"model": ["model", 0], "images": previous}}
    graph["save"] = {"class_type": "SaveImage", "inputs": {"images": ["remove", 0], "filename_prefix": "pixel-sprite-studio-v2/clean"}}
    return graph


def has_clean_black_border(raw):
    for index in range(8):
        with Image.open(raw / f"frame_{index:03d}.png") as source:
            rgb = source.convert("RGB")
            width, height = rgb.size
            points = [
                (x, y)
                for y in range(height)
                for x in range(width)
                if x < 4 or x >= width - 4 or y < 4 or y >= height - 4
            ]
            noisy = sum(1 for x, y in points if max(rgb.getpixel((x, y))) > 42)
            if noisy > len(points) * 0.005:
                return False
    return True


def clean_animations(base_url, actions, directions):
    for action in actions:
        for direction in directions:
            raw = OUTPUT / "raw/animations" / action / direction
            clean = OUTPUT / "clean/animations" / action / direction
            if not all((raw / f"frame_{index:03d}.png").exists() for index in range(8)):
                continue
            if all((clean / f"frame_{index:03d}.png").exists() for index in range(8)):
                continue
            if has_clean_black_border(raw):
                clean.mkdir(parents=True, exist_ok=True)
                for index in range(8):
                    shutil.copyfile(raw / f"frame_{index:03d}.png", clean / f"frame_{index:03d}.png")
                print(f"Preserving clean black background {action}/{direction}", flush=True)
                continue
            names = []
            for index in range(8):
                source = raw / f"frame_{index:03d}.png"
                upload = OUTPUT / "uploads" / f"clean-{action}-{direction}-{index}.png"
                upload.write_bytes(source.read_bytes())
                names.append(upload_image(base_url, upload))
            print(f"Removing background {action}/{direction}", flush=True)
            outputs = execute(base_url, rembg_workflow(names), "images", multiple=True)
            images = [content for kind, content in outputs if kind == "images"]
            if len(images) != 8:
                raise RuntimeError(f"Expected 8 cleaned frames for {action}/{direction}, got {len(images)}")
            clean.mkdir(parents=True, exist_ok=True)
            for index, content in enumerate(images):
                (clean / f"frame_{index:03d}.png").write_bytes(content)


def restore_accessories(content, raw, action, direction):
    result = content.copy()
    for x, y in ((x, y) for y in range(96) for x in range(96)):
        red, green, blue, alpha = raw.getpixel((x, y))
        if not alpha:
            continue
        kind = semantic_class(red, green, blue, x, y, action, direction)
        gold = red > 130 and green > 85 and blue < 105 and red < green * 1.85
        if kind in ("wand", "effect") or gold or action == "broom" and kind == "broom":
            result.putpixel((x, y), (red, green, blue, alpha))
    return result


def fit_death_side(content):
    scaled = content.resize((80, 80), Image.Resampling.LANCZOS)
    alpha = scaled.getchannel("A").point(lambda value: 255 if value >= 112 else 0)
    scaled.putalpha(alpha)
    frame = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
    frame.alpha_composite(scaled, (8, 8))
    return frame


def process_animations(actions, directions):
    for action in actions:
        for direction in directions:
            raw = OUTPUT / "raw/animations" / action / direction
            clean = OUTPUT / "clean/animations" / action / direction
            source_dir = clean if all((clean / f"frame_{index:03d}.png").exists() for index in range(8)) else raw
            if not all((source_dir / f"frame_{index:03d}.png").exists() for index in range(8)):
                continue
            frames = []
            base = OUTPUT / "animations" / action / direction
            base.mkdir(parents=True, exist_ok=True)
            prepared = []
            palette_source = Image.new("RGB", (96, 96 * 8), (0, 0, 0))
            for index in range(8):
                current_source = source_dir
                current_raw = raw
                if action == "death" and direction == "up" and index > 0:
                    down_raw = OUTPUT / "raw/animations/death/down"
                    down_clean = OUTPUT / "clean/animations/death/down"
                    current_source = down_clean if all((down_clean / f"frame_{frame_index:03d}.png").exists() for frame_index in range(8)) else down_raw
                    current_raw = down_raw
                with Image.open(current_source / f"frame_{index:03d}.png") as source:
                    content = remove_black(source)
                    content = content.resize((96, 96), Image.Resampling.LANCZOS)
                    alpha = content.getchannel("A").point(lambda value: 255 if value >= 112 else 0)
                    content = content.convert("RGB").convert("RGBA")
                    content.putalpha(alpha)
                    if "clean" in current_source.parts:
                        with Image.open(current_raw / f"frame_{index:03d}.png") as raw_source:
                            raw_content = remove_black(raw_source).resize((96, 96), Image.Resampling.LANCZOS)
                            raw_alpha = raw_content.getchannel("A").point(lambda value: 255 if value >= 112 else 0)
                            raw_content = raw_content.convert("RGB").convert("RGBA")
                            raw_content.putalpha(raw_alpha)
                        content = restore_accessories(content, raw_content, action, direction)
                    if action == "death" and direction in ("left", "right") and index > 0:
                        content = fit_death_side(content)
                    content = remove_alpha_specks(content, 2)
                    palette_source.paste(content.convert("RGB"), (0, index * 96))
                    prepared.append(content)
            palette = palette_source.quantize(colors=48, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE)
            for index, content in enumerate(prepared):
                alpha = content.getchannel("A")
                content = content.convert("RGB").quantize(palette=palette, dither=Image.Dither.NONE).convert("RGBA")
                content.putalpha(alpha)
                content.save(base / f"frame_{index:03d}.png")
                frames.append(content)
            sheet = Image.new("RGBA", (768, 96), (0, 0, 0, 0))
            for index, frame in enumerate(frames):
                sheet.alpha_composite(frame, (index * 96, 0))
            sheet.save(base / "sheet.png")
            frames[0].save(base / "animation.gif", save_all=True, append_images=frames[1:], duration=round(1000 / FRAME_RATES[action]), loop=0, disposal=2)
    available = [(action, direction) for action in ACTIONS for direction in DIRECTIONS if (OUTPUT / "animations" / action / direction / "sheet.png").exists()]
    if available:
        preview = Image.new("RGBA", (384, 96 * len(ACTIONS)), (0, 0, 0, 0))
        choices = {"idle": 0, "walk": 2, "attack": 4, "death": 7, "broom": 4}
        for action, direction in available:
            with Image.open(OUTPUT / "animations" / action / direction / "sheet.png") as sheet:
                index = choices[action]
                frame = sheet.crop((index * 96, 0, (index + 1) * 96, 96))
                preview.alpha_composite(frame, (DIRECTIONS.index(direction) * 96, ACTIONS.index(action) * 96))
        preview.resize((1536, 1920), Image.Resampling.NEAREST).save(OUTPUT / "animation-preview.png")


ROBES = {
    "navy": None,
    "festive_burgundy": (127, 29, 45),
    "emerald": (31, 77, 58),
    "plum": (76, 42, 92),
    "midnight_snow": (30, 41, 59),
}
HATS = {
    "midnight": None,
    "burgundy": (99, 22, 36),
    "forest": (23, 61, 45),
    "plum": (59, 31, 74),
    "snow": (203, 213, 225),
}
WANDS = {
    "rowan": None,
    "willow": (185, 164, 124),
    "holly": (91, 50, 29),
    "yew": (63, 39, 33),
    "elder": (214, 198, 161),
}
BROOMS = {
    "oak": None,
    "frost": (139, 190, 210),
    "emerald": (47, 107, 79),
    "nocturne": (48, 43, 70),
    "phoenix": (181, 74, 36),
}


def semantic_class(red, green, blue, x, y, action, direction):
    maximum = max(red, green, blue)
    minimum = min(red, green, blue)
    saturation = 0 if not maximum else (maximum - minimum) / maximum
    if action == "attack" and blue > 170 and green > 150 and blue > red * 1.12 and green > red * 1.05:
        return "effect"
    broom_region = y > 70 if direction in ("down", "up") else y > 52 or abs(x - 48) > 30 and y > 42
    if action == "broom" and broom_region and red > 95 and red > green * 1.3 and green > blue * 0.88:
        return "broom"
    if red > 130 and green > 85 and blue < 105 and red < green * 1.85:
        return "hat"
    if red > 115 and red > green * 1.4 and green > blue * 1.12:
        return "hair"
    if red > 130 and green > 100 and blue > 85:
        return "base"
    if maximum < 125 and red > green * 1.4 and red > blue * 1.35:
        outer_wand = x < 34 if direction in ("down", "up") else x > 62
        side_wand = y >= 30 and (x < 44 if direction == "left" else x > 52 if direction == "right" else False)
        return "wand" if outer_wand or side_wand or action == "death" and y > 55 else "hair"
    if saturation < 0.23:
        return "base"
    if maximum < 85 and blue < 72 and abs(red - green) < 16:
        return "base"
    if blue > red * 1.15:
        hue = 0
        if maximum != minimum:
            if maximum == red:
                hue = (60 * (green - blue) / (maximum - minimum)) % 360
            elif maximum == green:
                hue = 60 * (blue - red) / (maximum - minimum) + 120
            else:
                hue = 60 * (red - green) / (maximum - minimum) + 240
        return "hat" if y < 35 and action != "death" or hue >= 242 or red < 30 and green < 30 and blue > 60 else "robe"
    if blue > green and red > green * 1.08:
        return "hat"
    if red > green * 1.2 and red > blue * 1.2:
        return "hair" if maximum >= 105 else "wand"
    return "base"


def split_frame(frame, action, direction):
    layers = {name: Image.new("RGBA", (96, 96), (0, 0, 0, 0)) for name in ("base", "robe", "hair", "hat", "wand", "effect", "broom")}
    for x, y in ((x, y) for y in range(96) for x in range(96)):
        red, green, blue, alpha = frame.getpixel((x, y))
        if not alpha:
            continue
        name = semantic_class(red, green, blue, x, y, action, direction)
        layers[name].putpixel((x, y), (red, green, blue, alpha))
    if action == "attack":
        remaining = {(x, y) for y in range(96) for x in range(96) if layers["hair"].getpixel((x, y))[3]}
        while remaining:
            seed = remaining.pop()
            component = {seed}
            stack = [seed]
            while stack:
                x, y = stack.pop()
                for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                    point = (x + dx, y + dy)
                    if point in remaining:
                        remaining.remove(point)
                        component.add(point)
                        stack.append(point)
            bottom = max(y for _, y in component)
            average_luminance = sum(luminance(layers["hair"].getpixel(point)) for point in component) / len(component)
            if len(component) < 100 and bottom >= 35 and average_luminance < 80:
                for point in component:
                    layers["wand"].putpixel(point, layers["hair"].getpixel(point))
                    layers["hair"].putpixel(point, (0, 0, 0, 0))
    return layers


def recolour_layer(image, colour, kind):
    if colour is None:
        return image.copy()
    result = image.copy()
    for x, y in ((x, y) for y in range(96) for x in range(96)):
        red, green, blue, alpha = result.getpixel((x, y))
        if not alpha:
            continue
        if kind == "hat" and red > 130 and green > 85 and blue < 105 and red < green * 1.85:
            continue
        luminance = 0.25 * red + 0.55 * green + 0.2 * blue
        factor = max(0.45, min(1.85, 0.5 + luminance / 170))
        mapped = tuple(min(255, round(channel * factor)) for channel in colour)
        result.putpixel((x, y), (*mapped, alpha))
    return result


def save_sheet(frames, path):
    path.parent.mkdir(parents=True, exist_ok=True)
    sheet = Image.new("RGBA", (768, 96), (0, 0, 0, 0))
    for index, frame in enumerate(frames):
        sheet.alpha_composite(frame, (index * 96, 0))
    sheet.save(path)


def is_connected_sprite(frame):
    alpha = frame.getchannel("A")
    remaining = {(x, y) for y in range(96) for x in range(96) if alpha.getpixel((x, y))}
    if not remaining:
        return False
    stack = [remaining.pop()]
    while stack:
        x, y = stack.pop()
        for dx in (-1, 0, 1):
            for dy in (-1, 0, 1):
                point = (x + dx, y + dy)
                if point in remaining:
                    remaining.remove(point)
                    stack.append(point)
    return not remaining


def stabilize_rear_wand(frames, repair_short_frames=False):
    if not frames:
        return frames
    counts = [sum(frame.getchannel("A").histogram()[1:]) for frame in frames]
    if not max(counts):
        return frames
    boxes = [frame.getchannel("A").getbbox() for frame in frames]
    heights = [box[3] - box[1] if box else 0 for box in boxes]
    connected = [is_connected_sprite(frame) for frame in frames]
    stable_frames = [
        index for index, count in enumerate(counts)
        if count >= max(counts) * 0.6
        and (not repair_short_frames or (heights[index] >= max(heights) * 0.8 and connected[index]))
    ]
    result = [frame.copy() for frame in frames]
    for index, count in enumerate(counts):
        broken = repair_short_frames and (heights[index] < max(heights) * 0.8 or not connected[index])
        if count < max(counts) * 0.6 or broken:
            source = min(stable_frames, key=lambda candidate: abs(candidate - index))
            result[index] = frames[source].copy()
    return result


def composite_split(split, action, direction):
    default_layers = ("base", "robe", "hair", "hat", "wand", "effect", "broom") if action == "broom" else ("base", "robe", "hair", "hat", "wand", "effect")
    wands = [layers["wand"] for layers in split]
    if direction == "up" and action in ("idle", "walk"):
        wands = stabilize_rear_wand(wands, repair_short_frames=action == "walk")
    composites = []
    for index in range(8):
        frame = Image.new("RGBA", (96, 96), (0, 0, 0, 0))
        for layer in default_layers:
            frame.alpha_composite(wands[index] if layer == "wand" else split[index][layer])
        composites.append(frame)
    return composites


def build_layers(actions, directions):
    for action in actions:
        for direction in directions:
            source = OUTPUT / "animations" / action / direction
            if not all((source / f"frame_{index:03d}.png").exists() for index in range(8)):
                continue
            split = []
            for index in range(8):
                with Image.open(source / f"frame_{index:03d}.png") as frame:
                    split.append(split_frame(frame.convert("RGBA"), action, direction))
            variants = [("base", "base", {"base": None})]
            variants.extend((("robe", "robes", ROBES), ("hat", "hats", HATS), ("wand", "wands", WANDS)))
            if action == "broom":
                variants.append(("broom", "brooms", BROOMS))
            for layer, _, layer_variants in variants:
                for variant, colour in layer_variants.items():
                    frames = []
                    for layers in split:
                        if layer == "robe":
                            frame = recolour_layer(layers["robe"], colour, layer)
                            frame.alpha_composite(layers["hair"])
                        elif layer == "wand":
                            frame = recolour_layer(layers["wand"], colour, layer)
                            frame.alpha_composite(layers["effect"])
                        else:
                            frame = recolour_layer(layers[layer], colour, layer)
                        frames.append(frame)
                    if layer == "wand" and direction == "up" and action in ("idle", "walk"):
                        frames = stabilize_rear_wand(frames, repair_short_frames=action == "walk")
                    if layer != "broom" and not any(frame.getchannel("A").getbbox() for frame in frames):
                        raise RuntimeError(f"Empty generated layer: {layer}/{variant}/{action}/{direction}")
                    layer_path = "base" if layer == "base" else f"{layer}/{variant}"
                    save_sheet(frames, OUTPUT / "game" / layer_path / direction / f"{action}.png")
                    save_sheet(frames, OUTPUT / "layers" / layer_path / direction / f"{action}.png")
            composites = composite_split(split, action, direction)
            save_sheet(composites, OUTPUT / "composites" / direction / f"{action}.png")
            composites[0].save(
                OUTPUT / "composites" / direction / f"{action}.gif", save_all=True,
                append_images=composites[1:], duration=round(1000 / FRAME_RATES[action]), loop=0, disposal=2,
            )
    make_layer_previews()


def composite_sheet(layer_dir, direction, action, robe="navy", hat="midnight", wand="rowan", broom="oak"):
    result = Image.new("RGBA", (768, 96), (0, 0, 0, 0))
    paths = [layer_dir / "base" / direction / f"{action}.png", layer_dir / "robe" / robe / direction / f"{action}.png", layer_dir / "hat" / hat / direction / f"{action}.png", layer_dir / "wand" / wand / direction / f"{action}.png"]
    if action == "broom":
        paths.append(layer_dir / "broom" / broom / direction / f"{action}.png")
    for path in paths:
        with Image.open(path) as layer:
            result.alpha_composite(layer.convert("RGBA"))
    return result


def make_layer_previews():
    layer_dir = OUTPUT / "game"
    if not (layer_dir / "base/down/idle.png").exists():
        return
    choices = {"idle": 0, "walk": 2, "attack": 4, "death": 7, "broom": 4}
    preview = Image.new("RGBA", (384, 480), (0, 0, 0, 0))
    for action in ACTIONS:
        for direction in DIRECTIONS:
            path = layer_dir / "base" / direction / f"{action}.png"
            if not path.exists():
                continue
            sheet = composite_sheet(layer_dir, direction, action)
            index = choices[action]
            preview.alpha_composite(sheet.crop((index * 96, 0, (index + 1) * 96, 96)), (DIRECTIONS.index(direction) * 96, ACTIONS.index(action) * 96))
    preview.resize((1536, 1920), Image.Resampling.NEAREST).save(OUTPUT / "layer-preview.png")
    variants = [("navy", "midnight", "rowan"), ("festive_burgundy", "burgundy", "willow"), ("emerald", "forest", "holly"), ("plum", "plum", "yew"), ("midnight_snow", "snow", "elder")]
    equipment = Image.new("RGBA", (480, 96), (0, 0, 0, 0))
    for index, (robe, hat, wand) in enumerate(variants):
        sheet = composite_sheet(layer_dir, "down", "idle", robe, hat, wand)
        equipment.alpha_composite(sheet.crop((0, 0, 96, 96)), (index * 96, 0))
    equipment.resize((1920, 384), Image.Resampling.NEAREST).save(OUTPUT / "equipment-preview.png")
    if (layer_dir / "base/right/broom.png").exists():
        brooms = Image.new("RGBA", (480, 192), (0, 0, 0, 0))
        for index, broom in enumerate(BROOMS):
            for row, direction in enumerate(("right", "down")):
                sheet = composite_sheet(layer_dir, direction, "broom", broom=broom)
                brooms.alpha_composite(sheet.crop((4 * 96, 0, 5 * 96, 96)), (index * 96, row * 96))
        brooms.resize((1920, 768), Image.Resampling.NEAREST).save(OUTPUT / "broom-equipment-preview.png")


def luminance(pixel):
    red, green, blue = pixel[:3]
    return 0.2126 * red + 0.7152 * green + 0.0722 * blue


def copy_frame_region(frames, box, source=0):
    region = frames[source].crop(box)
    for frame in frames:
        frame.paste(region, box[:2])


def retouch_idle_up(frames):
    corrected = 0
    for y in range(96):
        for x in range(96):
            pixels = [frame.getpixel((x, y)) for frame in frames]
            opaque = [pixel for pixel in pixels if pixel[3]]
            if len(opaque) < 6:
                continue
            normal = statistics.median(luminance(pixel) for pixel in opaque)
            for index, pixel in enumerate(pixels):
                if not pixel[3]:
                    continue
                brightness = luminance(pixel)
                if brightness <= max(45, normal * 1.45 + 12):
                    continue
                factor = normal / brightness
                frames[index].putpixel((x, y), (
                    round(pixel[0] * factor), round(pixel[1] * factor), round(pixel[2] * factor), pixel[3],
                ))
                corrected += 1
    copy_frame_region(frames, (0, 30, 96, 96))
    print(f"Corrected {corrected} bright idle/up pixels", flush=True)


def retouch_walk_up_lighting(frames):
    stable = [frames[index].copy() for index in (1, 2, 4, 5)]
    order = (0, 1, 2, 3, 3, 2, 1, 0)
    frames[:] = [stable[index].copy() for index in order]


def retouch_walk_feet(frame, direction, index):
    threshold = {"down": 87, "up": 86, "left": 88, "right": 88}[direction]
    points = {(x, y) for y in range(threshold, 96) for x in range(32, 65) if frame.getpixel((x, y))[3]}
    if not points:
        return
    top = min(y for _, y in points)
    row = sorted(x for x, y in points if y == top)
    runs = []
    for x in row:
        if not runs or x > runs[-1][-1] + 1:
            runs.append([x])
        else:
            runs[-1].append(x)
    split = (runs[0][-1] + runs[1][0]) // 2 if len(runs) >= 2 else 48
    first = index in (1, 2)
    second = index in (5, 6)
    moved = []
    for x, y in points:
        lifted = first if x <= split else second
        dx = (1 if direction == "right" else -1 if direction == "left" else 0) if lifted else 0
        dy = -1 if lifted else 0
        moved.append(((x, y), (x + dx, y + dy), frame.getpixel((x, y))))
    for point in points:
        frame.putpixel(point, (0, 0, 0, 0))
    for _, destination, pixel in moved:
        if 0 <= destination[0] < 96 and 0 <= destination[1] < 96:
            frame.putpixel(destination, pixel)


def retouch_broom_down(frame):
    for y in range(90, 96):
        for x in range(96):
            frame.putpixel((x, y), (0, 0, 0, 0))
    for y in range(67, 96):
        for x in range(96):
            if not 44 <= x <= 52 and y < 80:
                continue
            red, green, blue, alpha = frame.getpixel((x, y))
            if alpha and red > green * 1.35 and red > blue * 1.5:
                frame.putpixel((x, y), (0, 0, 0, 0))
    for y in range(70, 89):
        frame.putpixel((47, y), (110, 52, 22, 255))
        frame.putpixel((48, y), (153, 79, 39, 255))


def save_retouched(action, direction, frames):
    target = OUTPUT / "animations" / action / direction
    for index, frame in enumerate(frames):
        frame.save(target / f"frame_{index:03d}.png")
    save_sheet(frames, target / "sheet.png")
    frames[0].save(
        target / "animation.gif", save_all=True, append_images=frames[1:],
        duration=round(1000 / FRAME_RATES[action]), loop=0, disposal=2,
    )


def retouch_animations():
    process_animations(("idle",), ("up", "down", "right"))
    process_animations(("walk",), DIRECTIONS)
    process_animations(("broom",), ("down",))
    for direction in ("up", "down", "right"):
        frames = [Image.open(OUTPUT / "animations/idle" / direction / f"frame_{index:03d}.png").convert("RGBA") for index in range(8)]
        if direction == "up":
            retouch_idle_up(frames)
        elif direction == "down":
            copy_frame_region(frames, (0, 30, 96, 96))
            copy_frame_region(frames, (20, 24, 40, 60))
        else:
            copy_frame_region(frames, (0, 30, 96, 96), source=2)
        save_retouched("idle", direction, frames)
    for direction in DIRECTIONS:
        frames = [Image.open(OUTPUT / "animations/walk" / direction / f"frame_{index:03d}.png").convert("RGBA") for index in range(8)]
        if direction == "up":
            retouch_walk_up_lighting(frames)
            copy_frame_region(frames, (18, 44, 36, 65), source=1)
        for index, frame in enumerate(frames):
            retouch_walk_feet(frame, direction, index)
        save_retouched("walk", direction, frames)
    broom_down = [Image.open(OUTPUT / "animations/broom/down" / f"frame_{index:03d}.png").convert("RGBA") for index in range(8)]
    for frame in broom_down:
        retouch_broom_down(frame)
    save_retouched("broom", "down", broom_down)


def expected_assets(root):
    for action in ACTIONS:
        for direction in DIRECTIONS:
            for layer, variants in (("base", ("base",)), ("robe", tuple(ROBES)), ("hat", tuple(HATS)), ("wand", tuple(WANDS))):
                for variant in variants:
                    path = "base" if layer == "base" else f"{layer}/{variant}"
                    yield layer, variant, action, direction, root / path / direction / f"{action}.png"
            if action == "broom":
                for variant in BROOMS:
                    yield "broom", variant, action, direction, root / "broom" / variant / direction / f"{action}.png"


def validate_assets(root, compare_source=False):
    count = 0
    for layer, variant, action, direction, path in expected_assets(root):
        if not path.exists():
            raise RuntimeError(f"Missing asset: {path}")
        with Image.open(path) as sheet:
            if sheet.size != (768, 96):
                raise RuntimeError(f"Invalid sheet size {sheet.size}: {path}")
            rgba = sheet.convert("RGBA")
            colours = set()
            for index in range(8):
                frame = rgba.crop((index * 96, 0, (index + 1) * 96, 96))
                if not frame.getchannel("A").getbbox():
                    raise RuntimeError(f"Empty frame {index}: {path}")
                colours.update(pixel for pixel in frame.getdata() if pixel[3])
                if any(pixel[3] not in (0, 255) for pixel in frame.getdata()):
                    raise RuntimeError(f"Non-binary alpha in frame {index}: {path}")
            if len(colours) > 256:
                raise RuntimeError(f"Too many colours ({len(colours)}): {path}")
        count += 1
    if count != 340:
        raise RuntimeError(f"Expected 340 sheets, validated {count}")
    if compare_source:
        for action in ACTIONS:
            for direction in DIRECTIONS:
                composite = composite_sheet(root, direction, action)
                split = []
                for index in range(8):
                    with Image.open(OUTPUT / "animations" / action / direction / f"frame_{index:03d}.png") as source:
                        split.append(split_frame(source.convert("RGBA"), action, direction))
                expected = composite_split(split, action, direction)
                for index, source in enumerate(expected):
                    generated = composite.crop((index * 96, 0, (index + 1) * 96, 96))
                    generated_pixels = [pixel for pixel in generated.getdata() if pixel[3]]
                    source_pixels = [pixel for pixel in source.getdata() if pixel[3]]
                    if generated_pixels != source_pixels:
                        raise RuntimeError(f"Default layers do not reconstruct {action}/{direction}/frame_{index:03d}")
    print(f"Validated {count} sprite sheets in {root}", flush=True)


def install_assets():
    validate_assets(OUTPUT / "game", compare_source=True)
    backup = OUTPUT / "previous-game"
    if not backup.exists():
        shutil.copytree(GAME, backup)
    for _, _, _, _, source in expected_assets(OUTPUT / "game"):
        relative = source.relative_to(OUTPUT / "game")
        target = GAME / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, target)
    validate_assets(GAME)
    print(f"Installed male hero assets in {GAME}", flush=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("mode", choices=("candidates", "portraits", "drivers", "animate", "i2v", "clean", "process", "retouch", "layers", "validate", "install"))
    parser.add_argument("--url", default="http://127.0.0.1:8188")
    parser.add_argument("--candidate", default="z-741203.png")
    parser.add_argument("--actions", nargs="+", choices=ACTIONS, default=ACTIONS)
    parser.add_argument("--directions", nargs="+", choices=DIRECTIONS, default=DIRECTIONS)
    args = parser.parse_args()
    base_url = args.url.rstrip("/")
    if args.mode == "candidates":
        generate_candidates(base_url)
    elif args.mode == "portraits":
        generate_portraits(base_url, args.candidate)
    elif args.mode == "drivers":
        create_drivers(base_url, args.actions, args.directions)
    elif args.mode == "animate":
        generate_animations(base_url, args.actions, args.directions)
    elif args.mode == "i2v":
        generate_i2v(base_url, args.actions, args.directions)
    elif args.mode == "clean":
        clean_animations(base_url, args.actions, args.directions)
    elif args.mode == "process":
        process_animations(args.actions, args.directions)
    elif args.mode == "retouch":
        retouch_animations()
    elif args.mode == "layers":
        build_layers(args.actions, args.directions)
    elif args.mode == "validate":
        validate_assets(OUTPUT / "game", compare_source=True)
    elif args.mode == "install":
        install_assets()


if __name__ == "__main__":
    main()
