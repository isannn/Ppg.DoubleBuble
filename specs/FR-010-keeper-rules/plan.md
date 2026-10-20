# FR-010 plan — keeper rules

## Approach

Pure in-memory scoring over already-loaded group members — no new
tables, no I/O. The scoring must be identical for CLI rendering, JSON
output and the web pages, so it lives in Core and every report builder
calls it after union-find grouping.

## Core (`Keep/`)

- `KeeperRules` — config-bound record: `PreferRoots` (ordered prefixes),
  `PreferExts`, `Prefer` (oldest|newest), `PreferResolution`
  (highest|lowest|null), `PreferSize` (largest|smallest|null).
- `KeeperInput` — normalized per-member view: path, ext, sizeBytes,
  mtimeTicks, exifDate?, width?, height?. Each row type maps into it via
  a tiny accessor (photo → exif+size; video → resolution→w*h; book/dup
  → size+mtime only).
- `KeeperService.Rank(inputs, rules)` → scored list: lexicographic
  comparer over configured criteria in priority order, each criterion
  appends a reason string ("preferred root", "older exif", "higher
  resolution", "larger size") to the winner. Always ends with a stable
  path tie-break → deterministic.
- `KeeperScored` = member + `IsKeeper` + `Reasons` (≤3).
- Path filters: `PathFilter` (include/exclude glob → regex, same
  Wildcard() helper as FileEnumerator) applied to members before
  grouping in CLI; empty-after-filter groups dropped.

## Member models

Add trailing optional fields to the five row records:
`bool Keeper = false`, `IReadOnlyList<string>? Reasons = null` —
existing constructor callsites keep compiling.

## Wiring

- Each `*Service.Build*Report` gains a `KeeperRules?` param (null =
  today's behavior: current per-type sort, no reasons).
- `AppConfig.KeeperRules` section + `PreferRoot`/`Prefer` CLI flags
  merge into the ruleset (flags override config).
- `dedup list` / `names` / `similar`: `--include/--exclude <glob>`
  filters applied to member lists before rendering/JSON.
- JSON: members get `keeper` + `reasons` fields.
- CLI tables: keeper row gets `[green]keep[/]` flag; other flags
  unchanged.
- Web `GroupCard` / pages: keep-badge on `member.Keeper` (already
  renders "keeper" style); `/selection` shows `member.Reasons` inline.

## Tests (`KeeperTests.cs`)

- Rule priority order (roots > date > resolution > size > path)
- Empty ruleset = legacy ordering
- `--prefer-root` flip, `--exclude` glob filtering, dropped groups
- Reasons content + cap at 3
- Determinism: same input → same output across runs

## Tasks

- task-21 `tasks/task-21-keeper-core` — Keep/ (Rules+Input+Service+
  PathFilter), AppConfig section, member-model fields, service
  rewiring, KeeperTests green
- task-22 `tasks/task-22-keeper-cli` — CLI flags + json + keep-badge,
  web reasons, README/usage, live smoke
