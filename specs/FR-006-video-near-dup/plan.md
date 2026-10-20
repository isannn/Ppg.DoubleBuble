# FR-006 plan: Video near-duplicate detection

Status: Approved
Spec: [spec.md](spec.md) (Approved)

## Approach

A **video fingerprint** per video file = ffprobe metadata + 4 frame
pHashes at timeline slots 10/40/70/90 % (spec FR-1). One ffprobe call
yields duration/fps/frame-count AND one ffmpeg call emits the 4 frame
images via the select filter with computed frame indices —
`select='eq(n,i1)+eq(n,i2)+eq(n,i3)+eq(n,i4)' -vsync vfr` → 4 PNGs in
a temp dir, hashed by the existing `PHashService`. If `nb_frames` is
missing (common for some containers) fall back to `-ss <t> -frames:v 1`
per slot.

Similarity rule (spec FR-4): `|durA−durB| ≤ max(2%·min, 2s)` AND
≥3 of 4 slot distances ≤ threshold — slot-vs-slot only. Fingerprint
fill mirrors the photo flow: pending → bounded-parallel probe → batch
save; failures set `vphash_at` (retry on file change only).

## Data / schema

Migration `db/Migrations/0005_video.sql`:

```sql
alter table files add column duration_seconds double precision;
alter table files add column resolution text;        -- "WxH"
alter table files add column video_codec text;
alter table files add column vphash bigint[];        -- 4 slot hashes
alter table files add column vphash_at timestamptz;  -- attempt marker
create index files_video_pending on files(id)
  where file_type='video' and status='ok' and vphash is null;
```

Pending query = `vphash is null and (vphash_at is null or vphash_at
< updated_at)` — same retry semantics as FR-005.

## Components

- `Core/Video/VideoProbe.cs`
  - `ProbeAsync(path, cfg) → VideoPrint?`
  - ffprobe: `-v quiet -print_format json -show_format -show_streams`
    → duration, first video stream's width/height/codec_name,
    nb_frames + r_frame_rate
  - ffmpeg single call when frame count known:
    `-i in -vf select='eq(n,i1)+eq(n,i2)+eq(n,i3)+eq(n,i4)' -vsync vfr
    -frames:v 4 tmp/v_%d.png`; else 4× `-ss <t> -frames:v 1`
  - frames → `PHashService.Compute` (existing) → `long[4]`
  - temp dir `Path.Combine(Path.GetTempPath(), $"doublebuble-{guid}")`
    created per file, deleted in finally
  - missing ffmpeg/ffprobe → throws `ToolMissingException`; caller
    turns it into CliResult.Fail once (pre-check `Command -v`-style:
    `Process.Start` with `where`/PATH probe at command start)
- `Core/Video/Models.cs` — `VideoPrint` (path, duration, WxH, codec,
  hashes[4]), `VideoRow` (catalog row + print), `VideoGroup`
  (members, max duration spread, avg slot distance), `VideoFillResult`
- `Core/Video/VideoSimilarityService.cs`
  - `EnsurePrintsAsync(catalog, cfg, progress)` — same batch loop as
    photo fill; bounded `Parallel.ForEachAsync` (cores/2) — subprocess
    I/O bound
  - `BuildVideoReport(rows, threshold)` — pairwise predicate
    (duration delta + ≥3/4 slots) → union-find reuse: extract the
    union-find into `Core/Phash/Clustering.cs` shared by both services
    (small refactor of SimilarityService.BuildReport)
  - groups sorted count desc then wasted desc; members by mtime asc
- `ICatalog` += `LoadPendingVideoPathsAsync(batchSize)`,
  `SaveVideoPrintsAsync(prints, failedPaths)`, `LoadVideoRowsAsync
  (minSize)`; PgCatalog SQL; FakeCatalog (prints stored in a dict like
  Phashes)
- `Config/AppConfig.cs` += `FfmpegPath`, `FfprobePath` (defaults
  `"ffmpeg"`/`"ffprobe"`), `VideoHashThreshold` (default 10)
- `Cli/Program.cs` — `similar` runs photo stage then video stage;
  video groups under a `video_groups` section in table + json;
  summary line counts both; pre-check tools present → Fail if absent
- `usage.txt` / README — video stage documented

## Tests (NUnit, PG-free, no real media)

- `VideoSimTests` on synthetic `VideoRow`s: duration ±2 %/±2 s edges,
  3/4-slot rule (exactly 3 in → group; only 2 → not), slot-vs-slot
  (no cross-slot match), union-find merge, sort order
- `VideoProbeTests`: ffprobe JSON parsing unit test on a captured
  sample JSON string (no subprocess); missing-tool →
  ToolMissingException → CliResult mapping
- `FakeCatalog` video methods + e2e: two fake videos, forced
  `VideoProbe` stub? — the probe hits real ffmpeg; unit scope keeps
  probe tested via parsing; e2e fill covered by a live smoke, not
  NUnit (documented in tasks.md)

## Task decomposition

- task-13-video-core — migration 0005, `VideoProbe` (ffprobe parse +
  ffmpeg frame select), models, `VideoSimilarityService` (incl.
  Clustering refactor), catalog trio, config, unit tests
- task-14-video-cli — `similar` video stage + json `video_groups` +
  tool precheck + usage/README + live smoke on generated clips
  (ffmpeg testsrc → re-encode copy)

## Risks / notes

- `nb_frames` absent on many containers → `-ss` fallback keeps spec
  slots (10/40/70/90 % of duration)
- ffmpeg select-filter scan is O(frames) decode — heavy on long rips;
  acceptable for v1, noted in spec NFR
- Audio-track mismatch not detected (documented)
