# FR-009 plan: Quarantine actions

Status: Approved

Spec: `specs/FR-009-quarantine/spec.md` (Approved)

## Approach

New `Actions/` area in Core (move semantics + journal + hardlink),
CLI verbs in `Program.cs`, web action bar in `/selection` + `/ops`
page. Everything destructive-looking is a move; the only byte-removal
is the verified post-copy delete on cross-volume moves.

### New code (Core)

- `Actions/Models.cs` — `ActionKind { Quarantine, Hardlink, Undo }`,
  `ActionItem(Source, Target, Kind, Status, Error)`,
  `ActionPlan(OpKind, Items)`, `OpSummary(id, kind, status, ts, items)`.
- `Actions/QuarantineService.cs`:
  - `PlanAsync(catalog, cfg, paths)`: for each path — catalog lookup;
    item refused when: not in catalog / `status!=ok` / `is_web_asset`
    without `AllowWebAssets` (refusal text suggests `hardlink`).
    Target = `<quarantineRoot>\<op-id>\<drive>\<original-path>`.
  - `ApplyAsync(catalog, plan)`: insert `operations` row → per item
    `Move` (same volume) or copy→`sha256` verify→delete (cross-volume);
    item statuses `moved|failed`; op `done|partial`.
  - `UndoAsync(catalog, opId)`: reverse `moved` items — target→source,
    only when target still exists AND source slot is free; marks items
    `restored|skipped`, op `undone|partial`.
  - `ResolveQuarantineRoot(cfg)`: `cfg.QuarantineRoot` (new config
    prop, default `%LOCALAPPDATA%\DoubleBuble\quarantine`).
- `Actions/HardlinkService.cs` — `CreateHardLink` P/Invoke
  (`kernel32.dll`); `Apply(paths)`: group by sha256 (first path wins),
  backup-free — unlink target name to `<name>.bkl` ONLY if needed?
  No — replace: rename duplicate to `.hardlink-tmp`, create link at
  original name, delete tmp on success, restore on failure.
- Scanner quarantine exclusion: `FileEnumerator` already matches
  `cfg.Exclusions` — `ScannerService` appends the resolved
  quarantine root automatically so ops never re-catalog
  quarantined content.

### Catalog

- Migration `db/Migrations/0007_ops.sql`:
  `operations(id identity pk, started_at timestamptz default now(),
   finished_at timestamptz, kind text, status text, note text)`;
  `operation_items(id pk, op_id fk, source_path text, target_path
   text, kind text, status text, error text)`.
- `ICatalog` += `LoadOkPathsAsync(paths)` → map path→(status,
  is_web_asset, sha256) for validation; `InsertOperationAsync(op)`
  → id; `FinishOperationAsync(id,status)`;
  `UpdateItemAsync(itemId,status,error)`;
  `LoadOpsAsync()` + `LoadOpAsync(opId)` for `ops`/undo/UI.
- `PgCatalog` + `FakeCatalog` mirrors.

### CLI (`Program.cs`)

- `quarantine --files f.txt | --paths p1..` `[--apply]`
  `[--allow-web-assets]` — plan table (source → target, refused items
  with reason); `--apply` runs and prints op-id.
- `undo <op-id>` — restore; `ops` — journal table.
- `hardlink --files f.txt | --paths ...` `[--apply]` — dry-run shows
  "keep → relink" pairs grouped by sha256 (only equal-sha256 inputs
  accepted); NTFS `CreateHardLink`.
- Literals via `CliMarkup`, results via `CliResult` as usual.

### Web

- `/selection`: action bar — buttons `preview quarantine` /
  `preview hardlink` → inline plan table → `apply`; per-item result
  rendered; applied paths removed from SelectionState.
- `/ops` page: journal rows + `undo` button on `done|partial` ops.
- `QuarantineService`/`HardlinkService` registered singleton-safe
  (they're stateless — catalog instance comes per-call).

### Config

`AppConfig.QuarantineRoot` (string?, default resolved to
`%LOCALAPPDATA%\DoubleBuble\quarantine` when null) +
`AllowWebAssets` not needed (CLI flag only).

## Tests (`tests/DoubleBuble.Tests/ActionTests.cs`)

- `QuarantineService` on temp dir + FakeCatalog rows:
  plan refuses unknown/missing/web_asset; apply moves and journals;
  undo restores byte-identical; occupied slot → skipped, file kept.
- Cross-volume path is exercised via the copy+verify+delete branch by
  pointing quarantineRoot at a different directory (same drive —
  File.Move path; the verify logic itself is unit-covered).
- `HardlinkService`: two identical temp files → link count ≥ 2 via
  `GetFileInformationByHandle` or `fsutil`-free check (file size +
  same content + `CreateHardLink` return true); differing files
  refused.
- Journal: FakeCatalog ops roundtrip.

## Task split

- task-19 `tasks/task-19-quarantine-core` — migration 0007, Models,
  QuarantineService, HardlinkService, ICatalog/Pg/Fake, config,
  scanner exclusion, CLI verbs, ActionTests green, live smoke on
  `_fixtures` copies.
- task-20 `tasks/task-20-quarantine-ui` — `/selection` action bar,
  `/ops` page, nav, README+usage, browser smoke, spec ACs.

## Risks / notes

- `File.Move` throws on cross-volume → we detect via
  `Path.GetPathRoot` comparison up-front and use the copy path.
- Hardlink is Windows/NTFS-only; non-NTFS target → CreateHardLink
  fails → item failed with reason (no crash).
- The `.hardlink-tmp` rename dance is crash-safe: tmp presence on a
  later run means an interrupted op — document, don't auto-clean.
- `status=ok` requirement means scanning must have seen the file;
  action on unscanned paths is refused by design.
