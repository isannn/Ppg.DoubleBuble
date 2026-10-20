# FR-005 tasks: Photo near-duplicate detection (pHash)

Spec/plan approved.

## task-11-phash-core

Branch: `tasks/task-11-phash-core` ← `features/FR-005-photo-phash`

- Migration `db/Migrations/0004_phash.sql`: `files.phash`,
  `phash_at`, `exif_date`, `exif_camera` + pending index
- `Core/Phash/PHashService.cs`: decode+resize+DCT+median bits →
  64-bit hash; EXIF `DateTimeOriginal`/`Model`; `Hamming()`
- `Core/Phash/Models.cs`: `PhotoRow`, `SimGroup`, `SimReport`
- `Core/Phash/SimilarityService.cs`: `EnsureHashesAsync` (bounded
  parallel fill) + `BuildReport` (union-find, groups ≥2, sort)
- `ICatalog` += `LoadPendingPhotosAsync` / `SavePhashesAsync` /
  `LoadPhotoRowsAsync`; `PgCatalog` SQL; `FakeCatalog` impl
- `AppConfig.PhotoHashThreshold` (default 10)
- NuGet `SixLabors.ImageSharp` → `DoubleBuble.Core.csproj`
- NUnit: hash determinism, resize/recompress invariance, corrupt →
  null, union-find, threshold edges, FakeCatalog e2e — all generated
  fixtures

## task-12-similar-cli

Branch: `tasks/task-12-similar-cli` ← `features/FR-005-photo-phash`

- `similar` command in `Program.cs`: schema preflight → fill
  (Spectre progress >100 pending) → group → render
- Options `--threshold N` (config override), `--min-size`, `--json`
- Group tables: max_distance header, members w/ exif date,
  `type_mismatch`/`web_asset` flags (`CliMarkup` constants only)
- Summary line: groups/files/hashed-now/failed; json contract per
  spec FR-6
- README: `similar` + json contract + threshold semantics
- Live smoke on `db_doublebuble`: fixture corpus (original + resize +
  recompress) → group; migration 0004 applied
- Mark spec ACs; status update
