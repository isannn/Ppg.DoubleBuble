-- FR-002: partial index for exact-duplicate grouping queries
create index if not exists idx_files_dup on files (size_bytes, sha256)
    where status = 'ok' and sha256 is not null;
