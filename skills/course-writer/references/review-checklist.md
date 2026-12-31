# Reviewing a lesson

This is the brief for the agent that reviews a lesson someone else wrote. The reviewer has not seen
the author's reasoning, only the draft, the lesson's scope (the stage plan or source of truth) and
the course's instructions. That independence is the point: review the text as the reader will meet
it.

The reviewer **returns findings and does not edit the lesson**. The lead author stays accountable
for the whole result and makes the changes.

## What to return

A list of findings, most serious first. Each one has:

- **Where**: the section heading, or the exercise title.
- **What is wrong**, in one or two sentences, quoting the passage when wording matters.
- **Why it matters**: wrong fact, contradiction, a step the reader cannot follow, an exercise the
  theory does not support, a claim that was not verified.
- **Proposed correction**: the replacement text, value or structure, specific enough to apply.
- **Severity**: `must-fix` (wrong, contradictory, or the reader cannot do an exercise),
  `should-fix` (unclear on first read, repetition, a missing reasoning step), `nit`.

End with a coverage table (below) and one paragraph: is the lesson publishable once the must-fix
findings are resolved?

Do not pad. A lesson with three real findings gets three findings.

## What to check

### 1. Coverage: can the exercises be done from the theory alone?

For every exercise and every practical requirement, find the passage that teaches what its
reference answer needs. Return a table:

| Exercise / requirement | Taught in | Verdict |
|---|---|---|
| title | section number | covered / partly (what is missing) / not covered |

"Hinted at" counts as not covered. Length is not evidence of coverage.

### 2. Correctness

- Recalculate every worked example from its stated inputs (weights, thresholds, units,
  denominators). Report any value that does not reproduce, and any value that differs between a
  table, the prose, the code and the answers.
- Check each technical claim you can check. For anything spec-shaped (API fields, protocol
  behaviour, library surfaces, prices, limits, versions), check the primary source if you have web
  access; otherwise list it as "unverified, needs a primary-source check" instead of guessing.
- Read the code. Is each block labelled honestly (executable, sketch, scaffolding)? Would the
  executable ones run as written? Do names and signatures match those used elsewhere in the lesson
  and in the shared specification?
- Does each check or mechanism prove what the text says it proves?
- Are invented numbers marked as illustrative, and published results cited with their scope?

### 3. First-read clarity

Read as the reader: someone with the stated prerequisites who has not memorised earlier lessons.

- Is the main point of each section stated early?
- Is there a step where the reader must reconstruct a connection the text skipped?
- Is there an "it", "this" or "the number" whose referent is unclear?
- Is a fact from an earlier lesson used without the one-sentence restatement that makes the
  example followable?
- Dramatic openings, rhetorical fragments, decorative story, unexplained metaphor, long clause
  chains: quote them.
- Is a course convention or a preference presented as a universal rule?

### 4. Consistency

- Terminology: one name per thing, the same as in the shared specification and the course's
  earlier lessons.
- Recap, self-check answers, flashcards, exercise reference answers and theory all say the same
  thing.
- Predictions and checkpoints each have an answer in `## Answers`, numbered to match.
- The lesson does not bring back something the stage plan lists as a conscious exclusion, and does
  not teach what the plan assigns to another lesson.

### 5. Economy

- Repeated definitions and explanations that can be merged.
- Material that fails the one-month test (rule 2 of the skill).
- References that are not worked references.

### 6. Shape

- Opens with `## What you will be able to do after this section` and three to five capabilities.
- Has an implementation subsection that supports the whole of the practical work.
- Closes with Recap, Self-check (five questions), Answers, Worked references.
- Flashcards are questions, one concept each, in the `- **Q:** … → **A:** …` form.
