# FR-014 plan — web paging, report cache, preview, dark theme + Telerik

Spec: `specs/FR-014-web-paging/spec.md` (Approved) · Jira: DB-14

## Approach

Everything lives in `src/DoubleBuble.Web` + one Core service for preview
extraction. Grouping stays in-memory; we page the **rendered group list**, not
the SQL. Dark theme is plain CSS tokens; Telerik widgets are adopted
selectively (pager + preview window) behind the local NuGet feed.

## Changes

### 1. Local NuGet feed + Telerik wiring

- `nuget.config` (repo root): add source `telerik-local` → `I:\tor\soft\telerik`
  (local UNC path; nothing secret committed).
- `DoubleBuble.Web.csproj`: `PackageReference Telerik.UI.for.Blazor 9.0.0`.
- `DoubleBuble.Core.csproj`: `PackageReference Telerik.Documents.Fixed` +
  `Telerik.Documents.Fixed.FormatProviders.Image.Skia` (2025.2.520) for PDF
  first-page rasterization — conditional on successful restore; if the feed is
  unreachable the code compiles via `#if` is NOT needed — packages are
  required; feed is fixed to the known path.
- `Program.cs`: `builder.Services.AddTelerikBlazor()`.
- `App.razor`/`MainLayout`: `TelerikRootComponent` wrapper + telerik css/js
  static assets; license key file path via `TELERIK_LICENSE_PATH` env or
  default `I:\tor\soft\telerik\telerik-license.txt` (runtime check, no commit).

### 2. ReportCache (scoped service, `Web/Services/ReportCache.cs`)

- `Task<DupReport> Duplicates()`, `Task<SimReport> Photos()`,
  `Task<VideoReport> Videos()`, `Task<BookReport> Books()` — lazy, memoized
  per circuit; `Invalidate()` clears all.
- `Pages/Duplicates.razor`, `Similar.razor` consume the cache instead of
  building reports in `OnInitializedAsync`.
- `Pages/Selection.razor`/`Ops.razor` call `ReportCache.Invalidate()` after
  quarantine/undo mutations.

### 3. Pager

- `Shared/Pager.razor`: `TotalItems`, `Page`, `PageSize=50`, `Href(int)` —
  `«`/`‹`/numbers/`›`/`»`, windowed numbers (…k-2..k+2…), hidden when
  `TotalItems <= PageSize`.
- `Similar.razor`: three sections page independently — query params
  `ppage`/`vpage`/`bpage` via `[SupplyParameterFromQuery]`; each section
  renders `groups.Skip((p-1)*size).Take(size)`.
- `Duplicates.razor`: `?page=`.
- Invalid pages clamp; `Href` preserves the other sections' params.

### 4. PreviewService + `/preview` endpoint

- `Core/Preview/PreviewService.cs`: `PreviewResult TryGet(path)` →
  `{Kind (Image|Pdf|Meta), Bytes?, ContentType?, Title?, Author?, ...}`.
  Dispatch by ext:
  - pdf → `Telerik.Documents.Fixed` `PdfFormatProvider` → export page 1 to PNG
    via Skia image format provider (fallback `Kind=Pdf` raw bytes for iframe);
  - epub → cover from OPF (`cover-image` property / `meta name=cover` →
    manifest item, else largest `image/*` entry);
  - fb2 → first `<binary>` with `content-type` image → decode base64;
  - photo exts → reuse ThumbService pipeline (jpeg ≤256 → but preview wants
    bigger: `ThumbService.RenderAsync(path, max=1024)` overload);
  - video exts → `ffmpeg -ss 1 -i file -frames:v 1 -f image2pipe` when ffmpeg
    resolves on PATH;
  - everything else → `Kind=Meta` with filename-derived meta.
- `Web/Services/PreviewCache.cs`: bounded LRU (64 items, `ConcurrentDictionary`
  + queue) keyed by path+kind.
- `Program.cs`: `MapGet("/preview", ...)` — same root-membership validation as
  `ThumbService.IsAllowed` generalized to all catalog exts (extend allowed-ext
  set to ebook/video), streams bytes + `X-Content-Type-Options: nosniff`.

### 5. Preview panel UI

- `Shared/PreviewPanel.razor`: modal-ish panel (Telerik `TelerikWindow` if the
  package restores, else styled div overlay). Parameters:
  `IReadOnlyList<string> Paths`, `int Index`, `EventCallback OnClose`.
  `‹`/`›` cycle within `Paths`; content = `<img src="/preview?path=…">` or
  `<iframe>` for `Kind=Pdf-fallback` or meta card; footer shows
  `index+1 / count · path`.
- `MemberRow`: `[Parameter] EventCallback OnPreview` + a `⧉`/`preview` button;
  `GroupCard`/`Similar`/`Duplicates` wire `OnPreview` to open the panel bound
  to `group.Members.Select(Path)`.

### 6. Dark theme

- `wwwroot/app.css` rewrite on CSS tokens:
  `--bg:#0d1117 --surface:#161b22 --border:#30363d --fg:#e6edf3
  --muted:#8b949e --accent:#58a6ff --keep:#3fb950 --warn:#d29922
  --danger:#f85149` (GitHub-dark-flavoured).
- Restyle: nav bar (sticky, accent links), group cards (surface + border +
  radius + subtle shadow), member rows (hover highlight, grid layout:
  checkbox | thumb | path | size | badges), badges (pill, token colors),
  pager, buttons, tables, preview panel overlay.
- Telerik theme: `telerik default dark` swatch from the package static assets
  when available; token colors aligned.

## Tasks

- **task-27 — core+web plumbing**: nuget.config + Telerik packages,
  `AddTelerikBlazor`, `ReportCache`, `Pager`, `/duplicates` + `/similar`
  paging, preview service + `/preview` endpoint, `PreviewPanel` + member
  preview button, dark theme css. NUnit: `PreviewService` ext dispatch on
  fixtures (epub cover, fb2 binary, meta fallback), pager clamping logic,
  LRU bounds.
- **task-28 — polish + smoke**: run web against real catalog, verify
  /similar first paint + page nav, preview on pdf/epub/fb2 members, ‹/›
  cycle; README/screenshot; spec ACs checked → Done.

## Risks

- `Telerik.Documents.Fixed` PDF rasterization API surface differs between
  versions — validate early on a fixture pdf; iframe fallback stays.
- Telerik license file required at runtime for the Blazor UI package (warning
  banner otherwise); loaded from local path env, never committed.
- Blazor Server interactive + `TelerikWindow` inside `GroupCard` — keep panel
  at page level, not per-card.
