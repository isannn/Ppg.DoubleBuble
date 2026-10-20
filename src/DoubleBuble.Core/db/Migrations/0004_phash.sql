-- FR-005: perceptual hash + EXIF for photo near-duplicate detection
alter table files add column if not exists phash bigint;
alter table files add column if not exists phash_at timestamptz;
alter table files add column if not exists exif_date timestamptz;
alter table files add column if not exists exif_camera text;

create index if not exists files_phash_pending
    on files(id)
    where file_type = 'photo' and status = 'ok' and phash is null;
