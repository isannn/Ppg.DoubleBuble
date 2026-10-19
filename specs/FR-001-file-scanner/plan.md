# FR-001: technical plan

## Approach

**Solution** `DoubleBuble.sln` (.NET 9): `DoubleBuble.Cli` — thin entry
point on `Microsoft.Extensions.Hosting` (DI + logging + options);
all logic in `DoubleBuble.Core`. Tests — NUnit.

**Config**: a single `doublebuble.json` (default `./doublebuble.json`
/ `%APPDATA%\DoubleBuble\`, overridable via `--config`): `roots[]`,
`parallelism`, `exclusions[]`, `extensions{type→[ext]}` table,
`hash_other`. The PG secret is **not in json**: env
`DOUBLEBUBLE__ConnectionString` (options pattern, env wins).
`roots` commands edit the json via `JsonNode` — other fields stay
untouched; `doublebuble.local.json` is gitignored.

**DB schema** — migrations via **DbUp** (`dbup-postgresql`):
versioned scripts `src/DoubleBuble.Core/db/Migrations/0001_init.sql`,
`0002_*.sql`… — embedded resources (they ship inside the exe);
the applied-scripts journal is the `schemaversions` table; DbUp runs
only pending scripts, each in a transaction.
Commands: `db migrate` (apply pending) — `db init` on a fresh base =
create DB + run all migrations; `scan` checks the schema version at
startup and asks for `db migrate` if behind. No monolithic schema.sql —
the schema is the migration chain; `0001_init.sql` creates:

```sql
scans(id pk, started_at, finished_at, status running|ok|aborted,
      total/new/changed/unchanged/missing/errors/type_mismatch counters)

files(id pk, path text unique,        -- normalized absolute path
      root text not null,             -- scan root that produced the record
      name, ext, file_type photo|video|ebook|other,
      size_bytes bigint, mtime_ticks bigint,   -- FileTimeUtc ticks: exact roundtrip
      sha256 bytea,                   -- null for other/unhashed
      status ok|error|missing,
      type_mismatch bool,             -- AC-6: flag, not a status
      error_message,
      first_seen_scan, last_seen_scan, updated_at)
  indexes: file_type, sha256 (partial), size_bytes

scan_errors(id pk, scan_id fk, path, message)  -- dir/root-level errors
```

`root` in files exists so `missing` is only applied within
**current** roots — a root removed from config must not mark its
files as gone.

**Scan pipeline** (Channels, producer/consumer):
file enumeration (per-root walk, exclusions) → diff vs catalog
(path+size+mtime) → hash workers (N from config, streaming sha256 +
head bytes for signatures) → db writer (batched upsert, 500/tx).
Counters go to `scans` at the end.
Ctrl+C → CancellationToken, scan is marked `aborted`, committed
batches stay — next run picks up the rest (incrementality).

**Catalog behind an interface** `ICatalog` — unit tests on an
in-memory fake; PG integration as a `[Category("pg")]` test, off by
default.

**Magic bytes** (FR-6) — signature table in code:

| ext | signature |
|---|---|
| pdf | `%PDF-` |
| png/jpg/gif/webp/tiff | standard prefixes |
| mp4/mov/m4v/heic | `ftyp` @4 (+brand for heic) |
| mkv/webm | EBML `1A45DFA3`; avi — `RIFF..AVI ` |
| djvu | `AT&TFORM`+`DJVU/DJVM` |
| epub | `PK` + entry `mimetype`=application/epub+zip |
| mobi/azw3 | PalmDB `BOOKMOBI` @60; fb2 — `<?xml`/`<FictionBook` |
| others (raw, etc.) | no reliable signature — check skipped, no mismatch flagged |

mismatch → `type_mismatch=true`, `status=ok`, sha256 still computed.

## Affected components

- `DoubleBuble.sln`, `src/DoubleBuble.Cli/{Program.cs}`, `src/DoubleBuble.Core/**` — new
- `Core/Config/AppConfig.cs`, `Core/Catalog/{Db,ICatalog,PgCatalog}.cs`,
  `Core/Scan/{FileEnumerator,Classifier,SignatureVerifier,Hasher,ScannerService}.cs` — new
- `src/DoubleBuble.Core/db/Migrations/0001_init.sql` (embedded resource — ships in the exe), `tests/DoubleBuble.Tests/**` — new
- `.gitignore` — `doublebuble.local.json`, `_fixtures/`
- `README.md` — build/run/scan commands

## Dependencies

NuGet (all long-stable): `Npgsql`, `Dapper`, `dbup-postgresql`,
`Microsoft.Extensions.{Hosting,Configuration.Json,Logging.Console}`,
`NUnit`+adapter+`Microsoft.NET.Test.Sdk`.
Infrastructure: DB `db_doublebuble` on postgres-central-srv — created.

## Risks / open questions

- zip containers (epub vs docx): only epub gets verified via the
  `mimetype` entry; other zip-based types skip the check — no false
  mismatches.
- fb2/mobi heuristics — rare false positives possible → mismatch is a
  flag, not a block; tune on real data.
- Windows paths are case-insensitive: `Path.GetFullPath` before write;
  path uniqueness in DB is exact-text.
- json rewriting drops comments — config file contract is
  "no comments inside".

## Install / deploy

- Artifact: `dotnet publish -c Release -r win-x64 --self-contained
  -p:PublishSingleFile=true` → single `doublebuble.exe` in
  `D:\apps\doublebuble\` (folder on PATH or full-path invocation).
- Config lives outside the exe folder: `%APPDATA%\DoubleBuble\doublebuble.json`
  (default `--config` path), survives binary updates.
- Upgrade: publish over the old exe → `doublebuble db migrate`.
- Web review (FR-008) — the same exe hosts Kestrel+Blazor Server on
  localhost via the `review` command, no IIS.
- External dependencies on the machine (ffmpeg, python+PyMuPDF) are
  untouched by deployment — paths in config. No CI pipeline yet —
  publish is manual.

## Decomposition (tasks.md preview)

1. task-1: sln + projects + config + `roots` + `db init/migrate` + 0001_init.sql
2. task-2: classifier + signature verifier + unit tests
3. task-3: scan pipeline + incrementality + errors + summary
4. task-4: nunit run on a synthetic corpus + README
