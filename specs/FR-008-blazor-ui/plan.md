# FR-008 plan: Blazor Server review UI

Status: Approved

Spec: `specs/FR-008-blazor-ui/spec.md` (Approved)

## Approach

New project `src/DoubleBuble.Web` — Blazor Web App scaffolded with
`dotnet new blazor --interactivity Server` (.NET 9), referencing
`DoubleBuble.Core` only (no duplicated logic). DI wires `AppConfig`
(from `AppConfigStore`) and `ICatalog` → `PgCatalog` from the same
env connection string as the CLI.

### Solution / project

- `dotnet new blazor -n DoubleBuble.Web -o src/DoubleBuble.Web
  --interactivity Server --empty` → csproj += `ProjectReference` to
  Core; `DoubleBuble.sln` += project.
- `Program.cs`: `AddRazorComponents().AddInteractiveServerComponents()`;
  `builder.Services.AddSingleton(AppConfig)` via `AppConfigStore`;
  `AddScoped<ICatalog>` → `new PgCatalog(connStr)`;
  `AddScoped<SelectionState>`; minimal `app.MapGet("/thumb")` endpoint.
- Global PG check on startup is lazy — pages catch `NpgsqlException`
  and render an error banner (FR non-crash requirement).

### Services (web project)

- `Services/SelectionState.cs` — `HashSet<string>` (path set),
  `Toggle(path)`, `SelectGroup(paths, skipFirst)`, `Clear()`,
  `Count`, `Changed` event for the badge counter.
- `Services/ThumbService.cs` — `TryGetThumb(path, cfg)`: full path
  must start with a configured root (canonicalized, ordinal) and
  exist; ImageSharp decode → resize to ≤256px → jpeg `MemoryStream`;
  `null` on any failure (404/403 in the endpoint). Photo exts only.

### Pages / components

- `Components/Pages/Home.razor` — dashboard: per-type totals +
  last scan row + duplicate/similar group counts (new catalog stats
  method below).
- `Components/Pages/Duplicates.razor` — `LoadDuplicatesAsync()` →
  group by `(size, sha256)` → member rows via shared component.
- `Components/Pages/Similar.razor` — three sections:
  `LoadPhotoRowsAsync`+`BuildReport`, `LoadVideoRowsAsync`+
  `BuildVideoReport`, `LoadBookRowsAsync`+`BuildBookReport`; same
  thresholds as config (no CLI overrides in v1).
- `Components/Pages/Selection.razor` — list + per-item uncheck +
  Clear-all; counter badge in `NavMenu`.
- `Components/Shared/MemberRow.razor` — checkbox + path + size +
  badges (`type_mismatch`, `web_asset` → "protected") + preview cell
  (`<img src="/thumb?path=...">` for photos, meta text otherwise).
- `Components/Shared/GroupCard.razor` — group header (count, kind,
  closeness metric, wasted) + "select all but first" button +
  `MemberRow`s.

### Catalog additions

- `ICatalog.LoadStatsAsync()` → `CatalogStats(per-type counts,
  last scan summary)` — one grouped query + latest `scans` row;
  `PgCatalog` + `FakeCatalog` implementations. Needed by the dashboard;
  keeps SQL in the catalog layer, not in razor.

### Styling

- Stock Blazor template CSS + a small `app.css` section for group
  cards/badges; no UI framework dependency.

## Tests (`tests/DoubleBuble.Tests/`)

- `SelectionStateTests` — toggle/select-all-but-first/clear, Changed
  event.
- `ThumbServiceTests` — path-under-root guard (rejects outside paths,
  `..` traversal), nonexistent → null; real jpg from a generated
  fixture → non-empty jpeg bytes ≤256px.
- `CatalogStatsTests` — FakeCatalog stats mapping.
- Razor pages/components are smoke-covered manually (no bUnit dep).

## Task split

- task-17 `tasks/task-17-web-core` — scaffold project + sln, DI wiring,
  `LoadStatsAsync` (+Pg/Fake), `SelectionState`, `ThumbService` +
  `/thumb` endpoint, Home dashboard, unit tests.
- task-18 `tasks/task-18-web-pages` — Duplicates/Similar/Selection
  pages, MemberRow/GroupCard, NavMenu counter, styling, README +
  usage notes, live smoke in browser, spec ACs.

## Risks / notes

- The exact-dup `DedupService` groups by `(size, sha256)` — re-used
  as-is; report building for a big catalog happens per page-load —
  acceptable for v1, caching is FR-011 territory.
- `/thumb` runs ImageSharp per request — no cache; fine for review
  volumes.
- Blazor Server circuit-scoped selection dies on reconnect — stated
  in spec as acceptable (v1 preview aid, not a work queue).
