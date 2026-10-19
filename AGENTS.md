# AGENTS.md — DoubleBuble

Конституция проекта: обязательные правила для агентов, работающих в этом
репозитории.

## Проект

- Назначение: дедупликатор фото/видео/электронных книг — точные и
  near-duplicate копии, группировка, безопасное удаление (quarantine +
  dry-run + undo)
- Стек (зафиксирован): **.NET 9 / C#** — консоль `doublebuble` (scan/
  roots/dedup) + ASP.NET Core + Blazor Server для веб-ревью; PostgreSQL-каталог — БД `db_doublebuble`
  на `postgres-central-srv` (:5433, Npgsql/Dapper); ImageSharp (pHash); subprocess:
  ffmpeg/ffprobe (видео) и **python-сайдкар** `tools/book_preview.py`
  (PyMuPDF — рендер/метаданные pdf/epub/djvu, JSON в stdout)
- Карточка проекта:
  `D:\projects\hlam\vscode_agentic_experiments\ppg_projects\DoubleBuble\`
  (описание, индекс фич `features.md`)
- Jira: http://localhost:8080/projects/DB — фича = story `DB-N`
- GitLab: http://gitlab.ppg.com:8929/main/doublebuble

## Spec-driven design (обязательно)

Вся работа идёт через спеки в `specs/`:

```
specs/FR-xxx-<slug>/
├── spec.md   — что/зачем: описание, ФТ, НФТ, критерии приёмки
├── plan.md   — как: подход, затрагиваемые файлы, зависимости
└── tasks.md  — декомпозиция на task-N
```

- **Не пиши код без аппрувнутой spec.md** (статус `Approved` в шапке файла).
- Фазы строго по порядку: spec → аппрув → plan → аппрув → tasks → implement.
- Требования поменялись — сначала правь spec.md, потом код. Не молча.
- После мержа фичи `specs/FR-xxx-*/` остаются в репо как документация.

## Git-flow (обязательно)

- `main` — стабильная, `dev` — интеграционная (default). **Никогда не
  коммить напрямую в `main` или `dev`.**
- Ветка фичи: `features/FR-xxx-<slug>` — от `dev`; spec/plan/tasks
  коммитятся в неё первыми.
- Ветка задачи: `tasks/task-N-<slug>` — от ветки фичи. `N` — глобальный
  счётчик задач проекта.
- Фича без задач — работа прямо в ветке фичи.
- Мержи только через MR и только снизу вверх:
  `tasks/*` → `features/*` → `dev` → (релиз) `main`.
- Коммиты: `<type>: <что сделано>`, type = feat/fix/refactor/docs/test/chore;
  ссылка на Jira-ключ (`DB-N`) в теле коммита — GitLab сам проставит
  комментарий в карточку (Jira integration включена).

## Данные (критично)

- Дедуп-операции необратимы для данных пользователя: **delete — только
  через quarantine** (перенос в отдельную папку), никогда прямое удаление.
- Любое действие над файлами — dry-run по умолчанию, журнал операций
  для undo.
- Тестовые корпуса файлов — в `_fixtures/` или генерятся; реальные
  пользовательские коллекции в репо не коммитить.

## Код

- `DoubleBuble.sln`: `src/DoubleBuble.Cli` (консоль), `src/DoubleBuble.Core`
  (сканер, каталог, матчеры), `src/DoubleBuble.Web` (ревью UI),
  `tools/book_preview.py` (сайдкар, вызывается Process-ом из Core)
- Nullable reference types, `file-scoped` namespace, records для моделей
- Комментарии в коде и README — на английском; консольный вывод/логи,
  spec/plan/tasks — на русском
- Конфиг — `appsettings`/json: корни сканирования, правила, пороги —
  не в коде
- Сайдкар-контракт: python-скрипт читает путь файла argv, отдаёт JSON
  в stdout (cover_path, pages_rendered, metadata); ошибки — stderr +
  exit≠0. Путь к python — из конфига (дефолт `python` в PATH)
- Проверка: `dotnet build`; тесты на сканер/матчер — синтетические
  корпуса (xunit), сайдкар — `python -m py_compile` + smoke-прогон
- Файлы от пользователя → `_inbox/` (не удалять), скриншоты → `_shots/`

## Нефункциональные требования (дефолтные)

- Инкрементальное сканирование: кэш хэшей в PostgreSQL, повторный прогон
  не пересчитывает неизменённые файлы
- Сканер не падает на битых/недоступных файлах — ошибка в каталог
  (`status=error`), обход продолжается
- Логирование `INFO`, формат `%(asctime)s %(name)s %(levelname)s %(message)s`

## Jira

- Фича = story `DB-N`, задача = subtask. Статусы карточек двигает
  агент вместе с работой: старт фичи → In Progress, мерж фичи в dev → Done.
- В карточку добавляются ссылки: remote link на каждый MR фичи/тасков
  + комментарий при частичном покрытии другой карточки.

## Полезное

- .NET SDK 9.0.308 установлен (+8/7/3.1); Python — системный 3.11.8
  (`python` в PATH), PyMuPDF 1.28.2 уже установлен — сайдкар считает
  его доступным по `python`. ffmpeg/ffprobe 7.1.1 в PATH.
- hermes-venv python сломан — системный python использовать.
