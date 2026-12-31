# Roadmap — agent notes

## Deploying (do NOT skip)

This app is deployed to **Railway**, which since 2026-10-02 **builds the root `Dockerfile` from the
GitHub repo `harutyun-shmavonyan/Roadmap`, branch `master`** (project `66371d0b-1c97-49f4-90b8-1f33106deb75`,
service `9271cb87-e63a-45e9-aa3c-74324561f4d3`, environment `43921fe0-f892-4f9e-97bd-bd3fd9b6e67f`).
Before that it pulled the image `h317280/roadmap-app:latest`, which needed a Docker daemon the
remote Claude sessions do not have; the switch was made so a deploy is a `git push`.

**To ship a change to `backend/` or `frontend/`: land it on `master` and push.** A push to a feature
branch does not deploy. Railway starts the build on the push (multi-stage image: `npm run build`,
`dotnet publish`), typically a few minutes; the Railway MCP `list-deployments` / `get-logs` tools
follow it, and `get-deployment-diagnosis` explains a failed one.

- **Deploy through the Railway MCP** (the user's call, 2026-10-19, replacing the 2026-10-04 rule
  that left every deploy to them). The push webhook is not reliable — on 2026-10-04 and again on
  2026-10-19 a push to `master` started no build — so after pushing, kick the build yourself:
  `connect-service-source` with `repo: harutyun-shmavonyan/Roadmap`, `branch: master` (re-attaching
  the same source builds the head of the branch immediately; it took ~3 minutes on 2026-10-19).
  `redeploy` is not it — that re-runs an old build. In an auto-mode session the permission
  classifier may refuse the Railway *reads* (`list-deployments`, `get-logs`) as "Production Deploy"
  while allowing the connect; the live checks below are the proof that works regardless.
- **Verify, do not assume.** Look at production for something the change added. `/mcp` needs a key
  (see Auth), so `tools/list` over JSON-RPC works only with an API key or the signed-in Roadmap
  connector; without either, the public surface is the proof — the hashed bundle that `index.html`
  names (grep it for a string the change added) or an anonymous endpoint such as
  `/api/auth/state` or `/.well-known/oauth-protected-resource`. On 2026-09-26 an image push looked done while production
  was still a day-old build.
- Every push to `master` rebuilds, docs included (`*.md` is outside the image via `.dockerignore`, so
  a docs-only push is a wasted but harmless build). Keep docs changes in the same push as code when
  you can.
- The build ships the **committed tree**, not the working tree: uncommitted edits never deploy.
- Rollback: the Railway MCP `redeploy` tool with a previous `deploymentId`, or revert on `master`.
- The service's variables (`AUTH_PASSWORD`, `DATABASE_URL`, `JWT_SECRET`, since 2026-11-09 the
  `BLOB_*` bucket references — see File storage — and, for Google sign-in, `GOOGLE_CLIENT_ID`,
  `GOOGLE_CLIENT_SECRET`, `GOOGLE_ALLOWED_EMAIL` — see Auth) are untouched by the source switch;
  `PORT` is injected by Railway. The app does not start without `JWT_SECRET`.
- The `build and push image` workflow (`.github/workflows/deploy-image.yml`, from the Stock Signals
  branch) still builds and pushes `h317280/roadmap-app` on GitHub's runners, but Railway no longer
  pulls that image — it is a spare artifact, not the deploy path.

## File storage — the Railway bucket (2026-11-09)

Every file the app holds — article images, experience photos, meal photos, tailored CV PDFs — lives
in the Railway bucket `embedded-tin` (S3-compatible, private), not in Postgres. Until 2026-11-09 they
were `bytea` columns, and four tables were ~270 MB of a 308 MB database on a 500 MB volume (the user's
call to move them: "store those in bucket").

- **`backend/Storage/`** owns it. `IBlobStore` (`S3BlobStore` over AWSSDK.S3, or `DisabledBlobStore`)
  is a singleton; `BlobFiles` is the only code that decides where bytes go and where they are read
  from, and every write and read site goes through it (REST uploads/downloads, the MCP image tools,
  `import_job_run`, the article HTML builder). Keys are `roadmap/articles/{articleId}/{imageId}-…`,
  `roadmap/experiences/…`, `roadmap/meals/{mealId}-…`, `roadmap/job-cvs/{postingId}-….pdf`, stored in
  full (prefix included) in `StorageKey` (`CvStorageKey` on `job_postings`) with `SizeBytes`.
- **Every write is a new object** (random suffix): a replace never overwrites bytes a reader is
  using; the old object becomes unreferenced.
- **Reads are bucket-first.** A query projects the old bytea only when the key is null
  (`Inline = StorageKey == null ? Data : null`), so a moved row never drags its old bytes out of
  Postgres. The REST URLs, the MCP tools' inputs and outputs and the frontend are unchanged — the
  tab, the skills (article-writer, job-scout, job-apply) and Finder's `attach-cvs.py` needed nothing.
- **No bucket configured → Postgres, exactly as before.** The `BLOB_*` variables on the service are
  Railway references to the bucket's own credentials: `BLOB_BUCKET=${{embedded-tin.BUCKET}}`,
  `BLOB_ENDPOINT=${{embedded-tin.ENDPOINT}}`, `BLOB_REGION=${{embedded-tin.REGION}}`,
  `BLOB_ACCESS_KEY_ID=${{embedded-tin.ACCESS_KEY_ID}}`,
  `BLOB_SECRET_ACCESS_KEY=${{embedded-tin.SECRET_ACCESS_KEY}}`. Optional: `BLOB_PREFIX` (default
  `roadmap/`), `BLOB_FORCE_PATH_STYLE` (only if the bucket's Credentials tab says path style),
  `BLOB_BACKFILL` / `BLOB_SWEEP` (default true), `BLOB_SWEEP_GRACE_MINUTES` (default 60).
- **`BlobMaintenanceService`** runs ~20 s after start and then daily: the **backfill** copies any file
  still only in Postgres into the bucket, reads it back, and records the key only if the bytes match;
  the **sweep** deletes objects no row references that are older than the grace period. Deletes in
  the database cascade (an article, an experience, a meal, a re-imported job-run day), so the sweep is
  the one mechanism that cleans up after all of them. It refuses to run when no row references
  anything while the bucket holds objects (wrong database, not an empty one).
- **The proof:** MCP `storage_status` (`deep=true` compares every bucket file with its Postgres copy
  byte for byte) / REST `GET /api/storage/status?deep=true`. `postgresOnly` > 0 means a file still
  depends on Postgres; `readyForCleanup` is true only when none does and every referenced object
  exists. `run_storage_maintenance` / `POST /api/storage/maintenance` runs a pass now.
- **The legacy columns are still there, on purpose.** The backfill leaves the old bytes in place;
  dropping `Data` / `TailoredCvPdf` (and `VACUUM FULL` on the four tables, without which Postgres
  keeps the disk space) is a separate cleanup the user starts when they decide. The cleanup also
  removes the bytea fallback in `BlobFiles` and the `Inline` projections.
- **CI:** `.github/workflows/storage-test.yml` runs `.github/storage-test/run.py` against Postgres
  and an S3 emulator (moto) on every branch push touching `backend/` — before/after the bucket, backfill, byte-exact
  reads, new writes, the sweep, and every file still served after the Postgres copies are wiped. It
  also runs `dotnet ef` (these sessions have no .NET SDK): a model change with no migration gets one
  generated and committed back to the branch, then the check must pass.

## Auth — sign-in, sessions, API keys and the MCP door (rebuilt 2026-12-22)

The user's call ("make the Roadmap app secure… SSO with Google and with 2FA… a difficulty bar for the
password… best practice for all MCPs… do all"). Everything lives in `backend/Auth/`; `SecurityService`
owns the rules so REST, the OAuth pages and `/mcp` cannot drift on who is signed in or what a
credential may do. One principal ("owner"). The proof is `.github/security-test/run.py` (124 checks;
it starts the app itself against an empty database and a stand-in for Google — never production).

**Every route needs a sign-in unless it says `AllowAnonymous`** (`FallbackPolicy` in `Program.cs`).
Until this change the default was open, and eleven groups that never asked — tasks, nodes, sprints,
sprint goals, work logs, week plans, schedule blocks, custom logs, task projects, habits, sprint
habits — answered anyone who knew a roadmap id, and the seeded roadmap's id is a constant in
`Seeding/`. Confirmed against production on 2026-12-22 (an anonymous GET returned 76 tasks). A new
endpoint group is closed without anyone remembering to close it; an unknown `/api/*` path is a 404
(401 to a stranger), not the app shell.

**Who is calling** (`Caller`, resolved by `SecurityService.AuthenticateAsync`):

| Credential | Opens | Access |
|---|---|---|
| Session cookie (`__Host-rm_session`, HttpOnly, Secure, SameSite=Lax; `rm_session` on plain http) | `/api`, the consent page | everything, incl. `/api/security/*` |
| API key `rk_…` (`Authorization: Bearer`, or `X-Api-Key` on `/mcp`) | `/api` and `/mcp` | its level, and its tool / path lists if it has any |
| OAuth access token (JWT, audience = the `/mcp` resource, 24 h) | `/mcp` only | the level granted on the consent page |
| Legacy: 30-day REST JWT, `MCP_SECRET` | `/api` resp. `/mcp` | everything, **while legacy access is on** |

- **Access levels** (`Access.cs`): `roadmap:read` ⊂ `roadmap:write` ⊂ `roadmap:admin`. On `/mcp` a tool's
  level comes from its name — `get_`/`list_`/`search_` read, `delete_` plus `issue_api_token` and
  `run_storage_maintenance` admin, the rest write; a tool that breaks the rule goes in the sets at the
  top of `Access.ToolLevel` (`get_due_flashcard_prompts` parks prompts, so it writes). On REST: GET
  reads, DELETE is admin, other methods write. The pre-2026-12 scope `roadmap` means admin, so
  connectors that were already signed in keep what they had.
- **`/api/security/*` is session-only** (policy `Session`): no key, connector or token can mint or
  widen a credential, turn two-step sign-in off, or read the audit log.
- **CSRF**: a session request that changes something must carry the app's own `Origin` (or
  `Sec-Fetch-Site: same-origin`); CORS is closed. The one cross-origin route is a one-posting CV link.

**Sign-in.** `SignIn.tsx` is the only sign-in screen; the OAuth consent page sends a signed-out browser
to it (`/?return=/oauth/authorize?…`) and gets it back.
- **Google** (`GoogleSignIn.cs`, OpenID Connect code flow with PKCE, done on the server): on when
  `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` and `GOOGLE_ALLOWED_EMAIL` are set. The ID token is
  checked in full (signature against Google's keys, issuer, audience, expiry, nonce, verified email).
  Only the allowed address gets in, and its Google account id is bound on first use — the same
  address on a different account is refused. Redirect URI: `<base>/auth/google/callback`. Roadmap
  issues its own session; a Google token is never used as a Roadmap credential or passed on.
- **Password**: an Argon2id hash in `auth_settings`, set in the Security tab. **Until one is set there,
  `AUTH_PASSWORD` is the password** (that is what keeps the owner able to sign in the day this
  deploys); once set, the variable no longer signs in. The strength bar is zxcvbn run on the server
  (`Passwords.Strength`), which is also the rule: 12+ characters and score ≥ 3. Changing it needs the
  current password or an authenticator code, and signs the other browsers out.
- **Second factor** (TOTP, RFC 6238; `Totp` in `Secrets.cs`): enrolled in the Security tab with a QR
  code, then required after either first factor. A code is never accepted twice; ten one-time
  recovery codes stand in for a lost phone. Until it is enrolled, one factor signs in — and the
  moment it is, a password alone yields no session and no token, so **a script that logs in with
  `AUTH_PASSWORD` stops working then; give it an API key first** (the tab says so).
- **Throttle**: ten wrong passwords in fifteen minutes close the password door (global, in memory);
  second-factor guesses are counted apart, so guessing passwords cannot lock the owner out of a
  Google sign-in. `/api/auth/login` had no limit at all before this.
- **Lost a factor** → `AUTH_RECOVERY` on the service, then redeploy (`Recovery.cs`): `totp` (two-step
  off), `password` (`AUTH_PASSWORD` signs in again), `google` (unbind the account), `all` (all three,
  every session ended). A value applies once (`totp:2` to repeat).
- **Forgot password** (2026-12-25, the user's ask) goes through Google; there is no email link. "Forgot password?"
  on the sign-in screen, or "Confirm with Google instead" in the Security tab → `/auth/google/start?reset=1` → the
  ordinary Google sign-in, second factor included → the Security tab with the new-password form open. The leave is
  `ResetTicket` (`SecurityService`): signed cookie, ten minutes, tied to that session and to the password it
  replaces, so it works once. The strength rule still applies and other browsers are signed out. It is shown only
  when Google sign-in is configured; without Google, `AUTH_RECOVERY=password` is the way.

**The MCP door** (`OAuthServer.cs`, `McpAccess.cs`). The OAuth 2.1 server is as before — metadata,
open registration with the redirect allowlist (claude.ai, claude.com, chatgpt.com, chat.openai.com,
platform.openai.com, loopback; more via `OAUTH_REDIRECT_HOSTS`), PKCE S256, audience-bound tokens,
refresh rotation with a two-minute grace — with three changes:
- `/oauth/authorize` is a **consent page with no password field**: it relies on the app's session
  (so Google and the second factor apply to connectors too), names the app and where the browser goes
  next, and the owner picks **Read only / Read and write / Full access**. Read-and-write is
  preselected and cannot delete. The form is bound to the session and client it was shown to.
- `tools/list` shows only what the caller's level allows, each tool marked `readOnlyHint` /
  `destructiveHint` so a client can ask before a delete; `tools/call` refuses the rest with the reason.
- The client row is the grant: removing a connector in Security → Connected apps ends its access
  token at once (not in 24 hours) and revokes any key it issued.
- **`issue_api_token`** now issues an API key: admin level needed to call it; the key is read/write
  (never delete), 1 day by default and 7 at most, listed and revocable in the Security tab.
- **API keys** (Security → API keys, `api_keys`): named, hashed, a level, an expiry, optionally limited
  to named MCP tools and `/api/…` path prefixes — the "Job scout only" preset is `import_job_run` +
  `/api/job-runs`, which is all Finder's scripts need. They replace `MCP_SECRET`, script logins and
  the old 90-day tokens.
- **Legacy access** (`AuthSettings.LegacyAccess`, on by default): old REST JWTs, `MCP_SECRET`, and
  the `token` in the password login's response. The Security tab shows when each was last used and
  has the switch; turn it off once nothing has used them. `MCP_OPEN=true` is for a local machine and
  CI and is **ignored on Railway**.
- **Audit** (`audit_events`, 180 days): sign-ins and failures, changes to the sign-in settings, keys
  and connectors, and one row per MCP tool call — who, which tool, whether it worked; never the
  arguments. Security → Activity.

**Agent-written content.** Markdown rendered into the page goes through `safeHtml` (DOMPurify) first —
lessons, notes, flashcards, experiences, signals, Markdown articles. Whole HTML documents (HTML
articles, newsletters) are shown in sandboxed frames, and "Open in new tab" uses `sandboxedTab`
(`safeHtml.ts`): the tab is a small shell of ours holding the document in a sandboxed frame, because a
bare blob: URL would run it with the app's origin and the owner's session. The shell relays an
article's reading position; that is all it accepts from the document.

**One-posting CV links.** `POST /api/job-runs/postings/{id}/cv/link` (`minutes`, 10 by default, 24 h
at most) → a URL under `/api/public/cv/…` that returns that one PDF with no credential. It exists for
job-apply's upload script, which runs inside an employer's page: the page gets a link to one file,
not a bearer token for the app.

**Also**: `JWT_SECRET` (32+ bytes) is required outside `ASPNETCORE_ENVIRONMENT=Development` — the
app refuses to start rather than run on a key that is in this repository; it signs the access tokens
and the short-lived tickets (`Signer`: Google state, the between-factors ticket, the consent form,
CV links). Response headers: HSTS, `nosniff`, `X-Frame-Options: DENY`, a short CSP (`object-src`,
`frame-ancestors` — article frames inherit it, so it cannot restrict scripts), `Referrer-Policy`.
The base URL still comes from the request (`X-Forwarded-Proto`) unless `PUBLIC_URL` is set.
Rotating `JWT_SECRET` ends every access token and legacy token at once; sessions and API keys are
rows, ended from the Security tab (or `AUTH_RECOVERY=all` for sessions).

## Jobs tab — application tracking

Each posting carries an application outcome the user sets from the card:
`ApplicationStatus` (none/applied/screening/interviewing/offer/rejected/ghosted,
free text in the column so the vocabulary can grow without a migration),
`AppliedAt`, `RespondedAt` and `ApplicationNotes`. Written via
`PATCH /api/job-runs/postings/{id}/application` — PATCH semantics, so only the
fields present in the body change and an empty string clears one.

**`import_job_run` carries these across a replace, keyed by URL.** The tool
replaces the whole day, and the Finder scout re-imports a date whenever it
re-scores; without the carry-over every "applied" the user had recorded would be
silently erased. The tool's result reports `applications_carried` so a re-import
that dropped them would be visible rather than quiet. URL is the only identity
stable between two imports of the same posting — if that ever changes, this
carry-over has to change with it.

This is the pipeline's only feedback loop. Finder can measure how many postings
it produced but not whether any of them converted, so a supply problem, a
staleness problem and a CV problem are otherwise indistinguishable.

**Three eligibility lanes since 2026-10-18** (the user's call), in the order the
import supplies them: `armenia-compatible` (doable from Armenia — worldwide, EMEA,
EOR or B2B stated), `eu-relocation` (a European role, onsite, hybrid or
remote-within-country, whose posting itself offers visa sponsorship and/or
relocation) and `eu-allowed` (remote but scoped to an EU/EEA country, EOR to
check). `Bucket` is a free-text column; the only validation is `ValidBuckets` in
`import_job_run`, so a new lane is a code change there and in the tab's `LANES`
map (`JobsPage.tsx`: pill label, hint, colour — green / accent / amber), no
migration. The import is lane-major, each lane by score, and the day header
counts the lanes so the grouping is visible while paging one card at a time.

## Weighted sprint scoring

A Weighted sprint moves points between items each day; planned points never move. Each morning
(from history up to the previous day) every committed item is **overdone**, **underdone** or **on
plan**, measured as `(done − planned so far) ÷ max(planned so far, one week of its plan)`.
Overdone items give up that fraction of their points (at most 70%, so ×0.3 is the floor) into a
bank; underdone items planned that day split it by `u × planned points today` (u = shortfall,
saturating at 70%), each at most ×(1 + 2u), so ×3 is the ceiling. On-plan items stay at ×1. Only
what underdone items can absorb is ever taken. The day is re-settled on every log, and a boost is
paid only out of penalties actually paid that day.

The rules this was designed against, all enforced in `ComputeWeightedPricingAsync`:
- Doing exactly the day's plan earns exactly the day's planned points.
- **Delaying never pays.** Any bonus for being behind that is not funded by same-day penalties
  lets "skip it, catch up later at a higher rate" beat doing it on time — the two earlier schemes
  (budget re-split by due/done, then by 1.25^sessions-behind) both had this hole.
- Coefficients stay in 0.3..3 and move continuously; equal shortfalls get equal coefficients.

Everything is recomputed from the logs on every request, so any log — on any day, from the app or
MCP — moves every *later* day's coefficients; the day view re-fetches after each of its writes.
**A day's own coefficients never move because of that day's logs** (the user's call): they come
from history up to the previous day. Today's logs only decide how much of them is paid — a boost
is paid in full once enough penalty has been paid in. An overdone item logged off its planned day
still pays its penalty into the bank, but that only funds the shares fixed that morning. The schedule response carries `itemPrices` (every committed item's coefficient, scheduled
that day or not), which "Log to any item" uses to badge and preview the weighted points. Custom
achievements are deliberately left alone: they store fixed points at the nominal rate and never
touch an item, so they bypass weighting, progress and the bank — the user chose to keep them so.

**Relax days follow the sprint, even after Start** (the user's call). The commitment is otherwise
frozen at Start Sprint, but a relax day added or removed while the sprint runs takes its sessions
out of (or back into) the commitment — Performance, the week view and the weighted pricing — just
as the day view always did. A running sprint reads `Sprint.RelaxDays` live in
`ComputeCommitmentAsync`; `ReplanStartedSprintsAsync` copies them into the frozen snapshot, so an
ended sprint keeps the relax days it actually had and a toggle on a closed sprint changes nothing.

## Schedule blocks — membership and order

A schedule block is a recurring time slot; a **queue** block works through its items in
`BlockSortOrder` (the first one still active or not started gets every session), a **pool** shares
its sessions between the items in play (`IsActiveInBlock`). `ScheduleBlockLogic` owns the writes —
assign (moves an item out of any other block, clears its own schedule, activates a NotStarted one,
puts an item new to a pool in play), remove, reorder (listed ids first, the rest keep their order;
every id must be a member) and in-play — so the tab's REST endpoints (`/api/roadmaps/{id}/blocks/…`)
and the MCP tools (`list_schedule_blocks`, `assign_to_schedule_block` with a 1-based `position`,
`reorder_schedule_block`, `remove_from_schedule_block`, `set_pool_items_in_play`) cannot drift.
Every write re-plans the running sprints, and a queue's membership and order are followed by the
commitment too (`ReseatQueues`), so reordering a queue moves which item is planned from today on.
Blocks themselves (name, days, times, mode) are still created and edited from the tab only.

## Tasks tab — projects and dependencies

A single task (`single_tasks`) can be filed under a **project** (`task_projects`: a name and a
palette colour, per roadmap, unique by name case-insensitively) and can **wait on** other tasks
(`task_dependencies`, one row per edge, both ends cascade). `TaskLogic` owns every rule and is
shared by the REST endpoints (`/api/roadmaps/{id}/tasks`, `/api/roadmaps/{id}/task-projects`) and
the MCP tools (`TaskMcpTools.cs`: `list_tasks`, `create_task`, `update_task`,
`set_task_dependencies`, `add_task_dependency`, `remove_task_dependency`, `complete_task`,
`delete_task`, `list_task_projects`, `create_task_project`, `update_task_project`,
`delete_task_project`), so the two cannot drift on what "blocked" means.

- **A project is a label, not a container.** Deleting one leaves its tasks in place, unassigned
  (FK `ON DELETE SET NULL`). Names are folded case-insensitively on write
  (`FindProjectByNameAsync`) so "launch" lands on "Launch"; the unique index on (RoadmapId, Name)
  is the backstop. MCP `create_task` / `update_task` take a project *name* as well as an id — an
  unknown name creates the project — because an assistant says "put it in Launch" and should not
  have to look the id up first.
- **Colours are palette keys** (`TaskLogic.Palette`: blue, orange, aqua, yellow, magenta, green,
  violet, red — the icon palette's eight hues), mapped to `--pj-<key>` tokens per theme in
  `styles.css`; a chip, a dot and a progress bar all read one inline `--pj`. A blank colour gets
  the least-used hue, ties in palette order, so the first eight projects all differ.
- **A dependency is "waits on", kept acyclic and inside one roadmap.** `ValidateDependenciesAsync`
  judges the graph as it would stand after the write (a replaced set as a whole, not edge by edge)
  and refuses self, another roadmap's task and any cycle — the error spells the loop out by title
  and the tab shows it verbatim. The form greys out everything downstream of the task being edited
  ("would loop"), so the refusal is rarely reached.
- **Blocked = open with an unfinished prerequisite** (`TaskLogic.IsBlocked`). A blocked task is
  marked in the tab, sorted after the ready ones in its group, and **left out of the day's task
  pick** (`/schedule/{date}/tasks`) — a dependency has to change what gets scheduled or it is
  decoration. Completing a blocked task is still allowed (the dependency is advice about order,
  not a lock): the tab asks first, and MCP `complete_task` reports `completed_ahead_of`.
- The list is ordered in memory (open first, High → Medium → Low, oldest first): the Priority
  column holds the enum's name, and ordering on it in SQL put Low before Medium — which the
  schedule pick used to do too.
- REST `PUT /tasks/{id}` replaces the fields (ProjectId null = unassigned) and takes
  `dependsOnIds` as an optional atomic replacement (null = untouched); `PUT /tasks/{id}/dependencies`
  is the sub-resource. MCP `update_task` patches: null keeps, `""` clears due date, weekdays or
  project.

## Courses — deleting one

A course is deleted from its page or its card in the Courses tab (after a confirmation that says what
goes with it), with REST `DELETE /api/courses/{course}?force=true`, or with MCP `delete_course`.
`CourseStructure.DeleteCourseAsync` soft-deletes, like stages and lessons: it sets `Course.DeletedAt`,
and every course table's query filter keys on it, so the stages, lessons, exercises, submissions,
grades, resources and timeline vanish from every read while the rows stay recoverable. Without
`force` a course with submissions is refused (the tab always sends it, having asked). The slug's
unique index is filtered to live courses (migration `CourseSlugUniqueAmongLive`), so a course can be
imported again under a deleted one's slug and starts fresh.

## Courses — writing them: the `course-writer` skill (2026-12-31)

`skills/course-writer/` holds the rules that are the same for every course (the user's ask: "take whatever
is not specific to Atlas… and create a skill"): the three content rules, the first-read explanation style,
how a theory section is built, one lead author plus a separate reviewer, the checks before publishing,
grading on meaning. They were lifted from the Atlas course's `instructions.md`, which keeps its own copy
plus the Atlas-only conventions (stage file, lesson = milestone, C#/.NET lens). **A course's
`instructions.md` wins over the skill**; the skill applies where the instructions are silent.

- `references/review-checklist.md` is the reviewer agent's brief, `references/grading.md` the grading rules,
  `references/roadmap-tools.md` the tool map, what the lesson page renders (standard Markdown, no Mermaid)
  and the on-disk lesson layout.
- `scripts/` (stdlib Python, `ROADMAP_TOKEN` from `issue_api_token` in `~/.config/roadmap/credentials.env`):
  `dump_course.py` puts a course on disk; `check_lesson.py` does the mechanical checks (objectives heading,
  predictions with answers, five self-check questions, flashcard form, `---` under text, Mermaid);
  `publish_lessons.py` sends a lesson directory through `import_course_outline` over `/mcp` and compares the
  read-back with the files. A theory section is 60–100 KB, so lessons are written as files and published
  from them, never retyped into a tool call.
- Like the other skills, the copy Claude runs is the one in the user's account; a change here has to be
  uploaded there.

## Courses — reading a lesson: the outline and the Markdown rules

A lesson page carries a **contents rail at its right edge** (`LessonOutline` in `CoursesPage.tsx`, the
user's ask, 2026-10-27): collapsed, one tick per entry with the one being read marked; open on hover
(only where hover is real), on a tap, or on keyboard focus; a title scrolls the page to its heading.
Entries are the lesson's written sections and, inside each, the **two shallowest heading levels of its
text** (chapters and subchapters; deeper ones stay out), read from the rendered DOM — so authoring a
lesson with `##` chapters and `###` subchapters is what makes it navigable. Exercise prompts are not
listed. Right side because the app's navigation rail owns the left.

`Md` renders lesson Markdown with two rules of its own, both found while building the rail:
- **`---` under a line of text is a divider, never a heading.** In Markdown it would make the line
  above a setext h2; the authoring agent uses `---` only as a divider, and its "check yourself"
  questions were being set as headings (and listed as chapters). Code fences are left alone.
- **Tables are wrapped in `.crs-table`**, which scrolls sideways, and the lesson grid's items have
  `min-width: 0`: one long code line or wide table had stretched every section to the 680px measure,
  cutting the text off on a phone.

## Notes v2 — flashcards (FSRS), a system of its own

A separate feature beside the v1 daily notes: its own tables (`flashcards`, `flashcard_prompts`,
`flashcard_reviews`), its own tab (**Notes v2**), REST (`/api/flashcards`) and MCP tools
(`create_flashcard`, `get_due_flashcard_prompts`, `record_flashcard_review`, …). **Nothing is shared
with `notes`** — no foreign key, no shared logic — so either system can be killed later without
touching the other. During the trial the skills write both: `add-daily-note` saves the v1 note *and*
the v2 card, and `interval-repeat-quiz` asks which engine to run.

The model: a **flashcard is one note** (one top-level bullet with its subpoints) in one book
(red/green). The card is the entity; its **date is a property and a filter** ("all cards of
2026-09-30"), not an identity — a day holds any number of cards and adding a note always creates a
new card. What is *scheduled* is the card's **prompts**: one question/answer pair per fact, **as many
as the subpoints need** (`MaxPromptsPerCard` is a sanity limit of 50), each with its own review
history. One grade per fact is the whole point. Scheduler `Fsrs` (FSRS-4.5, default parameters, pure
functions like `Sm2`); rules in `FlashcardLogic`, shared by REST and MCP so they cannot drift on
what "due" means. `split_flashcard` turns one card into several, moving each prompt with its
schedule and history — that is how the migrated day-cards became one card per note.

The decisions, each simulated before being adopted:
- **Writing the card is the first exposure.** A new prompt starts in the state a Good first rating
  gives (stability ≈ 4 days, due in 4 days). Intake is never limited — the user's call — and nothing
  new ever spends a slot of the cap. Asking first exposures ahead of reviews was simulated and held
  *fewer* memories, because it starved the reviews of things already learned.
- **Red and green are two separate worlds** (the user's call). The tab chooses the book first and
  every view, session, stat, dashboard and cap belongs to that book; no REST endpoint or MCP tool
  aggregates across books (`book` is required on every set-level read).
- **The cap is 25 recorded questions per day per book** (`FlashcardLogic.DailyCap`, Asia/Yerevan day;
  red and green each have their own). Reviews are never capped per prompt. At steady state each carried prompt costs
  about 7 questions a day at 0.9 retention, so the cap carries ≈ 3.6 new prompts a day; the tab
  shows that number so a growing backlog is visible rather than silent.
- **Triage inside the cap:** yesterday's lapses first, then due prompts by predicted recall,
  highest first. A prompt at 85% is cheap to reinforce and leaps to a long interval; one at 30% is
  mostly gone and costs the same to relearn next week.
- **Reviewed overflow below 50% predicted recall is parked** (`State = Parked`), not deleted, and
  pulled back in on a day with spare slots. Overflow above it simply stays due. **Never-answered
  prompts are never parked** — a backlog of first answers stays visibly due and shrinks under the cap. Parking happens only in a
  real session (`get_due_flashcard_prompts`, `POST /api/flashcards/session`); `GET …/session` is a
  read-only preview.
- **A backdated card is due when it would have been.** `backfill=true` (the default for a card dated
  before today) makes the card's own date the exposure — so a fact still recalled after months leaps
  to a long interval on its first pass, and a lost one comes back tomorrow — and its first review is
  that date + 4 days, i.e. today for anything older. (Until 2026-10-02 backfill was spread 10 a day
  from +4; the user found nothing due and asked for the whole backlog now — migration
  `FlashcardsDueFromExposure` re-dated every never-answered prompt the same way.)
- **Grades are again / hard / good / easy.** In chat the quiz skill grades; in the tab the learner
  self-grades. "O" from the user means "I know this perfectly" and is recorded as easy. Lapses come
  back tomorrow flagged `Relearning`; the eighth lapse suspends the prompt as a leech
  (`update_flashcard_prompt reset=true` after a rewrite).
- **Desired retention 0.9.** Lowering it buys almost no capacity (≈ 7.2 → 6.4 questions per carried
  prompt at 0.8), so the cap is the only knob. `TrueRetention30d` in the stats should hover near
  0.9; drifting away means the parameters want re-fitting from `flashcard_reviews`.
- Same EF caveat as `VocabStore.ApplyReview`: the review row is returned unattached and added by
  the caller, never through the navigation.

**Seeding (2026-10-02).** Migration `FlashcardsV2` *copied* every v1 note-day into a card (new ids)
and moved the 544 prompts written that day onto them; migration `FlashcardPerNote` dropped the
per-day identity (`DayNumber`, one card per book+date); then every card holding several top-level
bullets was split with `split_flashcard` into one card per note, each prompt assigned to the note
it asks about. The copies are snapshots — a later edit to a v1 note does not reach v2, by design.

The skills live in `skills/` in this repo (`interval-repeat-quiz`, `add-daily-note`); the copies
Claude actually runs are synced from the user's account, so a change here has to be uploaded there.

## Nutrition tab — meal book and food log

Two views in one tab: the **meal book** (`meals` — what is worth eating, a cookbook) and the
**food log** (`food_log` — what was actually eaten, day by day, with each day's calories, protein,
carbs and fat). REST `/api/food-log`, MCP `log_food`, `list_food_log`, `update_food_log_entry`,
`delete_food_log_entry`; `FoodLogLogic` owns the rules for both.

- **An entry is a snapshot.** Logging from the meal book (`mealId`, or "🍴 I ate this" on a meal)
  copies the name and per-serving macros as they are now; a later edit to the meal never rewrites
  history, and deleting the meal only nulls `MealId` (FK `ON DELETE SET NULL`).
- **Macros are per serving** × `Servings` (fractions fine) — the same unit a meal stores, so changing
  the portion is one field. Doubles, one decimal.
- **Unknown is not zero.** A missing macro stays null; day totals add the known figures only and
  `incompleteEntries` says how many entries had a gap, so the tab marks that day's totals as a lower
  bound and hides its calorie split (protein/carbs 4 kcal/g, fat 9) rather than misstate it.
- Days with nothing logged are not returned. Slot defaults by the Asia/Yerevan hour
  (`SlotForNow`), or to the meal's own slot when logged from the book in the tab.
- REST PUT replaces an entry; MCP `update_food_log_entry` patches (null keeps, empty note clears).
- **Day by day charts** (`FoodLog.tsx`): four small multiples — calories, protein, carbs, fat — one
  bar per day, each on its own axis (kcal and grams never share one). A range control (7/14/30/90
  days) scopes the charts and the day cards alike; unlogged days are gaps, incomplete days faded
  bars (lower bounds); hover per day column; a table view carries every value. Colours are
  `--macro-*` tokens over the validated `--k*` palette (calories teal, protein red, carbs blue, fat
  amber) — red and amber fail the dark-surface floor side by side (ΔE 13), so they never touch in
  the split bar's protein | carbs | fat order.
- **Targets** (`nutrition_targets`, migration `NutritionTargets`): maintenance calories and optional
  protein/carbs/fat grams, each set **effective from a date** (unique) and holding until the next,
  so a changed maintenance never re-judges earlier days. `FoodLogLogic.TargetOn` picks the set for
  a day; every `FoodLogDayDto` carries its `target`. REST `GET/PUT /api/food-log/targets`,
  `DELETE /targets/{date}`; MCP `set_nutrition_targets`, `get_nutrition_targets` (0 or blank = no
  target). The charts draw them as a dashed step line, and the "on track" line above each chart
  averages value − target over logged days **with complete macros** (an incomplete day undercounts
  intake and would flatter a deficit) and, for calories, turns the net into kg at 7,700 kcal/kg.
- **7-day moving average** on every chart (solid 2px line over a surface halo; target lines are
  dashed; a key above the charts names both): the trailing mean of the day and the 6 before it over
  days logged **with complete macros** (unlogged days are not zeros, incomplete ones undercount),
  drawn only where at least 3 such days fall in the window (`MA_DAYS`, `MA_MIN_DAYS`). The view
  fetches 6 days of lead-in before the range so the line is whole from the first day shown. Also in
  the tooltip and the table view.

## Professional Newsletter tab

Agent-published HTML editions of professional news, read in the app. The newsletter agent
(`ai-engineering-daily` skill) drives it over MCP in three steps:

1. `get_newsletter_cursor` — where to resume. `since` is the moment the newest edition the user
   ticked **read** stopped scanning, so consecutive editions abut exactly instead of overlapping or
   leaving a gap. No read edition yet → the newest edition's end; empty tab → 7 days. Clamped to 14
   days (`cappedToMaxWindow` says when that bit).
2. the agent's own scan/score/render.
3. `publish_newsletter` — stores the edition as one self-contained HTML document. An agent cannot
   write much more than ~135 KB into one tool call, so a larger edition goes up in parts instead:
   `start_newsletter_upload` (the same metadata, checked up front) → `append_newsletter_part` per
   part, numbered from 1 (a number sent again replaces that part, so retries are safe) →
   `finish_newsletter_upload`, which joins the parts and publishes through the same
   `NewsletterLogic.PublishAsync`. Nothing is published before the finish, which refuses while a
   part is missing and keeps the upload so the gap can be filled; the upload is deleted in the
   same save that publishes. Parts wait in `newsletter_uploads` / `newsletter_upload_parts`
   (migration `NewsletterUploads`) so a restart midway loses nothing; uploads unfinished after
   24 hours are cleared on the next start.

**One edition per calendar date** (unique index on `IssueDate`): republishing a date replaces it and
marks it unread again, because the tick is what the cursor reads and ticking a shorter edition was
never a statement about the longer one. Editions older than 14 days are pruned on every publish —
this is a rolling window, not an archive, and `NewsletterLogic` owns both rules so the REST
endpoints and the MCP tools cannot drift.

The edition is rendered in a sandboxed iframe that auto-sizes to its content (same reason as the
Articles reader: the pane scrolls, not the frame), and "Open in new tab" puts it in a sandboxed tab
(`sandboxedTab`, see Auth) so it stays behind the app's sign-in without being given the app's origin. Because the frame never scrolls, the shim in `NewsletterPage.tsx`
relays three things: the height is measured from the root's box (not `scrollHeight`, which never
drops below the frame's own height, so a filtered edition could not shrink it); an in-page link
(`href="#…"`) asks the page to scroll the pane to its target, clearing the sticky bar; and the page
posts which slice of the frame is on screen (`--nl-top`, `--nl-vh`, `data-nl-framed` on the
edition's root), to which the edition's `.modal` / `.mbox` (the Details modal, `position: fixed`,
which in a full-height frame centred on the middle of the whole document) are pinned.

**Rating stories for calibration (2026-12-20, the user's call).** Every story card carries "Your rating" buttons
on the newsletter's own bands — 90+ (`must`), 80s (`high`), 70s (`scan`), 60s (`context`), Cut — and a "Why?"
note. They are added by `RATE_SHIM` in `NewsletterPage.tsx`, not by the renderer, so every edition already
published has them; the sandboxed frame posts `__nlRate` and the page saves through REST
(`GET/PUT/DELETE /api/newsletters/ratings`, upsert by URL: band required the first time, then null keeps; note
null keeps, "" clears). Ratings live in `newsletter_ratings`, keyed by the normalised URL
(`NewsletterRatingLogic.KeyOf`, mirrored by `nlKey` in the shim), so a story keeps its rating across the editions it
appears in, and they are **never pruned** with the editions. MCP: `get_newsletter_ratings` (with a per-band
`calibration` of what the newsletter had scored the reader's picks), `rate_newsletter_story`,
`delete_newsletter_rating`. The skill calls `get_newsletter_ratings` before it scores: a rated story keeps its band
(a cut one never comes back), every other story is scored against the nearest rated ones, and each note is a rule.

**The skill's source is `skills/ai-engineering-daily/`** — like the other skills, the copy Claude
runs is synced from the user's account, so a change here has to be uploaded there. Editions come in
eight categories (agent tips & workflows, coding agents & IDEs, models & APIs, agents & MCP, RAG &
evals, local inference, data infrastructure, engineering craft) with a Top 10 overall and a
breaking-changes strip, all scored on one 0-100 scale. The page is built by the bundled
`scripts/render_edition.py`, not hand-written per run: it holds the approved design system, the
CSS-only filter chips and the per-category cap (10), and when the edition is over 100 KB it also
writes it as ≤80 KB part files for the upload above, so changing the look means changing the script.
Each story's Details panel opens with a lead, then a **digest** — the story retold in 1-3
paragraphs, or only the part worth reading, named in `focus` — then the key facts as bullets.

## Experiences tab

Things planned and things done, with photos — one list split by `Status` (`planned` | `done`),
because an experience moves from one half to the other rather than being copied. Only the title is
required: a plan is worth saving before it has a place, a date or a picture.

- **Categories are a closed list** (the user's call, 2026-10-23): Breakfast, Lunch, Dinner, Dessert, Date,
  Travel, Coworking, Misc — `ExperienceLogic.Categories`, mirrored by `EXPERIENCE_CATEGORIES` in
  `types.ts`. `ResolveCategory` folds case onto that spelling and refuses anything else, on REST and
  MCP alike; the form is a select. Text column, so a new category is a code change in both places,
  no migration. `list_experience_categories` returns them all in order with counts.
- **Tags are picked per category.** The form suggests only the tags already used by experiences in
  the selected category (none until one is picked), the filter row narrows to the selected category
  chip's tags, and `list_experience_tags` / `GET /api/experiences/tags` take an optional `category`.
  The server does not refuse a tag new to its category — a category's first entry has to start
  somewhere — the scoping is in what is offered.
- **Tags are free text, folded on write** (`ExperienceLogic.ResolveTagsAsync`): a leading
  `#` is dropped, whitespace collapsed, case-duplicates removed, and each one spelled the way it
  already is elsewhere. Up to 20 of up to 40 characters — too many is refused, never truncated.
  `text[]` with a GIN index and an `'{}'` default (the default is what let the column be added to
  a table that already had rows). `list_experience_tags` is the reuse list.
- **REST PUT replaces, MCP `update_experience` patches.** Same split as the meal book: the tab's
  form always sends every field, an assistant rarely restates what it is not changing. In the MCP
  tool a null argument keeps the stored value and an empty string clears it.
- **Photos are rows in `experience_images`**, many per experience, their bytes in the bucket (see
  File storage) and never loaded by a list query.
  The lowest `SortOrder` is the cover. They are fetched with the session and shown from
  object URLs, like meal photos.
- **`ImageLogic` is the shared image code** — type sniffing, base64/data-URI decoding, and the
  guarded server-side URL download. Meals and experiences both go through it; `MealLogic` keeps
  its old method names as forwards.

## Stock Signals tab

The market screener (repo `Screener`) publishes **every** run here after the US close — the quiet days too,
because "nothing fired" is the message and the tab shows it as one. One `SignalRun` per trading day (unique
on `RunDate`); each `Signal` is one thing the screener proposed, keyed by the screener's own `EventId`
(`2026-10-01_A_us_semiconductors_t1`), which is the identity that holds across two publishes of a day.

Three layers live on a signal, written by three hands:

1. **The rule's case** — arrives with `publish_signal_run`: a headline in numbers, the evidence table (each
   metric against its threshold), the thesis in words, the horizon, the proposal (sizes are proposals for a
   human; nothing executes), the candidates, and what would prove it wrong. Deterministic, from the screener.
2. **The triage verdict** — `set_signal_triage`, written by the `screener-alert-triage` skill after it has
   read filings and news: the verdict JSON plus a phone-readable narrative. Makes the day unread again.
3. **The reader's decision** — status `new | reviewed | acted | dismissed` and notes, from the tab
   (`PATCH /api/signals/items/{id}`) or `update_signal`.

`publish_signal_run` replaces a date the way `import_job_run` does, and **carries layers two and three across
by `EventId`**; its result reports `carried`, so a re-publish that dropped a decision is visible rather than
quiet. A re-publish with the same set of event ids keeps the day's read tick; one that changes the set makes
the day unread. Quiet days older than 120 days are pruned on publish; days that fired are never pruned — they
are the audit trail of what was proposed and why. `SignalLogic` owns every rule so the REST endpoints
(`/api/signals`) and the MCP tools cannot drift. The JSON blobs (markets, watch, evidence, candidates,
proposal detail, triage) are stored as text and parsed on the way out; their keys are the screener's
snake_case, mirrored by the tab's types. Opening a day in the tab ticks it read.

**Screen T — the weekly thematic pipeline (2026-11-08).** Screener's `src/screener/themes/` publishes one run
per **Saturday** (`is_trading_day=false`, summary starting `Themes ·`) through the same `publish_signal_run`; the
daily screens publish trading days only, so the dates never collide (if they did, the thematic routine merges).
Its signals are thesis cards (`ENTRY` / `WATCH` / `EXIT` / `TRIM` / `RE-UNDERWRITE`), `context` is a JSON object
(theme, maturity, routine vs baseline lateness), and `next_step` carries five questions plus the notes convention
the routine parses back the next Saturday: `limit 93.00`, `fill 92.80 x 120 2026-11-18`, `sold 88.10 x 60
2026-11-20` — one per line. Thematic signals are never triaged (`set_signal_triage` is not used), so the tab hides
the triage box for `T`. The tab recognises a thematic run by that summary prefix or a `T` signal (`isThematicRun`):
quiet thematic weeks get their own panel and an accent dot instead of "Not a trading day". `next_step` and
`context` are now shown for every screen ("Before you decide", "Context").

**Two subtabs (2026-11-08): Daily screens | Themes.** The Signals page splits runs by kind on the client
(`onBoard`: a `Themes ·` summary = Themes); each subtab has its own day strip, latest run and unread count, and
the choice is remembered in `localStorage['signals.board']`. The Themes subtab adds "Waiting for your decision"
(T-signals still `new` inside their 4-week window, with the expiry date) and "Entered" (acted entry cards with
the last notes lines, where fills get added) across the last eight thematic runs that had signals. No backend
change: runs keep one table and one `/api/signals` list. Evidence values longer than 24 characters (thematic
quotes) get their own full-width row, and a URL in `note` renders as a short `domain ↗` link — both for phones.

**The thematic card (`ThematicCard.tsx`, 2026-11-08).** T-signals no longer use the generic `SignalCard`: the
card leads with the ticker, a ring chip, and the **lateness verdict as a coloured chip** (Early green · Building
amber · Late red, the routine's 0–100 score), the theme with its maturity, the plan in one line ("Buy between … ·
3% of portfolio · hold up to 3 quarters"), and the four lateness inputs as plain sentences with zone dots ("Lagged
its sector fund (SMH) by 27% over 6 months — stock −45%, fund −18%"). Below, collapsible blocks: Why (thesis +
causal chain), How late is it (bars per component with the formula's tick), Evidence (quotes with actor, claim and
source link), What would prove it wrong (kill conditions with threshold/source/cadence chips), Same theme, Before
you decide (the five questions as a checklist). **The decision panel writes what the routine parses**: Enter (limit
inside the range — above `range_high` is refused — with a shares calculator from a portfolio value remembered per
device) → `acted` + `limit X`; Record a fill → `fill P x N date`; Watch → `reviewed`; Discard / Hold → `dismissed`
+ a required reason; exits record `sold P x N date`. The structured numbers come from `context.lateness` (Screener
adds it from 2026-11-08); older runs fall back to parsing the headline and evidence. A "📖 How to read a card"
glossary sits above the Themes cards and opens from each card's "?". The "T · Thematic" badge is not shown on these
cards (the subtab already says it).

**Company documents and detailed evidence (2026-11-08).** When Screener has read the candidate's own filings
(`context.filings`: exposure from the 10-K segment table, balance-sheet line, a management quote, a risk note,
links to the annual/quarterly report and results release), the card shows a "Company documents" block. Evidence
rows carry extra keys beyond `SignalEvidence` (`date`, `direction`, `magnitude`, `entity`, `confidence`,
`actor_type`, `horizon`, `kind` = fact | lateness) — stored as-is in the JSON blob — and the card shows each fact
with its date, ▲/▼, the number, what it is about, primary vs secondary source and a confidence bar; the first five,
then "Show all". Unknown attention is drawn grey ("scored neutral 50").

**Confidence and entry prices (2026-11-08).** `context.confidence` = {score 0–100, band high ≥ 80 · medium 60–79 ·
low < 60, parts[]} — Screener's transparent score of how well founded the thesis is (evidence 35, earliness 25,
exposure 20, company check 10, data quality 10), explicitly *not* a probability of profit and never used for sizing.
The card shows it as a chip next to the lateness verdict and as a "How confident?" breakdown. Entry cards open with
an "Entry prices" block from `proposal_detail`: last close and its date, the suggested limit and the highest price
allowed, each with its distance from the last close, the size and the time stop. The causal chain is drawn as a timeline when the run sends
`context.chain_steps` ([{step, detail, lag, facts:[{actor, date, magnitude, url, tier}]}], Screener prompts v3): one
numbered step per link with its source chips and the lag to the next step; a step with no facts is marked as the one
the card is betting on, and "What would break it" closes the chain in red. Older runs show the one-line chain.

**Themes redesign (2026-12-25, the user: "needs full redesign… only visuals and how the information is presented").**
This replaces the layout in the four paragraphs above; the data, the decision panel's writes and the notes convention
are unchanged. The Themes subtab opens on **Cards** (`ThemesCards` in `ThematicCard.tsx`, styles `themes.css`, `th-*`):
every thematic card of the last 300 days in one list, whichever Saturday published it, grouped Waiting for your decision
(nearest deadline first) / Entered / Watching / Past (folded). A row is ticker, theme, "Priced in N of 100" (lateness)
and confidence chips, the last close against the entry range (`RangeBar`: the range is always the middle half), and the
days left of the 4-week window. A row opens the card as **a page of its own** with Previous / Next: the plan and the two
scores stay in view, the theme's maturity is a four-step bar with the stage's meaning in a sentence, the research is in
tabs (Why · Evidence · What would prove it wrong · Scores · Other companies), then the five questions and the decision.
Nothing the routine publishes was dropped. Three things are read out of the weekly report's Markdown because they exist
nowhere else, each with a fallback when the report is written differently: the newest close per open card
(`reportCloses`, from the "Open cards" table — else the close the card was written on), the report's own line on a card
with the red-team verdict (`reportNote`), and nothing else. Runs stamp every European card EUR; `planOf` shows the
exchange's own currency by ticker suffix (`.ST` SEK…). **Weekly reports** is the second view: the old per-run page
(briefing, that run's cards opening in place, themes closed to new entries, health, technical report) with a line that
explains "proposed (W50)", "shadow-tracked" and "red team".

## Portfolio tab — stocks and ETFs (2026-12-20)

Replaces the user's "Assets" Google Sheet for stocks and ETFs (their call: "a real good product with charts and
positions, and MCP tools"). `#/portfolio`; backend in `backend/Investing/`, REST `/api/portfolio/*`
(`PortfolioEndpoints.cs`), MCP `PortfolioMcpTools.cs` (22 tools), frontend `PortfolioPage.tsx` / `PortfolioViews.tsx` /
`PortfolioCharts.tsx` / `portfolio.css`. **This repo is public: no holding, amount or date of the user's ever goes in
it** — the import ran from a scratch script against the API and was not committed.

- **The ledger is the truth.** `portfolio_transactions` (buy, sell, dividend, deposit, withdrawal, fee) is stored exactly
  as it happened; positions, lots, realised and unrealised gain, cash, the value series and every return are computed by
  `PortfolioLogic` on each read. Nothing is a stored running total, so an edited or back-dated trade just changes the answer.
- **Lots.** Every buy is a lot. A sell closes the lot it names (`LotId`, specific identification — the sheet was kept
  that way) or, with none, the oldest open ones (FIFO). `ValidateAsync` judges the ledger as it would stand after a write
  and refuses an oversell, a sale before its buy, and deleting a buy a sale needs — REST and MCP alike (`PortfolioWrites`).
- **Splits never rewrite the ledger.** A trade is stored in the share count of its own day ("as the broker confirmed it");
  reading scales it by the splits after it (`SplitFactor`), which is the share count the stored closes are in. Splits come
  from the provider (fetched in the request that creates an instrument, then a daily market-wide check) or by hand
  (`add_instrument_split`). `InstrumentSplit.PricesAdjusted` says whether the closes stored before the split are already on
  the new count: true for anything fetched after it (the provider adjusts at query time), otherwise
  `ApplyDueSplitsAsync` rescales them once, on the split's day. Getting that flag wrong doubles or halves a chart.
- **Two kinds of portfolio** (`TracksCash`). With deposits and withdrawals recorded there is a cash balance and the money
  from outside is the deposits; a negative balance is shown as a warning ("a deposit is missing"), never hidden. With trades
  only, each buy is money in and each sale money out. Returns are computed the same way on both: **time-weighted** (the
  `Twr` index — flows do not move it, so it is the one compared with the benchmark) and **money-weighted** (`Xirr`, null
  under 90 days of history or while a position has no price).
- **Benchmark** is an instrument's symbol (default VOO), compared as a price return — dividends are in neither side
  unless recorded. Where the benchmark's stored prices begin later than the range, the tab says so and compares over the
  days both exist.
- **"Since the sale"** on every closed lot: the price now against the price sold at, on the same shares. This is the
  sheet's "was selling OK" tab, computed for every sale instead of kept by hand.
- **Watchlist** (`watchlist_items`): a ticker with a reason, a priority and a target, or an idea in words with no ticker.
  Shared by all portfolios.

**Prices — documented sources only, and nothing depends on them answering** (Screener's data policy, applied here; the
user asked to avoid Yahoo, and no Yahoo endpoint is used). `MarketData.cs`:
- **Polygon.io**, free plan, `POLYGON_API_KEY`: end-of-day closes for every US stock and ETF in one request per date
  (grouped daily), two years of split-adjusted history per symbol, splits, the ticker directory (search, name, stock/ETF,
  exchange, SIC industry, listing date). **Five requests a minute**: `RateGate` holds background work to four so a search or
  Refresh never waits behind a backfill. The key rides in a header, never a URL. **No intraday on this plan.**
- **ECB** reference rates (public XML, read as a stream — the runtime heap is capped at 128 MB): fetched only once a second
  currency is in use; a trade converts at the fix of its own day.
- **Finnhub**, optional, `FINNHUB_API_KEY`: the price during the session (the user, 2026-12-20: "I want to see the
  current day as well"). **Enough on its own**: each refresh also writes the quote as that day's row in
  `instrument_prices` (it is the close once the session ends; an official Polygon close for the day overwrites it), a new
  ticker is accepted when a quote comes back for it (no directory, so its name stays the ticker until edited), and the
  tab re-reads once a minute while on screen. What Finnhub alone lacks: history before the key was added, automatic
  splits, name search. Quotes are asked for at most once a minute in the session and once after the close, not all
  night. The code path was tested only against a local stand-in (`FINNHUB_BASE_URL`), never the real API — check
  `get_market_data_status` after the first live refresh. `summary.live` is true only while the US session is open.
  Yahoo was looked at again the same day and left out: its endpoints answered 429 to a client that names itself, and
  getting through means posing as a browser.
- **The price sheet**, optional, `PRICE_SHEET_CSV_URL` (the user's idea, 2026-12-22: "create a Google Sheet with the
  GoogleFinance function, keep there the stocks we need, and read it from there"). A Google Sheet of the user's own
  ("Roadmap prices"): one row per ticker, `GOOGLEFINANCE` formulas for price, previous close, currency, trade time and
  name, **nothing else in it** — no quantities, no amounts — shared "anyone with the link can view" and fetched as CSV
  (`…/spreadsheets/d/{id}/export?format=csv&gid=0`) by `PriceSheetClient`. One request prices everything Google covers:
  US tickers in real time, XETRA fifteen minutes behind, so a non-US holding no longer needs a hand-entered price (a
  manual instrument the sheet lists becomes provider-priced). Read at most every 45 seconds; each changed price is also
  written as that day's row in `instrument_prices`, as with Finnhub, and Finnhub is not asked when the sheet is set.
  Columns are found by header. Trade time is in the exchange's own clock, which is why its date is the trading day.
  **The server cannot write to the sheet**: a ticker it does not list is `missingFromPriceSheet` in the status, a
  warning in the tab with a link to the sheet, and a `priceSheet` note on `add_portfolio_transaction` — an assistant
  with the Google Sheets connector adds the row (ticker in A and B, B in Google's form such as `ETR:RHM`, formulas
  copied from the row above). `GOOGLEFINANCE` history cannot be read this way (Google blocks it outside the Sheets UI).
- **Manual**: an instrument no provider covers (anything outside the US) has `PriceSource = manual` and keeps the price
  it was given (`set_instrument_price`, or "Set price" on the position). `import_price_history` loads closes for it, or
  for the years before the free plan's two.
- Every close is stored (`instrument_prices`), so the tab renders from Postgres with every provider down.
  `MarketDataService` (a `BackgroundService`) backfills new instruments, fetches each day's closes after the US close,
  applies splits, updates FX; it wakes on a kick or every five minutes. `MARKET_DATA_BACKGROUND=false` turns it off.
  `get_market_data_status` / `GET /api/portfolio/status` says what is configured, stored, pending and failing.
- **Days before stored prices begin** are drawn between the user's own trade prices (`PriceSeries`), flagged `estimated`
  when more than 5% of that day's value is such a guess, and shown dashed with a sentence under the chart.
- Three things found while building it, each of which silently corrupts data if undone: Polygon's daily bars are stamped
  02:00, 04:00 or 05:00 UTC, so the bar's day is its **UTC date** (`BarDate`; subtracting New York's offset moved some a
  day back); **tickers are reused** — a provider's history for a symbol runs through whatever held it before, so closes
  before `Instrument.ListedOn` are dropped; and the US close is found without the tz database (`UsMarketClock`), since the
  runtime image has none.

**The tab.** A hero value, a row of figures, then Overview (value vs money put in, or return vs benchmark; range chips;
a table twin; allocation as ranked bars; biggest moves; by year), Positions (sortable; a row opens the price chart with
the user's buys and sells on it, the average cost, and the lots), Closed, Transactions ("With a note" finds every row the
import had to assume something about) and Watchlist. Charts are SVG, no library, to the dataviz method the palette comes
from: one y-axis (money and percent are two modes), a crosshair with one tooltip for every series, ←/→ on the keyboard,
gains never by colour alone (sign and arrow always). `--pf-s1` / `--pf-s2` are the validated blue/orange pair.

## Phones — one scroller per tab (2026-11-13)

Below 768px each tab scrolls as one page between the top of the screen and the bottom bar; its
header, stats and filters scroll away with the content (the user: "not mobile friendly, sometimes it
doesn't scroll well"). Measured before: inner panes of 289–552px of a 664px screen under pinned
headers, and two side-by-side panes on Notes / Notes v2.

- **`m-shell` / `m-flow`** (`styles.css`, mobile block): `m-shell` on the tab's root makes it the
  scroller; `m-flow` on every box between it and the content that scrolls on a desktop makes that box
  flow instead. They are inert on a desktop, which keeps its pinned headers. A new tab with its own
  inner scroller needs both, or its list is a slot again on a phone.
- **The document never scrolls** (`html, body` overflow hidden, overscroll none, on phones too). It
  used to be `overflow: auto` on phones, and a few pixels of slack let a swipe move the document
  instead of the tab.
- **List beside detail → list, then detail** (`usePhoneDetail` in `usePhone.ts`): Notes and Notes v2
  show the list, open the item on its own screen with a back link, and restore the list's scroll.
- Not converted, because they are already one scroller or keep their own: Articles (the reader's
  scroll position is saved), Courses (the lesson rail spies on its scroller), Newsletter,
  Experiences, and the Schedule time grid (a calendar; its habits row is one swipeable line).

## Sprint experiences schedule (2026-11-16)

A sprint cannot be started until every Monday–Sunday week of it (clipped to the sprint window) has
**at least 2 experiences** dated in it — the user's call. A clipped week owes ceil(2 × days ÷ 7), so a
1–3 day stub owes 1. An experience counts in the week of its `StartDate`; `done` = had, `planned` =
scheduled. Nothing is stored: `SprintExperiences` (`backend/SprintExperiences.cs`) reads the
Experiences tab live, and REST Start, MCP `start_sprint` (refusal lists the short weeks), Performance
(`experiences` on the summary), MCP `get_sprint_performance`, the week view (`experiences` on
`WeekPlanDto`) and `GET /sprints/{id}/experiences` all go through it. The sprint modal shows each
draft sprint's weeks with the experiences dated in each, disables ▶ Start until they are met, and its
"+ Add" opens **the whole Experiences tab** over the sprint modal (`ExperiencesPage` with its
`schedule` prop — `ExperienceScheduleMode`: the week's from/to, `onChanged`, `onClose`): the same cards,
filters, detail view and form, filtered to Planned by default, plus a banner naming the week,
"+ New experience" with the week filled in (`initialPeriod`), and "📅 Add to this week" on each card offered
and its detail view. Every save, flip or delete calls `onChanged`, so the sprint modal's counts follow.

**Schedule mode offers only what still needs a week** (2026-12-31, the user's call: "if something is scheduled
already don't suggest it in the scheduling list"). A planned experience that already has a week — this one, or
any week that is not over yet (`isScheduled` in `ExperiencesPage.tsx`: dated, and `max(end date, the Sunday of
its start date's week) ≥ today`) — is left out of the cards. This week's own are **chips in the banner**
(`.xp-week-chip`: the title opens the detail view, × takes a planned one back out, undated; a done one has a ✓
and no ×). A plan whose week passed without it being done is not scheduled any more, so it is offered again,
as "Move to this week". Done experiences are untouched by this (the All / Done filters still list them), and
the ordinary Experiences tab lists everything as before.

**An experience belongs to a week, not to a day of it** (2026-12-31, the user's call: "attached to the week not
to specific days… every day to show all experiences"; it replaces the From–To period picker of 2026-12-25).
- **The week is the one the start date falls in** — the rule `SprintExperiences` always counted by, so the
  backend did not change. No new column: scheduling writes the week as the period (start = the week's first
  day, clipped to the sprint; end = its last; a one-day stub has no end), in one click through the ordinary PUT
  (`setWeek` in `ExperiencesPage.tsx`). There is no day to pick anywhere in schedule mode.
- **Every day page of the week shows all of the week's experiences** (`DayExperiences`): start date inside the
  day's Monday–Sunday week, whatever day it carries — so the rows dated to one day or two before this change
  needed no conversion — plus a period that began in an earlier week on the days it still covers (a trip). A done
  one stays, ticked, on all seven days. The card says "This week", or the period when it reaches outside the week.
- **Missed = the week is over** (`ExperienceList`), not the day: `max(end date, the week's last day) < today`.
  Week lists (Performance, the week view, the draft card) show no day beside an experience inside its week,
  only a period that runs past it. The Network schedule follows the same rules since the same day (see
  Sprint network schedule) and shares these lists.
- It still counts, and earns its points, on its **start date** — for a week-scheduled one that is the week's
  first day, whichever day it was ticked on. Moving the points to the day of the tick needs a done date stored
  (there is none); not done, the user has not asked.
- MCP: `create_experience` / `update_experience` say to schedule a plan by giving it the week as its period. A week's listed
experience opens `ExperienceForm` to edit. Both are portals over the sprint modal (`SprintExperiences.tsx`). Already-started sprints are not affected by the rule.

**A done experience earns 5 points** (`SprintExperiences.PointsPerDone`, mirrored by `POINTS_PER_DONE`
in `SprintExperiences.tsx`) on its start date — earned only, never planned, in the "other" bucket with
tasks and custom logs, so it moves Performance's earned total, daily points and overall progress. The
schedule DTOs carry `earnedPoints`. Like completed tasks, it is not added to the day view's Earned
figure.

**Day page (2026-12-25, the user's ask; by week since 2026-12-31):** `DayExperiences` shows a row of cards above
the day's tasks for every experience of the day's week (see above) — tick for done, click the title for the form;
no sprint needed.
Icons for these surfaces (a tile per category, section tiles, status marks) are in `ExperienceIcons.tsx`; a new
category needs a glyph there, or it falls back to Misc's.

## Sprints window — layout (2026-11-16 redesign)

`SprintModal.tsx` (opened from the day view and Performance): **Active** sprint as a card (badge, dates,
"Day N of M · K days left", a day-progress bar, the experiences tally), **Drafts** as cards with a "Ready
to start?" checklist (today one check: experiences — `SprintExperiencesChecklist` with `hideHeader`) and a
full-width ▶ Start that stays visible and says why it is locked, and **History** (ended sprints) folded
into one quiet row each. "+ New sprint" opens the form on demand, pre-filled to start the day after the
last sprint and run two weeks. Edit / Close / Delete live in a ⋯ menu; Close and Delete confirm in a bar
inside the card that names the sprint. Escape closes the window unless an experience modal is open.
Styles are the `sp-*` block in `styles.css`. A new start condition belongs in the draft card's checklist.
**On phones** (< 768px) the Sprints window and the Experiences tab opened from it are full-screen sheets
(safe areas respected, sticky Sprints header, 44px close/⋯ targets, dates and "days left" on separate
lines); in schedule mode the Experiences cards drop their cover image so "Add to this week" stays in
reach. Inline badge icons (`NavIcons.tsx`: `ScalesIcon` for Weighted scoring, `CalendarIcon` for Schedule, `BookIcon` / `PlateIcon` for the Nutrition views) are app-icon tiles — gradient + gloss in `currentColor` (or `tone`), glyph knocked out in `ink` (white; on a filled button pass the button colour as `ink` and `tone="#fff"`). No emoji for these.

## Sprint network schedule (2026-11-16)

The second start condition (the user's call): **a new person to meet each week** of the sprint. The people
are the tasks of the roadmap's **Network** task project (matched by name, any case —
`SprintNetwork.ProjectName`); one task = one person, its **DueDate is the meeting** (it counts in that
Monday–Sunday week), completing the task = met. A clipped week owes ceil(1 × days ÷ 7) = 1. No points of
its own — the task's own points apply. `SprintNetwork` (`backend/SprintNetwork.cs`) reuses the experiences
DTOs (`SprintExperienceScheduleDto` / `WeekDto` / `RefDto`, Category null) and owns
`StartChecksAsync`, the **one place every Start Sprint check runs** (REST start and MCP `start_sprint`
both call it; refusals are joined). Surfaces: `GET /sprints/{id}/network`, `network` on the Performance
summary and on `WeekPlanDto`, MCP `get_sprint_performance`. Frontend `SprintNetwork.tsx`: the draft
card's second check + week list; "+ Add" opens the **Network picker** (`.nw-*` styles; full-screen on
phones) — your Network list (search; "Show met"), "Meet this week" on a person, and "Someone new"
adds a task (creating the Network project on first use). Sections reuse `SprintExperiencesSection` /
`WeekExperiencesSection` with `kind="network"` (title Network, "met").

**A person belongs to a week, not to a day of it** (2026-12-31, the user's call: "let's do the same for Network" —
the experiences rules of that day, applied here; it replaces the picker's day field and the per-day reschedule).
- **The week is the one the due date falls in** — what `SprintNetwork.ComputeAsync` always counted by, so the
  count did not change. Scheduling (`setMeeting`: one task PUT) sets **DueDate = the week's last day** (clipped to
  the sprint) and pulls StartDate back to its first day when it would start later; unscheduling clears the due
  date. Existing people dated to a particular day were left as they are: the day is simply read as its week.
- **Every day page of the week shows the week's people**: the day's task pick
  (`GET /schedule/{date}/tasks`) adds every Network task whose due date is in the day's Monday–Sunday week,
  **outside the 3-hour cap** and whatever its priority or start date (with 7 hours of open High tasks a Medium
  person never made the pick, so they were never on a day page). A met one stays, ticked, on all seven days; a
  3-day delay still hides one. In that response a Network task is **overdue only once its week is over**.
  This part was written without a compiler (these sessions have no .NET SDK); the Railway build was its
  compile check.
- **The picker offers only people who still need a week** (`isScheduled`: not met, due, and the Sunday of the
  due date's week ≥ today → left out; the banner counts those in other weeks). This week's own are chips in the
  banner (`.xp-week-chip`, × unschedules; a met one has ✓). Someone whose week passed without the meeting is
  offered again as "Move to this week" ("Was planned for <week> — not met").
- **Missed = the week is over**, and the week lists show no day beside a person (`ExperienceList`, shared).
- **Rescheduling** (2026-12-01, by week since 2026-12-31): each upcoming person in the draft card's week list has
  a Reschedule button (`RescheduleDialog`): every week of the sprint as a chip, another week by picking any day in
  it, or Unschedule; it warns when the move leaves a week with nobody.

## Sprint habits to track (2026-11-17)

The third start condition (the user's call): **at least `SprintNetwork.MinHabits` (1) habit linked to
the sprint**, paused ones not counted. Checked in `SprintNetwork.StartChecksAsync` with the other two
(REST start, MCP `start_sprint` — its refusal carries `habits_tracked`). In the Sprints window the draft
card's third check lists the habit library as toggle chips (`SprintHabits.tsx`, `.hb-*` styles; ✓ =
tracked, click to add/remove via the existing sprint-habit endpoints) plus "New habit… → Add & track".
Daily checks, streaks and ±2 pts are unchanged (day view, Habits tab, Performance).

## Morning Read (2026-11-17)

A separate general-reading tab at `#/reading`; the AI Engineering Newsletter remains unchanged.
`backend/Reading/ReadingService.cs` owns shared REST/MCP validation and persistence. REST is
`/api/reading/*` (sign-in required); MCP is registered automatically through assembly scanning.
`get_reading_contract` documents the agent JSON shapes; `get_reading_context` returns the news
checkpoint, settings, weekly topic balance, feedback and evaluation history. The portable workflow
is `skills/morning-read/SKILL.md`, including provider model tiers and scoring anchors.

Evaluations are immutable by evaluationKey (exact retries return the same ID). New assessments use
new keys. Nine dimensions allow null when unassessable; original/briefing evidence gates cannot
pass unknown scores. Original recommendations require full access. The app does not verify the
agent's claim of having read full text: source retrieval and honest assessment are runner duties.
Generated summaries/syntheses are plain text, escaped by React, with explicit provenance labels.
Images use verified external HTTP(S) URLs and credits; no server-side URL fetching is added.

**Layout = the AI Engineering newsletter's (2026-11-17, the user's call: "exact same style as the professional newsletter with categories").** `ReadingPage.tsx` renders the edition in React with the newsletter's design system (`reading.css` copies the tokens and components of `render_edition.py`, prefixed `mrn-`; change the two together): header, category filter chips (no overall ranking and no Exploration list — the user's calls, same day; exploration items stay in their subject's category and carry a violet compass mark, `ExploreIcon`, beside the title and in their pill), one section per category ordered by score, cards with a 0–100 badge, `whyRead` as the summary, `learningGain` as "What you'll learn", and a Details modal holding the labelled AI summary, caveats, the nine dimensions, sources and the reader's feedback. React rather than an iframe so the feedback controls stay live. **AI-written cards (summary/synthesis) carry the AI sparkle mark** (`AiIcon`, teal `--ai-*` tokens) beside the title and in their pill, and have no article link or URL line — they are not one article, and may rest on several sources or none shown; sources live only in Details. Original articles keep the title link and URL. Two optional `EvaluationInput` fields carry it, stored in the JSON payload (no migration): `category` (`ReadingService.Categories`: world, economy, climate, tech, science, health, society, ideas — mirrored by `CATEGORIES` in the page) and `score` (the editor's 0–100 judgment, never the dimensions' average); both are required unless the decision is discard. `other` is **Uncategorized** (the user's call, 2026-11-17): cool pieces that fit none of the eight — curiosities, travel and places; items saved before categories existed show there too, with a "–" badge. Contract/rubric version 2.

**"Since you last read" recap (2026-11-18, the user's call).** Every edition can carry `recap` (`EditionInput.Recap`, a list of `RecapItem`: category, kind `event|discovery`, headline, one-or-two-sentence summary, up to 6 sources, optional date, importance 1–3), stored in the edition's JSON payload (no migration), validated in `ReadingService.ValidateRecap` (≤ 80 items) and returned by `get_reading_edition` / `GET /editions/{id}`; `recapCount` is on the summary. It covers the edition's window (since the last read edition, ≤ 14 days) across all categories, leaving out stories that have a card. `ReadingPage.tsx` renders it at the top (`Recap`: AI mark, grouped by category, majors first with a warn border, Event/Discovery pills, source domains), collapsible, and the category chips count and filter it too.

**Baseline sources (2026-11-17).** `skills/morning-read/sources.json` is the reader's verified source list (≈ 80 outlets and people by category, plus creative, curiosity and travel sources; each with feed, access `free|partial|metered`, how to read it `page|feed|listing`, and filters), researched and tested from a cloud container. `skills/morning-read/scripts/harvest_feeds.py --since <context.since>` fetches every feed for the window and reports empty/failed/no-feed sources; the skill scans it first, then adds open search. Paywalls are per article (free pieces of partly paywalled sources are used, cut-off ones skipped). The list is data: re-test a source before adding it, and record blocked or closed ones under `unusable`.

One edition per Yerevan date; changed replacements need expectedRevision and clear the read flag,
exact retries do not. Mark-read checks revision to reject stale UI clicks. Only read editions
advance the checkpoint; unacknowledged editions do not skip coverage. The news window caps at 14
days explicitly; evergreen exploration is not date-limited. No automatic pruning of evaluations,
feedback or editions. Feedback is keyed by canonical source URL and survives re-evaluation.
Weekly metrics are based on current editions, not discarded candidates. Preferences default to
30 minutes/day and 25% exploration, with a protected minimum of 20%.

Agent scheduling is external: these endpoints store/read/publish, not crawl or invoke paid models.
No model credentials or automatic daily execution are introduced. Run `.github/reading-test/run.py`
against an isolated local app (`AUTH_PASSWORD=reading-test`, `MCP_OPEN=true`, port 5056) for REST/MCP
checks. Never use that fixture-writing test against production.
