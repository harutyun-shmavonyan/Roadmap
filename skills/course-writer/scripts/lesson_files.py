"""Read a lesson directory (see references/roadmap-tools.md for the layout)."""
import json
import os
import re

NOT_SECTIONS = {"lesson.json", "outline.json"}


def read_lesson(path):
    """Return (meta, sections{kind: text}, exercises[list of dict]) for one lesson directory."""
    meta_path = os.path.join(path, "lesson.json")
    if not os.path.exists(meta_path):
        raise SystemExit(f"{path}: no lesson.json")
    meta = json.load(open(meta_path, encoding="utf-8"))
    for key in ("code", "title", "stageCode"):
        if not meta.get(key):
            raise SystemExit(f"{meta_path}: '{key}' is required")
    sections = {}
    for name in sorted(os.listdir(path)):
        if name.endswith(".md") and name not in NOT_SECTIONS:
            sections[name[:-3]] = open(os.path.join(path, name), encoding="utf-8").read().strip() + "\n"
    exercises = []
    ex_dir = os.path.join(path, "exercises")
    if os.path.isdir(ex_dir):
        for name in sorted(os.listdir(ex_dir)):
            if name.endswith(".md"):
                exercises.append(read_exercise(os.path.join(ex_dir, name)))
    return meta, sections, exercises


def read_exercise(path):
    text = open(path, encoding="utf-8").read()
    m = re.search(r"^=== PROMPT ===\s*$", text, re.M)
    r = re.search(r"^=== REFERENCE ===\s*$", text, re.M)
    if not m:
        raise SystemExit(f"{path}: no '=== PROMPT ===' line")
    ex = {"_file": path}
    for line in text[:m.start()].splitlines():
        if ":" in line:
            k, v = line.split(":", 1)
            ex[k.strip()] = v.strip()
    for key in ("kind", "title"):
        if not ex.get(key):
            raise SystemExit(f"{path}: '{key}:' is required above the prompt")
    ex["promptMd"] = text[m.end():(r.start() if r else len(text))].strip() + "\n"
    ex["referenceMd"] = (text[r.end():].strip() + "\n") if r else None
    for key in ("maxScore", "weight"):
        if key in ex:
            ex[key] = float(ex[key])
    if "required" in ex:
        ex["required"] = ex["required"].lower() not in ("false", "no", "0")
    return ex
