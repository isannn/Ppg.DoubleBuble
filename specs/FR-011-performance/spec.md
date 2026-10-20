# FR-011: Performance — scan throughput, incremental correctness, resume

Status: Approved

## Description

The scanner is already incremental in principle: unchanged files
(path + size + mtime) skip rehashing. What is missing is **evidence
and tuning**: no measured baseline, no guarantee hashing saturates
cores without drowning PostgreSQL, and no defined behavior when a
scan is interrupted mid-run (Ctrl+C, crash) — TouchAsync marks seen
files only at the end? correctness of partial scans must be pinned.

## Functional requirements

- `scan --benchmark` — reports files/sec, hashed bytes/sec, and the
  three phase times (enumerate / classify+verify / hash+upsert)
  separately; machine-readable with `--json`
- Parallelism tuning: hashing workers bounded by `parallelism` config
  (exists) and DB upserts batched at 500 rows (exists) — verify both
  actually apply under load; expose `--parallel N` CLI override
- Interruption semantics pinned and tested: cancelling mid-scan
  finishes the current file batch, marks the scan `interrupted`,
  and the NEXT scan re-hashes only files that were never written
  (their catalog rows are absent/stale, so they hash on first pass)
- Resume is implicit — no partial hash state is stored; an
  interrupted scan leaves the catalog valid (files seen so far are
  upserted, missing-marking is skipped for that scan)
- Web dashboard shows `interrupted` status distinctly (not "failed")

## Non-functional requirements

- Benchmark on the fixture corpus: repeat scan of unchanged files
  must hash zero files (prove incremental works), full rescan after
  `touch` of all files must rehash all (prove it is not sticky)
- No regression: cancellation mid-batch never corrupts catalog rows
  (single upsert transaction per batch already)
- Targets on dev corpus (~1-2k fixture + real roots): cold scan
  throughput documented in README; incremental scan &lt; 5% of cold time

## Acceptance criteria

- [ ] AC-1: `scan --benchmark` prints per-phase timings + rates
- [ ] AC-2: interrupted scan (SIGINT-equivalent CancellationToken)
      leaves catalog consistent; next scan completes normally
- [ ] AC-3: repeat scan rehashes 0 files; touch → rehashes all
- [ ] AC-4: `--parallel N` visibly bounds hashing concurrency
- [ ] AC-5: `dotnet test` green incl. interruption test

## Out of scope

- Distributed/remote scanning, io_uring-style async FS APIs
- Progress bars beyond the existing Spectre table
- Tuning PostgreSQL server-side (indexes stay per-migration review)
