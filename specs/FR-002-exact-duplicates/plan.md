# FR-002 plan: Exact duplicate detection

Status: Approved
Spec: [spec.md](spec.md) (Approved)

## Approach

Grouping lives in SQL — the catalog can reach hundreds of thousands
of rows, so PostgreSQL filters and aggregates; .NET only materializes
the member rows of actual groups (small). The CLI layer stays a thin
args[]-switch like the existing commands; logic goes into a new
`Dedup` component in Core.

## Data / schema

Migration `db/Migrations/0002_dedup_index.sql` — partial index to
make the grouping query a single index scan:

```sql
create index idx_files_dup on files (size_bytes, sha256)
    where status = 'ok' and sha256 is not null;
```

Grouping query (CTE, parameters `@fileType`, `@minSize` optional):

```sql
with g as (
    select size_bytes, sha256
    from files
    where status = 'ok' and sha256 is not null
      and (@fileType is null or file_type = @fileType)
      and size_bytes >= @minSize
    group by size_bytes, sha256
    having count(*) > 1
)
select f.path, f.name, f.ext, f.file_type, f.size_bytes,
       f.type_mismatch, f.sha256
from files f join g
  on g.size_bytes = f.size_bytes and g.sha256 = f.sha256
where f.status = 'ok'
order by f.size_bytes desc, f.path;
```

Members are grouped in memory by `(size_bytes, sha256)` — only
duplicate rows arrive over the wire.

## Components

- `Core/Dedup/Models.cs`
  - `DupMember(Path, Name, Ext, FileType, SizeBytes, TypeMismatch)`
  - `DupGroup(SizeBytes, Count, IReadOnlyList<DupMember>)` +
    `WastedBytes => SizeBytes * (Count - 1)`
  - `DupStats(Groups, Files, WastedBytes)`
- `ICatalog` += `Task<List<DupRow>> LoadDuplicatesAsync(string?
  fileType, long minSize, CancellationToken)` — flat member rows;
  `FakeCatalog` implements it in LINQ over `Files` (keeps NUnit
  PG-free).
- `Core/Dedup/DedupService.cs` — turns flat rows into `DupGroup`s
  ordered by wasted desc, computes `DupStats`, owns `FormatBytes`
  (B/KB/MB/GB, Int64-exact) used by both text and json paths.
- `Cli/Program.cs` — `["dedup", "list", ..]` branch:
  - options via existing `OptionValue`: `--type`, `--min-size`,
    `--json` (flag = presence check)
  - text mode: Spectre table per group (`#`, `size`, `count`,
    `wasted`, paths; `type_mismatch` members marked `[orange1]*[/]`)
    + summary line
  - `--json`: `JsonSerializer` of `{generated_at, filters,
    stats{groups,files,wasted_bytes}, groups[]}` — shape documented
    in README (stable contract for the future web UI)
  - empty result → friendly message, exit 0; `status` column never
    surfaces because SQL already excludes non-ok rows
  - pending-migration guard reused from `scan`
- `Db.cs` untouched; `AppConfig` untouched.

## Tests (NUnit, fake catalog)

- grouping: 2 identical → 1 group; same size diff hash → no group;
  `missing`/`error` rows excluded; `type_mismatch` member flagged
- ordering by wasted desc; `WastedBytes` math
- `--min-size`/`--type` filters through `LoadDuplicatesAsync`
- `FormatBytes` boundary values
- live smoke: `dedup list` on `db_doublebuble` (known 3 pdf files
  with identical content exist from FR-001 e2e)

## Task decomposition

- task-5-dedup-core — migration 0002, models, `ICatalog`/`PgCatalog`/
  `FakeCatalog` `LoadDuplicatesAsync`, `DedupService`, NUnit tests
- task-6-dedup-cli — `dedup list` command (text+json), README +
  json contract, smoke on live DB
