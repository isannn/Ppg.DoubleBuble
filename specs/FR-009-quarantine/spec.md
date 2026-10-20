# FR-009: Quarantine actions — dry-run, journal, undo, hardlinks

Status: Approved

## Description

Everything so far is read-only. This feature makes DoubleBuble able to
*act* on duplicates — safely. There is **no delete**: files marked for
removal are moved into a quarantine directory (a move, recoverable),
every action is journaled, and `undo` restores files exactly where
they came from. Dry-run is the default; nothing happens without an
explicit apply.

## Functional requirements

- FR-1: `QuarantineService` in Core:
  - `Plan(paths, options)` → list of `ActionItem` (what would happen,
    per file, without touching anything).
  - `Apply(plan)` → moves each source file into
    `<quarantine-root>/<op-id>/` preserving the original absolute path
    structure (`D:\photos\a.jpg` → `<q>\<op-id>\D\photos\a.jpg`);
    same-volume → `File.Move`, cross-volume → copy+size/sha verify+delete.
  - `Undo(opId)` → restores every journaled move back to the recorded
    source path (only if the quarantined file still exists and the
    destination slot is free; conflicts reported, not overwritten).
- FR-2: CLI:
  - `doublebuble quarantine --files <list.txt>` (one path per line)
    and/or `--paths p1 p2 ...` — plan shown first; `--apply` executes,
    without it prints the plan only (dry-run).
  - `doublebuble undo <op-id>` — restore a journaled operation;
    `doublebuble ops` — list journal.
  - `doublebuble hardlink --files <list.txt>` — for groups of
    byte-identical files: keeps the first path per sha256-group and
    replaces the rest with hardlinks to it (zero extra space, both
    paths intact). This is the designated treatment for `web_asset`
    duplicates — quarantining them is refused unless `--allow-web-assets`.
- FR-3: Quarantine root: config `quarantineRoot` (default
  `<first-root-or-temp>\_quarantine`); created on demand, never inside
  scan roots? — actually it MUST not be scanned: scanner excludes it
  automatically (added to `exclusions`).
- FR-4: Journal: migration `0007_ops.sql` — `operations(id, started_at,
  kind, status, note)` + `operation_items(id, op_id, source_path,
  target_path, kind, status, error)`. Undo is driven purely by the
  journal — survives restarts.
- FR-5: Safety rules:
  - `web_asset` members refuse quarantine unless `--allow-web-assets`
    (they break saved pages); the hardlink path is the suggested
    alternative shown in the refusal line.
  - Only files tracked in the catalog (`status=ok`) may be acted on;
    unknown/missing paths are refused per-item with reason.
  - Undo never overwrites: if the original slot is occupied the item
    is skipped and reported.
- FR-6: Web UI: `/selection` page gets an action bar —
  "preview quarantine" (shows the plan inline) → "apply" executes
  through the same `QuarantineService` (in-process, Blazor Server);
  result shown per-item; a `/ops` page lists journal + "undo" button
  per finished op.
- FR-7: Reports unchanged — quarantined files disappear from future
  scans as `missing` only if roots shrink; the quarantine root itself
  is excluded via config exclusion (documented).

## Non-functional requirements

- Atomicity per file: a failed move marks the item failed, the rest
  continue; partial ops are still undoable.
- No real deletion ever — not even `--apply` deletes; the only
  byte-removal is the post-copy delete in the cross-volume move
  (after checksum verification).
- Journal rows are append-only; undo marks items `restored`, ops
  `undone` — history is never rewritten.
- Same english CLI/web output.

## Acceptance criteria

- [ ] AC-1: `quarantine --files` without `--apply` prints the plan and
       changes nothing on disk (verified by file still existing).
- [ ] AC-2: `--apply` moves files into quarantine preserving path
       structure; journal row written; `undo <op-id>` restores them
       byte-identically to the original locations.
- [ ] AC-3: `web_asset` file refused without `--allow-web-assets`;
       refusal suggests `hardlink`.
- [ ] AC-4: `hardlink` on identical files leaves both paths working,
       content equal, link count > 1 (verified on NTFS); non-identical
       files refused.
- [ ] AC-5: `/selection` → preview → apply shows moved items; `/ops`
       shows the op and undo restores.
- [ ] AC-6: `dotnet test` green: plan/apply/undo roundtrip on temp
       dirs, web-asset refusal, occupied-slot undo conflict.

## Out of scope

- Choosing WHICH files to quarantine inside the UI per-group
  (selection already provides it; auto-select rules are FR-010).
- Recycle-bin integration.
- Permanent purge of quarantine contents (manual, by design).
- Background/scheduled dedup runs.

## Dependencies

- Catalog `files` table + `is_web_asset` flag (FR-004).
- `SelectionState` in the web project (FR-008).
- NTFS hardlinks via `CreateHardLink` P/Invoke (Windows-only feature,
  documented).
