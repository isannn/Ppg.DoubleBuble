# FR-007: Book near-duplicate and cross-format matching

Status: Approved

## Description

Exact dedup (FR-002) catches byte-identical ebooks, but the same book
often exists as several files that differ: different formats
(`book.pdf` vs `book.epub`), re-saved/re-encoded copies, different
metadata containers. This feature adds *content-level* near-duplicate
detection for `type=ebook` files.

Two complementary signals:

1. **Normalized metadata** — title + author (+year) extracted from the
   container (PDF Info dict, EPUB OPF, FB2 title-info), normalized to a
   canonical string. Equal normalized `(title, author)` is a strong
   near-dup signal and also gives human-readable group titles.
2. **Text fingerprint** — a MinHash signature over word shingles of the
   extracted plain text. Estimates Jaccard similarity of the *content*,
   which survives format conversion (pdf↔epub↔fb2) since the words are
   the same even when bytes differ entirely.

## Functional requirements

- FR-1: Text extraction per format:
  - `pdf` — PdfPig (Apache-2.0 .NET library).
  - `epub` — built-in `System.IO.Compression` (zip) + XHTML strip +
    OPF metadata.
  - `fb2` — XML parse (`title-info`, body text).
  - `djvu`, `mobi`, `azw/azw3`, `cbr/cbz`, `djv` — **metadata-only**
    (no practical .NET text extraction); they still participate via
    metadata matching, never via text fingerprint.
- FR-2: Metadata normalization: lowercase, strip punctuation/diacritics,
  collapse whitespace; missing title falls back to normalized filename
  stem (so metadata-less files still cluster).
- FR-3: Text fingerprint: normalized plain text → word 5-shingles →
  128×64-bit MinHash signature → estimated Jaccard by matching
  signature positions.
- FR-4: Match rule: two books are near-dup when
  - both have text fingerprints AND estimated Jaccard ≥
    `bookSimThreshold` (default 0.50), OR
  - normalized `(title, author)` equal AND titles are non-trivial
    (≥ 3 chars) — catches pairs where one side has no text layer.
- FR-5: Cross-format: members of one group MAY have different
  extensions (that is the point); `ext` shown per member.
- FR-6: Groups via the shared union-find (`Phash/Clustering.cs`),
  ≥ 2 members. Members sorted largest-first (richest container ~ best
  copy).
- FR-7: `similar` gains a third stage `books`: metadata+signature fill
  for pending ebooks → grouping → table `#B` with columns
  path/size/format(title/author shown)/flags. `--book-threshold X`
  (0–100 %) CLI override; `--min-size`, `--json` consistent with other
  stages (`book_groups` in json).
- FR-8: Migration `0006_book.sql`: `book_title`, `book_author`,
  `book_year`, `book_words` (word count — sanity signal),
  `bsig bigint[]` (minhash signature), `bsig_at`. Same retry semantics
  as phash/vphash: failed extraction marks `bsig_at`, retry only after
  the file changes.
- FR-9: Corrupt/DRM-ed files → failed, scanning continues.
- FR-10: `web_asset`/`type_mismatch` flags preserved.

## Non-functional requirements

- Incremental: computed signatures are never recomputed while the file
  is unchanged.
- No new external processes — everything in-process (.NET only).
- Pairwise Jaccard via signature positions = O(sig²) per pair, no
  full-text comparison at match time.
- English CLI/log output.

## Acceptance criteria

- [ ] AC-1: Same text as `.epub` and `.fb2` (and `.pdf` where feasible)
       groups together cross-format; unrelated book does not.
- [ ] AC-2: Same title/author with no extractable text still groups via
       metadata rule; different-author books do not.
- [ ] AC-3: Second `similar` run does not re-extract (cache hit);
       `bsig_at` set.
- [ ] AC-4: `similar --json` carries `book_groups` with title/author/
       words/estimated similarity.
- [ ] AC-5: Truncated/corrupt `.epub` counted failed, run completes.
- [ ] AC-6: `dotnet test` green: normalization, shingle/MinHash Jaccard
       on synthetic texts, union-find; fixtures generated in-test
       (epub=zip, fb2=xml), no real book files committed.

## Out of scope

- OCR of scanned/image-only PDFs.
- DjVu/MOBI text extraction (metadata-only).
- Edition/language detection (different translation = different book,
  accepted as separate — low Jaccard anyway).
- "Which one to keep" ranking beyond size/mtime sort (FR-010).

## Dependencies

- `Phash/Clustering.cs` union-find (FR-006).
- PdfPig NuGet package (Apache-2.0).
- ffmpeg/ffprobe NOT involved.
