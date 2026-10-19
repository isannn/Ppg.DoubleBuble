# FR-001: задачи

N — глобальный счётчик задач по проекту. Ветка задачи: `tasks/task-N-<slug>`
от `features/FR-001-file-scanner`; закрывается MR обратно в ветку фичи.

| # | Ветка | Задача | Статус |
|---|-------|--------|--------|
| task-1 | `tasks/task-1-skeleton` | Каркас: `DoubleBuble.sln` (Cli/Core/Tests-NUnit), конфиг `doublebuble.json` (+`--config`, env `DOUBLEBUBLE__ConnectionString`), команды `roots list/add/remove`, `db init`/`db migrate` на DbUp + `db/migrations/0001_init.sql` (scans/files/scan_errors), `dotnet build` зелёный | TODO |
| task-2 | `tasks/task-2-classifier` | `Classifier` (ext→photo/video/ebook/other из конфига) + `SignatureVerifier` (magic bytes по таблице плана; zip/xml-эвристики epub/fb2/mobi; типы без сигнатуры — пропуск), NUnit-тесты на сигнатуры и классификацию | TODO |
| task-3 | `tasks/task-3-scanner` | `ScannerService`: обход корней (exclusions), diff по path+size+mtime, параллельный streaming sha256, batched upsert через `ICatalog`, статусы ok/error/missing/type_mismatch, `scan_errors`, сводка в консоль, Ctrl+C → aborted | TODO |
| task-4 | `tasks/task-4-e2e` | Интеграция на синтетическом корпусе (`_fixtures/`): полный прогон + повторный инкрементальный + переименованный txt→pdf; проверка всех AC; README (build/run/scan) | TODO |
