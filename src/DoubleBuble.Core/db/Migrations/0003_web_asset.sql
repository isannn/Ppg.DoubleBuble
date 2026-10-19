-- FR-004: web-asset guard flag + scan counter
alter table files add column if not exists is_web_asset boolean not null default false;
alter table scans add column if not exists web_assets bigint not null default 0;
