-- FR-009: operation journal — append-only, drives undo
create table if not exists operations (
    id          bigint generated always as identity primary key,
    started_at  timestamptz not null default now(),
    finished_at timestamptz,
    kind        text not null,          -- quarantine | hardlink | undo
    status      text not null default 'running',  -- running | done | partial | failed | undone
    note        text
);

create table if not exists operation_items (
    id          bigint generated always as identity primary key,
    op_id       bigint not null references operations(id),
    source_path text not null,
    target_path text,
    kind        text not null,          -- move | hardlink | restore
    status      text not null default 'pending',  -- pending | moved | linked | restored | skipped | failed | refused
    error       text
);

create index if not exists operation_items_op_idx on operation_items (op_id);
