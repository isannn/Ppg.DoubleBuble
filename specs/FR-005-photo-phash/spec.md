# FR-005: Photo near-duplicate detection (perceptual hash)

Status: Approved

Jira: DB-7 | Branch: `features/FR-005-photo-phash`

## Description

Exact dedup (FR-002) only catches byte-identical files. Real photo
collections are full of *near*-duplicates: resized exports, messenger
recompressions, cropped/edited variants. This feature adds perceptual
hashing for `photo`-typed catalog rows: a 64-bit pHash per file,
persisted in the catalog, grouped by Hamming distance — so `photo.jpg`
and its 800px recompressed copy land in one candidate group.

Near-dup groups are *candidates for review*, never auto-actionable:
they feed the future review UI (FR-008) and selection rules (FR-010).

## Functional requirements

- FR-1: Compute a 64-bit perceptual hash (DCT-based pHash: decode →
  32×32 grayscale → DCT → keep top-left 8×8 low frequencies → bits by
  median) for every catalog row with `type = 'photo'` and
  `status = 'ok'`. Undecodable files get no hash and are counted.
- FR-2: Persist hashes in a new column `files.phash bigint` via
  migration `0004_phash.sql` (+ `files.phash_at timestamptz`). Hashing
  is incremental — rows that already have `phash` are not re-decoded.
- FR-3: During the same pass, read EXIF `DateTimeOriginal` and camera
  `Model` when present into `files.exif_date timestamptz` /
  `files.exif_camera text` — used for tie-break display inside groups
  (older = likely original).
- FR-4: New command `similar` — fills missing pHashes (progress shown),
  then groups photos by pairwise Hamming distance `<= threshold`
  (default 10 of 64 bits, option `--threshold N`) using union-find so
  chains A~B, B~C collapse into one group. Only groups with ≥2 members.
- FR-5: Groups rendered like `dedup list`: a table per group
  (max Hamming inside the group shown), members with path, size,
  mtime/exif date, `type_mismatch`/`web_asset` flags; sorted by group
  size desc then wasted bytes desc. Summary: groups, files, avg
  distance.
- FR-6: `--json` output mirrors the dedup contract:
  `{ groups: [{max_distance, members:[{path,size_bytes,phash,exif_date,
  flags}]}], total_groups, total_files, threshold }`.
- FR-7: `--min-size N` filter (same semantics as `dedup list`).
- FR-8: Config: `photoHashThreshold` (default 10) in
  `doublebuble.json`; CLI `--threshold` overrides.
- FR-9: Web-asset photos stay in groups and keep their flag — the
  guard still applies to future actions.

## Non-functional requirements

- NFR-1: Hashing runs off the catalog (no rescan of roots); decode via
  `SixLabors.ImageSharp`. Parallel hashing with bounded concurrency;
  progress line for >100 files.
- NFR-2: Grouping is O(n²) pairwise on 64-bit ints — fine for ≤100k
  photos in .NET; documented limit, BK-tree optimization is out of
  scope.
- NFR-3: A broken/corrupt photo sets no phash, logs a warning, does
  not abort the pass.
- NFR-4: English output; `.editorconfig` style; `CliResult` model;
  Spectre rendering with `CliMarkup` constants for any new literals.
- NFR-5: Unit tests PG-free via `FakeCatalog`; decode tests on
  generated images (solid fills, resized, recompressed).

## Acceptance criteria

- [x] AC-1: Scan a fixture dir, run `similar` → a 1920px JPEG and its
       800px recompressed copy form one group; unrelated photos do not.
- [x] AC-2: `--threshold 0` behaves like exact visual match; high
       threshold merges more — counter shown in output respects it.
- [x] AC-3: Second `similar` run does not re-decode files (phash cache
       hit); `phash_at` populated.
- [x] AC-4: `dedup list` unchanged; `similar --json` parses and carries
       `phash`, `exif_date`, `web_asset` flags.
- [x] AC-5: A corrupt `.jpg` is skipped with a warning, pass completes.
- [x] AC-6: `dotnet test` green: hash determinism, resize-invariance,
       threshold edges, union-find grouping, corrupt-file path.

## Out of scope

- Video/book perceptual hashing — FR-006/FR-007 (same command gains
  sections later)
- Original-selection heuristics and actions — FR-009/FR-010
- BK-tree / LSH index for >100k photo sets
- dHash/aHash comparison engine — pHash is the chosen primary
- RAW formats (cr2/nef/arw) — JPEG/PNG/WebP/BMP/GIF/TIFF only

## Dependencies

- FR-001 catalog (`files` rows, `type=photo`); DbUp migration pipeline
- FR-002 report conventions (group tables, json contract, `CliResult`)
- SixLabors.ImageSharp NuGet (decode + EXIF)
