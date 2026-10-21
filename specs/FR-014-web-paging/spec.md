# FR-014: Web list paging, report cache, member preview

Status: Approved (implemented)
Jira: DB-14

## Problem

`/similar` renders all near-duplicate groups in one page: on the real catalog
(2031 book groups / ~5000 members) Blazor Server builds thousands of components
and ships the whole DOM over SignalR — page load takes many seconds. The same
shape affects `/duplicates` and `/ops` when data grows. Additionally, every
navigation re-runs the full grouping (`Load*RowsAsync` + `Build*Report`) even
though the underlying catalog rarely changes between page views.

During review the user also needs to **see the first page** of a candidate file
to confirm a duplicate visually — today there is no preview at all (photos have
thumbnails; books/videos show only path + metadata).

## Goals

### A. Paging

- `/similar` and `/duplicates` render one **page of groups** (default 50) with
  pager controls (`« prev`, page numbers, `next »`, `?page=N` deep link).
- Paging is per media section on `/similar` (photos/videos/books each get own
  `ppage`/`vpage`/`bpage` query params; sections with 0 groups collapse their
  pager).
- Group ordering stays deterministic across pages (existing ordering preserved).

### B. Report cache

- Reports are computed **once per circuit-data change**: a scoped
  `ReportCache` service memoizes the built reports and exposes `Invalidate()`;
  the cache is invalidated when a scan completes or when selection/quarantine
  mutations run (anything that changes catalog state). Page switches reuse the
  cached report — no re-grouping, no re-query.
- Pages consuming reports (`/similar`, `/duplicates`) read through the cache.

### C. Member preview

- A preview panel on `/similar` and `/duplicates`: clicking a member's preview
  button opens the panel showing a visual of that file; `‹`/`›` buttons cycle
  through the members of the same group **without closing** — fast A/B compare
  of candidate duplicates.
- Preview kinds by extension (graceful fallback to a metadata card —
  title/author/year/size/path — when a renderer is unavailable):
  - `pdf` — first page rasterized to PNG via `Telerik.Documents.Fixed`
    (`PdfFormatProvider` + Skia export, present in the licensed Telerik
    distribution); fallback: raw file in `<iframe>` + `#page=1`
    (browser-native PDF viewer);
  - `epub` — cover image extracted from the OPF manifest
    (`meta name="cover"` / `properties="cover-image"`, fallback: largest
    raster image in the package);
  - `fb2` — cover `<binary>` (base64) from document XML;
  - `jpg`/`png`/… — the image itself (thumbnail pipeline already exists);
  - `mp4`/… video — single frame via `ffmpeg -ss` when ffmpeg is on PATH;
  - `djvu`, `mobi`, `azw3`, others — metadata card (no decoder in deps;
    djvu rendering via external `ddjvu` is a possible follow-up).
- Preview content is served by a web endpoint `GET /preview?path=…` returning
  the rendered image (`image/jpeg`/`image/png`) or the PDF byte stream
  (`application/pdf`). **Path validation**: path must resolve inside a
  configured scan root and exist on disk — no arbitrary file read
  (`nosniff` header, no user-controlled content type).
- Preview bytes are cheap-cached in memory (bounded LRU, e.g. 64 items) so
  `‹`/`›` switching is instant; invalidated together with `ReportCache`.

### D. Dark theme + Telerik UI for Blazor

- The web UI gets a coherent **dark theme**: CSS custom-property tokens
  (surface/bg/accent/muted), applied to layout, nav, group cards, member rows,
  badges, pager, preview panel. Style direction: dark neutral surfaces, muted
  borders, single accent color — inspired by modern dark dev-tool UIs.
- **Telerik UI for Blazor** (licensed distribution at
  `I:\tor\soft\telerik\` — local `.nupkg` NuGet source; license key file
  `telerik-license.txt` is referenced locally, never committed) is used where
  it clearly helps:
  - `TelerikPager` for paging controls,
  - `TelerikWindow`/dialog for the preview panel,
  - theme CSS variables aligned with our dark tokens.
- Our `GroupCard`/`MemberRow` components stay (custom layout); Telerik widgets
  are adopted selectively — no wholesale rewrite to grids.
- `nuget.config` gains a local package source pointing at the distribution
  folder; if the Blazor UI package is absent, the feature ships the CSS theme
  without Telerik widgets and the suite wiring becomes a follow-up.

## Non-goals

- SQL-level paging of member rows (grouping is in-memory by design; the heavy
  cost is component rendering, which paging fixes).
- Infinite scroll / virtualization.
- Full in-browser ebook readers (epub.js etc.) — first-page/cover visual is
  enough for duplicate confirmation.
- DJVU page rendering without an external decoder.
- Migrating the whole UI onto Telerik grids/forms (selective adoption only).
- Changes to CLI reports or JSON output.

## Functional requirements

- `Pager` shared component: `TotalItems`, `Page`, `PageSize`, `Href(page)` —
  renders numbered links with current-page highlight; hidden when
  `TotalItems <= PageSize`. Invalid `page` values clamp to a valid range.
- `ReportCache` (scoped): lazily builds `DupReport`/`SimReport`/`VideoReport`/
  `BookReport` on first request; `Invalidate()` drops all cached reports.
- `PreviewService` (Core): `PreviewResult Get(path)` →
  `{ kind: image|pdf|meta, bytes?, contentType?, meta }`; extension dispatch +
  cover/frame extraction; throws/none → meta card.
- Dark theme via CSS tokens on `app.css` + a `telerik` Blazor script/css
  reference when the suite package resolves.
- `GET /preview?path=…` minimal API endpoint in the web app: root-membership
  validation, streams bytes, correct content type.
- `GroupCard`/`MemberRow`: a `preview` affordance per member opens
  `PreviewPanel` bound to the group's ordered member list with `‹`/`›`
  cycling.

## Acceptance criteria

- [x] `/similar` on the real catalog renders first paint with ≤ page-size
      groups per section (no multi-thousand DOM).
- [x] Pager navigation works per section via query params; deep link
      `/similar?bpage=2` shows the second book page.
- [x] Navigating between pages does not re-run `LoadBookRowsAsync` (single
      query per circuit data-load; verified via test or instrumentation).
- [x] `/duplicates` paginates the same way (`?page=`).
- [x] Clicking preview on a book member shows its cover/first page; `‹`/`›`
      switches between members of the same group.
- [x] `GET /preview` rejects paths outside configured roots (403) and missing
      files (404); djvu/mobi show a metadata card instead of an image.
- [x] After `quarantine`/selection mutations the cache is invalidated and
      fresh data shows on next load.
- [x] Whole UI renders in the dark theme; Telerik widgets (pager/window)
      resolve from the local package source — or the build cleanly skips them
      if the package is missing.
- [x] `dotnet test` green.
