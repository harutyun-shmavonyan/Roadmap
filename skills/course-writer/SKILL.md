---
name: course-writer
description: "Write, extend, rewrite and review courses in the Roadmap app's Courses tab: design a course or a stage, write lessons (theory, questions, build and break-it work, flashcards), rewrite an existing lesson in the house explanation style, review a lesson before it is published, and grade submissions. Use this whenever the user asks to write or continue a course, 'write stage N', 'add a lesson on X', 'rewrite lesson 7.2 in the new style', 'make a course from this plan', 'review this lesson', or 'grade my answer' — for any course, even when they name only the course or the stage and never say 'skill'. It carries the rules that are the same for every course (how to explain, how a lesson is built, who writes and who reviews, what to check before publishing); each course's own instructions.md adds what is specific to that course."
---

# Course writer

Courses live in the **Roadmap app** (Courses tab) and are written through its **MCP server**. A
course is stages → lessons → sections and exercises; a lesson follows the course's *template* (the
ordered section kinds and the kinds of gradeable exercise).

Two documents govern how a course is written, and they do different jobs:

- **This skill** holds what is true for every course: the explanation style, how a lesson is
  built, the write-then-review workflow, the checks before publishing, how to grade.
- **The course's `instructions.md`** (stored on the course, returned by `get_course_resume`) holds
  what is true for that course only: its reader and lens, its language and stack, how a stage maps
  to lessons, its running examples, its conventions, anything the user agreed for it.

Where the two disagree, the course's instructions win, because they record a decision the user
made about that course. Where the instructions are silent, this skill applies.

## The reader

The reader is working towards being genuinely good at the subject in practice, and towards holding
their own on it under expert questioning (for the engineering courses: a Principal-level
interview). Both, not one. A course's instructions may sharpen this; if they do not, write for
this reader.

## Before writing anything

1. `get_course_resume(courseSlug)` — where the course stands, the last handoff note, and the
   course's `instructions.md`. Read the instructions in full; they are short and they override.
2. `get_course(slug, depth="lessons")` — the stages, lessons, statuses and the template. The
   template's section kinds and exercise kinds are the only ones a lesson may use.
3. Read at least one finished lesson of the same course, in full, before writing a new one
   (`get_lesson`, or `scripts/dump_course.py` to put the whole course on disk). The course's
   existing lessons fix its names, examples, depth and section shapes; a new lesson that
   contradicts them is wrong even if it is well written.
4. If the course has a source of truth outside Roadmap (a stage file, a plan the user wrote, a
   syllabus), find it. Lessons are cut from it, not invented beside it. If it does not exist for
   the part you were asked to write, write that plan first (see "Designing a stage") and show
   it as part of the result.

Load the Roadmap tools with a tool search (query: "roadmap course lesson") if they are not already
available. `references/roadmap-tools.md` has the tool map, the Markdown the lesson page renders,
and the scripts that publish from files.

## Three rules that decide what goes in

### 1. The theory section carries the whole lesson

After reading the theory section and nothing else, the reader must be able to:

- answer every question in the lesson correctly and completely,
- do the practical work (build, break-it, or whatever the template calls it) without going
  elsewhere to find out how,
- hold their own on the topic under expert questioning,
- and actually be good at it in practice, not merely able to talk about it.

The bar is testable: read the theory, then read the questions and the practical work. If anything
in them needs knowledge the theory did not give, the theory is not finished. Not "hinted at".
Gave.

So write it in full. Explain the mechanism, not the vocabulary: what actually happens, in what
order, holding what state, failing how. Prefer the concrete: a real call, a real payload, a real
error, a real number. Where there is a decision, say what the alternatives are, what each costs,
and how to tell which situation you are in. That judgement is what an expert answer is made of,
and it is exactly what a summary leaves out.

Length is not the goal; completeness is. Do not trade completeness away to keep a section short.

### 2. Cut anything that will not survive a month

If it is uncommon, peripheral, or the reader will have forgotten it in a few weeks and be no worse
off, leave it out: deprecated APIs kept "for completeness", exhaustive parameter tables, the fourth
way to do something when two are enough, history for its own sake.

The test: would a strong practitioner still be using this, or still be glad they knew it, a month
from now? If not, it is spending attention that rule 1 needs.

The exception is the rare but catastrophic: the failure that takes production down at 3am stays,
because it is the reason the lesson exists.

### 3. References must be worked references

Pointing at documentation is allowed. Pointing vaguely is not: "see the docs" is a way of not
writing the section. A reference earns its place when it says:

- the precise page or section, not the product's front door;
- which parts to read (the named headings, the specific paragraphs);
- which parts to skip, and why;
- what the reader should come away with, so they can tell whether they got it;
- what the page gets wrong or leaves out, when it does.

If you cannot be that specific about a source, do not link it; write the material out instead.

## Writing standard: understanding on the first read

Make the subject demanding and the explanation easy to follow. The reader should never have to
reconstruct a missing connection or remember an incidental story detail to follow the argument.

- State each section's main point early, under a descriptive heading, with a short orienting
  explanation.
- Use complete sentences, clear subjects and explicit causal connections. One main idea per
  paragraph.
- Say what a check, mechanism or result actually establishes before discussing its limits.
- For a failure example, prefer this order: the requirement or expected behaviour → what actually
  happened → why the two differ → what it means for the design.
- Define a term briefly when that helps orientation, then explain its mechanism and demonstrate
  it. A definition alone is not an explanation, but definitions are not forbidden.
- No dramatic openings, rhetorical fragments, decorative story details, unexplained metaphors or
  long chains of clauses. Name the actor or the value instead of an ambiguous "it", "this" or
  "the number".
- Concise is not compressed. Add a sentence when it makes a logical step explicit; remove
  sentences that add atmosphere without adding understanding.
- Keep the technical terminology and the depth. Simplify the expression, not the subject.
- Assume the stated prerequisites, not perfect memory of earlier lessons. Restate in a sentence
  any fact the current example depends on.
- Keep uncertainty and limits precise. A preference, a course convention or one suggestive study
  is not a universal rule; say which of those it is.

## How a theory section is built

These are teaching devices, used where they help. None of them is a quota.

1. **Objectives first.** Open with `## What you will be able to do after this section`: three to
   five capabilities, each something the reader can explain, decide, implement or verify.
2. **Orient before developing the example.** State the problem and the main idea briefly, then
   use a concrete situation from the lesson's scope to show why it matters. A failed first attempt
   is worth showing when it exposes a misconception; it is not required before every explanation.
3. **Explain the mechanism and the decision.** What happens, in what order, with what state, and
   how it fails. The alternatives, their costs, and the conditions under which each is right.
   Connect to what the reader already knows when the connection is real; do not force an analogy.
4. **Work examples end to end.** Each substantial new mechanism gets concrete inputs, intermediate
   steps and outputs. Reuse the course's established examples where they fit, with the context
   needed to follow them locally. Do not force every running example into every lesson.
5. **Separate the hypothetical from the recorded.** Invented numbers and scenarios are marked
   ("suppose", "illustrative"). They are never described as measurements the learner took. Published
   results are cited accurately, with their scope.
6. **Predictions at meaningful decisions.** `> **Predict N.**` after a concept or decision where
   applying the explanation tests it. Give enough information to answer; where the result depends
   on assumptions, ask the reader to name them. Answers go in the final `## Answers` block.
7. **Checkpoints at conceptual boundaries.** After a substantial unit, one or two recall questions
   and a natural place to stop. Boundaries follow the ideas, not a word count. Answers in
   `## Answers`.
8. **Visuals for explanatory value.** Tables for exact comparisons and mappings. The lesson page
   renders standard Markdown only (no Mermaid), so show a flow as numbered steps, a table, or a
   small fenced text sketch, and explain every visual in the prose next to it.
9. **Guidance fitted to the material.** Fully work the first unfamiliar example, then give a
   similar one for the reader to attempt before the solution. Refer briefly to what is established;
   explain any assumption the current mechanism needs.
10. **Support the whole of the practical work.** A dedicated implementation subsection gives the
    types, interfaces, signatures, algorithms and failure behaviour the exercises require. Label
    code honestly: executable example, API sketch, or unfinished scaffolding. Never call incomplete
    code compilable. Name what earlier lessons supply.
11. **Close with retrieval and references.** A recap that ties each important rule to the reason
    it exists; a five-question self-check at the "fluent, no notes" bar; the `## Answers` block;
    worked references. The answer key uses the same definitions and assumptions as the lesson.
12. **Length follows coverage.** No word-count target. Keep the depth, remove repetition, and keep
    conceptual explanation apart from implementation reference. A longer lesson has to earn its
    length through mechanisms, examples, decisions and exercise support.

**Reading order:** objectives → problem and short orientation → concepts, mechanisms and worked
examples in dependency order → application and implementation guidance → Recap → Self-check →
Answers → Worked references.

Number the main sections (`## 1. …`, `### 1.1 …`). The lesson page builds its contents rail from
the two shallowest heading levels, so `##` chapters and `###` subchapters are what make a long
lesson navigable; give them headings that say what the section establishes.

## The other sections of a lesson

The template names them; these are the usual ones and what each is for.

- **Opening problem.** Short (roughly 100–200 words). The concrete situation that makes the lesson
  necessary, in the course's own setting. It poses the problem; it does not teach.
- **Questions.** A line or two of framing; the questions themselves are exercises. Use the
  template's kinds as intended: comprehension checks the mechanism, prediction asks what will
  happen in a specified situation, design asks for a decision with its trade-offs.
- **Practical sections (build, break-it, …).** State what "done" means in checkable terms. A
  break-it task names the deliberate failure, what the reader should observe, and what it proves.
- **Capstone / project increment.** One or two sentences: what this lesson adds to the thing the
  course is building.
- **Flashcards.** Questions, not statements, one concept per card, covering the durable rules from
  the recap. Roughly 8–14 when that fits; never filler to reach a number, never an important
  concept dropped to stay under one. Format:

  `- **Q:** <situation-shaped question> → **A:** <one or two sentences>`

**Exercises.** Every exercise has a prompt and a reference answer. The prompt gives everything
needed to answer (values, the situation, what form the answer takes). The reference answer is what
a full-credit answer contains, written as the points that earn credit, so that grading on meaning
is possible. Every exercise must be answerable from the theory section alone (rule 1), and its
reference must agree with the theory, the recap and the flashcards.

## Who writes and who reviews

**One lead author owns a lesson; a separate agent reviews it.** Splitting a lesson's sections among
several authors is how terminology, example values and assumptions drift apart, so it is the
exception, not the default.

1. **Design (lead).** Read the source of truth and the lesson's scope. List the objectives,
   questions and practical tasks, and map each to the section that will teach it. Fix the
   prerequisites, terminology, example facts and values, interfaces, and the order of ideas.
2. **Draft (same lead).** Write the whole lesson. The outline is a planning aid, not a substitute
   for coherent prose.
3. **Review (separate agent).** Independently check the draft against the scope and the exercises:
   technical correctness, first-read clarity, missing reasoning steps, consistency, repetition,
   coverage. The reviewer returns specific findings and proposed corrections; it does not edit the
   lesson. `references/review-checklist.md` is the reviewer's brief.
4. **Revise and publish (lead).** Resolve the findings, verify calculations and code claims, align
   recap, answer key and flashcards, publish, then read the saved lesson back.

Parallel agents are most useful for bounded verification: checking a claim against a primary
source, recalculating an example, checking code, mapping exercise coverage. Give each one explicit
inputs and one bounded question.

When several lessons are written at once (a whole stage), each lesson still has one lead. What
keeps them consistent is a shared specification written first: lesson boundaries, what each lesson
may assume from the ones before it, shared definitions, example data, interfaces, and the
conclusions each must reach. After the lessons come back, the person coordinating does a real
integration pass (contradictions, repeated explanations, gaps between lessons); concatenating
drafts is not integration.

If no separate agent is available, do distinct drafting and review passes and say that the review
was not independent. Never report an independent review that did not happen. A small correction
does not need the full workflow.

## Before publishing

Run `scripts/check_lesson.py <lesson-dir>` for the mechanical part (objectives heading, numbered
predictions with answers, five self-check questions, flashcard format, headings the page would
mis-render, exercises missing a reference). Then check what a script cannot:

- Every exercise and practical requirement maps to an explanation or worked example. Find the
  actual gaps; length is not evidence of coverage.
- Every example recalculates from its stated weights, thresholds, units and denominators, and its
  values agree across tables, prose, code and answers.
- The important success, failure, partial-result and missing-evidence cases are traced through
  both the explanation and the implementation.
- Each check is described as proving exactly what it proves (calling an approval tool does not
  establish that approval was granted).
- Course conventions are distinguished from general principles, and hypotheses from findings.
- Anything spec-shaped (API fields, protocol messages, library surfaces, prices, limits, version
  behaviour) was verified against a primary source at the time of writing, and the lesson says
  what the source supports and what is the course's own choice. Never write these from memory.
- Questions, answer keys, recap and flashcards do not contradict the theory.
- After saving: the content read back is what was written, and nothing else in the lesson
  (other sections, submissions, grades, progress) changed.

## Rewriting an existing lesson

A rewrite replaces the theory and brings the flashcards in line with it. The opening problem,
questions, practical sections and capstone stay as written unless the new theory makes one of
them wrong. Exercise prompts, the reader's submissions, grades and progress are never altered by a
rewrite. If an existing graded exercise or its reference answer contains an error, flag the
specific inconsistency to the user; do not silently change the terms the reader was graded on.

Changing a course's instructions, or this skill, changes guidance for future work. It does not by
itself authorise a bulk rewrite of lessons that already exist; ask.

## Designing a stage or a course

When the plan for the part you are writing does not exist yet, write it before any lesson, in the
form the course's instructions prescribe (or, if they prescribe none, as below), and keep it with
the course (the stage's summary, or a file handed to the user).

- **Scope and budget.** What the stage delivers, in the course's setting, and the hours it has.
  Cut lessons to fit the hours; a lesson of two to four hours is the usual unit.
- **Requirements.** What the reader will have built or be able to do, stated checkably.
- **Lessons.** For each: code, title, hours, what it may assume, what it must teach, the practical
  task and its "done when", the deliberate failures, and what it must leave to a later lesson.
- **Shared facts.** Names, types, interfaces, example data and numbers that more than one lesson
  uses, stated once.
- **Exclusions.** What the stage consciously leaves out, so a lesson does not quietly bring it
  back.
- **Sources.** The primary sources checked, and what each was checked for.

Create the structure with `import_course_outline` (it upserts and never deletes), lessons as
placeholders, then fill them. A lesson moves to `ready` only when every section the template
requires is present.

## Grading

Read `references/grading.md` before grading a submission. In short: grade the meaning, not the
wording; a clarification in the same exchange is part of the answer; ask before assuming the
weaker reading of an ambiguous answer; credit what is stated or clearly entailed and name
specifically what is not.

## Ending a session

Write a handoff on the course timeline (`log_course_event`, type `handoff`): what was written,
what was reviewed and by whom, what is unverified, and what comes next. It is the first thing the
next session reads.
