-- FR-006: video fingerprint (ffprobe + 4 frame pHashes) for near-dup detection
alter table files add column if not exists duration_seconds double precision;
alter table files add column if not exists resolution text;        -- "WxH"
alter table files add column if not exists video_codec text;
alter table files add column if not exists vphash bigint[];        -- 4 slot hashes
alter table files add column if not exists vphash_at timestamptz;  -- attempt marker

create index if not exists files_video_pending
    on files(id)
    where file_type = 'video' and status = 'ok' and vphash is null;
