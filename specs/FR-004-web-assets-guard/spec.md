# FR-004: Web-assets guard

Status: Approved

Jira: DB-3 | Branch: `features/FR-004-web-assets-guard`

## Description

Saved web pages come with satellite folders: `page.html` +
`page_files/` (or `page.fld/`, `page.data/`) holding css/js/images
referenced by relative paths. These satellites are naturally full of
duplicates across many saved pages (jquery.min.js, blank.gif…), yet
deleting them silently breaks the pages. The guard marks such files
in the catalog as `protected` so that:

- future dedup *actions* (FR-009 quarantine) skip them entirely
- reports can still show them (they are real duplicates — the
  savings will come from hardlinks, not deletion)

This feature adds the detection + flagging + report surface. The
hardlink action itself stays in FR-009.

## Functional requirements

- FR-1: Web-asset detection rule — a file is `web_asset` when its
  parent directory name ends (case-insensitive) in one of:
  `_files`, `.fld`, `.data` — AND that directory sits next to a
  sibling `.htm/.html` file with the same base name
  (`page.html` + `page_files/`). The sibling check prevents flagging
  random folders merely named `*_files`.
- FR-2: A second rule: files in the same directory as a `.htm/.html`
  file are NOT automatically assets — only `*_files/`-style satellite
  directories count (an image lying next to an html is user content
  unless it is inside a satellite dir).
- FR-3: Scanner marks detected files with `is_web_asset = true`
  (new column, migration `0003_web_asset.sql`) at scan time.
  Once flagged, a row keeps the flag until the path is re-scanned
  and no longer matches.
- FR-4: `dedup list` marks web-asset members (`[blue]web_asset[/]`
  flag next to `type_mismatch`); json gets `web_asset: true`.
- FR-5: New report section in `names` is NOT needed — the flag lives
  on file rows, all reports can surface it.
- FR-6: `scan` summary gains a `web_assets` counter (files flagged
  in this run).
- FR-7: Config escape hatch: `webAssets: false` in `doublebuble.json`
  disables detection entirely (default true).

## Non-functional requirements

- NFR-1: Detection cost is per-file O(1) — parent dir name + one
  sibling existence check, no extra I/O beyond a `File.Exists` on
  `parentBase.html` / `parentBase.htm` (checked once per directory,
  cached in the walk).
- NFR-2: Flagging must not change scan results otherwise: same
  classification, hash, statuses.
- NFR-3: Migration adds `is_web_asset boolean not null default false`
  — existing rows unflagged, next scan re-flags where applicable.
- NFR-4: English output; `.editorconfig` style; `CliResult` model.

## Acceptance criteria

- [x] AC-1: `site/page.html` + `site/page_files/jquery.js` scanned →
      `jquery.js` has `is_web_asset=true`, `page.html` does not.
- [x] AC-2: `stuff_files/img.png` with NO sibling `stuff.htm/.html` →
      not flagged.
- [x] AC-3: Scan summary shows the `web_assets` counter; flag persists
      across incremental scans without recompute errors.
- [x] AC-4: `dedup list` shows `web_asset` flag on flagged members;
      `--json` emits `web_asset` on members.
- [x] AC-5: `webAssets: false` config → nothing flagged.
- [x] AC-6: `dotnet test` green with scanner e2e covering AC-1/2/3/5.

## Out of scope

- Hardlink/dedup actions on web-assets — FR-009
- Hiding web-assets from reports — the flag informs, never filters
- Heuristics inside HTML content (parsing relative links) — the
  directory-shape rule is the documented tradeoff

## Dependencies

- FR-001 scanner + `files` table; DbUp migration pipeline
- FR-002 `dedup list` report surface (flag rendering)
