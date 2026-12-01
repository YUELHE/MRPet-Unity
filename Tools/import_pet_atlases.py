import argparse
import json
import shutil
import subprocess
from dataclasses import dataclass, replace
from io import BytesIO
from pathlib import Path, PurePosixPath
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from PIL import Image


MAX_TEXTURE_SIZE = 2048
OUTPUT = Path(__file__).resolve().parents[1] / "Assets/Resources/PetAnimations"
LABELS = Path(__file__).with_name("mrpet-action-labels.json")
PORTRAITS = OUTPUT.parent / "PetPortraits"
AUDIO_EXTENSIONS = (".m4a", ".wav", ".ogg", ".mp3")
AUDIO_STEM = "action_audio"
SILENT_BINDINGS = {("qwen", "Idle")}


@dataclass(frozen=True)
class ClipRecipe:
    start: int = 0
    stop: int | None = None
    stride: int = 1
    scale: float = 1.0
    align_top: bool = False


CLIPS = {
    "Idle": ClipRecipe(),
    "Wave": ClipRecipe(),
    "HeadShy": ClipRecipe(start=8, stride=2, scale=0.6),
    "HeadAnnoyed": ClipRecipe(stride=2, scale=0.6),
    "BodyHappy": ClipRecipe(start=16, stride=2, scale=0.6),
    "BodyTicklish": ClipRecipe(start=20, stride=2, scale=0.6),
    "Curious": ClipRecipe(scale=0.6),
    "Startled": ClipRecipe(start=12, stride=2, scale=0.6),
    "Lifted": ClipRecipe(start=20, stop=90, scale=0.6, align_top=True),
    "Walk": ClipRecipe(start=16, stop=102, scale=0.6),
    "Step": ClipRecipe(start=14, stop=102, scale=0.6),
    "IdleHum": ClipRecipe(scale=0.6),
    "IdleDaze": ClipRecipe(scale=0.6),
    "IdleSleep": ClipRecipe(scale=0.6),
    "IdleStretch": ClipRecipe(scale=0.6),
    "IdleDance": ClipRecipe(scale=0.6),
}

ROLE_TAGS = {
    "Wave": ("greet", "wave"),
    "HeadShy": ("head_touch", "shy"),
    "HeadAnnoyed": ("annoyed", "pout"),
    "BodyHappy": ("body_tap", "hop"),
    "BodyTicklish": ("body_tap", "tickle"),
    "Curious": ("curious", "look_around"),
    "Startled": ("startled", "scared"),
    "Step": ("walk", "step"),
    "IdleHum": ("idle", "hum"),
    "IdleDaze": ("idle", "daze"),
    "IdleSleep": ("idle", "sleep"),
    "IdleStretch": (None, "stretch"),
}

IDLE_WEIGHTS = {
    "Curious": 3,
    "IdleHum": 3,
    "IdleDaze": 2,
    "IdleSleep": 1,
    "IdleStretch": 2,
    "IdleDance": 1,
}

# Hair pinch and missing head/body rectangles are calibrated against the first idle frame.
AVATARS = {
    "dsh": ("蓝毛小女仆", "", (0.37, 0.17, 0.26, 0.24)),
    "gpt": ("GPT", "gpt", (0.37, 0.075, 0.26, 0.225)),
    "dsh1": ("蓝毛·新动作包", "dsh1", (0.37, 0.10, 0.26, 0.23)),
    "claude": ("Claude", "claude", (0.37, 0.10, 0.26, 0.23)),
    "gemini": ("Gemini", "gemini", (0.37, 0.06, 0.26, 0.25)),
    "glm": ("GLM", "glm", (0.37, 0.10, 0.26, 0.23)),
    "grok": ("Grok", "grok", (0.37, 0.11, 0.26, 0.23)),
    "kimi": ("Kimi", "kimi", (0.37, 0.08, 0.26, 0.23)),
    "qwen": ("Qwen", "qwen", (0.37, 0.09, 0.26, 0.23)),
}
REGION_FALLBACKS = {
    "glm": {"head": (0.37, 0.10, 0.27, 0.38), "body": (0.365, 0.495, 0.285, 0.415)},
    "grok": {"head": (0.375, 0.115, 0.25, 0.385), "body": (0.35, 0.505, 0.30, 0.375)},
    "kimi": {"head": (0.37, 0.085, 0.26, 0.40), "body": (0.35, 0.49, 0.30, 0.41)},
    "qwen": {"head": (0.37, 0.095, 0.26, 0.395), "body": (0.355, 0.505, 0.29, 0.395)},
}
ACTION_OVERRIDES = {
    "dsh1": {"IdleDance": "踢踏舞"},
    "claude": {"IdleStretch": "超大伸懒腰"},
}


def import_clip(archive, pack, action, source, destination):
    entry = f"pets/{pack}/spritesheet/{action}"
    metadata = json.loads(archive.read(f"{entry}.json"))
    source_width, source_height = metadata["FrameWidth"], metadata["FrameHeight"]
    width, height = round(source_width * source.scale), round(source_height * source.scale)
    source_columns, source_rows = metadata["Columns"], metadata["Rows"]
    count, fps = metadata["FrameCount"], metadata["SampleFps"]
    columns, rows = MAX_TEXTURE_SIZE // width, MAX_TEXTURE_SIZE // height
    stop_frame = source.stop if source.stop is not None else count
    if not (columns and rows and source_columns > 0 and source_rows > 0
            and 0 <= source.start < stop_frame <= count <= source_columns * source_rows
            and source.stride > 0 and fps > 0):
        raise ValueError(f"Invalid sprite sheet metadata for {pack}/{action}")

    source_frames = range(source.start, stop_frame, source.stride)
    frame_count = len(source_frames)
    per_page = columns * rows
    destination.mkdir(parents=True, exist_ok=True)
    pages = []
    anchor_tops = []
    with Image.open(BytesIO(archive.read(f"{entry}.webp"))) as webp:
        sheet = webp.convert("RGBA")
        if sheet.size != (source_width * source_columns, source_height * source_rows):
            raise ValueError(f"Unexpected sprite sheet dimensions for {pack}/{action}: {sheet.size}")

        bounds = alpha_bounds(sheet.crop((0, 0, source_width, source_height)))
        if bounds is None:
            raise ValueError(f"Empty reference frame for {pack}/{action}")
        _, reference_top, _, reference_bottom = bounds

        for first_frame in range(0, frame_count, per_page):
            page = Image.new("RGBA", (columns * width, rows * height))
            for cell, index in enumerate(source_frames[first_frame:first_frame + per_page]):
                source_column, source_row = index % source_columns, index // source_columns
                x, y = source_column * source_width, source_row * source_height
                frame = sheet.crop((x, y, x + source_width, y + source_height))
                if source.align_top:
                    anchor_tops.append(alpha_bounds(frame)[1] / source_height)
                if source.scale != 1:
                    frame = frame.resize((width, height), Image.Resampling.LANCZOS)
                page.paste(frame, (cell % columns * width, cell // columns * height))

            name = f"atlas_{len(pages):02d}"
            page.save(destination / f"{name}.png")
            pages.append(name)

    info = dict(frameWidth=width, frameHeight=height, columns=columns, rows=rows,
                frameCount=frame_count, fps=fps, referenceTop=round(reference_top * source.scale),
                referenceBottom=round(reference_bottom * source.scale), pages=pages)
    if anchor_tops:
        info["anchorTops"] = anchor_tops
    (destination / "clip.json").write_text(json.dumps(info, indent=2) + "\n", encoding="utf-8")
    for previous_page in destination.glob("atlas_*.png"):
        if previous_page.stem.removeprefix("atlas_").isdigit() and previous_page.stem not in pages:
            previous_page.unlink()
            previous_page.with_suffix(".png.meta").unlink(missing_ok=True)
    print(f"{pack}/{destination.name}: {frame_count} frames, {fps} fps, {len(pages)} atlases")


def alpha_bounds(frame):
    return frame.getchannel("A").point(lambda alpha: 255 if alpha >= 128 else 0).getbbox()


def find_audio(entries, pack, action, declared):
    pack_path = PurePosixPath("pets", pack)
    if declared:
        path = PurePosixPath(declared)
        entry = (pack_path / path).as_posix()
        if path.is_absolute() or ".." in path.parts or path.suffix.lower() not in AUDIO_EXTENSIONS:
            raise ValueError(f"Invalid audio path for {pack}/{action}: {declared}")
        if entry not in entries:
            raise ValueError(f"Missing declared audio for {pack}/{action}: {entry}")
        return entry
    for extension in AUDIO_EXTENSIONS:
        entry = (pack_path / "audio" / f"{action}{extension}").as_posix()
        if entry in entries:
            return entry
    return None


def import_audio(archive, pack, binding, entry, recipe, destination, stage, ffmpeg):
    action = binding["actionId"]
    source_info = json.loads(archive.read(f"pets/{pack}/spritesheet/{action}.json"))
    info = json.loads((destination / "clip.json").read_text(encoding="utf-8"))
    fps = source_info["SampleFps"]
    stop_frame = recipe.stop if recipe.stop is not None else source_info["FrameCount"]
    frame_count = len(range(recipe.start, stop_frame, recipe.stride))
    if fps != info["fps"] or frame_count != info["frameCount"]:
        raise ValueError(f"Reimport the atlas before adding audio for {pack}/{action}")

    # The atlas keeps the source FPS even when its recipe skips frames.
    filters = [f"atrim=start={recipe.start / fps:.9f}", "asetpts=PTS-STARTPTS"]
    if recipe.stride != 1:
        filters.append(f"atempo={recipe.stride}")
    source = stage / ("source" + PurePosixPath(entry).suffix)
    source.write_bytes(archive.read(entry))
    resource = f"{binding['resource']}/{AUDIO_STEM}"
    output = stage / f"{resource}.ogg"
    output.parent.mkdir(parents=True, exist_ok=True)
    subprocess.run(
        [ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-i", str(source),
         "-map", "0:a:0", "-af", ",".join(filters), "-t", f"{frame_count / fps:.9f}",
         "-ac", "1", "-ar", "48000", "-c:a", "libvorbis", "-q:a", "5", str(output)],
        check=True,
    )
    binding["audio"] = resource
    return output


def resolve_bindings(pack, manifest, actions, labels):
    by_id = {row["actionId"]: row for row in labels if row["packId"] == pack}
    source_categories = {animation["id"]: animation["category"] for animation in actions}
    if source_categories != {action: row["category"] for action, row in by_id.items()}:
        raise ValueError(f"Action labels do not match the action catalog for {pack}")

    selected = {
        "Idle": manifest["idleAnimationId"],
        "Walk": manifest["movement"]["leftAnimationId"],
        "Lifted": manifest["movement"]["dragAnimationId"],
        "IdleDance": "可爱宅舞",
    }
    overrides = ACTION_OVERRIDES.get(pack, {})
    for slot, (role, tag) in ROLE_TAGS.items():
        if slot in overrides:
            continue
        matches = [row for row in by_id.values() if not row["needsReview"]
                   and (role is None or role in row["roleCandidates"]) and tag in row["tags"]]
        if not matches:
            continue
        if len(matches) > 1:
            raise ValueError(f"{pack}/{slot} needs a unique reviewed match for {role}/{tag}: "
                             f"{[row['actionId'] for row in matches]}")
        selected[slot] = matches[0]["actionId"]
    selected.update(overrides)

    _, directory, _ = AVATARS[pack]
    for slot, action in selected.items():
        if action is None or (slot in IDLE_WEIGHTS and action == selected["Idle"]):
            continue
        row = by_id[action]
        if row["needsReview"]:
            raise ValueError(f"Default action {pack}/{action} requires review")
        path = (Path("PetAnimations") / directory / slot).as_posix()
        binding = dict(slot=slot, actionId=action, resource=path, tags=row["tags"])
        if slot in IDLE_WEIGHTS:
            binding["idleWeight"] = IDLE_WEIGHTS[slot]
        yield binding


def build_profile(pack, manifest, actions, labels):
    regions = {region["id"]: region for region in manifest["regions"] if region["enabled"]}
    rect_keys = ("x", "y", "width", "height")
    name, _, hair = AVATARS[pack]
    movement = manifest["movement"]
    contacts = {key: {coordinate: regions[key][coordinate] for coordinate in rect_keys}
                if key in regions else dict(zip(rect_keys, REGION_FALLBACKS[pack][key]))
                for key in ("head", "body")}
    idle_min = movement.get("minIdleSeconds", 8)
    idle_max = movement.get("maxIdleSeconds", 20)
    if not 0 < idle_min <= idle_max:
        raise ValueError(f"Invalid idle interval for {pack}")
    return dict(id=pack, name=name,
                idleMinSeconds=idle_min, idleMaxSeconds=idle_max,
                **contacts,
                hair=dict(zip(rect_keys, hair)),
                clips=list(resolve_bindings(pack, manifest, actions, labels)))


def import_portrait(archive, pack, idle):
    entry = f"pets/{pack}/spritesheet/{idle}"
    metadata = json.loads(archive.read(f"{entry}.json"))
    with Image.open(BytesIO(archive.read(f"{entry}.webp"))) as sheet:
        frame = sheet.crop((0, 0, metadata["FrameWidth"], metadata["FrameHeight"])).convert("RGBA")
        portrait = frame.crop(alpha_bounds(frame))
        portrait.thumbnail((140, 170), Image.Resampling.LANCZOS)
        PORTRAITS.mkdir(parents=True, exist_ok=True)
        portrait.save(PORTRAITS / f"{pack}.png")


def main():
    parser = argparse.ArgumentParser(description="Import the MRPet action library and Unity atlases")
    parser.add_argument("archive", type=Path, help="大肥鱼桌宠模型.zip")
    parser.add_argument("--labels", type=Path, default=LABELS, help="Action labels JSON")
    parser.add_argument("--clip", choices=CLIPS, action="append", help="Import only the named clip")
    parser.add_argument("--pack", choices=AVATARS, action="append", help="Reimport atlases for selected packs")
    parser.add_argument("--audio-only", action="store_true", help="Bind audio to existing atlases without rebuilding them")
    parser.add_argument("--ffmpeg", default="ffmpeg", help="FFmpeg executable (needed for packs with audio)")
    args = parser.parse_args()

    library_path = OUTPUT / "ActionLibrary.json"
    if args.audio_only and not library_path.is_file():
        parser.error("--audio-only requires an existing ActionLibrary.json")
    existing = json.loads(library_path.read_text(encoding="utf-8")) if library_path.is_file() else {}
    previous = {profile["id"]: profile for profile in existing.get("avatars", [])}
    if args.audio_only:
        library = existing
        packs = previous
    else:
        labels = json.loads(args.labels.read_text(encoding="utf-8-sig"))["actions"]
        keys = {(row["packId"], row["actionId"]) for row in labels}
        if len(keys) != len(labels):
            raise ValueError("Duplicate packId/actionId in action labels")
        library = dict(schemaVersion=2, sourceActionCount=len(labels), avatars=[])
        packs = AVATARS

    ffmpeg = shutil.which(args.ffmpeg)
    with ZipFile(args.archive) as archive, TemporaryDirectory(dir=OUTPUT.parents[2]) as temp:
        stage = Path(temp)
        entries = set(archive.namelist())
        converted = []
        stale = []
        for pack in packs:
            update = args.pack is None or pack in args.pack
            if args.audio_only and not update:
                continue
            manifest = json.loads(archive.read(f"pets/{pack}/manifest.json"))
            actions = json.loads(archive.read(f"pets/{pack}/actions.json"))["animations"]
            declared = {action["id"]: action["audio"]
                        for action in [*manifest.get("animations", []), *actions] if action.get("audio")}
            previous_clips = {(clip["slot"], clip["actionId"]): clip.copy()
                              for clip in previous.get(pack, {}).get("clips", [])}
            if args.audio_only:
                profile = previous[pack]
            else:
                profile = build_profile(pack, manifest, actions, labels)
                library["avatars"].append(profile)

            for binding in profile["clips"]:
                slot = binding["slot"]
                action = binding["actionId"]
                destination = OUTPUT.parent / binding["resource"]
                selected = update and (args.clip is None or slot in args.clip)
                recipe = CLIPS[slot]
                if selected and not args.audio_only:
                    if pack not in ("dsh", "gpt") and slot in ("Idle", "Wave"):
                        recipe = replace(recipe, scale=0.6)
                    import_clip(archive, pack, action, recipe, destination)
                elif not (destination / "clip.json").is_file():
                    raise ValueError(f"Import all clips first. Missing metadata in {destination}")
                if not args.audio_only and slot == "Idle" and (update or not (PORTRAITS / f"{pack}.png").is_file()):
                    import_portrait(archive, pack, action)

                old = previous_clips.get((slot, action), {})
                if "volume" in old:
                    binding["volume"] = old["volume"]
                if not selected:
                    if "audio" in old:
                        binding["audio"] = old["audio"]
                    continue
                output = destination / f"{AUDIO_STEM}.ogg"
                entry = None if (pack, slot) in SILENT_BINDINGS else find_audio(entries, pack, action, declared.get(action))
                if entry is None:
                    binding.pop("audio", None)
                    stale.append(output)
                    continue
                if ffmpeg is None:
                    parser.error("FFmpeg is required to import native audio. Set --ffmpeg or add it to PATH.")
                staged_audio = import_audio(archive, pack, binding, entry, recipe, destination, stage, ffmpeg)
                converted.append((staged_audio, output))

        staged_library = stage / library_path.name
        staged_library.write_text(json.dumps(library, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        for staged_audio, output in converted:
            staged_audio.replace(output)
        staged_library.replace(library_path)
        for output in stale:
            output.unlink(missing_ok=True)
            output.with_suffix(".ogg.meta").unlink(missing_ok=True)
        print(f"Imported {len(converted)} native audio clips.")


if __name__ == "__main__":
    main()
