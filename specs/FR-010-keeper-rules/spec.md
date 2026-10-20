# FR-010: Original-selection rules — keeper scoring, preferences, filters

Status: Approved

## Description

Groups (exact / name-similar / photo / video / book) currently sort
members by a fixed heuristic (exif ?? mtime — oldest first). Users need
a declarative way to say *which* member of a group is the keeper and
which are the discard candidates — before quarantine, not after.
This feature adds a scoring ruleset, a `keep` marking on every group
member, and optional include/exclude path filters on reports.

## Functional requirements

- `KeeperRules` config section (all optional, stable order = priority):
  - `preferRoots` — ordered path prefixes: member under an earlier
    prefix beats any member outside/under a later one
  - `preferExts` — ordered extension list (per file-type relevant)
  - `prefer` — `oldest|newest` (exif ?? mtime), default `oldest`
  - `preferResolution` — `highest|lowest` for photo/video, default none
  - `preferSize` — `largest|smallest` as final tie-break
- `KeeperService.Score(members, rules)` — deterministic ordering:
  lexicographic over the configured criteria; first member = keeper,
  rest = candidates. Exposed as `Rank()` returning keeper + reasons
  per member ("older exif", "preferred root", …) for UI transparency
- `--prefer-root`, `--prefer` CLI flags override config; json reports
  carry `keeper: true` + `reasons[]` on members
- `--include <glob>` / `--exclude <glob>` on `dedup list`/`names`/
  `similar` — path filters applied to group members; groups that
  collapse below 2 members after filtering are dropped
- Web: keep-badge on the keeper (exists), GroupCard button already
  selects "all but first" — first is now the scored keeper; selection
  page shows reasons
- No new tables — pure in-memory scoring over loaded rows

## Non-functional requirements

- Deterministic: same input → same keeper, always (no wall-clock deps)
- Empty ruleset = today's behavior (exif ?? mtime, path tie-break)
- Reasons list capped at 3 per member for readability
- Scoring is pure — zero I/O, usable by CLI, web, future API

## Acceptance criteria

- [x] AC-1: `similar` group shows configured keeper first + reason
- [x] AC-2: `--prefer-root D:\originals` flips keeper when a dup lives
      there; without it falls back to date
- [x] AC-3: `--exclude *_files/*` drops web-asset dirs from reports
- [x] AC-4: json members carry `keeper` + `reasons`
- [x] AC-5: `dotnet test` green incl. rules unit tests + e2e re-rank

## Out of scope

- Auto-quarantine based on keeper (still manual selection — FR-009 flow)
- ML/perceptual quality scoring (bitrate IS used for video if probed)
- Persistent per-group user overrides
