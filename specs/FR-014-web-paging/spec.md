# FR-014: Web list paging + report cache

Status: Draft
Jira: DB-14

## Problem

`/similar` renders all near-duplicate groups in one page: on the real catalog
(2031 book groups / ~5000 members) Blazor Server builds thousands of components
and ships the whole DOM over SignalR — page load takes many seconds. The same
shape affects `/duplicates` and `/ops` when data grows. Additionally, every
navigation re-runs the full grouping (`Load*RowsAsync` + `Build*Report`) even
though the underlying catalog rarely changes between page views.

## Goals

- `/similar` and `/duplicates` render one **page of groups** (default 50) with
  pager controls (`« prev`, page numbers, `next »`, `?page=N` deep link).
- Paging is per media section on `/similar` (photos/videos/books each get own
  `ppage`/`vpage`/`bpage` query params; sections with 0 groups collapse their
  pager).
- Reports are computed **once per circuit-data change**: a scoped
  `ReportCache` service memoizes the built reports and exposes `Invalidate()`;
  the cache is invalidated when a scan completes or when selection/quarantine
  mutations run (anything that changes catalog state). Page switches reuse the
  cached report — no re-grouping, no re-query.
- Group ordering stays deterministic across pages (existing ordering preserved).

## Non-goals

- SQL-level paging of member rows (grouping is in-memory by design; the heavy
  cost is component rendering, which paging fixes).
- Infinite scroll / virtualization.
- Changes to CLI reports or JSON output.

## Functional requirements

- `Pager` shared component: `TotalItems`, `Page`, `PageSize`, `Href(page)` —
  renders numbered links with current-page highlight; hidden when
  `TotalItems <= PageSize`.
- Invalid `page` values (< 1 or past the end) clamp to a valid range.
- Deep links preserve section params: `/similar?bpage=3` jumps to book page 3.
- `ReportCache` (scoped): lazily builds `DupReport`/`SimReport`/`VideoReport`/
  `BookReport` on first request; `Invalidate()` drops all cached reports.
- Pages consuming reports (`/similar`, `/duplicates`) read through the cache.

## Acceptance criteria

- [ ] `/similar` on the real catalog renders first paint with ≤ page-size
      groups per section (no multi-thousand DOM).
- [ ] Pager navigation works per section via query params; deep link
      `/similar?bpage=2` shows the second book page.
- [ ] Navigating between pages does not re-run `LoadBookRowsAsync` (single
      query per circuit data-load; verified via test or instrumentation).
- [ ] `/duplicates` paginates the same way (`?page=`).
- [ ] After `quarantine`/selection mutations the cache is invalidated and
      fresh data shows on next load.
- [ ] `dotnet test` green.
