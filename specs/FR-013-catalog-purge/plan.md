# FR-013: Catalog purge — implementation plan

Status: Approved

## Approach

Pure-catalog feature: one new `ICatalog` pair + CLI command + a hint
in `roots remove`. No filesystem touch.

## Changes

**Core / ICatalog** (`src/DoubleBuble.Core/Catalog/`):

- `Task<List<OrphanRoot>> LoadOrphanRootsAsync(IReadOnlyList<string> activeRoots)` —
  `select root, count(*), sum(size_bytes) from files
   where root <> all(@activeRoots) group by root`
  (exact match on `root` column; edge: empty root list = everything orphan)
- `Task<long> MarkOrphansMissingAsync(IReadOnlyList<string> roots)` —
  `update files set status='missing' where root=any(@roots) and status<>'missing'`
- `Task<long> PruneMissingAsync()` —
  `delete from files where status='missing'`
- `OrphanRoot(string Root, long Files, long Bytes)` record in ICatalog.cs
- `PgCatalog` implementations + `FakeCatalog` (in-memory equivalents)

**CLI** (`Program.cs`):

- `catalog purge [--apply] [--prune] [--json]`:
  - load orphans → print per-root table (path / files / bytes) + total
  - dry-run (default): preview only, exit 0
  - `--apply`: `MarkOrphansMissingAsync` → prints `marked N rows missing`
  - `--apply --prune`: additionally `PruneMissingAsync()` — deletes only
    rows that were already missing *before* this run's marking (order:
    prune first, then mark — so freshly orphaned rows survive as `missing`)
  - `--json`: `{roots:[{root,files,bytes}], marked, pruned}`
- `roots remove`: after success, query orphan count for that root and
  print `hint: N catalog rows remain — run "catalog purge"` when >0
- `usage.txt` line for `catalog purge`

**Files**

- `src/DoubleBuble.Core/Catalog/ICatalog.cs` — OrphanRoot record + 3 methods
- `src/DoubleBuble.Core/Catalog/PgCatalog.cs` — SQL + impl
- `tests/DoubleBuble.Tests/FakeCatalog.cs` — impl
- `src/DoubleBuble.Cli/Program.cs`, `Resources/usage.txt`
- `tests/DoubleBuble.Tests/PurgeTests.cs` — new

## Tests

- orphan detection: rows under removed root reported, active untouched
- `--apply` marks missing; reports exclude them
- `--apply --prune` deletes only previously-missing rows
- re-add root + rescan resurrects rows — `TouchSql` already sets
  `status='ok'` on touch, so the lifecycle round-trips for free
- `roots remove` hint appears when rows remain

## Tasks

- task-25: ICatalog + PgCatalog + FakeCatalog + PurgeTests + `catalog purge` CLI
- task-26: `roots remove` hint + usage.txt + live smoke on real catalog
