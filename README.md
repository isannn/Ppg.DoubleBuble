# DoubleBuble

Дедупликатор файлов: фотографии, видео и электронные книги
(pdf, epub, djvu, fb2, mobi и др.). Находит точные и похожие
(near-duplicate) копии, группирует их и помогает безопасно удалить лишнее.

## Ссылки

- **Jira**: http://localhost:8080/projects/DB (ключ `DB`, kanban), первая фича — [DB-1](http://localhost:8080/browse/DB-1)
- **GitLab**: http://gitlab.ppg.com:8929/main/doublebuble (default branch `dev`)
- **Карточка проекта**: `D:\projects\hlam\vscode_agentic_experiments\ppg_projects\DoubleBuble\`
  (описание + индекс фич `features.md`)

## Подход к дедупу

| Тип | Точные дубли | Похожие дубли |
|-----|--------------|----------------|
| Фото | size + sha256 | perceptual hash (pHash/dHash), EXIF |
| Видео | size + sha256 | duration+resolution, pHash кадров (ffmpeg), аудио-фингерпринт |
| Книги | size + sha256 | метаданные (автор/название/ISBN), текстовые шинглы — кросс-формат |

Плюс сигналы по именам: Telegram-автосейв `name (n).ext`
(book.pdf ↔ book (1).pdf) — схожесть имён группирует кандидатов.

**Web-assets guard**: мелкие ресурсы сохранённых страниц (`*_files/`,
gif/css/js рядом с `.htm/.html`) не удаляются — страницы держат
относительные ссылки и сломаются. Вместо удаления — hardlinks к одному
inode либо пометка protected.

Результат — веб-страница с группами дублей (N≥2): предпросмотр
картинок и страниц книг (pdf/epub/djvu) для визуальной проверки,
чекбоксы выбора файлов на удаление.

Действия над дублями — только после ревью: quarantine/move/delete
с dry-run по умолчанию и журналом для undo.

## Использование

```bash
set DOUBLEBUBLE__ConnectionString=Host=localhost;Port=5433;Username=doublebuble;Password=...;Database=db_doublebuble

doublebuble db init                      # создать БД + накатить миграции (DbUp)
doublebuble roots add D:\books           # реестр корней
doublebuble roots list / remove <path>
doublebuble scan                         # обход корней → каталог PG
doublebuble db migrate / db status       # докатить миграции / проверить версию
```

Конфиг — `doublebuble.json` (дефолт `%APPDATA%\DoubleBuble\`,
переопределяется `--config`): roots, parallelism, exclusions,
таблица расширений→тип. Секреты — только env-переменными.

Скан: обход всех корней рекурсивно, классификация по расширению,
проверка по magic bytes (`type_mismatch`), стриминговый sha256,
инкрементальность (path+size+mtime без изменений → хэш не считается),
битые/недоступные файлы → `status=error`, скан не падает.

Билд: `dotnet build`, тесты: `dotnet test` (NUnit),
паблик: `dotnet publish -c Release -r win-x64 --self-contained
-p:PublishSingleFile=true` → `doublebuble.exe`.

## Стек

**.NET 9 / C#**: консоль `doublebuble` (scan/roots/dedup) +
ASP.NET Core + Blazor Server для веб-ревью; PostgreSQL-каталог
(postgres-central-srv :5433, БД `db_doublebuble`, Npgsql/Dapper); ImageSharp для
перцептивных хэшей. Внешние инструменты через subprocess:

- `ffmpeg`/`ffprobe` — метаданные и кадры видео
- **python-сайдкар** `tools/book_preview.py` — PyMuPDF: рендер
  страниц/обложек и метаданные pdf/epub/djvu → JSON в stdout

Сайдкар — тонкий скрипт: принимает путь файла, отдаёт JSON
(cover, pages, title/author/isbn); нужен только для книг.

## Процесс

Разработка по spec-driven design (см. `AGENTS.md`):
фича → `spec.md` → `plan.md` → `tasks.md` → код → MR → Jira.
Карточки Jira двигаются вместе с MR — вручную не трогать.
