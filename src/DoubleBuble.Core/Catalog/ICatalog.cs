namespace DoubleBuble.Core.Catalog;

public enum FileStatus { Ok, Error, Missing }

public sealed record FileRecord(
    string Path, string Root, string Name, string Ext, string FileType,
    long SizeBytes, long MtimeTicks, byte[]? Sha256,
    FileStatus Status, bool TypeMismatch, string? ErrorMessage);

/// <summary>Известная запись каталога для diff: size+mtime+sha256.</summary>
public sealed record KnownFile(long SizeBytes, long MtimeTicks, byte[]? Sha256, FileStatus Status);

public sealed record ScanStats(
    long Total = 0, long New = 0, long Changed = 0, long Unchanged = 0,
    long Missing = 0, long Errors = 0, long TypeMismatch = 0);

/// <summary>Интерфейс каталога — реализации: PgCatalog (Dapper) и fake для тестов.</summary>
public interface ICatalog
{
    Task<long> BeginScanAsync(CancellationToken ct = default);
    /// <summary>Известные файлы в пределах текущих корней (path → запись).</summary>
    Task<Dictionary<string, KnownFile>> LoadKnownAsync(IReadOnlyList<string> roots, CancellationToken ct = default);
    Task UpsertAsync(IReadOnlyList<FileRecord> files, long scanId, CancellationToken ct = default);
    /// <summary>Неизменённые файлы: только поднять last_seen_scan.</summary>
    Task TouchAsync(IReadOnlyList<string> paths, long scanId, CancellationToken ct = default);
    /// <summary>Файлы под текущими корнями, не увиденные в этом скане → missing.</summary>
    Task<long> MarkMissingAsync(IReadOnlyList<string> roots, long scanId, CancellationToken ct = default);
    Task LogErrorAsync(long scanId, string path, string message, CancellationToken ct = default);
    Task FinishScanAsync(long scanId, ScanStats stats, string status, CancellationToken ct = default);
}
