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

**Web-assets guard**: small assets of saved web pages (`*_files/`,
gif/css/js next to `.htm/.html`) are never deleted — pages hold
relative links and would break. Instead — hardlinks to a single
inode, or a `protected` flag.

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
doublebuble db migrate / db status       # apply migrations / check schema version
```

Config — `doublebuble.json` (default `%APPDATA%\DoubleBuble\`,
overridable via `--config`): roots, parallelism, exclusions,
extension→type table. Secrets — env variables only.

Scan: recursive walk of all roots, extension-based classification,
magic-bytes verification (`type_mismatch`), streaming sha256,
incremental mode (unchanged path+size+mtime → no rehash),
broken/inaccessible files → `status=error`, scan never aborts.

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
