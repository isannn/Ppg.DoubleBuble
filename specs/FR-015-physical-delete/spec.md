# FR-015: Physical delete — Recycle Bin

Status: Approved

## Description

FR-009 made actions safe but stopped at quarantine: the only way to
free space is to empty the quarantine folder by hand. Users asked for
a real delete. This feature adds a journaled **physical delete** that
sends selected files to the **Windows Recycle Bin** — the file leaves
its folder and frees space, yet stays recoverable via Explorer.

There is intentionally **no permanent mode** in v1: anything that
cannot be recycled (network/UNC paths, bin-disabled volumes, oversized
files) is reported `failed` per item — never a silent fallback to
`File.Delete`. There is also **no undo**: the journal records sources,
restoration happens via the Recycle Bin.

## Functional requirements

- FR-1: `DeleteService` in Core, mirroring `QuarantineService`:
  - `PlanAsync(paths, allowWebAssets)` — same validation pipeline
    (extracted into a shared helper): not in catalog → refused;
    `status != ok` → refused; `is_web_asset` → refused unless
    `allowWebAssets`.
  - `ApplyAsync(plan)` — inserts the op + item rows **before** touching
    the filesystem (journal survives a crash), then per pending item
    calls the Windows shell delete
    (`Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile` with
    `RecycleOption.SendToRecycleBin`), journaled as `deleted`/`failed`.
    `target_path` is the literal `recycle-bin`.
  - After apply, catalog rows of successfully deleted paths are marked
    `status=missing` immediately (new `ICatalog` method), so reports
    stop offering gone files without waiting for the next scan.
- FR-2: `ActionKind.Delete`, `ItemStatus.Deleted` in `Actions/Models.cs`.
  Journal text values `delete`/`deleted` — no schema migration
  (columns are `text`). `OpSummary` unchanged.
- FR-3: The filesystem delete sits behind an internal seam
  (`IFileDeleter`, default = shell recycle) so unit tests use a fake
  and never touch the real Recycle Bin.
- FR-4: CLI: `doublebuble delete <path…> [--apply] [--allow-web-assets]`
  — dry-run prints the plan (per-file target `→ recycle-bin`, refusals
  with reasons); `--apply` executes and prints moved/failed counts +
  op id. Same option/output style as `quarantine`. `usage.txt` + README
  updated.
- FR-5: Web `/selection`: a delete section next to the quarantine one —
  "preview delete" shows the plan inline (targets `→ recycle-bin`,
  refusal reasons); "apply delete" is **disabled until the user ticks
  an "I understand — files go to the Recycle Bin" checkbox**
  (re-arms for every plan). Applied files drop out of the selection;
  the report cache is invalidated.
- FR-6: `/ops`: delete ops are listed with `deleted`/`failed` items and
  **no undo button** (undo stays quarantine-only). A hint explains that
  restoration happens via the Recycle Bin.
- FR-7: Safety rules (unchanged from FR-009):
  - only cataloged `status=ok` files may be acted on
  - `web_asset` refused unless `allowWebAssets`
  - any shell-delete failure is per-item `failed`, never an abort of
    the whole batch, never a permanent-delete fallback
- FR-8: `AGENTS.md` Data section amended: deletion is allowed via the
  journaled `DeleteService` → Recycle Bin; silent `File.Delete` stays
  forbidden.

## Non-functional requirements

- Windows-only shell call — consistent with the existing NTFS
  hardlink feature; no cross-platform shims.
- Delete throughput is not a goal — actions are human-paced; per-item
  journal writes stay synchronous like quarantine.
- No schema migration; `DbUp` chain untouched.

## Acceptance criteria

- [x] AC-1: `delete` without `--apply` prints the plan and touches
  nothing (file still on disk, nothing in the journal) — CLI smoke:
  dry-run plan shown, file intact
- [x] AC-2: `delete --apply` on a synthetic dup set: file gone from its
  folder, present in the Recycle Bin, catalog row `status=missing`,
  journal op `delete/done` with `deleted` items — live smoke op #2:
  Recycle Bin holds the file, `files.status='missing'`,
  `operations.kind=delete/done`, `operation_items.status=deleted`
- [x] AC-3: a `web_asset` path is refused without `--allow-web-assets`;
  accepted with it — DeleteTests Plan_refuses/allowed matrix
- [x] AC-4: a path that can't be recycled (e.g. UNC share) is journaled
  `failed` with the OS reason; the file is still there — DeleteTests
  Apply_shell_failure_is_per_item_failed
- [x] AC-5: web `/selection` — apply stays disabled until the
  understand-checkbox is ticked; applied files vanish from selection
  and from `/duplicates` after the refresh — `disabled="@(busy ||
  !understandDelete)"`, checkbox re-arms per plan; ReportCache
  invalidated on apply
- [x] AC-6: `/ops` shows the delete op, items `deleted`, and no undo
  button — SSR check on :5107 shows `#2 delete done`, `deleted →
  recycle-bin`, "restore via the Recycle Bin" hint, no undo
