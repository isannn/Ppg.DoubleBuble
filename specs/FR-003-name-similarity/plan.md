# FR-003 plan: Name-similarity duplicate signal

Status: Approved
Spec: [spec.md](spec.md) (Approved)

## Approach

Pure analysis feature — no schema changes, no new infrastructure.
Pipeline: flat catalog fetch (ok rows only) → .NET normalization →
in-memory grouping → report. Reuses the FR-002 row shape and CLI
patterns.

## Components

- `Core/Names/NameNormalizer.cs` — `Normalize(string fileName)`:
  - `Path.GetFileNameWithoutExtension` → strip markers from stem,
    keep ext for the group key separately (ext is NOT folded into
    the base)
  - regex passes (applied until stable):
    - trailing/mid `\s*\(\d+\)` → `book (1)` → `book`
    - `\s*-\s*Copy(\s*\(\d+\))?$`, `\s*-\s*копия(\s*\(\d+\))?$`,
      `_copy$` (case-insensitive) → stripped
    - trailing `[_\-]\d+$` counters → `img_2` → `img`
  - collapse inner whitespace, trim, OrdinalIgnoreCase for the key;
    if the stem becomes empty → original stem (safety: never group
    everything under "")
- `Core/Names/Models.cs`:
  - `NameMember(Path, Name, Ext, FileType, SizeBytes, TypeMismatch,
    Sha256, ExactDup)` — `ExactDup` = shares non-null sha256 with at
    least one other member of the same group
  - `NameGroup(Base, Ext, IReadOnlyList<NameMember>)`
  - `NameReport(Groups)` (+ member count for the summary)
- `ICatalog.LoadNameRowsAsync(fileType?, minSize, ct)` →
  `List<DupRow>` — flat `status='ok'` rows, no grouping in SQL
  (name signal is computed, not stored). `FakeCatalog` — LINQ filter.
  `DupRow` already carries every needed field — reused, not cloned.
- `Core/Names/NameSimService.cs` — rows → groups:
  - key `(Normalize(name), ext.ToLowerInvariant())`
  - keep groups with 2+ members
  - set `ExactDup` inside each group (sha256 null → never equal)
  - order: member count desc, then base asc
- `Cli/Program.cs` — `["names", ..]` branch, same option surface as
  `dedup list`: `--type`, `--min-size`, `--json`; `CliResult` return;
  group tables with `=` marker on ExactDup members; summary line;
  json shape mirrors dedup (`generated_at`, `stats{groups, files}`,
  `groups[]{base, ext, count, members[]{...}}`) — README update.

## Tests (NUnit)

- Normalizer: every marker kind; `book (1) final.pdf` mid-name `(n)`;
  `report (2020).pdf` — year parens ALSO stripped by `\(\d+\)` rule
  (accepted: false-positive base `report`; documented in spec/tests);
  empty-after-strip fallback; case/whitespace.
- Grouping: base+ext key, no cross-ext groups, ExactDup marking
  (same hash → `=`, different → none, null hash → none),
  exclusions (missing/error via the catalog contract), filters,
  ordering.

## Task decomposition

- task-7-name-core — normalizer, models, `LoadNameRowsAsync`
  (ICatalog+Pg+Fake), `NameSimService`, NUnit tests
- task-8-names-cli — `names` command (text+json), README + json
  contract, live smoke on `db_doublebuble`
