# FR-007 plan: Book near-duplicate and cross-format matching

Status: Approved

Spec: `specs/FR-007-book-near-dup/spec.md` (Approved)

## Approach

Mirror the photo/video pipeline: catalog columns filled incrementally
by a dedicated service, grouping via shared union-find, rendered as a
third stage of `similar`. All extraction is in-process (.NET) — no
external tools.

### New code (Core)

- `Books/Models.cs` — `BookRow` (path/name/ext/size/mtime/title/
  author/year/words/bsig/flags), `BookGroup` (est. similarity, count,
  wasted, members), `BookReport`, `BookFillResult`.
- `Books/TextExtract.cs` — `BookExtractor.Extract(path, ext)` →
  `BookMeta(Title, Author, Year, Words)` + normalized text:
  - `pdf` → **PdfPig** (`UglyToad.PdfPig`, Apache-2.0): Info dict +
    `page.GetWords()` joined.
  - `epub` → `ZipArchive`: parse `container.xml` → OPF →
    `dc:title`/`dc:creator`/`dc:date`; concat `.xhtml/.html/.htm`
    spine docs, strip tags (regex), decode entities.
  - `fb2` → `XDocument`: `title-info` (book-title, author first/last,
    date) + all `<p>` text under `<body>`.
  - metadata-only exts (`djvu/djv/mobi/azw/azw3/cbr/cbz`) → meta from
    filename stem (`Author - Title (Year)` heuristics: split on
    ` - `, trailing `(YYYY)`/`(YYYY)`), `text = null`.
  - Any extraction throw → `BookExtractException` (file → failed).
- `Books/Normalize.cs` — `NormalizeMeta(s)`: NFKD strip diacritics,
  lowercase, remove punctuation, collapse spaces.
  `NormalizeText(s)`: same + keep only word tokens.
- `Books/MinHash.cs` — `Signature(text)`: word 5-shingles (hashed
  FNV-1a 64-bit) → 128 universal-hash min values.
  `Jaccard(sigA, sigB)` = matching positions / 128.
- `Books/BookSimilarityService.cs` —
  `EnsureSigsAsync(catalog, cfg)`: parallel-bounded fill
  (`Parallelism`), extract → normalize → signature → `SaveBookSig`;
  failure → `MarkBookSigAttempt` (retry after file change only).
  `BuildBookReport(rows, jaccardThreshold)`: candidate pairs where
  both `bsig` non-empty → Jaccard ≥ threshold; OR normalized
  `(title, author)` equal (title ≥ 3 chars after normalize); union-find;
  members sorted size desc (richest container first); groups ≥ 2.

### Catalog

- Migration `db/Migrations/0006_book.sql`:
  `book_title text`, `book_author text`, `book_year int`,
  `book_words int`, `bsig bigint[]`, `bsig_at timestamptz`,
  index on pending (`type='ebook' and status='ok'`).
- `ICatalog` += `LoadPendingBookPathsAsync`, `LoadBookRowsAsync(minSize)`,
  `SaveBookSigAsync(id, meta, sig)`, `MarkBookSigAttemptAsync(id)`.
- `PgCatalog` (Dapper) + `FakeCatalog` mirror phash/vphash semantics
  (attempt stamp, retry on `bsig_at < updated_at`).

### CLI (`Program.cs`)

- Stage 3 in `SimilarList` — after videos:
  pending books → fill (`extracting N book(s)…`) → `LoadBookRows` →
  `BuildBookReport`; tables `#B` cols: path / size / words / title·author /
  ext / flags; title col truncated to ~40 chars.
- `--book-threshold X` — percent 0–100 → Jaccard threshold
  (config `bookSimThreshold` = 0.5).
- `--json` += `book_total_*`, `book_groups[]` (est_similarity max,
  members with title/author/words/ext).
- Summary line third segment `| N book groups, M files`.

### Config

`AppConfig.BookSimThreshold` (double, 0.50); camelCase in json.

## Tests (`tests/DoubleBuble.Tests/BookTests.cs`)

- `Normalize`: diacritics (`Борис`/`boris` case-folding — latin only
  for diacritics, cyrillic folds via lowercase), punctuation collapse.
- `MinHash`: same words → Jaccard ≈ 1.0; disjoint → ≈ 0; partial
  overlap monotonic.
- `TextExtract`: generated fixtures — epub built via `ZipArchive`
  (mimetype/container.xml/opf/one xhtml), fb2 as raw xml string;
  assert meta + text extraction, cross-format same-text → Jaccard ≥ 0.5.
- `BookSimilarityService` e2e via `FakeCatalog`: two epub texts
  (one paraphrased-shuffled) group; unrelated doesn't; metadata-rule
  pair with `bsig = null` groups; failed attempt retries on change.
- No real book binaries committed — all fixtures synthesized in-test.
- PDF covered by unit-light path (extract call wrapped); live smoke
  uses a generated minimal PDF if feasible, else pdf is exercised in
  the manual live run only.

## Task split

- task-15 `tasks/task-15-book-core` — migration 0006, Models,
  Normalize, MinHash, TextExtract, BookSimilarityService, ICatalog/
  PgCatalog/FakeCatalog, AppConfig, BookTests, `dotnet test` green,
  apply migration on `db_doublebuble`.
- task-16 `tasks/task-16-book-cli` — `similar` stage 3, `#B` tables,
  `--book-threshold`, `book_groups` json, usage.txt + README, live
  smoke (synthetic epub/fb2 corpus on `db_doublebuble`), ACs marked.

## Risks / notes

- PDF is the risky extractor (encodings, font maps) — wrapped per-file,
  failure → `bsig_at` + `failed` count, never fatal.
- MinHash over *words* (not chars): translation-free duplicates only;
  a translated edition is a different book — accepted (spec FR note).
- 128-position signature: Jaccard estimate error ±~5 % at 0.5 —
  threshold is a filter, not a verdict; review UI (FR-008) shows
  members for human confirm.
- Metadata-only exts can group ONLY via the metadata rule — a djvu
  never matches a pdf by text; cross-format metadata pairs still
  surface (that's intended, flagged for review).
