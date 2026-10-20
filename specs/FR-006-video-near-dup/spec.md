# FR-006: Video near-duplicate detection

Status: Approved

Jira: DB-8 | Branch: `features/FR-006-video-near-dup`

## Description

Same-movie collections accumulate near-dupes: re-encodes at different
resolutions/bitrates, format conversions, re-uploads with watermarks,
truncated rips. Exact dedup (FR-002) misses all of them. This feature
adds a video fingerprint: container metadata (duration, resolution,
codec) via `ffprobe` + perceptual hashes of a fixed timeline frame
grid via `ffmpeg` → near-dup groups in the `similar` report surface
(video section).

Groups remain review candidates only — no actions (FR-009/FR-010).

## Functional requirements

- FR-1: For every `file_type='video'`, `status='ok'` catalog row,
  collect a **video fingerprint**:
  - `duration_seconds`, `width`, `height`, `codec` via `ffprobe -v
    quiet -print_format json -show_format -show_streams`
  - **frame pHashes**: N=4 frames sampled at 10/40/70/90 % of
    duration, extracted by ffmpeg to a temp image, hashed with the
    FR-005 DCT-pHash engine
- FR-2: Fingerprint persists (migration `0005_video.sql`):
  `files.duration_seconds double`, `files.resolution text` (`WxH`),
  `files.video_codec text`, `files.vphash bigint[]` (N hashes),
  `files.vphash_at timestamptz` (attempt marker, same semantics as
  `phash_at`: retry only after file change).
- FR-3: `similar` gains a video stage after the photo stage:
  incremental fill of pending videos (same `phash_at < updated_at`
  retry rule), then video groups.
- FR-4: Two videos are similar when **both** hold:
  - duration within 2 % (±2 s minimum slack), AND
  - ≥3 of 4 frame hashes within `videoHashThreshold` (default 10,
    config `videoHashThreshold`) pairwise at matching timeline slots
    (slot i vs slot i only — no sliding)
- FR-5: Video groups render like photo groups: members with path,
  size, duration, resolution, codec, frame-distance summary, flags;
  `--json` gets a `video_groups` array. `--min-size` applies.
- FR-6: Missing ffprobe/ffmpeg → clean `CliResult.Fail` explaining
  the dependency (not an exception traceback). Corrupt/unplayable
  files → failed count, pass continues.
- FR-7: `web_asset` videos keep their flag; still grouped.

## Non-functional requirements

- NFR-1: ffmpeg/ffprobe located via `PATH` (`config.ffmpegPath` /
  `config.ffprobePath` overrides, defaults `"ffmpeg"`/`"ffprobe"`).
- NFR-2: Frame extraction = one ffmpeg call per video emitting all 4
  frames (select filter), temp files under `%TEMP%\doublebuble-*`,
  cleaned up after hashing.
- NFR-3: Fill pass is I/O-bound (subprocess) — bounded parallel,
  default `max(1, cores/2)`.
- NFR-4: O(n²) pairwise on the compact fingerprint — documented limit
  shared with FR-005.
- NFR-5: English output; `.editorconfig` style; `CliResult`; literals
  in `CliMarkup`.

## Acceptance criteria

- [x] AC-1: A re-encoded copy of the same clip (different resolution/
       bitrate) groups with the original; an unrelated clip does not.
- [x] AC-2: Same clip trimmed >2 % in duration does NOT group.
- [x] AC-3: Second `similar` run does not re-probe (cache hit);
       `vphash_at` set.
- [x] AC-4: `similar --json` carries `video_groups` with duration,
       resolution, codec, per-slot distances.
- [x] AC-5: Corrupt `.mp4` counted failed; run completes; retried
       only after the file changes.
- [x] AC-6: `dotnet test` green: duration filter, ≥3/4 slot rule,
       union-find on video fingerprints — synthetic fingerprints, no
       real media files needed in tests.

## Out of scope

- Audio fingerprints (audio is often identical across video edits —
  candidate for a later refinement flag)
- Sliding-window scene matching / different cut detection
- HDR/rotation-aware sampling — first video stream, fixed grid only
- Books — FR-007; UI — FR-008; actions — FR-009

## Dependencies

- FR-005 `similar` command, `PHashService`, fill/persist machinery
- ffmpeg + ffprobe on PATH (documented requirement, AGENTS NFR)
- Migration 0005
