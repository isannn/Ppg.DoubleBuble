# FR-013: Catalog purge — clean rows of removed scan roots

Status: Approved

## Description

Removing a root from config (`roots remove`) leaves its file rows in
the catalog **forever**: `MarkMissingAsync` only marks files under
roots that are still configured, so rows whose root was deleted,
moved or simply unregistered stay `status=ok` and keep polluting
`dedup`/`names`/`similar` reports with ghosts (e.g. the stale
`Temp\dbl_scan` rows that survived until manual SQL cleanup).

## Functional requirements

- New CLI command `catalog purge` — finds catalog rows whose `root`
  is NOT in the currently configured root list
- **Dry-run by default**: prints grouped counts per orphan root +
  total size; `--apply` executes
- Apply semantics: mark orphan rows `status=missing` (non-destructive,
  consistent with the existing missing lifecycle) — a re-added root
  resurrects them on the next scan for free
- `--prune` (with `--apply` only): hard-DELETE rows instead of marking
  — for rows already `missing` before the run (i.e. truly gone), keeps
  the catalog compact; new orphans are still only marked
- JSON output via `--json`: `{roots: [{root, files, bytes}], purged, pruned}`
- `roots remove <path>` prints a hint: `N catalog rows remain — run
  "catalog purge" to clean`

## Non-functional requirements

- No filesystem access at all — this is a pure catalog operation
- Orphan detection by exact `root` column match (not path prefix —
  a root can be a prefix of another)
- Runs in one transaction per root-group batch
- Safe to run repeatedly — second run reports zero orphans

## Acceptance criteria

- [x] AC-1: `catalog purge` after `roots remove` shows orphan rows;
      after `--apply` they no longer appear in `dedup`/`names`/`similar`
- [x] AC-2: `--apply --prune` deletes previously-missing rows; freshly
      orphaned rows are only marked missing
- [x] AC-3: purge + re-add root + rescan restores rows to `ok`
- [x] AC-4: `dotnet test` green incl. FakeCatalog purge tests
