# FR-001: технический план

## Подход

**Решение** `DoubleBuble.sln` (.NET 9): `DoubleBuble.Cli` — тонкий вход на
`Microsoft.Extensions.Hosting` (DI + logging + options), команды через
`System.CommandLine`; вся логика в `DoubleBuble.Core`. Тесты — NUnit.

**Конфиг**: единый файл `doublebuble.json` (дефолт `./doublebuble.json`,
переопределяется `--config`): `roots[]`, `parallelism`, `exclusions[]`,
таблица `extensions{type→[ext]}`, `hash_other`. Секрет — строка PG —
**не в json**: env `DOUBLEBUBLE__ConnectionString` (options pattern,
env имеет приоритет). Команды `roots` правят json через `JsonNode` —
остальные поля не трогают; `doublebuble.local.json` в .gitignore.

**Схема БД** — миграции через **DbUp** (`dbup-postgresql`):
версионные скрипты `src/DoubleBuble.Core/db/Migrations/0001_init.sql` (embedded ресурс — едет внутри exe), `0002_*.sql`… —
embedded resources; журнал применённых — таблица `schemaversions`,
DbUp гоняет только недостающие, каждый скрипт в транзакции.
Команды: `db migrate` (накатить недостающие) — `db init` для новой
базы = создать БД + прогнать все миграции; `scan` при старте
проверяет версию и просит `db migrate`, если схема отстала.
Монолитного schema.sql нет — схема = цепочка миграций; `0001_init.sql`
создаёт:

```sql
scans(id pk, started_at, finished_at, status running|ok|aborted,
      total/new/changed/unchanged/missing/errors/type_mismatch counters)

files(id pk, path text unique,        -- нормализованный абс. путь
      root text not null,             -- корень, породивший запись
      name, ext, file_type photo|video|ebook|other,
      size_bytes bigint, mtime timestamptz,
      sha256 bytea,                   -- null для other/не хэшированных
      status ok|error|missing,
      type_mismatch bool,             -- AC-6: флаг, не статус
      error_message,
      first_seen_scan, last_seen_scan, updated_at)
  indexes: file_type, sha256 (partial), size_bytes

scan_errors(id pk, scan_id fk, path, message)  -- ошибки уровня папок/корней
```

`root` в files нужен, чтобы `missing` ставился только в пределах
**текущих** корней — удалённый из конфига корень не должен помечать
свои файлы пропавшими.

**Пайплайн скана** (Channels, producer/consumer):
enum-файлов (SequentialWalk по корням, отсев по exclusions) →
diff с каталогом (path+size+mtime) → hash-воркеры (N из конфига,
стриминг sha256 + чтение первых байт для сигнатуры) → db-писатель
(batched upsert по 500, транзакция). Счётчики в `scans` в конце.
Ctrl+C → CancellationToken, скан помечается `aborted`, батчи уже
закоммичены — следующий прогон добирает (инкрементальность).

**Каталог за интерфейсом** `ICatalog` — unit-тесты на in-memory fake;
PG-интеграция отдельным тестом `[Category("pg")]`, не гоняется по
умолчанию.

**Magic bytes** (ФТ-6) — таблица сигнатур в коде:

| ext | сигнатура |
|---|---|
| pdf | `%PDF-` |
| png/jpg/gif/webp/tiff | стандартные префиксы |
| mp4/mov/m4v/heic | `ftyp` @4 (+brand для heic) |
| mkv/webm | EBML `1A45DFA3`; avi — `RIFF..AVI ` |
| djvu | `AT&TFORM`+`DJVU/DJVM` |
| epub | `PK` + entry `mimetype`=application/epub+zip |
| mobi/azw3 | PalmDB `BOOKMOBI` @60; fb2 — `<?xml`/`<FictionBook` |
| прочие (raw, heic-бренды…) | без надёжной сигнатуры — проверка пропускается, mismatch не ставится |

mismatch → `type_mismatch=true`, `status=ok`, sha256 считается.

## Затрагиваемые компоненты

- `DoubleBuble.sln`, `src/DoubleBuble.Cli/{Program.cs}`, `src/DoubleBuble.Core/**` — создаются
- `Core/Config/AppConfig.cs`, `Core/Catalog/{Db,FileRepository,ScanRepository,ICatalog}.cs`,
  `Core/Scan/{FileEnumerator,Classifier,SignatureVerifier,Hasher,ScannerService}.cs` — новые
- `src/DoubleBuble.Core/db/Migrations/0001_init.sql` (embedded ресурс — едет внутри exe), `tests/DoubleBuble.Tests/**` — новые
- `.gitignore` — `doublebuble.local.json`, `_fixtures/`
- `README.md` — команды build/run/scan

## Зависимости

NuGet (все давно стабильные): `Npgsql`, `Dapper`, `dbup-postgresql`,
`Microsoft.Extensions.{Hosting,Configuration.Json,Logging.Console}`,
`System.CommandLine` (beta5), `NUnit`+adapter+`Microsoft.NET.Test.Sdk`.
Инфраструктура: БД `db_doublebuble` на postgres-central-srv — создана.

## Риски / открытые вопросы

- zip-контейнеры (epub vs docx): только epub получает проверку через
  entry `mimetype`; остальные zip-based — без проверки, false-mismatch
  исключён.
- fb2/mobi эвристики — может быть редкий false-positive → mismatch
  это флаг, не блок; уточним по реальным данным.
- Windows-пути case-insensitive: перед записью — `Path.GetFullPath`
  + единый регистр диска; уникальность path в БД — по точному тексту.
- Перезапись json убивает комменты — фиксируем формат файла без
  комментариев как контракт.

## Установка / деплой

- Артефакт: `dotnet publish -c Release -r win-x64 --self-contained
  -p:PublishSingleFile=true` → один `doublebuble.exe` в
  `D:\apps\doublebuble\` (папка в PATH или вызов по полному пути).
- Конфиг — вне exe-папки: `%APPDATA%\DoubleBuble\doublebuble.json`
  (дефолт пути `--config`), переживает обновление бинаря.
- Апгрейд: publish поверх старого exe → `doublebuble db migrate`.
- Веб-ревью (FR-008) — тот же exe поднимает Kestrel+Blazor Server
  на localhost командой `review`, без IIS.
- Внешние зависимости на машине (ffmpeg, python+PyMuPDF) деплой не
  трогает — пути в конфиге. CI-пайплайн пока нет — publish ручной.

## Декомпозиция (превью tasks.md)

1. task-1: sln + проекты + конфиг + `roots` + `db init/migrate` + 0001_init.sql
2. task-2: classifier + signature verifier + unit-тесты
3. task-3: pipeline скана + инкрементальность + ошибки + сводка
4. task-4: nunit-прогон на синтетическом корпусе + README
