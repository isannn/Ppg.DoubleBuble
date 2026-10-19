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

Пользователь ведёт список папок-корней для сканирования
(`roots add/remove/list`, хранится в конфиге); сканер обходит
все корни и группирует дубли в т.ч. между разными папками.

## Стек (предложение)

Python 3.11+, SQLite-каталог, CLI (typer/click); Pillow+imagehash,
ffmpeg/ffprobe для видео, PyMuPDF/ebooklib для книг.
Финальный стек фиксируется в `specs/FR-001-*/spec.md`.

## Процесс

Разработка по spec-driven design (см. `AGENTS.md`):
фича → `spec.md` → `plan.md` → `tasks.md` → код → MR → Jira.
Карточки Jira двигаются вместе с MR — вручную не трогать.
