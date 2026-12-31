#!/usr/bin/env python3
"""Publish lessons from files through import_course_outline, then read them back and compare.

usage: publish_lessons.py <course-slug> <lesson-dir> [<lesson-dir> ...] [--status ready] [--dry-run]

Upserts: sections by kind, exercises by kind + title. Nothing is deleted. Without --status the
lesson's status is left as it is (a new lesson starts as a placeholder).
"""
import json
import os
import sys

from lesson_files import read_lesson
from roadmap_mcp import call


def outline_for(slug, template_name, meta, sections, exercises, status):
    lesson = {"code": meta["code"], "title": meta["title"]}
    for key in ("estimatedHours", "summaryMd"):
        if meta.get(key) is not None:
            lesson[key] = meta[key]
    if status:
        lesson["status"] = status
    lesson["sections"] = [{"kind": k, "contentMd": v} for k, v in sections.items()]
    lesson["exercises"] = [
        {k: e[k] for k in ("kind", "title", "promptMd", "referenceMd", "maxScore", "weight", "required")
         if e.get(k) is not None}
        for e in exercises]
    return {"course": {"slug": slug, "templateName": template_name},
            "stages": [{"code": meta["stageCode"], "lessons": [lesson]}]}


def main():
    args = sys.argv[1:]
    dry = "--dry-run" in args
    status = None
    if "--status" in args:
        status = args[args.index("--status") + 1]
        del args[args.index("--status"):args.index("--status") + 2]
    args = [a for a in args if a != "--dry-run"]
    if len(args) < 2:
        raise SystemExit(__doc__)
    slug, dirs = args[0], args[1:]

    course = call("get_course", {"slug": slug, "depth": "lessons"})
    template = course["template"]
    kinds = [s["kind"] for s in template["sections"]]
    required = [s["kind"] for s in template["sections"] if s.get("required")]
    ex_kinds = {k["kind"] for k in template["exerciseKinds"]}
    stage_codes = {s["code"] for s in course["stages"]}

    failed = False
    for d in dirs:
        meta, sections, exercises = read_lesson(d)
        code = meta["code"]
        problems = []
        if meta["stageCode"] not in stage_codes:
            problems.append(f"stage {meta['stageCode']} does not exist in {slug}")
        problems += [f"section file '{k}.md' is not a kind of template {template['name']} ({', '.join(kinds)})"
                     for k in sections if k not in kinds]
        problems += [f"exercise '{e['title']}' has kind '{e['kind']}', not one of {sorted(ex_kinds)}"
                     for e in exercises if e["kind"] not in ex_kinds]
        titles = [(e["kind"], e["title"]) for e in exercises]
        problems += [f"two exercises share kind + title {t}" for t in set(titles) if titles.count(t) > 1]
        if status == "ready":
            problems += [f"required section '{k}' is missing" for k in required if k not in sections]
        if problems:
            failed = True
            print(f"{code}: NOT SENT\n  - " + "\n  - ".join(problems))
            continue
        sections = {k: sections[k] for k in kinds if k in sections}      # template order
        outline = outline_for(slug, template["name"], meta, sections, exercises, status)
        if dry:
            out = os.path.join(d, "outline.json")
            json.dump(outline, open(out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
            print(f"{code}: dry run, wrote {out} ({os.path.getsize(out)} bytes)")
            continue
        result = call("import_course_outline", {"outline": outline})
        errors = result.get("errors") or [] if isinstance(result, dict) else []
        if errors:
            failed = True
            print(f"{code}: importer reported:\n  - " + "\n  - ".join(map(str, errors)))

        saved = call("get_lesson", {"courseSlug": slug, "lessonCode": code, "include": ["sections", "exercises"]})
        saved_sections = {s["kind"]: (s.get("contentMd") or "") for s in saved.get("sections") or []}
        bad = [k for k, v in sections.items() if saved_sections.get(k, "").strip() != v.strip()]
        saved_ex = {(e["kind"], e["title"]): e for e in saved.get("exercises") or []}
        missing = [t for t in titles if t not in saved_ex]
        ref_bad = [t for e in exercises for t in [(e["kind"], e["title"])]
                   if t in saved_ex and (saved_ex[t].get("promptMd") or "").strip() != e["promptMd"].strip()]
        extra = [t for t in saved_ex if t not in titles]
        line = (f"{code}: {saved.get('status')}, {len(sections)} sections "
                f"({sum(len(v) for v in sections.values()):,} chars), {len(saved_ex)} exercises saved")
        if bad or missing or ref_bad:
            failed = True
            line += (f"\n  READ-BACK MISMATCH sections={bad} missing exercises={missing} "
                     f"exercise prompts differ={ref_bad}")
        if extra:
            line += f"\n  note: exercises on the lesson that are not in the files (left alone): {extra}"
        print(line)
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
