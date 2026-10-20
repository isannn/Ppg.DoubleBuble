# FR-006 tasks: Video near-duplicate detection

Spec/plan approved.

## task-13-video-core

Branch: `tasks/task-13-video-core` ← `features/FR-006-video-near-dup`

- Migration `db/Migrations/0005_video.sql`: `duration_seconds`,
  `resolution`, `video_codec`, `vphash bigint[]`, `vphash_at` +
  pending index
- `Core/Phash/Clustering.cs` — shared union-find extracted from
  `SimilarityService` (photo path keeps behavior)
- `Core/Video/VideoProbe.cs`: ffprobe json → duration/codec/WxH/
  nb_frames/fps; ffmpeg single-call `select='eq(n,i1)+…+eq(n,i4)'`
  → 4 PNGs → `PHashService`; `-ss` fallback when nb_frames absent;
  temp dir per file, cleaned; `ToolMissingException`
- `Core/Video/Models.cs` + `VideoSimilarityService.cs`:
  `EnsurePrintsAsync` (bounded parallel) + `BuildVideoReport`
  (duration ±2%/±2s AND ≥3/4 slots ≤ threshold)
- `ICatalog` += `LoadPendingVideoPathsAsync`/`SaveVideoPrintsAsync`/
  `LoadVideoRowsAsync`; PgCatalog; FakeCatalog
- `AppConfig`: `FfmpegPath`, `FfprobePath`, `VideoHashThreshold`
- NUnit: duration edges, 3/4-slot rule, no cross-slot, union-find,
  ffprobe-JSON parse, FakeCatalog impl — no real media

## task-14-video-cli

Branch: `tasks/task-14-video-cli` ← `features/FR-006-video-near-dup`

- `similar` video stage: tool precheck → pending fill → groups;
  video tables (duration/res/codec/slot distances, flags)
- `--json` `video_groups` array; summary counts both stages
- `usage.txt` + README (video section, ffmpeg requirement)
- Live smoke on `db_doublebuble`: ffmpeg testsrc clips — original +
  re-encoded copy grouped, unrelated clip not; trimmed >2 % not
- Mark spec ACs; status update
