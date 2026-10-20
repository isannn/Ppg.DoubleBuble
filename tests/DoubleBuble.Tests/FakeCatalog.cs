using DoubleBuble.Core;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Dedup;
using DoubleBuble.Core.Phash;
using DoubleBuble.Core.Books;
using DoubleBuble.Core.Video;

namespace DoubleBuble.Tests;

/// <summary>In-memory ICatalog for NUnit — mirrors the PG semantics.</summary>
public sealed class FakeCatalog : ICatalog
{
    public long NextId = 1;
    public readonly Dictionary<string, FileRecord> Files = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, long> LastSeen = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<(string path, string message)> Errors = [];
    public ScanStats? Finished;
    public string? FinishStatus;

    public Task<long> BeginScanAsync(CancellationToken ct = default)
    {
        return Task.FromResult(NextId++);
    }

    public Task<Dictionary<string, KnownFile>> LoadKnownAsync(IReadOnlyList<string> roots, CancellationToken ct = default)
    {
        return Task.FromResult(
            Files
                .Where(pair => roots.Any(root => pair.Key.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
                .ToDictionary(
                    pair => pair.Key,
                    pair => new KnownFile(pair.Value.SizeBytes, pair.Value.MtimeTicks, pair.Value.Sha256, pair.Value.Status),
                    StringComparer.OrdinalIgnoreCase));
    }

    public Task UpsertAsync(IReadOnlyList<FileRecord> files, long scanId, CancellationToken ct = default)
    {
        foreach (FileRecord file in files)
        {
            Files[file.Path] = file;
            LastSeen[file.Path] = scanId;
            // A re-scanned (changed) file is re-hashed — mirrors phash_at < updated_at.
            Phashes.Remove(file.Path);
            PhashAttempts.Remove(file.Path);
            VideoPrints.Remove(file.Path);
            VideoAttempts.Remove(file.Path);
            BookSigs.Remove(file.Path);
            BookAttempts.Remove(file.Path);
        }
        return Task.CompletedTask;
    }

    public Task TouchAsync(IReadOnlyList<string> paths, long scanId, CancellationToken ct = default)
    {
        foreach (string path in paths)
        {
            LastSeen[path] = scanId;
            if (Files.TryGetValue(path, out FileRecord? file))
            {
                Files[path] = file with { Status = FileStatus.Ok };
            }
        }
        return Task.CompletedTask;
    }

    public Task<long> MarkMissingAsync(IReadOnlyList<string> roots, long scanId, CancellationToken ct = default)
    {
        var missed = Files.Values
            .Where(file => roots.Any(root => file.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                && file.Status != FileStatus.Missing
                && LastSeen.GetValueOrDefault(file.Path) < scanId)
            .ToList();
        foreach (FileRecord file in missed)
        {
            Files[file.Path] = file with { Status = FileStatus.Missing };
        }
        return Task.FromResult((long)missed.Count);
    }

    public Task LogErrorAsync(long scanId, string path, string message, CancellationToken ct = default)
    {
        Errors.Add((path, message));
        return Task.CompletedTask;
    }

    public Task FinishScanAsync(long scanId, ScanStats stats, string status, CancellationToken ct = default)
    {
        Finished = stats;
        FinishStatus = status;
        LastScan = new ScanSummary(scanId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, status,
            stats.Total, stats.New, stats.Changed, stats.Errors, stats.WebAssets);
        return Task.CompletedTask;
    }

    public Task<List<DupRow>> LoadDuplicatesAsync(string? fileType = null, long minSize = 0,
        CancellationToken ct = default)
    {
        List<DupRow> rows = Files.Values
            .Where(file => file.Status == FileStatus.Ok
                && file.Sha256 != null
                && (fileType == null || file.FileType == fileType)
                && file.SizeBytes >= minSize)
            .GroupBy(file => (file.SizeBytes, Convert.ToHexString(file.Sha256!)))
            .Where(group => group.Count() > 1)
            .SelectMany(group => group)
            .Select(file => new DupRow(
                file.Path, file.Name, file.Ext, file.FileType,
                file.SizeBytes, file.TypeMismatch, file.Sha256!, file.IsWebAsset))
            .ToList();
        return Task.FromResult(rows);
    }

    public Task<List<DupRow>> LoadNameRowsAsync(string? fileType = null, long minSize = 0,
        CancellationToken ct = default)
    {
        List<DupRow> rows = Files.Values
            .Where(file => file.Status == FileStatus.Ok
                && (fileType == null || file.FileType == fileType)
                && file.SizeBytes >= minSize)
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Select(file => new DupRow(
                file.Path, file.Name, file.Ext, file.FileType,
                file.SizeBytes, file.TypeMismatch, file.Sha256, file.IsWebAsset))
            .ToList();
        return Task.FromResult(rows);
    }

    public readonly Dictionary<string, PhashSave> Phashes = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Paths already attempted (success or failure) — mirrors phash_at.</summary>
    public readonly HashSet<string> PhashAttempts = new(StringComparer.OrdinalIgnoreCase);

    public Task<List<string>> LoadPendingPhotoPathsAsync(int batchSize, CancellationToken ct = default)
    {
        List<string> paths = Files.Values
            .Where(file => file.Status == FileStatus.Ok
                && file.FileType == FileTypes.Photo
                && !Phashes.ContainsKey(file.Path)
                && !PhashAttempts.Contains(file.Path))
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Take(batchSize)
            .Select(file => file.Path)
            .ToList();
        return Task.FromResult(paths);
    }

    public Task SavePhashesAsync(IReadOnlyList<PhashSave> hashes, IReadOnlyList<string> failedPaths,
        CancellationToken ct = default)
    {
        foreach (PhashSave hash in hashes)
        {
            Phashes[hash.Path] = hash;
            PhashAttempts.Add(hash.Path);
        }
        foreach (string path in failedPaths)
        {
            PhashAttempts.Add(path);
        }
        return Task.CompletedTask;
    }

    public Task<List<PhotoRow>> LoadPhotoRowsAsync(long minSize = 0, CancellationToken ct = default)
    {
        List<PhotoRow> rows = Files.Values
            .Where(file => file.Status == FileStatus.Ok
                && file.FileType == FileTypes.Photo
                && file.SizeBytes >= minSize
                && Phashes.ContainsKey(file.Path))
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Select(file =>
            {
                PhashSave saved = Phashes[file.Path];
                return new PhotoRow(
                    file.Path, file.Name, file.Ext,
                    file.SizeBytes, file.MtimeTicks, saved.Hash,
                    saved.ExifDate, saved.ExifCamera,
                    file.TypeMismatch, file.IsWebAsset);
            })
            .ToList();
        return Task.FromResult(rows);
    }

    public readonly Dictionary<string, VideoPrint> VideoPrints = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Video paths already attempted — mirrors vphash_at.</summary>
    public readonly HashSet<string> VideoAttempts = new(StringComparer.OrdinalIgnoreCase);

    public Task<List<string>> LoadPendingVideoPathsAsync(int batchSize, CancellationToken ct = default)
    {
        List<string> paths = Files.Values
            .Where(file => file.Status == FileStatus.Ok
                && file.FileType == FileTypes.Video
                && !VideoPrints.ContainsKey(file.Path)
                && !VideoAttempts.Contains(file.Path))
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Take(batchSize)
            .Select(file => file.Path)
            .ToList();
        return Task.FromResult(paths);
    }

    public Task SaveVideoPrintsAsync(IReadOnlyList<VideoPrint> prints, IReadOnlyList<string> failedPaths,
        CancellationToken ct = default)
    {
        foreach (VideoPrint print in prints)
        {
            VideoPrints[print.Path] = print;
            VideoAttempts.Add(print.Path);
        }
        foreach (string path in failedPaths)
        {
            VideoAttempts.Add(path);
        }
        return Task.CompletedTask;
    }

    public Task<List<VideoRow>> LoadVideoRowsAsync(long minSize = 0, CancellationToken ct = default)
    {
        List<VideoRow> rows = Files.Values
            .Where(file => file.Status == FileStatus.Ok
                && file.FileType == FileTypes.Video
                && file.SizeBytes >= minSize
                && VideoPrints.ContainsKey(file.Path))
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Select(file =>
            {
                VideoPrint print = VideoPrints[file.Path];
                return new VideoRow(
                    file.Path, file.Name, file.Ext,
                    file.SizeBytes, file.MtimeTicks,
                    print.DurationSeconds, print.Resolution, print.Codec, print.Hashes,
                    file.TypeMismatch, file.IsWebAsset);
            })
            .ToList();
        return Task.FromResult(rows);
    }

    public readonly Dictionary<string, BookSig> BookSigs = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Book paths already attempted — mirrors bsig_at.</summary>
    public readonly HashSet<string> BookAttempts = new(StringComparer.OrdinalIgnoreCase);

    public Task<List<string>> LoadPendingBookPathsAsync(int batchSize, CancellationToken ct = default)
    {
        List<string> paths = Files.Values
            .Where(file => file.Status == FileStatus.Ok
                && file.FileType == FileTypes.Ebook
                && !BookSigs.ContainsKey(file.Path)
                && !BookAttempts.Contains(file.Path))
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Take(batchSize)
            .Select(file => file.Path)
            .ToList();
        return Task.FromResult(paths);
    }

    public Task SaveBookSigsAsync(IReadOnlyList<BookSig> sigs, IReadOnlyList<string> failedPaths,
        CancellationToken ct = default)
    {
        foreach (BookSig sig in sigs)
        {
            BookSigs[sig.Path] = sig;
            BookAttempts.Add(sig.Path);
        }
        foreach (string path in failedPaths)
        {
            BookAttempts.Add(path);
        }
        return Task.CompletedTask;
    }

    public Task<List<BookRow>> LoadBookRowsAsync(long minSize = 0, CancellationToken ct = default)
    {
        List<BookRow> rows = Files.Values
            .Where(file => file.Status == FileStatus.Ok
                && file.FileType == FileTypes.Ebook
                && file.SizeBytes >= minSize
                && BookSigs.ContainsKey(file.Path))
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Select(file =>
            {
                BookSig sig = BookSigs[file.Path];
                return new BookRow(
                    file.Path, file.Name, file.Ext,
                    file.SizeBytes, file.MtimeTicks,
                    sig.Meta.Title, sig.Meta.Author, sig.Meta.Year, sig.Meta.Words, sig.Signature,
                    file.TypeMismatch, file.IsWebAsset);
            })
            .ToList();
        return Task.FromResult(rows);
    }

    public Task<CatalogStats> LoadStatsAsync(CancellationToken ct = default)
    {
        List<TypeStat> types = Files.Values
            .GroupBy(file => (file.FileType, file.Status))
            .Select(group => new TypeStat(group.Key.FileType, group.Key.Status,
                group.Count(), group.Sum(file => file.SizeBytes)))
            .ToList();
        return Task.FromResult(new CatalogStats(types, LastScan));
    }

    /// <summary>Last finished scan summary — set by FinishScanAsync.</summary>
    public ScanSummary? LastScan { get; private set; }
}
