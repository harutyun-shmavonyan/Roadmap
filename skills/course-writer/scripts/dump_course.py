#!/usr/bin/env python3
"""Put a whole course on disk: course.json plus one readable lesson-<code>.md per lesson.

usage: dump_course.py <course-slug> <out-dir>
"""
import json
import os
import sys

from roadmap_mcp import call


def main():
    if len(sys.argv) != 3:
        raise SystemExit(__doc__)
    slug, out = sys.argv[1], sys.argv[2]
    os.makedirs(out, exist_ok=True)
    course = call("get_course", {"slug": slug, "depth": "full"})
    with open(os.path.join(out, "course.json"), "w", encoding="utf-8") as f:
        json.dump(course, f, ensure_ascii=False, indent=1)
    if course.get("instructionsMd"):
        with open(os.path.join(out, "instructions.md"), "w", encoding="utf-8") as f:
            f.write(course["instructionsMd"])
    for stage in course.get("stages", []):
        for lesson in stage.get("lessons", []):
            path = os.path.join(out, f"lesson-{lesson['code']}.md")
            with open(path, "w", encoding="utf-8") as f:
                f.write(f"# {lesson['code']} {lesson['title']}\n\n"
                        f"stage: {stage['code']} {stage['title']}\nstatus: {lesson.get('status')}\n"
                        f"estimatedHours: {lesson.get('estimatedHours')}\nsummary: {lesson.get('summaryMd')}\n")
                for s in lesson.get("sections") or []:
                    f.write(f"\n\n<<<<< SECTION kind={s['kind']} title={s.get('title')} >>>>>\n\n{s.get('contentMd') or ''}\n")
                for e in lesson.get("exercises") or []:
                    f.write(f"\n\n<<<<< EXERCISE kind={e['kind']} title={e['title']} maxScore={e.get('maxScore')} "
                            f"weight={e.get('weight')} required={e.get('required')} >>>>>\n\n"
                            f"PROMPT:\n{e.get('promptMd') or ''}\n\nREFERENCE:\n{e.get('referenceMd') or ''}\n")
            sizes = {s["kind"]: len(s.get("contentMd") or "") for s in lesson.get("sections") or []}
            print(f"{lesson['code']:>8}  {lesson.get('status', ''):<12} {len(lesson.get('exercises') or [])} ex  {sizes}")
    print("wrote", out)


if __name__ == "__main__":
    main()
