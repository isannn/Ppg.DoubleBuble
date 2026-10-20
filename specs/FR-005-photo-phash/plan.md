# FR-005 plan: Photo near-duplicate detection (pHash)

Status: Approved
Spec: [spec.md](spec.md) (Approved)

## Approach

Two phases inside one `similar` command: (1) a **fill pass** computes
pHashes for catalog photos that lack them (incremental, persisted),
(2) a **group pass** clusters hashed photos by Hamming distance via
union-find. Hashing works off the catalog — no root rescan.

pHash algorithm (standard 64-bit DCT variant): decode via ImageSharp →
resize 32×32 grayscale → 2D DCT → take top-left 8×8 coefficients
(skip DC) → 1 bit per coefficient vs median. EXIF `DateTimeOriginal` +
camera `Model` read from `Image.Metadata.ExifProfile` in the same
decode — one pass, two products.

## Data / schema

Migration `db/Migrations/0004_phash.sql`:

```sql
alter table files add column phash bigint;
alter table files add column phash_at timestamptz;
alter table files add column exif_date timestamptz;
alter table files add column exif_camera text;
create index files_phash_pending on files(id) where type='photo'
    and status='ok' and phash is null;
```

No partial-value index needed for grouping itself (we load candidates
into memory, O(n²) on 64-bit ints).

## Components

- `Core/Phash/PHashService.cs`
  - `ComputeHash(path) → (long? hash, DateTimeOffset? exifDate,
    string? camera)` — decode+resize+DCT+median bits + EXIF read;
    returns null hash on decode failure (caller logs/counts)
  - `Hamming(long a, long b)` — `PopCount(a^b)`
  - DCT: separable cosine transform on 32×32 float matrix, ~60 lines,
    no external FFT dep
- `Core/Phash/Models.cs` — `PhotoRow` (id/path/size/mtime/phash/exif/
  flags), `SimGroup` (members, MaxDistance), `SimReport`
- `Core/Phash/SimilarityService.cs`
  - `EnsureHashesAsync(catalog)` — `LoadPendingPhotosAsync` → parallel
    `ComputeHash` (bounded `Parallel.ForEachAsync`, default
    `Environment.ProcessorCount/2`) → `SavePhashesAsync` batch update;
    returns `(hashed, failed)` for the summary
  - `BuildReport(rows, threshold)` — union-find over pairwise
    Hamming ≤ threshold; groups ≥2; `MaxDistance` per group; sort
    members by exif_date??mtime asc (probable original first); groups
    by size desc then wasted desc
- `ICatalog` additions:
  - `LoadPendingPhotosAsync(limit)` — photo/ok rows with `phash is
    null` (id, path)
  - `SavePhashesAsync(IEnumerable<(id, phash, exifDate, camera)>,
    failedIds)` — batch `update files set phash=…`
  - `LoadPhotoRowsAsync(minSize)` — photo/ok rows with phash for
    grouping
  - `FakeCatalog` implements all three via in-memory list
- `Config/AppConfig.cs` — `PhotoHashThreshold` int, default 10
- `Cli/Program.cs` — `similar` command: schema preflight →
  `EnsureHashes` (Spectre progress when >100 pending) → load rows →
  `BuildReport` → render `SimGroup` tables (reuse `CliMarkup` flags;
  new literals → constants) or `--json`. Options: `--threshold N`
  (overrides config), `--min-size`, `--json`

## Tests (NUnit, PG-free)

- `PHashTests`: determinism (same file → same hash); generated images
  via ImageSharp — solid color vs gradient vs noise produce different
  hashes; resize 1920→800 keeps Hamming ≤10; JPEG recompress q50 keeps
  Hamming ≤10; corrupt bytes → null hash
- `SimilarityTests`: union-find chains merge; threshold edges
  (== threshold in, +1 out); groups <2 dropped; sort order;
  `FakeCatalog` fill+group e2e
- Generated fixtures only — `ImageSharp.Image.Save` in temp dirs, no
  binary test assets

## Task decomposition

- task-11-phash-core — migration 0004, `PHashService` (DCT+EXIF),
  `SimilarityService` (fill+union-find), catalog methods, `FakeCatalog`
  impl, `AppConfig.PhotoHashThreshold`, NUnit tests
- task-12-similar-cli — `similar` command + json + flags + threshold,
  README, live smoke: fixture corpus → real `db_doublebuble`

## Risks / notes

- ImageSharp decode is the slow part (~5-15ms/img) — bounded
  parallelism + progress; 10k photos ≈ a few minutes worst case
- O(n²) grouping at 64-bit ints ≈ 1e10/2 ops at 100k photos — too slow
  in theory; document ~10-20k practical limit, BK-tree later
- GIF: first frame only (`Image.Frames[0]` semantics via
  `Frames.CreateClone(0)` if needed)
- EXIF absent → null columns, no failure
