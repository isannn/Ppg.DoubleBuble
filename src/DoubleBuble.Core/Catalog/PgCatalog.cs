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
                          status, type_mismatch, error_message, first_seen_scan, last_seen_scan)
        values(@Path, @Root, @Name, @Ext, @FileType, @SizeBytes, @MtimeTicks, @Sha256,
               @Status, @TypeMismatch, @ErrorMessage, @scanId, @scanId)
        on conflict (path) do update set
            root=@Root, name=@Name, ext=@Ext, file_type=@FileType,
            size_bytes=@SizeBytes, mtime_ticks=@MtimeTicks, sha256=@Sha256,
            status=@Status, type_mismatch=@TypeMismatch, error_message=@ErrorMessage,
            last_seen_scan=@scanId, updated_at=now()
        """;

    private const string TouchSql =
        "update files set last_seen_scan=@scanId, status='ok', error_message=null where path = any(@paths)";

    private const string MarkMissingSql = """
        update files set status='missing', updated_at=now()
        where root = any(@roots) and last_seen_scan < @scanId and status <> 'missing'
        """;

    private const string LogErrorSql =
        "insert into scan_errors(scan_id, path, message) values(@scanId, @path, @message)";

    private const string FinishScanSql = """
        update scans set finished_at=now(), status=@status,
            total_files=@Total, new_files=@New, changed_files=@Changed,
            unchanged=@Unchanged, missing=@Missing, errors=@Errors, type_mismatch=@TypeMismatch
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
                stats.TypeMismatch
            },
            cancellationToken: ct));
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
