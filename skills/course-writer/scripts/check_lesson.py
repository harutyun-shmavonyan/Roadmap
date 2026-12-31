#!/usr/bin/env python3
"""Mechanical checks on a lesson directory before it is reviewed or published.

usage: check_lesson.py <lesson-dir> [<lesson-dir> ...]

Errors are things the lesson page would show wrongly or the house format requires; warnings are
things to look at. Exit code 1 if any lesson has an error. It cannot judge whether the lesson is
correct or clear; that is the reviewer's job.
"""
import re
import sys

from lesson_files import read_lesson

OBJECTIVES = "## What you will be able to do after this section"


def strip_code(text):
    return re.sub(r"^```.*?^```\s*$", "", text, flags=re.M | re.S)


def check(path):
    errors, warnings = [], []
    meta, sections, exercises = read_lesson(path)
    theory = sections.get("theory")
    if theory is None:
        errors.append("no theory.md")
    else:
        prose = strip_code(theory)
        heads = re.findall(r"^(#{1,6}) +(.+?)\s*$", prose, re.M)
        if not prose.lstrip().startswith(OBJECTIVES):
            errors.append(f"theory does not open with '{OBJECTIVES}'")
        if any(h == "#" for h, _ in heads):
            errors.append("theory uses a '# ' heading; chapters are '## ' and subchapters '### '")
        names = [t for h, t in heads if h == "##"]
        for must in ("Recap", "Self-check", "Answers"):
            if not any(n.lower().startswith(must.lower()) for n in names):
                errors.append(f"no '## {must}' chapter")
        if not any("reference" in n.lower() for n in names):
            warnings.append("no '## Worked references' chapter")
        if theory.count("```") % 2:
            errors.append("an unclosed code fence in the theory")
        for m in re.finditer(r"^(?P<above>[^\n]*\S[^\n]*)\n-{3,}\s*$", prose, re.M):
            if not m.group("above").lstrip().startswith("|"):
                errors.append(f"'---' directly under a line of text (a heading in most Markdown readers): "
                              f"'{m.group('above')[:60]}'")
        if re.search(r"^```mermaid", theory, re.M):
            errors.append("a Mermaid block; the lesson page does not render Mermaid")
        answers = prose.split("\n## Answers", 1)[1] if "\n## Answers" in prose else ""
        body = prose.split("\n## Answers", 1)[0]
        predicts = re.findall(r"\*\*Predict (\d+)\.?\*\*", body)
        if len(set(predicts)) != len(predicts):
            errors.append(f"prediction numbers repeat: {predicts}")
        for n in predicts:
            if not re.search(rf"\b(Predict(ion)?\s*{n}\b|^\s*(\*\*)?{n}[.)])", answers, re.M):
                errors.append(f"Predict {n} has no answer in '## Answers'")
        if not predicts:
            warnings.append("no predictions; fine only if the lesson has no decision worth testing")
        sc = re.search(r"\n## Self-check\s*\n(.*?)(?=\n## )", prose + "\n## ", re.S)
        if sc:
            n = len(re.findall(r"^\s*\d+[.)]\s", sc.group(1), re.M))
            if n != 5:
                errors.append(f"Self-check has {n} numbered questions, expected 5")
        objectives = re.search(re.escape(OBJECTIVES) + r"\s*\n(.*?)(?=\n## )", prose, re.S)
        if objectives:
            n = len(re.findall(r"^\s*[-*] ", objectives.group(1), re.M))
            if not 3 <= n <= 5:
                warnings.append(f"{n} objectives; three to five is the range")
        if re.search(r"\b(compilable|compiles as[- ]is)\b", theory, re.I):
            warnings.append("the theory calls code compilable; make sure that is literally true")
        print(f"  theory: {len(theory):,} chars, {len(theory.split()):,} words, "
              f"{len(names)} chapters, {len(predicts)} predictions")

    cards = sections.get("flashcards")
    if cards is not None:
        lines = [l for l in cards.splitlines() if l.strip().startswith("- ")]
        bad = [l[:70] for l in lines if not re.match(r"- \*\*Q:\*\* .+ \u2192 \*\*A:\*\* .+", l.strip())]
        if bad:
            errors.append(f"{len(bad)} flashcard(s) not in '- **Q:** … → **A:** …' form, e.g. '{bad[0]}'")
        if not lines:
            errors.append("flashcards.md has no cards")
        elif not 8 <= len(lines) <= 14:
            warnings.append(f"{len(lines)} flashcards; roughly 8–14 is usual")

    seen = set()
    for e in exercises:
        key = (e["kind"], e["title"])
        if key in seen:
            errors.append(f"two exercises share kind + title {key}")
        seen.add(key)
        if not e.get("referenceMd") or len(e["referenceMd"].strip()) < 40:
            warnings.append(f"exercise '{e['title']}' ({e['kind']}) has no reference answer; "
                            f"write what full credit contains, so it can be graded on meaning")
        if len(e["promptMd"].strip()) < 40:
            errors.append(f"exercise '{e['title']}' has an empty prompt")
    if not exercises:
        warnings.append("no exercises")

    for kind, text in sections.items():
        if len(text.encode("utf-8")) > 200_000:
            errors.append(f"{kind}.md is over the 200 KB cap")
    return meta, errors, warnings


def main():
    if len(sys.argv) < 2:
        raise SystemExit(__doc__)
    failed = False
    for path in sys.argv[1:]:
        print(path)
        meta, errors, warnings = check(path)
        for e in errors:
            print("  ERROR  ", e)
        for w in warnings:
            print("  warning", w)
        if not errors and not warnings:
            print("  ok")
        failed |= bool(errors)
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
