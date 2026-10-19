# FR-003 tasks: Name-similarity duplicate signal

Plan: [plan.md](plan.md) (Approved)

| # | Task | Branch | Status |
|---|------|--------|--------|
| 7 | name core: normalizer + models + rows query + service + tests | `tasks/task-7-name-core` | pending |
| 8 | names CLI (text+json), README, live smoke | `tasks/task-8-names-cli` | pending |

## task-7-name-core

- `Core/Names/NameNormalizer.cs` — regex marker stripping per plan,
  empty-stem fallback
- `Core/Names/Models.cs` — `NameMember` (+`ExactDup`), `NameGroup`,
  `NameReport`
- `ICatalog.LoadNameRowsAsync(fileType?, minSize, ct)` → `List<DupRow>`
  — `PgCatalog` (`status='ok'` + filters) + `FakeCatalog` LINQ
- `Core/Names/NameSimService.cs` — group by (normalized base, ext),
  2+ members, `ExactDup` marking, ordering count desc
- NUnit: all marker kinds, mid-name `(n)`, year parens, empty-stem,
  case/whitespace; grouping + ExactDup + exclusions + filters
- Verify: `dotnet test` green

## task-8-names-cli

- `Program.cs`: `["names", ..]` — `--type`/`--min-size`/`--json`,
  `CliResult`; group tables, `=` marker for ExactDup members,
  summary line
- Usage text update; README: command + json contract
- Smoke: `names` on live `db_doublebuble`; AC-1..AC-7
