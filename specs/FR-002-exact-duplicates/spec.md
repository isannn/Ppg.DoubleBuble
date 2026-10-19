# FR-002: Exact duplicate detection

Status: Approved

Jira: DB-6 | Branch: `features/FR-002-exact-duplicates`

## Description

The catalog is already populated with `size_bytes` + `sha256` per file
(FR-001). This feature turns that into actionable output: grouping of
byte-identical files and a report the user can review before any
cleanup decision.

Exact duplicate = identical `size_bytes` and identical `sha256`.
Groups contain 2+ files. Files without a hash (`other` type, hashing
disabled in config) or with `status != ok` (`missing`, `error`) do not
participate in grouping.

No file actions — review only. Deletion/quarantine is FR-009.

## Functional requirements

- FR-1: Command `doublebuble dedup list` — queries the catalog,
  groups by `(size_bytes, sha256)`, keeps only groups with 2+ files.
- FR-2: Output: for each group — index, file size, count, full paths
  of members. Groups ordered by wasted space descending
  (`size * (count - 1)`).
- FR-3: Summary after the list: number of groups, number of duplicate
  files, total wasted bytes (human-readable, e.g. `1.2 GB`).
- FR-4: Option `--type photo|video|ebook|other` — filter groups to a
  single file type.
- FR-5: Option `--min-size <bytes>` — skip groups smaller than the
  threshold (useful to hide tiny files like thumbs).
- FR-6: Option `--json` — machine-readable output (groups, members,
  stats) instead of the console table — groundwork for the future
  web UI (FR-008).
- FR-7: Only rows with `status = ok` and non-null `sha256` are
  considered — `missing`/`error` rows are excluded. `type_mismatch`
  is a flag, not a status: a renamed-but-identical file still joins
  its group and is marked accordingly in the output.
- FR-8: Empty result → friendly message ("no exact duplicates found"),
  exit code 0.
- FR-9: `dedup list` never touches the filesystem — pure read from
  the catalog. If the catalog is empty → hint to run `scan` first.

## Non-functional requirements

- NFR-1: Grouping is done in PostgreSQL (GROUP BY), not in memory —
  catalog may grow to hundreds of thousands of files.
- NFR-2: `dedup list` on a 100k-row catalog completes in seconds —
  index on `(size_bytes, sha256)` if the query plan requires it
  (decision in plan.md; likely a new migration `0002_*`).
- NFR-3: Wasted-space computation is exact (Int64), formatted
  human-readable in console output.
- NFR-4: `--json` output is stable and documented in README — future
  consumers (web UI, scripts) depend on its shape.
- NFR-5: All output English; style per `.editorconfig`; console via
  Spectre.Console.

## Acceptance criteria

- [ ] AC-1: catalog with `book.pdf` + `book (1).pdf` (same bytes) →
      `dedup list` shows one group of 2 files with both paths.
- [ ] AC-2: files identical in size but different bytes → not grouped.
- [ ] AC-3: summary line reports correct groups/files/wasted totals.
- [ ] AC-4: `--type ebook` returns only ebook groups; `--min-size`
      hides smaller groups.
- [ ] AC-5: `--json` emits valid JSON parseable by `jq`/Python.
- [ ] AC-6: catalog without duplicates → friendly message, exit 0.
- [ ] AC-7: `missing`/`error` rows never appear in groups.
- [ ] AC-8: `dotnet test` green, including new NUnit cases for the
      grouping logic.

## Out of scope

- File actions (quarantine/delete/hardlink) — FR-009
- Web review UI — FR-008
- Near-duplicates (perceptual hash, filename fuzzy, video frames,
  book content) — FR-003..FR-007
- `type_mismatch`-only reports (may become a separate flag later)

## Dependencies

- FR-001 catalog: `files.size_bytes`, `files.sha256`, `files.status`
- PostgreSQL `db_doublebuble` on postgres-central-srv :5433
- DbUp migration pipeline from FR-001 (for the index, if needed)
