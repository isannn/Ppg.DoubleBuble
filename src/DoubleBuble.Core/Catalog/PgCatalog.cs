using Dapper;
using Npgsql;

namespace DoubleBuble.Core.Catalog;

/// <summary>PostgreSQL catalog via Dapper.</summary>
public sealed class PgCatalog : ICatalog
{
    private const int BatchSize = 500;

    private const string BeginScanSql =
        "insert into scans default values returning id";

    private const string LoadKnownSql =
        "select path, size_bytes, mtime_ticks, sha256, status from files where root = any(@roots)";

    private const string UpsertSql = """
        insert into files(path, root, name, ext, file_type, size_bytes, mtime_ticks, sha256,
                          status, type_mismatch, error_message, is_web_asset,
                          first_seen_scan, last_seen_scan)
        values(@Path, @Root, @Name, @Ext, @FileType, @SizeBytes, @MtimeTicks, @Sha256,
               @Status, @TypeMismatch, @ErrorMessage, @IsWebAsset, @scanId, @scanId)
        on conflict (path) do update set
            root=@Root, name=@Name, ext=@Ext, file_type=@FileType,
            size_bytes=@SizeBytes, mtime_ticks=@MtimeTicks, sha256=@Sha256,
            status=@Status, type_mismatch=@TypeMismatch, error_message=@ErrorMessage,
            is_web_asset=@IsWebAsset, last_seen_scan=@scanId, updated_at=now()
        """;

    private const string TouchSql =
        "update files set last_seen_scan=@scanId, status='ok', error_message=null where path = any(@paths)";

    private const string MarkMissingSql = """
        update files set status='missing', updated_at=now()
        where root = any(@roots) and last_seen_scan < @scanId and status <> 'missing'
        """;

    private const string OrphanRootsSql = """
        select root, count(*)::bigint as files, coalesce(sum(size_bytes),0)::bigint as bytes
        from files where not (root = any(@activeRoots))
        group by root order by root
        """;

    private const string MarkOrphansMissingSql = """
        update files set status='missing', updated_at=now()
        where root = any(@roots) and status <> 'missing'
        """;

    private const string MarkPathsMissingSql = """
        update files set status='missing', updated_at=now()
        where path = any(@paths) and status <> 'missing'
        """;

    private const string PruneMissingSql = "delete from files where status='missing'";

    private const string LogErrorSql =
        "insert into scan_errors(scan_id, path, message) values(@scanId, @path, @message)";

    private const string LoadDuplicatesSql = """
        with g as (
            select size_bytes, sha256
            from files
            where status = 'ok' and sha256 is not null
              and (@fileType is null or file_type = @fileType)
              and size_bytes >= @minSize
            group by size_bytes, sha256
            having count(*) > 1
        )
        select f.path, f.name, f.ext, f.file_type, f.size_bytes, f.type_mismatch, f.sha256,
               f.is_web_asset, f.mtime_ticks
        from files f
        join g on g.size_bytes = f.size_bytes and g.sha256 = f.sha256
        where f.status = 'ok'
        order by f.size_bytes desc, f.path
        """;

    private const string LoadNameRowsSql = """
        select path, name, ext, file_type, size_bytes, type_mismatch, sha256, is_web_asset,
               mtime_ticks
        from files
        where status = 'ok'
          and (@fileType is null or file_type = @fileType)
          and size_bytes >= @minSize
        order by path
        """;

    private const string LoadPendingPhotosSql = """
        select path from files
        where file_type = 'photo' and status = 'ok' and phash is null
          and (phash_at is null or phash_at < updated_at)
        order by id
        limit @batchSize
        """;

    private const string SavePhashSql = """
        update files set phash=@Hash, phash_at=now(),
            exif_date=@ExifDate, exif_camera=@ExifCamera
        where path=@Path
        """;

    private const string FailPhashSql =
        "update files set phash_at=now() where path=@Path";

    private const string LoadPhotoRowsSql = """
        select path, name, ext, size_bytes, mtime_ticks, phash,
               exif_date, exif_camera, type_mismatch, is_web_asset
        from files
        where file_type = 'photo' and status = 'ok' and phash is not null
          and size_bytes >= @minSize
        order by path
        """;

    private const string LoadPendingVideosSql = """
        select path from files
        where file_type = 'video' and status = 'ok' and vphash is null
          and (vphash_at is null or vphash_at < updated_at)
        order by id
        limit @batchSize
        """;

    private const string SaveVideoPrintSql = """
        update files set duration_seconds=@DurationSeconds, resolution=@Resolution,
            video_codec=@Codec, vphash=@Hashes, vphash_at=now()
        where path=@Path
        """;

    private const string FailVideoPrintSql =
        "update files set vphash_at=now() where path=@Path";

    private const string LoadVideoRowsSql = """
        select path, name, ext, size_bytes, mtime_ticks,
               duration_seconds, resolution, video_codec, vphash,
               type_mismatch, is_web_asset
        from files
        where file_type = 'video' and status = 'ok' and vphash is not null
          and size_bytes >= @minSize
        order by path
        """;

    private const string LoadPendingBooksSql = """
        select path from files
        where file_type = 'ebook' and status = 'ok' and bsig is null
          and (bsig_at is null or bsig_at < updated_at)
        order by id
        limit @batchSize
        """;

    private const string SaveBookSigSql = """
        update files set book_title=@Title, book_author=@Author, book_year=@Year,
            book_words=@Words, bsig=@Signature, bsig_at=now()
        where path=@Path
        """;

    private const string FailBookSigSql =
        "update files set bsig_at=now() where path=@Path";

    private const string StatsTypesSql = """
        select file_type, status, count(*) as cnt, coalesce(sum(size_bytes),0) as bytes
        from files
        group by file_type, status
        order by file_type, status
        """;

    private const string StatsScanSql = """
        select id, started_at, finished_at, status, total_files,
               new_files, changed_files, errors, web_assets
        from scans order by id desc limit 1
        """;

    private const string LoadBookRowsSql = """
        select path, name, ext, size_bytes, mtime_ticks,
               book_title, book_author, book_year, book_words, bsig,
               type_mismatch, is_web_asset
        from files
        where file_type = 'ebook' and status = 'ok' and bsig_at is not null
          and size_bytes >= @minSize
        order by path
        """;

    private const string FinishScanSql = """
        update scans set finished_at=now(), status=@status,
            total_files=@Total, new_files=@New, changed_files=@Changed,
            unchanged=@Unchanged, missing=@Missing, errors=@Errors, type_mismatch=@TypeMismatch,
            web_assets=@WebAssets
        where id=@scanId
        """;

    private readonly string _connectionString;

    public PgCatalog(string connectionString)
    {
        _connectionString = connectionString;
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    public async Task<long> BeginScanAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        return await conn.ExecuteScalarAsync<long>(
            new CommandDefinition(BeginScanSql, cancellationToken: ct));
    }

    public async Task<Dictionary<string, KnownFile>> LoadKnownAsync(IReadOnlyList<string> roots, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<KnownRow> rows = await conn.QueryAsync<KnownRow>(
            new CommandDefinition(LoadKnownSql, new { roots }, cancellationToken: ct));
        return rows.ToDictionary(
            row => row.path,
            row => new KnownFile(row.size_bytes, row.mtime_ticks, row.sha256,
                Enum.Parse<FileStatus>(row.status, ignoreCase: true)),
            StringComparer.OrdinalIgnoreCase);
    }

    public async Task UpsertAsync(IReadOnlyList<FileRecord> files, long scanId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        foreach (FileRecord[] chunk in files.Chunk(BatchSize))
        {
            ct.ThrowIfCancellationRequested();
            await using var tx = await conn.BeginTransactionAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition(UpsertSql,
                chunk.Select(file => new
                {
                    file.Path,
                    file.Root,
                    file.Name,
                    file.Ext,
                    file.FileType,
                    file.SizeBytes,
                    file.MtimeTicks,
                    file.Sha256,
                    Status = file.Status.ToString().ToLowerInvariant(),
                    file.TypeMismatch,
                    file.ErrorMessage,
                    file.IsWebAsset,
                    scanId
                }),
                transaction: tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
        }
    }

    public async Task TouchAsync(IReadOnlyList<string> paths, long scanId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        foreach (string[] chunk in paths.Chunk(BatchSize))
        {
            ct.ThrowIfCancellationRequested();
            await conn.ExecuteAsync(new CommandDefinition(TouchSql,
                new { paths = chunk, scanId }, cancellationToken: ct));
        }
    }

    public async Task<long> MarkMissingAsync(IReadOnlyList<string> roots, long scanId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(MarkMissingSql,
            new { roots, scanId }, cancellationToken: ct));
    }

    public async Task<List<OrphanRoot>> LoadOrphanRootsAsync(IReadOnlyList<string> activeRoots, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<OrphanRoot> rows = await conn.QueryAsync<OrphanRoot>(
            new CommandDefinition(OrphanRootsSql, new { activeRoots }, cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<long> MarkOrphansMissingAsync(IReadOnlyList<string> roots, CancellationToken ct = default)
    {
        if (roots.Count == 0)
        {
            return 0;
        }
        await using var conn = await OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(MarkOrphansMissingSql,
            new { roots }, cancellationToken: ct));
    }

    public async Task<long> MarkPathsMissingAsync(IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        if (paths.Count == 0)
        {
            return 0;
        }
        await using var conn = await OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(MarkPathsMissingSql,
            new { paths = paths.ToArray() }, cancellationToken: ct));
    }

    public async Task<long> PruneMissingAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(PruneMissingSql, cancellationToken: ct));
    }

    public async Task LogErrorAsync(long scanId, string path, string message, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(LogErrorSql,
            new { scanId, path, message }, cancellationToken: ct));
    }

    public async Task FinishScanAsync(long scanId, ScanStats stats, string status, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(FinishScanSql,
            new
            {
                scanId,
                status,
                stats.Total,
                stats.New,
                stats.Changed,
                stats.Unchanged,
                stats.Missing,
                stats.Errors,
                stats.TypeMismatch,
                stats.WebAssets
            },
            cancellationToken: ct));
    }

    public async Task<List<Dedup.DupRow>> LoadDuplicatesAsync(string? fileType = null, long minSize = 0,
        CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<DupMemberRow> rows = await conn.QueryAsync<DupMemberRow>(
            new CommandDefinition(LoadDuplicatesSql, new { fileType, minSize }, cancellationToken: ct));
        return rows
            .Select(row => new Dedup.DupRow(
                row.path, row.name, row.ext, row.file_type,
                row.size_bytes, row.type_mismatch, row.sha256!, row.is_web_asset,
                row.mtime_ticks))
            .ToList();
    }

    public async Task<List<Dedup.DupRow>> LoadNameRowsAsync(string? fileType = null, long minSize = 0,
        CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<DupMemberRow> rows = await conn.QueryAsync<DupMemberRow>(
            new CommandDefinition(LoadNameRowsSql, new { fileType, minSize }, cancellationToken: ct));
        return rows
            .Select(row => new Dedup.DupRow(
                row.path, row.name, row.ext, row.file_type,
                row.size_bytes, row.type_mismatch, row.sha256, row.is_web_asset,
                row.mtime_ticks))
            .ToList();
    }

    public async Task<List<string>> LoadPendingPhotoPathsAsync(int batchSize, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<string> rows = await conn.QueryAsync<string>(
            new CommandDefinition(LoadPendingPhotosSql, new { batchSize }, cancellationToken: ct));
        return rows.ToList();
    }

    public async Task SavePhashesAsync(IReadOnlyList<Phash.PhashSave> hashes,
        IReadOnlyList<string> failedPaths, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(SavePhashSql,
            hashes.Select(hash => new
            {
                hash.Path,
                hash.Hash,
                ExifDate = hash.ExifDate?.ToUniversalTime(),
                hash.ExifCamera
            }),
            cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(FailPhashSql,
            failedPaths.Select(path => new { Path = path }),
            cancellationToken: ct));
    }

    public async Task<List<Phash.PhotoRow>> LoadPhotoRowsAsync(long minSize = 0, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<PhotoMemberRow> rows = await conn.QueryAsync<PhotoMemberRow>(
            new CommandDefinition(LoadPhotoRowsSql, new { minSize }, cancellationToken: ct));
        return rows
            .Select(row => new Phash.PhotoRow(
                row.path, row.name, row.ext,
                row.size_bytes, row.mtime_ticks, row.phash,
                row.exif_date, row.exif_camera,
                row.type_mismatch, row.is_web_asset))
            .ToList();
    }

    public async Task<List<string>> LoadPendingVideoPathsAsync(int batchSize, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<string> rows = await conn.QueryAsync<string>(
            new CommandDefinition(LoadPendingVideosSql, new { batchSize }, cancellationToken: ct));
        return rows.ToList();
    }

    public async Task SaveVideoPrintsAsync(IReadOnlyList<Video.VideoPrint> prints,
        IReadOnlyList<string> failedPaths, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(SaveVideoPrintSql,
            prints.Select(print => new
            {
                print.Path,
                print.DurationSeconds,
                print.Resolution,
                print.Codec,
                print.Hashes
            }),
            cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(FailVideoPrintSql,
            failedPaths.Select(path => new { Path = path }),
            cancellationToken: ct));
    }

    public async Task<List<Video.VideoRow>> LoadVideoRowsAsync(long minSize = 0, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<VideoMemberRow> rows = await conn.QueryAsync<VideoMemberRow>(
            new CommandDefinition(LoadVideoRowsSql, new { minSize }, cancellationToken: ct));
        return rows
            .Select(row => new Video.VideoRow(
                row.path, row.name, row.ext,
                row.size_bytes, row.mtime_ticks,
                row.duration_seconds, row.resolution, row.video_codec, row.vphash,
                row.type_mismatch, row.is_web_asset))
            .ToList();
    }

    public async Task<List<string>> LoadPendingBookPathsAsync(int batchSize, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<string> rows = await conn.QueryAsync<string>(
            new CommandDefinition(LoadPendingBooksSql, new { batchSize }, cancellationToken: ct));
        return rows.ToList();
    }

    private static string? StripNul(string? value)
    {
        return value?.Replace("\0", string.Empty);
    }

    public async Task SaveBookSigsAsync(IReadOnlyList<Books.BookSig> sigs,
        IReadOnlyList<string> failedPaths, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(SaveBookSigSql,
            sigs.Select(sig => new
            {
                sig.Path,
                Title = StripNul(sig.Meta.Title),
                Author = StripNul(sig.Meta.Author),
                sig.Meta.Year,
                sig.Meta.Words,
                sig.Signature
            }),
            cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(FailBookSigSql,
            failedPaths.Select(path => new { Path = path }),
            cancellationToken: ct));
    }

    public async Task<List<Books.BookRow>> LoadBookRowsAsync(long minSize = 0, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<BookMemberRow> rows = await conn.QueryAsync<BookMemberRow>(
            new CommandDefinition(LoadBookRowsSql, new { minSize }, cancellationToken: ct));
        return rows
            .Select(row => new Books.BookRow(
                row.path, row.name, row.ext,
                row.size_bytes, row.mtime_ticks,
                row.book_title, row.book_author, row.book_year, row.book_words, row.bsig,
                row.type_mismatch, row.is_web_asset))
            .ToList();
    }

    public async Task<CatalogStats> LoadStatsAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<TypeStatRow> typeRows = await conn.QueryAsync<TypeStatRow>(
            new CommandDefinition(StatsTypesSql, cancellationToken: ct));
        IEnumerable<ScanSummaryRow> scanRows = await conn.QueryAsync<ScanSummaryRow>(
            new CommandDefinition(StatsScanSql, cancellationToken: ct));
        var types = typeRows
            .Select(row => new TypeStat(row.file_type, Enum.Parse<FileStatus>(row.status, ignoreCase: true),
                row.cnt, row.bytes))
            .ToList();
        ScanSummary? scan = scanRows.Select(row => new ScanSummary(
            row.id, row.started_at, row.finished_at, row.status,
            row.total_files, row.new_files, row.changed_files, row.errors, row.web_assets))
            .FirstOrDefault();
        return new CatalogStats(types, scan);
    }

    private const string LoadActionableSql =
        "select path, status, is_web_asset, sha256 from files where path = any(@paths)";

    private const string InsertOpSql =
        "insert into operations(kind) values(@kind) returning id";

    private const string InsertItemSql =
        "insert into operation_items(op_id, source_path, target_path, kind, status, error) " +
        "values(@opId, @source, @target, @kind, @status, @error) returning id";

    private const string UpdateItemSql =
        "update operation_items set target_path=@target, status=@status, error=@error where id=@id";

    private const string FinishOpSql =
        "update operations set finished_at=now(), status=@status where id=@id";

    private const string LoadOpsSql =
        "select id, kind, status, started_at, finished_at from operations order by id desc";

    private const string LoadOpSql =
        "select id, kind, status, started_at, finished_at from operations where id=@id";

    private const string LoadItemsSql =
        "select id, source_path, target_path, status, error from operation_items where op_id=@opId order by id";

    public async Task<Dictionary<string, ActionableFile>> LoadActionableAsync(
        IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<ActionableRow> rows = await conn.QueryAsync<ActionableRow>(
            new CommandDefinition(LoadActionableSql, new { paths = paths.ToArray() }, cancellationToken: ct));
        return rows.ToDictionary(
            row => row.path,
            row => new ActionableFile(
                Enum.Parse<FileStatus>(row.status, ignoreCase: true), row.is_web_asset, row.sha256));
    }

    public async Task<(long OpId, IReadOnlyList<long> ItemIds)> InsertOperationAsync(
        Actions.ActionKind kind, IReadOnlyList<Actions.ActionItem> items,
        CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        long opId = await conn.ExecuteScalarAsync<long>(
            new CommandDefinition(InsertOpSql,
                new { kind = kind.ToString().ToLowerInvariant() }, cancellationToken: ct));
        var ids = new List<long>(items.Count);
        foreach (Actions.ActionItem item in items)
        {
            long itemId = await conn.ExecuteScalarAsync<long>(
                new CommandDefinition(InsertItemSql,
                    new
                    {
                        opId,
                        source = item.Source,
                        target = item.Target,
                        kind = kind.ToString().ToLowerInvariant(),
                        status = item.Status.ToString().ToLowerInvariant(),
                        error = item.Error,
                    },
                    cancellationToken: ct));
            ids.Add(itemId);
        }
        return (opId, ids);
    }

    public async Task UpdateItemAsync(long itemId, Actions.ActionItem item,
        CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(UpdateItemSql,
            new
            {
                id = itemId,
                target = item.Target,
                status = item.Status.ToString().ToLowerInvariant(),
                error = item.Error,
            },
            cancellationToken: ct));
    }

    public async Task FinishOperationAsync(long opId, Actions.OpStatus status,
        CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(FinishOpSql,
            new { id = opId, status = status.ToString().ToLowerInvariant() }, cancellationToken: ct));
    }

    public async Task<List<Actions.OpSummary>> LoadOpsAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        IEnumerable<OpRow> ops = await conn.QueryAsync<OpRow>(
            new CommandDefinition(LoadOpsSql, cancellationToken: ct));
        var result = new List<Actions.OpSummary>();
        foreach (OpRow op in ops)
        {
            result.Add(await LoadOpItemsAsync(conn, op, ct));
        }
        return result;
    }

    public async Task<Actions.OpSummary?> LoadOpAsync(long opId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        OpRow? op = await conn.QueryFirstOrDefaultAsync<OpRow>(
            new CommandDefinition(LoadOpSql, new { id = opId }, cancellationToken: ct));
        return op is null ? null : await LoadOpItemsAsync(conn, op, ct);
    }

    private static async Task<Actions.OpSummary> LoadOpItemsAsync(
        NpgsqlConnection conn, OpRow op, CancellationToken ct)
    {
        IEnumerable<ItemRow> rows = await conn.QueryAsync<ItemRow>(
            new CommandDefinition(LoadItemsSql, new { opId = op.id }, cancellationToken: ct));
        var items = rows.Select(row => new Actions.ActionItem(
            row.source_path, row.target_path,
            Enum.Parse<Actions.ItemStatus>(row.status, ignoreCase: true), row.error)
        { Id = row.id }).ToList();
        return new Actions.OpSummary(op.id, op.kind, op.status, op.started_at, op.finished_at, items);
    }

    private sealed class ActionableRow
    {
        public string path { get; set; } = string.Empty;
        public string status { get; set; } = string.Empty;
        public bool is_web_asset { get; set; }
        public byte[]? sha256 { get; set; }
    }

    private sealed class OpRow
    {
        public long id { get; set; }
        public string kind { get; set; } = string.Empty;
        public string status { get; set; } = string.Empty;
        public DateTimeOffset started_at { get; set; }
        public DateTimeOffset? finished_at { get; set; }
    }

    private sealed class ItemRow
    {
        public long id { get; set; }
        public string source_path { get; set; } = string.Empty;
        public string? target_path { get; set; }
        public string status { get; set; } = string.Empty;
        public string? error { get; set; }
    }

    private sealed class TypeStatRow
    {
        public string file_type { get; set; } = string.Empty;
        public string status { get; set; } = string.Empty;
        public long cnt { get; set; }
        public long bytes { get; set; }
    }

    private sealed class ScanSummaryRow
    {
        public long id { get; set; }
        public DateTimeOffset started_at { get; set; }
        public DateTimeOffset? finished_at { get; set; }
        public string status { get; set; } = string.Empty;
        public int total_files { get; set; }
        public int new_files { get; set; }
        public int changed_files { get; set; }
        public int errors { get; set; }
        public int web_assets { get; set; }
    }

    private sealed class BookMemberRow
    {
        public string path { get; set; } = string.Empty;
        public string name { get; set; } = string.Empty;
        public string ext { get; set; } = string.Empty;
        public long size_bytes { get; set; }
        public long mtime_ticks { get; set; }
        public string? book_title { get; set; }
        public string? book_author { get; set; }
        public int? book_year { get; set; }
        public int? book_words { get; set; }
        public long[] bsig { get; set; } = [];
        public bool type_mismatch { get; set; }
        public bool is_web_asset { get; set; }
    }

    private sealed class VideoMemberRow
    {
        public string path { get; set; } = string.Empty;
        public string name { get; set; } = string.Empty;
        public string ext { get; set; } = string.Empty;
        public long size_bytes { get; set; }
        public long mtime_ticks { get; set; }
        public double duration_seconds { get; set; }
        public string resolution { get; set; } = string.Empty;
        public string? video_codec { get; set; }
        public long[] vphash { get; set; } = [];
        public bool type_mismatch { get; set; }
        public bool is_web_asset { get; set; }
    }

    private sealed class PhotoMemberRow
    {
        public string path { get; set; } = string.Empty;
        public string name { get; set; } = string.Empty;
        public string ext { get; set; } = string.Empty;
        public long size_bytes { get; set; }
        public long mtime_ticks { get; set; }
        public long phash { get; set; }
        public DateTimeOffset? exif_date { get; set; }
        public string? exif_camera { get; set; }
        public bool type_mismatch { get; set; }
        public bool is_web_asset { get; set; }
    }

    private sealed class DupMemberRow
    {
        public string path { get; set; } = string.Empty;
        public string name { get; set; } = string.Empty;
        public string ext { get; set; } = string.Empty;
        public string file_type { get; set; } = string.Empty;
        public long size_bytes { get; set; }
        public bool type_mismatch { get; set; }
        public byte[]? sha256 { get; set; }
        public bool is_web_asset { get; set; }
        public long mtime_ticks { get; set; }
    }

    private sealed class KnownRow
    {
        public string path { get; set; } = string.Empty;
        public long size_bytes { get; set; }
        public long mtime_ticks { get; set; }
        public byte[]? sha256 { get; set; }
        public string status { get; set; } = string.Empty;
    }
}
