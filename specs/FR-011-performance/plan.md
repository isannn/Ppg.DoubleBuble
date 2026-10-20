# FR-011 plan — performance

## Current state (verified)

- ScannerService already: bounded channel writer, Parallel.ForEachAsync
  on _cfg.Parallelism, 500-row flush batches, OperationCanceledException
  → `aborted` status + MarkMissing skipped + batch tail flushed.
- Missing: per-phase timings, --parallel override, interruption tests,
  benchmark mode.

## Core

- `ScanStats` += per-phase durations: `EnumerateMs`, `HashMs`,
  `UpsertMs` — Stopwatch accumulation inside ProcessFile (per file:
  enumerate is the enumerator cost, hash is HashFile timing; DB time is
  the writer's upsert/touch elapsed, approximated by summing flush
  durations — documented as approximate).
- `ScanReport` — wraps ScanStats + throughput derivations
  (files/sec, hashed bytes/sec); `scan --benchmark` renders the
  extended table, `--json` serializes it.
- `--parallel N`: AppConfig clone with Parallelism override for that
  run (cfg is mutable — just set before scanner construction).
- Status naming: keep existing `aborted` DB value; CLI table and web
  dashboard map it to the word "interrupted" for display only —
  zero migration churn.
- Interruption test: FakeCatalog + CancellationTokenSource cancelled
  mid-enumeration → assert status=aborted, rows written up to cancel
  point stay, MarkMissing NOT called (already the behavior — the test
  pins it).

## CLI

- `scan --benchmark [--json] [--parallel N]` — same pipeline, extended
  summary: total files, files/sec, hashed bytes/sec, phase rows.
- `--parallel` also valid without --benchmark.

## Tests

- Benchmark accumulation: known values → derived rates correct.
- Cancel mid-run via FakeCatalog → status aborted, catalog valid,
  missing=0.
- --parallel N: ParallelOptions receives N (assert via ctor of
  ScannerService? — expose MaxDegree as ctor param / verified via
  measurable concurrency counter test with slow hash stub).
- Incremental proof: FakeCatalog with unchanged known rows → 0 hashed;
  stale mtime → rehashed (ScannerTests already partly covers; extend).

## Tasks

- task-23 `tasks/task-23-perf-core` — phase timing fields, benchmark
  report model, --parallel plumbing, cancellation test, 145+→green
- task-24 `tasks/task-24-perf-cli` — --benchmark table+json, aborted→
  "interrupted" label CLI+web, README numbers, live smoke
