# FR-008: Blazor Server review UI

Status: Approved

## Description

The CLI reports groups; reviewing them means reading tables in a
terminal. This feature adds a **Blazor Server** web UI for browsing
duplicate groups (exact + similar across photos/videos/books),
previewing members, and marking files for a future action pass
(FR-009 quarantine).

This is a *review* UI: it never modifies catalog data or files. The
only persisted state is an optional per-user selection (checkboxes),
kept in-memory per session — file actions land in FR-009.

## Functional requirements

- FR-1: New project `src/DoubleBuble.Web` — Blazor Server (.NET 9),
  added to the solution; reuses `DoubleBuble.Core` (catalog, report
  services, config). Reads the same `doublebuble.json` +
  `DOUBLEBUBLE__ConnectionString`.
- FR-2: Pages:
  - `/` — dashboard: catalog totals by type, last scan summary,
    counts of duplicate/similar groups.
  - `/duplicates` — exact-dup groups (size+sha256) with per-file
    checkboxes and member flags.
  - `/similar` — near-dup groups; tabs or sections per kind
    (photo / video / book).
- FR-3: Per-file checkbox selection: each member row has a checkbox;
  group-level "select all but largest/first" shortcut button;
  selection kept in a scoped `SelectionState` service (per circuit),
  shown as a running counter; a `/selection` page lists chosen paths
  and allows clearing.
- FR-4: Previews:
  - photos — thumbnail via `/thumb?path=...` endpoint (ImageSharp
    decode → 256px jpeg, in-memory); serving is restricted to
    configured scan roots.
  - videos — duration/resolution/codec + slot distances.
  - books — title/author/year/words + ext.
  - non-photo files get a placeholder icon, never raw content.
- FR-5: Flags (`type_mismatch`, `web_asset`) shown as badges on member
  rows; `web_asset` members get a visible "protected" hint.
- FR-6: Read-only guarantee: no endpoint writes files or catalog rows;
  selection lives only in the Blazor circuit.
- FR-7: English UI text; dark-friendly default layout (built-in Blazor
  template styling is acceptable, lightly adapted).

## Non-functional requirements

- Runs as `dotnet run --project src/DoubleBuble.Web` on
  `http://localhost:5xxx`; no IIS/nginx needed.
- Grouping computed on request from catalog rows (same services as
  CLI); no duplicated fingerprint logic in the web project.
- Graceful degradation: if PG is unreachable the UI shows an error
  banner, not a crash loop.
- Image thumbnails bounded: max dimension 256px, generated on demand,
  no disk cache for v1.

## Acceptance criteria

- [x] AC-1: `dotnet run` starts; `/` shows catalog totals and last
       scan; `/duplicates` and `/similar` render real groups from
       `db_doublebuble`.
- [x] AC-2: Photo member rows show image thumbnails (from
       `_fixtures/photos`); video rows show meta; book rows show
       title/author.
- [x] AC-3: Checkboxes accumulate into `/selection`; "select all but
       first" leaves exactly one unmarked member per group.
- [x] AC-4: `/thumb` refuses paths outside configured roots (403/400)
       and non-existent files (404).
- [x] AC-5: `dotnet test` stays green (UI covered by smoke-level
       service tests; razor components not unit-tested).
- [x] AC-6: README documents `dotnet run --project src/DoubleBuble.Web`.

## Out of scope

- Quarantine/delete/hardlink actions (FR-009) — checkboxes prepare
  for it but trigger nothing destructive.
- Auth/multi-user; server-side rendering only, no WASM.
- Infinite scroll/virtualization for 10k+ groups.
- Video frame preview images (needs ffmpeg stills; maybe later).

## Dependencies

- `DoubleBuble.Core` catalog + `SimilarityService`/
  `VideoSimilarityService`/`BookSimilarityService`/`DedupService`.
- ImageSharp (already referenced) for thumbnails.
- Same `doublebuble.json` config + env connection string.
