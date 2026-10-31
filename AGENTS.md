# AGENTS.md — DoubleBuble

Project constitution: mandatory rules for agents working in this
repository.

## Project

- Purpose: photo/video/e-book deduplicator — exact and near-duplicate
  copies, grouping, safe removal (quarantine + dry-run + undo)
- Stack (fixed): **.NET 9 / C#** — `doublebuble` console (scan/
  roots/dedup) + ASP.NET Core + Blazor Server for web review;
  PostgreSQL catalog — DB `db_doublebuble` on `postgres-central-srv`
  (:5433, Npgsql/Dapper); ImageSharp (pHash); subprocess:
  ffmpeg/ffprobe (video) and **python sidecar** `tools/book_preview.py`
  (PyMuPDF — pdf/epub/djvu rendering/metadata, JSON on stdout)
- Project card:
  `D:\projects\hlam\vscode_agentic_experiments\ppg_projects\DoubleBuble\`
  (description, feature index `features.md`)
- Jira: http://localhost:8080/projects/DB — feature = story `DB-N`
- GitLab: http://gitlab.ppg.com:8929/main/doublebuble

## Spec-driven design (mandatory)

All work goes through specs in `specs/`:

```
specs/FR-xxx-<slug>/
├── spec.md   — what/why: description, FRs, NFRs, acceptance criteria
├── plan.md   — how: approach, affected files, dependencies
└── tasks.md  — decomposition into task-N
```

- **No code without an approved spec.md** (`Approved` status in the header).
- Phases strictly in order: spec → approve → plan → approve → tasks → implement.
- Requirements changed — fix spec.md first, then the code. Not silently.
- After the feature merges, `specs/FR-xxx-*/` stays in the repo as documentation.

## Git-flow (mandatory)

- `main` — stable, `dev` — integration (default). **Never commit
  directly to `main` or `dev`.**
- Feature branch: `features/FR-xxx-<slug>` — off `dev`; spec/plan/tasks
  are committed there first.
- Task branch: `tasks/task-N-<slug>` — off the feature branch. `N` is the
  global project task counter.
- A feature without tasks — work directly on the feature branch.
- Merges only via MR and only bottom-up:
  `tasks/*` → `features/*` → `dev` → (release) `main`.
- Merge rights: the agent merges `tasks/*` → `features/*` after green
  tests; `features/*` → `dev` and `dev` → `main` — **the user reviews
  and merges** in GitLab (or explicitly approves in chat).
- **Never squash `dev` → `main`** (and prefer merge commits on every
  MR): a squashed release gives `main` dev's tree but not its history —
  the next `dev` → `main` then loses the common ancestor and blows up
  with add/add conflicts across the whole diff.
- Commits: `<type>: <what was done>`, type = feat/fix/refactor/docs/test/chore;
  a Jira key (`DB-N`) in the commit body — GitLab auto-comments the card
  (Jira integration enabled).

## Data (critical)

- Dedup operations are irreversible for user data: **delete — only
  via quarantine** (move to a dedicated folder) or via `DeleteService`
  → **Recycle Bin** (journaled, recoverable via Explorer); silent
  `File.Delete` / permanent deletion is forbidden.
- Any file action — dry-run by default, operation journal for undo
  (delete ops journal sources but have no undo — restore via Recycle Bin).
- Test file corpora go to `_fixtures/` or are generated; real user
  collections must not be committed.

## Code

- `DoubleBuble.sln`: `src/DoubleBuble.Cli` (console), `src/DoubleBuble.Core`
  (scanner, catalog, matchers), `src/DoubleBuble.Web` (review UI),
  `tools/book_preview.py` (sidecar, invoked via Process from Core)
- Nullable reference types, `file-scoped` namespaces, records for models
- Code comments, docs (spec/plan/tasks, README, features index) and
  console output/log messages — all in English
- Style is enforced by `.editorconfig`: Allman braces (opening brace on a
  new line everywhere), braces required for every `if`/`else`/loop body,
  no single-letter/unreadable names, literals → named constants; console
  output via Spectre.Console (colored by severity)
- Config — `doublebuble.json`: scan roots, rules, thresholds —
  not in code; secrets via env only
- Sidecar contract: python script takes a file path via argv, returns
  JSON on stdout (cover_path, pages_rendered, metadata); errors —
  stderr + non-zero exit. Python path from config (default `python` in PATH)
- Verification: `dotnet build`; scanner/matcher tests on synthetic
  corpora (nunit), sidecar — `python -m py_compile` + smoke run
- User files → `_inbox/` (never delete), screenshots → `_shots/`

## Non-functional requirements (defaults)

- Incremental scanning: hash cache in PostgreSQL, re-runs don't rehash
  unchanged files
- The scanner doesn't die on corrupt/inaccessible files — the error goes
  to the catalog (`status=error`), traversal continues
- `INFO` logging, single-line console format
- Schema changes — DbUp migrations only (`db/Migrations/NNNN_*.sql`,
  embedded); roll-forward only, `db migrate` before code that needs it

## Jira

- Feature = story `DB-N`, task = subtask. The agent moves cards along
  the board with the work: spec writing starts → Selected for
  Development; first `tasks/*` branch created / code work begins →
  In Progress; feature merged to dev (by the user) → Done.
- Cards get links attached: remote link per feature/task MR + a comment
  when a change partially covers another card.
- Ask spec/plan approvals, merge confirmations, and "start next
  feature?" prompts via the interactive question tool (button options
  like Approve / Request changes / Merged / Not yet / Start FR-xxx),
  not plain-text prompts.

## Useful

- .NET SDK 9.0.308 installed (+8/7/3.1); Python — system 3.11.8
  (`python` in PATH), PyMuPDF 1.28.2 already installed — the sidecar
  assumes it via `python`. ffmpeg/ffprobe 7.1.1 in PATH.
- hermes-venv python is broken — use the system python.
