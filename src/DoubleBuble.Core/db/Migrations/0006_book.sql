-- FR-007: ebook metadata + MinHash text fingerprint
alter table files
    add column book_title text,
    add column book_author text,
    add column book_year integer,
    add column book_words integer,
    add column bsig bigint[],
    add column bsig_at timestamptz;

create index files_book_pending_idx on files (id)
    where file_type = 'ebook' and status = 'ok';
