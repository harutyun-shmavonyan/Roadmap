# Roadmap: tools, Markdown and publishing from files

## Tool map

| To do this | Use |
|---|---|
| Pick a course back up | `get_course_resume` (state, last handoff, instructions.md) |
| See the structure | `get_course` with `depth` = `stages` / `lessons` / `full` |
| Read one lesson | `get_lesson` (`include`: sections, exercises, submissions, grades) |
| Read / write the course's house rules | `get_course_instructions`, `set_course_instructions` (replaces; `append=true` adds) |
| Create or extend structure in one call | `import_course_outline` (upserts by slug / stage code / lesson code / section kind / exercise kind+title; never deletes) |
| One stage, one lesson | `create_stage`, `update_stage`, `create_lesson`, `update_lesson`, `move_lesson` |
| One section | `upsert_lesson_section` (one section per kind; calling again replaces it) |
| One exercise | `create_exercise`, `update_exercise`, `reorder_exercises` |
| Status | `set_lesson_status`, `set_stage_status`, `set_course_status` |
| Links | `upsert_course_resource` (course-wide or per lesson) |
| Templates | `list_lesson_templates`, `create_lesson_template`, `update_lesson_template` |
| Submissions and grades | `add_submission`, `grade_submission`, `grade_latest` |
| Notes and handoff | `log_course_event` (`note` / `handoff`), `get_course_timeline` |

Facts worth knowing before a mistake teaches them:

- Lesson codes are unique in the course, not in the stage; a lesson keeps its code when it moves.
- A lesson's status only moves forward out of `placeholder` / `draft`, and never over a lesson that
  has submissions. `ready` is refused while a section the template requires is missing.
- Deletes are soft, and deleting anything with submissions needs an explicit flag. Do not delete to
  "start clean"; upsert over what is there.
- Every Markdown field is capped at 200 KB.
- An exercise is identified by kind + title. Renaming one in an outline creates a second exercise;
  use `update_exercise` to rename.

## What the lesson page renders

The page renders standard Markdown (the `marked` parser), sanitised. That means headings, lists,
tables, block quotes, fenced code, inline code, links, emphasis. It does **not** render Mermaid,
LaTeX, footnotes or raw HTML widgets.

- **Headings make the contents rail.** The rail lists each written section and, inside it, the two
  shallowest heading levels of its text. Write chapters as `##` and subchapters as `###`; deeper
  levels are not listed. Do not start a section with `#`.
- **`---` is only ever a divider.** Put a blank line above it. (The page already refuses to treat
  `---` under a line of text as a heading, but other Markdown readers will not.)
- **Tables scroll sideways** on a narrow screen, so a wide table is safe; a very long unbroken code
  line is also safe. Prefer tables for exact comparisons.
- **Diagrams**: numbered steps, a table, or a small fenced text sketch. Explain it in the prose.
- **Code fences** carry a language tag (`csharp`, `json`, `bash`, `python`, `text`).

## Writing on disk, publishing from files

A theory section runs to tens of kilobytes. Typing that into a tool call a second time, after
writing it once, doubles the cost and invites truncation, and one call cannot carry much more than
about 130 KB. So write lessons as files and publish the files.

**Layout** (one directory per lesson; section files are named by the template's section kinds):

```text
<workdir>/<lesson-code>/
  lesson.json            {"code": "8.0", "title": "…", "stageCode": "S8",
                          "estimatedHours": 3, "summaryMd": "…"}
  problem.md             one file per section kind in the course template
  theory.md
  questions.md
  build.md
  break_it.md
  capstone.md
  flashcards.md
  exercises/
    01-comprehension.md  one file per exercise, in display order
    02-prediction.md
    …
```

**Exercise file**:

```text
kind: design
title: The routing licence
maxScore: 10          (optional; the template's default otherwise)
weight: 3             (optional)
required: true        (optional)
=== PROMPT ===
<Markdown>
=== REFERENCE ===
<Markdown>
```

**Scripts** (Python 3, standard library only). They read `ROADMAP_URL` and `ROADMAP_TOKEN` from
the environment or from `~/.config/roadmap/credentials.env`. In a session that has the Roadmap
connector but no key on disk, call the MCP tool `issue_api_token` (one day is enough) and write
that file with mode 600. The key never goes into a repository.

```bash
python3 scripts/dump_course.py <course-slug> <out-dir>
```

Writes `course.json` and one readable `lesson-<code>.md` per lesson (every section, every exercise
with its reference). Use it to read existing lessons without filling the conversation with them.

```bash
python3 scripts/check_lesson.py <lesson-dir> [<lesson-dir> …]
```

The mechanical checks listed in the skill. Exit code 1 when a lesson has an error; warnings do not
fail it.

```bash
python3 scripts/publish_lessons.py <course-slug> <lesson-dir> [<lesson-dir> …] [--status ready] [--dry-run]
```

Builds one `import_course_outline` document per lesson from the files and sends it. It upserts:
sections by kind, exercises by kind + title. It then reads each lesson back and compares every
section byte for byte with the file, and reports the exercise count. `--dry-run` writes the outline
JSON next to the lesson and sends nothing. Without `--status` the lesson's status is left alone.

The sandbox running the scripts must be allowed to reach the Roadmap host; the connector reaching
it proves nothing about the sandbox. If the scripts cannot reach it, publish through the MCP tools
(`create_lesson`, then `upsert_lesson_section` per section, then `create_exercise` per exercise).
