# FR-004 plan: Web-assets guard

Status: Approved
Spec: [spec.md](spec.md) (Approved)

## Approach

Detection happens at scan time inside `ProcessFile` — the flag is a
file attribute like `type_mismatch`, not a post-pass. A sibling-html
check is cached per directory (ConcurrentDictionary — `ProcessFile`
is parallel) so cost stays O(1) per file.

## Data / schema

Migration `db/Migrations/0003_web_asset.sql`:

```sql
alter table files add column is_web_asset boolean not null default false;
alter table scans add column web_assets bigint not null default 0;
```

`UpsertSql` gains `is_web_asset=@IsWebAsset`; `FinishScanSql` gains
`web_assets=@WebAssets`. `FileRecord` += `IsWebAsset`; `ScanStats` +=
`WebAssets`.

## Components

- `Core/Guard/WebAssetDetector.cs`
  - dir name ends (OrdinalIgnoreCase) `_files` | `.fld` | `.data`
    → base = name minus suffix → `File.Exists(<parent>\<base>.htm)`
    or `.html` → asset
  - `ConcurrentDictionary<string,bool>` per scan root — sibling
    check runs once per directory, not per file
  - `AppConfig.WebAssets` (default true) — `false` short-circuits
- `ScannerService.ProcessFile` — `isWebAsset = _detector.IsWebAsset(path)`
  for non-vanished files; counter in `MutableStats`; column on the
  upserted `FileRecord`. Unchanged files (touch-path) keep their old
  flag — flagging consistency is by construction since the rule is
  path-based and stable.
- `ICatalog` — `DupRow` += `WebAsset`; both `LoadDuplicates*` and
  `LoadNameRows` select `is_web_asset`; `DupMember`/`NameMember` +=
  `WebAsset`; `FakeCatalog` maps it through.
- `Cli/Program.cs` — scan summary row `web_assets`; `dedup list` and
  `names` member flags `[blue]web_asset[/]`; json `web_asset` on
  members (both contracts).
- `Config/AppConfig.cs` — `WebAssets` bool, default true.

## Tests (NUnit)

- Detector unit cases: `page.html`+`page_files/` → asset; `*_files/`
  w/o sibling → no; `.fld`/`.data` variants; case-insensitivity;
  `page.htm` (not just `.html`).
- Scanner e2e on synthetic tree: flagged file lands in fake catalog
  with `IsWebAsset`; `WebAssets: false` config → nothing flagged;
  summary counter.
- Grouping plumbing: `dedup`/`names` rows carry the flag.

## Task decomposition

- task-9-guard-core — migration 0003, detector, scanner integration,
  FileRecord/ScanStats, NUnit tests
- task-10-guard-report — dedup/names flag rendering + json, README,
  live smoke on `db_doublebuble`
