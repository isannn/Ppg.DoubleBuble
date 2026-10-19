# FR-002 tasks: Exact duplicate detection

Plan: [plan.md](plan.md) (Approved)

| # | Task | Branch | Status |
|---|------|--------|--------|
| 5 | dedup core: migration + models + query + service + tests | `tasks/task-5-dedup-core` | pending |
| 6 | dedup list CLI (text+json), README, live smoke | `tasks/task-6-dedup-cli` | pending |

## task-5-dedup-core

- `db/Migrations/0002_dedup_index.sql` — partial index per plan
- `Core/Dedup/Models.cs` — `DupRow` (flat row), `DupMember`,
  `DupGroup` (+`WastedBytes`), `DupStats`
- `ICatalog.LoadDuplicatesAsync(fileType?, minSize, ct)` +
  `PgCatalog` SQL (CTE per plan) + `FakeCatalog` LINQ impl
- `Core/Dedup/DedupService.cs` — rows → groups (wasted desc),
  `DupStats`, `FormatBytes`
- NUnit: grouping rules, exclusions (missing/error), mismatch flag,
  filters, ordering, wasted math, FormatBytes boundaries
- Verify: `dotnet test` green; `db migrate` applies 0002 on live DB

## task-6-dedup-cli

- `Program.cs`: `dedup list` + `--type`/`--min-size`/`--json`
  (OptionValue; `--json` = presence flag)
- Text: Spectre group tables + summary line; `type_mismatch` → `*`
- JSON: documented shape in README (`generated_at`, `filters`,
  `stats`, `groups[].members[]`)
- Empty catalog → "run scan first"; no dupes → friendly message
- Smoke: `dedup list` on live `db_doublebuble`; check AC-1..AC-8
- README: command + options + json contract
