# FR-003: Name-similarity duplicate signal

Status: Approved

Jira: DB-2 | Branch: `features/FR-003-name-similarity`

## Description

Messengers and browsers rename copies automatically:
`book.pdf` → `book (1).pdf` → `book (2).pdf`, `photo.jpg` →
`photo (1).jpg`, `file - Copy.ext`, `file_2.ext`. Identical bytes are
already caught by FR-002 — but near-copies (recompressed, edited,
different format container) only share the *name shape*. This feature
extracts a normalized "base name" and flags same-base groups as
duplicate candidates.

A name-similarity group is a *signal*, not a verdict: it feeds the
review UI (FR-008) and cross-checks the exact-duplicate groups —
e.g. an exact-dup group where all names share one base is safer to
act on. No deletion, pure analysis.

## Functional requirements

- FR-1: Name normalizer in Core — strips copy markers from the file
  stem (extension untouched):
  - `(n)` / ` (n)` trailing or mid suffixes: `book (1).pdf` → `book`
  - ` - Copy`, ` - Copy (2)`, `_copy`, ` - копия` variants
  - trailing `_N` / `-N` counters: `img_2.jpg` → `img`, `doc-3.docx` → `doc`
  - case-folding (OrdinalIgnoreCase), whitespace collapse
  - a bare name with no markers normalizes to itself
- FR-2: Command `doublebuble names` — catalog query: groups of 2+
  files sharing `(normalized base, ext)` under status `ok`.
  Output like `dedup list`: table per group (paths, sizes, types),
  members already known byte-identical are marked `=`.
- FR-3: Mark in the group which members are exact duplicates of each
  other (same sha256) — visually `=`, so the report reads as
  "name-similar AND byte-identical" vs "name-similar only".
- FR-4: `--type`, `--min-size`, `--json` options — same contract and
  CLI shape as `dedup list` (json documented in README).
- FR-5: Members with `status != ok` or no need (unhashed `other`)
  still participate — the signal is path/name-based, not hash-based.
  `missing`/`error` rows are excluded.
- FR-6: `dedup list` output stays unchanged — name similarity is a
  separate command/report, not merged into FR-002 groups.
- FR-7: Normalizer is pure Core logic, unit-tested separately from
  the query: `Normalize("book (1).pdf") == "book"`.

## Non-functional requirements

- NFR-1: Normalization happens in .NET after a flat catalog fetch
  (name/ext/status/sha256 only — no size grouping needed in SQL;
  row count is bounded by catalog size and fields are light).
- NFR-2: No schema changes — everything derives from existing
  `files.name` / `files.ext` / `files.status` / `files.sha256`.
- NFR-3: Report ordering: groups by member count desc, then base name.
- NFR-4: All English output; style per `.editorconfig`; Spectre
  tables like `dedup list`.
- NFR-5: `CliResult` model for the new command, same as existing.

## Acceptance criteria

- [ ] AC-1: `book.pdf`, `book (1).pdf`, `book (2).pdf` in the catalog
      → one `book` group of 3.
- [ ] AC-2: `photo.jpg` and `photo.png` do NOT group — different ext.
- [ ] AC-3: `a.pdf` + `a (1).pdf` byte-identical → shown with `=`
      marker; `a.pdf` + `a (2).pdf` different bytes → no `=`.
- [ ] AC-4: `img_2.jpg` + `img.jpg`, `doc - Copy.docx` + `doc.docx`
      grouped by their base.
- [ ] AC-5: `--json` emits parseable JSON; `--type`/`--min-size`
      filter groups.
- [ ] AC-6: No similar names → friendly message, exit 0.
- [ ] AC-7: `dotnet test` green with normalizer cases (each marker
      type, edge cases: empty stem after strip, `(n)` inside name
      not stripped mid-word).

## Out of scope

- Fuzzy matching beyond copy markers (edit-distance/Levenshtein,
  transliteration) — separate feature if needed
- Merging name-signal into dedup list scoring — later FR
- Web UI — FR-008; file actions — FR-009

## Dependencies

- FR-001 catalog fields `name`, `ext`, `status`, `sha256`, `size_bytes`
- FR-002 CLI patterns (option parsing, CliResult, table layout,
  json contract shape)
