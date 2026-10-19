# FR-004 tasks: Web-assets guard

Plan: [plan.md](plan.md) (Approved)

| # | Task | Branch | Status |
|---|------|--------|--------|
| 9 | guard core: migration + detector + scanner integration + tests | `tasks/task-9-guard-core` | pending |
| 10 | flag rendering in dedup/names + json + README + smoke | `tasks/task-10-guard-report` | pending |

## task-9-guard-core

- `db/Migrations/0003_web_asset.sql` — `files.is_web_asset`,
  `scans.web_assets`
- `FileRecord` += `IsWebAsset`; `ScanStats`/`MutableStats` +=
  `WebAssets`; `UpsertSql`/`FinishScanSql` columns
- `Core/Guard/WebAssetDetector.cs` — suffix set + sibling html,
  per-dir ConcurrentDictionary cache, `AppConfig.WebAssets` switch
- `ScannerService` — flag on upserted records + counter
- `DupRow`/`DupMember`/`NameMember` += `WebAsset`; SQL selects +
  `FakeCatalog`
- NUnit: detector cases + scanner e2e + plumbing
- Verify: `dotnet test` green; `db migrate` applies 0003

## task-10-guard-report

- Scan summary row `web_assets`; dedup/names member flag
  `[blue]web_asset[/]`; `web_asset` in both json contracts
- README: flag + config switch
- Smoke: synthetic `page.html`+`page_files/` root → flag in catalog,
  visible in `dedup list`
