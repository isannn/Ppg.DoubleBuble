# FR-001: tasks

N — global per-project task counter. Task branch: `tasks/task-N-<slug>`
off `features/FR-001-file-scanner`; closed by MR back into the feature branch.

| # | Branch | Task | Status |
|---|--------|------|--------|
| task-1 | `tasks/task-1-skeleton` | Skeleton: `DoubleBuble.sln` (Cli/Core/Tests-NUnit), `doublebuble.json` config (+`--config`, env `DOUBLEBUBLE__ConnectionString`), `roots list/add/remove`, DbUp `db init`/`db migrate` + `db/Migrations/0001_init.sql` (scans/files/scan_errors), clean `dotnet build` | DONE |
| task-2 | `tasks/task-2-classifier` | `Classifier` (ext→photo/video/ebook/other from config) + `SignatureVerifier` (magic bytes per plan table; zip/xml heuristics for epub/fb2/mobi; types without a signature are skipped), NUnit tests | DONE |
| task-3 | `tasks/task-3-scanner` | `ScannerService`: root walk (exclusions), diff by path+size+mtime, parallel streaming sha256, batched upsert via `ICatalog`, ok/error/missing/type_mismatch statuses, `scan_errors`, console summary, Ctrl+C → aborted | DONE |
| task-4 | `tasks/task-4-e2e` | Integration on a synthetic corpus (`_fixtures/`): full run + incremental re-run + renamed txt→pdf; all ACs verified; README (build/run/scan) | DONE |
