# DoubleBuble

File deduplicator: photos, videos and e-books
(pdf, epub, djvu, fb2, mobi and more). Finds exact and near-duplicate
copies, groups them and helps remove extras safely.

## Links

- **Jira**: http://localhost:8080/projects/DB (key `DB`, kanban), first feature — [DB-1](http://localhost:8080/browse/DB-1)
- **GitLab**: http://gitlab.ppg.com:8929/main/doublebuble (default branch `dev`)
- **Project card**: `D:\projects\hlam\vscode_agentic_experiments\ppg_projects\DoubleBuble\`
  (description + feature index `features.md`)

## Dedup approach

| Type | Exact duplicates | Near-duplicates |
|------|------------------|-----------------|
| Photos | size + sha256 | perceptual hash (pHash/dHash), EXIF |
| Video | size + sha256 | duration+resolution, frame pHash (ffmpeg), audio fingerprint |
| Books | size + sha256 | metadata (author/title/ISBN), text shingles — cross-format |

Plus name signals: Telegram auto-save `name (n).ext`
(book.pdf ↔ book (1).pdf) — name similarity groups candidates.

**Web-assets guard**: files in satellite dirs of saved pages
(`<name>_files/`, `.fld/`, `.data/` next to `<name>.htm/.html`) are
flagged `is_web_asset` at scan time — shown in reports (`web_asset`)
and excluded from future delete actions (hardlinks instead).
Disable via `"webAssets": false` in config.

Result — a web page with duplicate groups (N≥2): image thumbnails
and book page previews (pdf/epub/djvu) for visual verification,
per-file checkboxes for deletion.

Any action on duplicates happens only after review: quarantine/move/delete
with dry-run by default and an operation journal for undo.

## Usage

```bash
set DOUBLEBUBLE__ConnectionString=Host=localhost;Port=5433;Username=doublebuble;Password=...;Database=db_doublebuble

doublebuble db init                      # create DB + apply migrations (DbUp)
doublebuble roots add D:\books           # scan-root registry
doublebuble roots list / remove <path>
doublebuble scan                         # walk roots → PG catalog
doublebuble scan --parallel 8            # per-run worker override (config default otherwise)
doublebuble scan --benchmark             # + phase timings, files/sec, bytes/sec
doublebuble scan --benchmark --json      # machine-readable benchmark
doublebuble dedup list                   # exact duplicates (size+sha256), grouped
doublebuble dedup list --type ebook --min-size 1048576
doublebuble dedup list --json            # machine-readable report
doublebuble names                        # same-base-name candidate groups
doublebuble names --json                 # (name (n).ext / - Copy / _2 markers)
doublebuble similar                      # near-duplicate photos (pHash)
doublebuble similar --threshold 6 --json # stricter matching, machine-readable
doublebuble similar --prefer oldest --prefer-root D:\originals
doublebuble dedup list --exclude "*_files*"   # drop web-asset dirs from groups
doublebuble db migrate / db status       # apply migrations / check schema version

doublebuble quarantine <paths…>          # dry-run: move to quarantine root
doublebuble quarantine <paths…> --apply  # actually move (journaled)
doublebuble quarantine <paths…> --apply --allow-web-assets
doublebuble delete <paths…>              # dry-run: send to the Recycle Bin
doublebuble delete <paths…> --apply      # actually delete (journaled, no undo)
doublebuble undo <op-id>                 # restore moved files (never overwrites)
doublebuble ops                          # operation journal
doublebuble hardlink <paths…> --apply    # relink byte-identical dups (NTFS)

dotnet run --project src/DoubleBuble.Web  # review UI → http://localhost:5299
```

Config — `doublebuble.json` (default `%APPDATA%\DoubleBuble\`,
overridable via `--config`): roots, parallelism, exclusions,
extension→type table. Secrets — env variables only.

Web UI (`src/DoubleBuble.Web`, Blazor Server) — review dashboard:
`/` catalog stats + last scan, `/duplicates` exact groups, `/similar`
photo/video/book near-dup groups with photo thumbnails (`/thumb` serves
only files under configured roots, ≤256 px jpeg). Per-file checkboxes
accumulate into `/selection` (in-memory per session) with
preview→apply quarantine and Recycle-Bin delete action bars; `/ops`
lists the operation journal and offers undo for quarantines.

Actions (FR-009): `quarantine` moves files into `quarantineRoot`
(default `%LOCALAPPDATA%\DoubleBuble\quarantine`, auto-excluded from
scans) under `<op-id>\<drive>\<path>` — same volume `File.Move`,
cross-volume copy+sha256 verify+delete-source. Nothing is ever
deleted; every applied action is journaled (`operations` +
`operation_items`, append-only) and `undo <op-id>` restores by the
journal — occupied destination slots are skipped, never overwritten.
`web_asset` members refuse quarantine unless `--allow-web-assets`;
`hardlink` is the suggested action for byte-identical duplicates
(NTFS `CreateHardLink`, crash-safe `.hardlink-tmp` dance).

Delete (FR-015): `delete` sends files to the **Recycle Bin** via the
Windows shell — never a silent `File.Delete`; paths the shell can't
recycle (UNC, bin-disabled volumes) fail per item. Same dry-run →
apply → journal flow; deleted catalog rows are marked `missing`
right away. There is no `undo` for deletes — restore via Explorer's
Recycle Bin. The web `/selection` gates delete-apply behind an
"I understand" checkbox.

Keeper rules (FR-010): every group re-ranks members by the configured
ruleset — config section `keeper` (`preferRoots`, `preferExts`,
`prefer` oldest|newest, `preferResolution`, `preferSize`) merged with
CLI flags `--prefer-root`/`--prefer`/`--prefer-res`/`--prefer-size`;
the winner renders with a `keep` badge and `reasons[]` in `--json`.
`--include`/`--exclude <glob>` filter group members; groups collapsing
below 2 members are dropped. Empty ruleset = legacy ordering.

Scan: recursive walk of all roots, extension-based classification,
magic-bytes verification (`type_mismatch`), streaming sha256,
incremental mode (unchanged path+size+mtime → no rehash),
broken/inaccessible files → `status=error`, scan never aborts.

`dedup list` — read-only report of exact duplicates: groups of 2+
files with identical `size_bytes`+`sha256`, ordered by wasted space
(`size × (count − 1)`); `missing`/`error` rows are excluded,
`type_mismatch` members are flagged. Options: `--type`, `--min-size`
(bytes), `--json`.

JSON contract (stable, consumed by future web UI):

```json
{
  "generated_at": "2026-10-20T00:00:00+00:00",
  "stats": { "groups": 1, "files": 4, "wasted_bytes": 93 },
  "groups": [{
    "sha256": "0E28…", "size_bytes": 31, "count": 4, "wasted_bytes": 93,
    "members": [{ "path": "…", "name": "book.pdf", "ext": "pdf",
                  "file_type": "ebook", "size_bytes": 31,
                  "type_mismatch": false }]
  }]
}
```

`names` — candidate groups by shared *normalized* base name + ext
(`book (1).pdf`/`book - Copy.pdf`/`img_2.jpg` → base `book`/`img`).
Members sharing a sha256 are flagged `= exact` (json: `exact_dup`);
different-ext names never group. Same options as `dedup list`; json
groups carry `base`, `ext`, `count`, `members[]`.

`similar` — near-duplicates by perceptual hash, two stages:

*photos* — fills missing 64-bit DCT pHashes (`files.phash`, incremental
— a failed decode marks `phash_at` and retries only after the file
changes), then clusters photos whose pairwise Hamming distance ≤
threshold via union-find. Members are ordered oldest-first (`exif_date`
else mtime — probable original first).

*videos* — probes metadata with `ffprobe` and extracts 4 representative
frames at 10/40/70/90% with `ffmpeg` (one select-filter pass, `-ss`
fallback when frame count is unknown), pHashes each frame, and matches
videos only when durations agree within ±2%/±2 s **and** ≥3 of 4
corresponding frame slots are within threshold. Stored in
`duration_seconds`/`resolution`/`video_codec`/`vphash`/`vphash_at`
(migration 0005) with the same incremental semantics. Missing
ffmpeg/ffprobe fails cleanly when probing is needed — existing prints
still render. Broken videos are marked failed, never fatal.

*books* — extracts metadata (title/author/year: PDF Info, EPUB OPF,
FB2 title-info; filename heuristics for djvu/mobi/cbr) and a 128×64-bit
MinHash signature over word 5-shingles of the text (pdf via PdfPig,
epub/fb2 built-in; djvu/mobi are metadata-only). Books match when
estimated Jaccard ≥ `bookSimThreshold` (default 0.50) **or** normalized
(title, author) are equal — which makes groups *cross-format* by
design (pdf↔epub↔fb2 show per-member `ext`). Stored in
`book_*`/`bsig`/`bsig_at` (migration 0006), same incremental semantics.

`web_asset`/`type_mismatch` flags surface as usual.
Options: `--threshold N` (0–64, default `photoHashThreshold`/
`videoHashThreshold` = 10 in config — CLI value applies to both),
`--book-threshold P` (0–100 percent → Jaccard), `--min-size`,
`--json` (adds `video_groups`, `book_groups` etc.).

```json
{
  "threshold": 10, "total_groups": 1, "total_files": 4,
  "hashed_now": 4, "failed": 0,
  "groups": [{
    "max_distance": 0, "count": 3, "wasted_bytes": 7174,
    "members": [{ "path": "…", "size_bytes": 11272,
                  "phash": -6308961756715880689,
                  "exif_date": null, "exif_camera": null,
                  "web_asset": false }]
  }]
}
```

Build: `dotnet build`, tests: `dotnet test` (NUnit),
publish: `dotnet publish -c Release -r win-x64 --self-contained
-p:PublishSingleFile=true` → `doublebuble.exe`.

## Stack

**.NET 9 / C#**: `doublebuble` console (scan/roots/dedup) +
ASP.NET Core + Blazor Server for web review; PostgreSQL catalog
(postgres-central-srv :5433, DB `db_doublebuble`, Npgsql/Dapper); ImageSharp
for perceptual hashes. External tools via subprocess:

- `ffmpeg`/`ffprobe` — video metadata and frames
- **python sidecar** `tools/book_preview.py` — PyMuPDF: page/cover
  rendering and pdf/epub/djvu metadata → JSON on stdout

The sidecar is a thin script: takes a file path, returns JSON
(cover, pages, title/author/isbn); needed only for books.

## Process

Spec-driven development (see `AGENTS.md`):
feature → `spec.md` → `plan.md` → `tasks.md` → code → MR → Jira.
Jira cards move along the board together with MRs — do not touch manually.
