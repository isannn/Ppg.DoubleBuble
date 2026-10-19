# FR-001: Repo bootstrap + scanner/inventory

Status: Done

Jira: DB-1 | Branch: `features/FR-001-file-scanner`

## Description

Project foundation: .NET solution, config with a scan-root registry,
and the first scanner pass — recursive traversal of user folders,
file classification (photo / video / books / other) and inventory
persistence into a PostgreSQL catalog on `postgres-central-srv`.

Without the catalog there is nothing to deduplicate — every later
feature (FR-002 exact duplicates, FR-003 names, per-type near-dup,
web review) builds on this data.

## Functional requirements

- FR-1: `DoubleBuble.sln` — `src/DoubleBuble.Cli` (console),
  `src/DoubleBuble.Core` (logic), `tests/DoubleBuble.Tests` (nunit).
  `DoubleBuble.Web` is not created in this feature.
- FR-2: Config `doublebuble.json` (+ env override): `roots: []`,
  PG connection string, parallelism degree, per-type extension lists,
  exclusions (path/dir patterns).
- FR-3: Commands `doublebuble roots list|add <path>|remove <path>` —
  maintain the root registry in the config (covers the core of
  DB-4 / FR-012).
- FR-4: Command `doublebuble scan` — recursive walk of all roots;
  an inaccessible root → warning to log/catalog, remaining roots
  still processed.
- FR-5: Extension-based classification (configurable table):
  photo (jpg/jpeg/png/gif/webp/tiff/heic/raw…), video
  (mp4/mkv/avi/mov/wmv/flv/webm…), ebook (pdf/epub/djvu/fb2/mobi/azw3…),
  everything else → `other`.
- FR-6: Content verification: types with a signature are checked via
  magic bytes (pdf=%PDF, djvu, png/jpg/gif/webp, mp4/mkv…; epub/fb2/mobi —
  where signatures are unreliable or the format is a zip/xml container —
  heuristic or skip, details in plan.md). Extension mismatch (a txt
  masquerading as .pdf) → dedicated `type_mismatch` flag in the catalog;
  the hash is still computed, the file stays in the inventory.
- FR-7: PostgreSQL catalog (`db_doublebuble` on postgres-central-srv):
  files (unique path, root, type, size, mtime, name, sha256, status,
  first_seen/last_seen, scan_id) + scan-run table (timestamps, counters,
  errors). Schema — in plan.md.
- FR-8: sha256 — streaming, for classified types (photo/video/ebook);
  `other` — unhashed by default (config flag).
- FR-9: Incremental scan: an unchanged file (path+size+mtime match the
  catalog) — sha256 is not recomputed; changed — rehash and update;
  vanished — marked `missing` (row is not deleted).
- FR-10: Resilience: a corrupt/locked/inaccessible file or folder →
  `status=error` record (or a scan-errors entry) and the walk
  continues; the scan never aborts as a whole.
- FR-11: Console summary: files total/per type, new/changed/missing/
  type_mismatch, errors, elapsed time.

## Non-functional requirements

- NFR-1: Parallel read/hash, degree from config; streaming — a file
  is never loaded into memory whole.
- NFR-2: Ctrl+C cancel — batched commits, partial progress persists;
  the next scan picks up the rest (resume-by-design via
  incrementality).
- NFR-3: `INFO` logging, format per AGENTS.md; per-file errors —
  WARN with path and reason.
- NFR-4: Re-scan of an unchanged tree — no rehashing (this is the
  incrementality check itself).
- NFR-5: .gitignore/config carry no secrets; PG password — env only.

## Acceptance criteria

- [x] AC-1: `roots add <p>` → path persisted; `roots list` prints;
      `roots remove` removes.
- [x] AC-2: `scan` on a test root → catalog rows with correct
      type/size/mtime/sha256; `book.pdf` and `book (1).pdf` — both
      recorded as ebook.
- [x] AC-3: Repeat `scan` on an unchanged tree does not recompute
      hashes (new scan_id, unchanged counter), and is noticeably faster.
- [x] AC-4: A file with changed mtime/size → new sha256 in catalog;
      a deleted file → `status=missing`.
- [x] AC-5: Inaccessible folder/file (lock/corrupt) → scan completes,
      error is recorded, summary shows an error counter.
- [x] AC-6: A renamed txt → `fake.pdf` lands in the catalog with
      `type_mismatch`, scan continues; a genuine .pdf passes the check.
- [x] AC-7: `dotnet build` is clean, nunit run on a synthetic tree
      is green.

## Out of scope

- Duplicate search/grouping (FR-002+), fuzzy names (FR-003),
  web-assets guard (FR-004)
- perceptual hash, EXIF, video frames, book metadata, sidecar —
  each in its own FR
- Web UI (FR-008), quarantine/hardlink actions (FR-009)

## Dependencies

- postgres-central-srv :5433, DB `db_doublebuble` — created by this
  feature, credentials in `selfhosted\postgres\readme.md`
- .NET SDK 9.0.308 — on the machine
