namespace DoubleBuble.Core.Catalog;

public enum FileStatus { Ok, Error, Missing }

public sealed record FileRecord(
    string Path, string Root, string Name, string Ext, string FileType,
    long SizeBytes, long MtimeTicks, byte[]? Sha256,
    FileStatus Status, bool TypeMismatch, string? ErrorMessage,
    bool IsWebAsset = false);

/// <summary>Known catalog entry for diff: size+mtime+sha256.</summary>
public sealed record KnownFile(long SizeBytes, long MtimeTicks, byte[]? Sha256, FileStatus Status);

/// <summary>Catalog row validated for file actions (quarantine/hardlink).</summary>
public sealed record ActionableFile(FileStatus Status, bool IsWebAsset, byte[]? Sha256);

public sealed record ScanStats(
    long Total = 0, long New = 0, long Changed = 0, long Unchanged = 0,
    long Missing = 0, long Errors = 0, long TypeMismatch = 0, long WebAssets = 0,
    long HashedBytes = 0, long HashMs = 0, long DbMs = 0, long ElapsedMs = 0,
    bool Interrupted = false)
{
    /// <summary>Files walked per second of wall time.</summary>
    public double FilesPerSec => ElapsedMs > 0 ? Total * 1000.0 / ElapsedMs : 0;

    /// <summary>Bytes hashed per second of hashing time.</summary>
    public double BytesPerSec => HashMs > 0 ? HashedBytes * 1000.0 / HashMs : 0;
}

/// <summary>Dashboard row: file counts + bytes per type/status.</summary>
public sealed record TypeStat(string FileType, FileStatus Status, long Count, long SizeBytes);

/// <summary>Latest completed scan for the dashboard.</summary>
public sealed record ScanSummary(
    long Id, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status,
    long TotalFiles, long NewFiles, long ChangedFiles, long Errors, long WebAssets);

/// <summary>Dashboard stats: per-type file stats + last scan.</summary>
public sealed record CatalogStats(IReadOnlyList<TypeStat> Types, ScanSummary? LastScan);

/// <summary>Rows grouped under a root that is no longer in the scan-root list.</summary>
public sealed record OrphanRoot(string Root, long Files, long Bytes);

/// <summary>Catalog abstraction — PgCatalog (Dapper) and an in-memory fake for tests.</summary>
public interface ICatalog
{
    Task<long> BeginScanAsync(CancellationToken ct = default);
    /// <summary>Known files under current roots (path → record).</summary>
    Task<Dictionary<string, KnownFile>> LoadKnownAsync(IReadOnlyList<string> roots, CancellationToken ct = default);
    Task UpsertAsync(IReadOnlyList<FileRecord> files, long scanId, CancellationToken ct = default);
    /// <summary>Unchanged files: just bump last_seen_scan.</summary>
    Task TouchAsync(IReadOnlyList<string> paths, long scanId, CancellationToken ct = default);
    /// <summary>Files under current roots not seen in this scan → missing.</summary>
    Task<long> MarkMissingAsync(IReadOnlyList<string> roots, long scanId, CancellationToken ct = default);
    /// <summary>Catalog rows whose root is no longer configured, grouped per root.</summary>
    Task<List<OrphanRoot>> LoadOrphanRootsAsync(IReadOnlyList<string> activeRoots, CancellationToken ct = default);
    /// <summary>Rows under the given (orphan) roots → status=missing.</summary>
    Task<long> MarkOrphansMissingAsync(IReadOnlyList<string> roots, CancellationToken ct = default);
    /// <summary>Rows at the given paths → status=missing (used by delete
    /// actions so reports stop offering gone files before the next scan).</summary>
    Task<long> MarkPathsMissingAsync(IReadOnlyList<string> paths, CancellationToken ct = default);
    /// <summary>Hard-delete rows already missing. Returns deleted count.</summary>
    Task<long> PruneMissingAsync(CancellationToken ct = default);
    Task LogErrorAsync(long scanId, string path, string message, CancellationToken ct = default);
    Task FinishScanAsync(long scanId, ScanStats stats, string status, CancellationToken ct = default);
    /// <summary>Member rows of exact-duplicate groups (status=ok, sha256 not null, 2+ per key).</summary>
    Task<List<Dedup.DupRow>> LoadDuplicatesAsync(string? fileType = null, long minSize = 0,
        CancellationToken ct = default);
    /// <summary>Flat ok-rows for name-similarity analysis (hash may be null for unhashed types).</summary>
    Task<List<Dedup.DupRow>> LoadNameRowsAsync(string? fileType = null, long minSize = 0,
        CancellationToken ct = default);
    /// <summary>Paths of photo/ok rows still missing a pHash (up to batchSize). A row is
    /// pending while phash_at is null or older than updated_at — failures are retried
    /// only after the file changes.</summary>
    Task<List<string>> LoadPendingPhotoPathsAsync(int batchSize, CancellationToken ct = default);
    /// <summary>Persist computed pHashes (+EXIF); failedPaths get phash_at set so they
    /// are not re-attempted until the file changes.</summary>
    Task SavePhashesAsync(IReadOnlyList<Phash.PhashSave> hashes, IReadOnlyList<string> failedPaths,
        CancellationToken ct = default);
    /// <summary>Photo/ok rows that already have a pHash (for similarity grouping).</summary>
    Task<List<Phash.PhotoRow>> LoadPhotoRowsAsync(long minSize = 0, CancellationToken ct = default);
    /// <summary>Paths of video/ok rows still missing a fingerprint (same phash_at retry rule).</summary>
    Task<List<string>> LoadPendingVideoPathsAsync(int batchSize, CancellationToken ct = default);
    /// <summary>Persist video fingerprints; failedPaths get vphash_at set.</summary>
    Task SaveVideoPrintsAsync(IReadOnlyList<Video.VideoPrint> prints, IReadOnlyList<string> failedPaths,
        CancellationToken ct = default);
    /// <summary>Video/ok rows that already have a fingerprint (for grouping).</summary>
    Task<List<Video.VideoRow>> LoadVideoRowsAsync(long minSize = 0, CancellationToken ct = default);
    /// <summary>Paths of ebook/ok rows still missing a signature (same retry rule as phash).</summary>
    Task<List<string>> LoadPendingBookPathsAsync(int batchSize, CancellationToken ct = default);
    /// <summary>Persist ebook metadata + MinHash signatures; failedPaths get bsig_at set.</summary>
    Task SaveBookSigsAsync(IReadOnlyList<Books.BookSig> sigs, IReadOnlyList<string> failedPaths,
        CancellationToken ct = default);
    /// <summary>Ebook/ok rows that have a signature or metadata attempt (for grouping).</summary>
    Task<List<Books.BookRow>> LoadBookRowsAsync(long minSize = 0, CancellationToken ct = default);
    /// <summary>Dashboard stats: per-type counts/bytes + latest scan summary.</summary>
    Task<CatalogStats> LoadStatsAsync(CancellationToken ct = default);
    /// <summary>Action validation rows for the given paths (missing → absent).</summary>
    Task<Dictionary<string, ActionableFile>> LoadActionableAsync(IReadOnlyList<string> paths,
        CancellationToken ct = default);
    /// <summary>Insert operation + item rows (in given order); returns op id + item ids
    /// aligned with the input list.</summary>
    Task<(long OpId, IReadOnlyList<long> ItemIds)> InsertOperationAsync(
        Actions.ActionKind kind, IReadOnlyList<Actions.ActionItem> items,
        CancellationToken ct = default);
    /// <summary>Persist an item's final status/target/error.</summary>
    Task UpdateItemAsync(long itemId, Actions.ActionItem item, CancellationToken ct = default);
    /// <summary>Close an operation with a final status.</summary>
    Task FinishOperationAsync(long opId, Actions.OpStatus status, CancellationToken ct = default);
    /// <summary>All operations newest-first, with items (for `ops` / UI journal).</summary>
    Task<List<Actions.OpSummary>> LoadOpsAsync(CancellationToken ct = default);
    /// <summary>One operation with items (for undo).</summary>
    Task<Actions.OpSummary?> LoadOpAsync(long opId, CancellationToken ct = default);
}
