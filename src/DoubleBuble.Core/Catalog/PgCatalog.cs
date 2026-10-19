using Dapper;
using Npgsql;

namespace DoubleBuble.Core.Catalog;

/// <summary>PostgreSQL catalog via Dapper.</summary>
public sealed class PgCatalog : ICatalog
{
    private const int BatchSize = 500;
    private readonly string _cs;

    public PgCatalog(string connectionString) => _cs = connectionString;

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var c = new NpgsqlConnection(_cs);
        await c.OpenAsync(ct);
        return c;
    }

    public async Task<long> BeginScanAsync(CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct);
        return await c.ExecuteScalarAsync<long>(new CommandDefinition(
            "insert into scans default values returning id", cancellationToken: ct));
    }

    public async Task<Dictionary<string, KnownFile>> LoadKnownAsync(IReadOnlyList<string> roots, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct);
        var rows = await c.QueryAsync<KnownRow>(new CommandDefinition(
            "select path, size_bytes, mtime_ticks, sha256, status from files where root = any(@roots)",
            new { roots }, cancellationToken: ct));
        return rows.ToDictionary(r => r.path,
            r => new KnownFile(r.size_bytes, r.mtime_ticks, r.sha256, Enum.Parse<FileStatus>(r.status, true)),
            StringComparer.OrdinalIgnoreCase);
    }

    public async Task UpsertAsync(IReadOnlyList<FileRecord> files, long scanId, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct);
        foreach (var chunk in files.Chunk(BatchSize))
        {
            ct.ThrowIfCancellationRequested();
            await using var tx = await c.BeginTransactionAsync(ct);
            await c.ExecuteAsync(new CommandDefinition("""
                insert into files(path, root, name, ext, file_type, size_bytes, mtime_ticks, sha256,
                                  status, type_mismatch, error_message, first_seen_scan, last_seen_scan)
                values(@Path, @Root, @Name, @Ext, @FileType, @SizeBytes, @MtimeTicks, @Sha256,
                       @Status, @TypeMismatch, @ErrorMessage, @scanId, @scanId)
                on conflict (path) do update set
                    root=@Root, name=@Name, ext=@Ext, file_type=@FileType,
                    size_bytes=@SizeBytes, mtime_ticks=@MtimeTicks, sha256=@Sha256,
                    status=@Status, type_mismatch=@TypeMismatch, error_message=@ErrorMessage,
                    last_seen_scan=@scanId, updated_at=now()
                """,
                chunk.Select(f => new
                {
                    f.Path, f.Root, f.Name, f.Ext, f.FileType, f.SizeBytes, f.MtimeTicks,
                    f.Sha256, Status = f.Status.ToString().ToLowerInvariant(),
                    f.TypeMismatch, f.ErrorMessage, scanId
                }), transaction: tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
        }
    }

    public async Task TouchAsync(IReadOnlyList<string> paths, long scanId, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct);
        foreach (var chunk in paths.Chunk(BatchSize))
        {
            ct.ThrowIfCancellationRequested();
            await c.ExecuteAsync(new CommandDefinition(
                "update files set last_seen_scan=@scanId, status='ok', error_message=null where path = any(@paths)",
                new { paths = chunk, scanId }, cancellationToken: ct));
        }
    }

    public async Task<long> MarkMissingAsync(IReadOnlyList<string> roots, long scanId, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct);
        return await c.ExecuteAsync(new CommandDefinition("""
            update files set status='missing', updated_at=now()
            where root = any(@roots) and last_seen_scan < @scanId and status <> 'missing'
            """, new { roots, scanId }, cancellationToken: ct));
    }

    public async Task LogErrorAsync(long scanId, string path, string message, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(
            "insert into scan_errors(scan_id, path, message) values(@scanId, @path, @message)",
            new { scanId, path, message }, cancellationToken: ct));
    }

    public async Task FinishScanAsync(long scanId, ScanStats stats, string status, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct);
        await c.ExecuteAsync(new CommandDefinition("""
            update scans set finished_at=now(), status=@status,
                total_files=@Total, new_files=@New, changed_files=@Changed,
                unchanged=@Unchanged, missing=@Missing, errors=@Errors, type_mismatch=@TypeMismatch
            where id=@scanId
            """, new { scanId, status, stats.Total, stats.New, stats.Changed, stats.Unchanged, stats.Missing, stats.Errors, stats.TypeMismatch },
            cancellationToken: ct));
    }

    private sealed class KnownRow
    {
        public string path { get; set; } = "";
        public long size_bytes { get; set; }
        public long mtime_ticks { get; set; }
        public byte[]? sha256 { get; set; }
        public string status { get; set; } = "";
    }
}
