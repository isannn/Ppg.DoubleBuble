create table if not exists scans (
    id            bigint generated always as identity primary key,
    started_at    timestamptz not null default now(),
    finished_at   timestamptz,
    status        text not null default 'running',  -- running | ok | aborted
    total_files   int not null default 0,
    new_files     int not null default 0,
    changed_files int not null default 0,
    unchanged     int not null default 0,
    missing       int not null default 0,
    errors        int not null default 0,
    type_mismatch int not null default 0
);

create table if not exists files (
    id              bigint generated always as identity primary key,
    path            text not null unique,           -- normalized absolute path
    root            text not null,                  -- scan root that produced the record
    name            text not null,
    ext             text not null default '',
    file_type       text not null,                  -- photo | video | ebook | other
    size_bytes      bigint not null,
    mtime_ticks     bigint not null,                -- FileTimeUtc ticks: exact roundtrip, no TZ issues
    sha256          bytea,                          -- null for other/unhashed
    status          text not null default 'ok',     -- ok | error | missing
    type_mismatch   boolean not null default false,
    error_message   text,
    first_seen_scan bigint not null references scans(id),
    last_seen_scan  bigint not null references scans(id),
    updated_at      timestamptz not null default now()
);

create index if not exists ix_files_type on files (file_type);
create index if not exists ix_files_sha256 on files (sha256) where sha256 is not null;
create index if not exists ix_files_size on files (size_bytes);

create table if not exists scan_errors (
    id       bigint generated always as identity primary key,
    scan_id  bigint not null references scans(id),
    path     text not null,
    message  text not null
);
create index if not exists ix_scan_errors_scan on scan_errors (scan_id);
