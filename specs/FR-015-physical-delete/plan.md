# FR-015: Physical delete — implementation plan

Status: Approved

## Approach

Mirror `QuarantineService` with a `DeleteService` whose primitive is
the Windows shell recycle (`Microsoft.VisualBasic.FileIO`). Reuse the
action/journal machinery unchanged (`InsertOperationAsync` derives
op/item kind from `ActionKind`), add one catalog write for instant
`missing` marking, and surface the action in CLI + `/selection`.

## Changes

**Core** (`src/DoubleBuble.Core/`):

- `Actions/Models.cs`: `ActionKind.Delete`, `ItemStatus.Deleted`.
- `Actions/ActionPlanner.cs` (new, internal): shared plan validation
  extracted from `QuarantineService.PlanAsync` — load actionable rows,
  per-path classification (`not in catalog` / `status!=ok` /
  `web_asset`), target produced by a caller-supplied `Func<string,
  string?>`. `QuarantineService.PlanAsync` refactored onto it.
- `Actions/IFileDeleter.cs` (new, internal): `void DeleteToRecycleBin(string path)`;
  default impl `RecycleBinFileDeleter` calls
  `Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
  UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin)` —
  Windows-only, exceptions propagate per-item.
- `Actions/DeleteService.cs` (new): `PlanAsync` (target =
  `"recycle-bin"`), `ApplyAsync(catalog, cfg, plan, deleter?)`:
  `InsertOperationAsync(ActionKind.Delete, …)` → per pending item
  `deleter.DeleteToRecycleBin(source)` → `deleted`/`failed` journaled →
  `FinishOperationAsync` → `MarkPathsMissingAsync` on succeeded paths →
  `LoadOpAsync`. No `UndoAsync`.
- `Catalog/ICatalog.cs` + `PgCatalog.cs` + test `FakeCatalog`:
  `Task<long> MarkPathsMissingAsync(IReadOnlyList<string> paths)` —
  `update files set status='missing', updated_at=now() where path =
  any(@paths) and status <> 'missing'`.

**CLI** (`src/DoubleBuble.Cli/`):

- `Program.cs`: `["delete", ..] => DeleteRun(command)` — same option
  parsing style as `QuarantineRun`: paths args, `--apply`, `--allow-web-assets`;
  dry-run prints per-item plan (`→ recycle-bin`, refusals), `--apply`
  prints `op #N done: X deleted, Y failed` (Spectre severities).
- `Resources/usage.txt`: `delete <path…> [--apply] [--allow-web-assets]
  — send files to the Recycle Bin (journaled; dry-run unless --apply)`.

**Web** (`src/DoubleBuble.Web/`):

- `Components/Pages/Selection.razor`: second action row —
  "preview delete" → plan inline (`deletePlan`, targets
  `→ recycle-bin`, refusals); "apply delete" shown only when
  `deletePlan.OkCount > 0` and **disabled until**
  `understandDelete` checkbox is ticked; checkbox resets whenever a new
  plan is built or applied. After apply: `Reports.Invalidate()` and
  successfully `deleted` items toggled out of `SelectionState`.
  Explainer paragraph updated: quarantine = move, delete = Recycle Bin.
- `Components/Pages/Ops.razor`: `CanUndo` already excludes `delete`
  (kind check) — add a `db-extra` hint on delete ops
  ("restore via Recycle Bin"); `deleted`/`failed` rows render as-is.

**Docs**: `AGENTS.md` Data section (recycle-bin delete allowed via
journaled `DeleteService`; silent `File.Delete` stays forbidden),
`README.md` usage block, project card `features.md` FR-015 row.

## Files

- `src/DoubleBuble.Core/Actions/{Models,ActionPlanner,IFileDeleter,
  DeleteService,QuarantineService}.cs`
- `src/DoubleBuble.Core/Catalog/{ICatalog,PgCatalog}.cs`
- `src/DoubleBuble.Cli/{Program.cs,Resources/usage.txt}`
- `src/DoubleBuble.Web/Components/Pages/{Selection,Ops}.razor`
- `tests/DoubleBuble.Tests/{FakeCatalog.cs,ActionTests.cs or
  DeleteTests.cs}`
- `AGENTS.md`, `README.md`, `specs/FR-015-physical-delete/`

## Tests

- Plan: ok / not-in-catalog / status!=ok / web_asset (+allow flag) —
  same matrix as ActionTests quarantine cases
- Apply with fake deleter: success → `deleted` + op `done` +
  `MarkPathsMissingAsync` called with those paths; deleter throwing
  `IOException` → item `failed`, op `partial`, source untouched
- Fake deleter is required — never send files to the real Recycle Bin
  in tests
- CLI: usage errors (no paths), dry-run exit codes per `fix/mr16`
  conventions

## Open risks

- `Microsoft.VisualBasic.FileIO` availability: part of the .NET shared
  framework since .NET Core 3.0 — no extra package, but the reference
  must be checked on `net9.0` build.
- Non-recyclable volumes throw per-item → covered by AC-4.
