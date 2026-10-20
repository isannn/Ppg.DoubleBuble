using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Core.Guard;

namespace DoubleBuble.Core.Scan;

/// <summary>
/// Scan pipeline: walk roots → diff vs catalog → parallel sha256 →
/// batched upsert → missing → summary. A failing file never aborts the scan.
/// </summary>
public sealed class ScannerService
{
    private const int FlushThreshold = 500;
    private const int ChannelCapacity = 10_000;

    private readonly AppConfig _cfg;
    private readonly ICatalog _catalog;
    private readonly Classifier _classifier;
    private readonly WebAssetDetector _webAssets;
    private readonly ILogger _log;

    public ScannerService(AppConfig cfg, ICatalog catalog, ILogger log)
    {
        _cfg = cfg;
        _catalog = catalog;
        _classifier = new Classifier(cfg);
        _webAssets = new WebAssetDetector(cfg.WebAssets);
        _log = log;
    }

    private abstract record Result
    {
        public sealed record Upsert(FileRecord File) : Result;
        public sealed record Touch(string Path) : Result;
        public sealed record Error(string Path, string Message) : Result;
    }

    public async Task<ScanStats> RunAsync(CancellationToken ct = default)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        long scanId = await _catalog.BeginScanAsync(ct);
        var stats = new MutableStats();
        var channel = Channel.CreateBounded<Result>(
            new BoundedChannelOptions(ChannelCapacity) { SingleReader = true });
        var aborted = false;

        var writer = Task.Run(async () =>
        {
            var upserts = new List<FileRecord>();
            var touches = new List<string>();
            await foreach (Result result in channel.Reader.ReadAllAsync(CancellationToken.None))
            {
                long dbStart = System.Diagnostics.Stopwatch.GetTimestamp();
                switch (result)
                {
                    case Result.Upsert upsert:
                        upserts.Add(upsert.File);
                        break;
                    case Result.Touch touch:
                        touches.Add(touch.Path);
                        break;
                    case Result.Error error:
                        await _catalog.LogErrorAsync(scanId, error.Path, error.Message);
                        break;
                }

                if (upserts.Count >= FlushThreshold)
                {
                    await _catalog.UpsertAsync(upserts, scanId);
                    upserts.Clear();
                }
                if (touches.Count >= FlushThreshold)
                {
                    await _catalog.TouchAsync(touches, scanId);
                    touches.Clear();
                }
                Interlocked.Add(ref stats.DbMs,
                    System.Diagnostics.Stopwatch.GetElapsedTime(dbStart).Milliseconds);
            }

            long tailStart = System.Diagnostics.Stopwatch.GetTimestamp();
            if (upserts.Count > 0)
            {
                await _catalog.UpsertAsync(upserts, scanId);
            }
            if (touches.Count > 0)
            {
                await _catalog.TouchAsync(touches, scanId);
            }
            Interlocked.Add(ref stats.DbMs,
                System.Diagnostics.Stopwatch.GetElapsedTime(tailStart).Milliseconds);
        });

        try
        {
            Dictionary<string, KnownFile> known = await _catalog.LoadKnownAsync(_cfg.Roots, ct);

            foreach (string root in _cfg.Roots)
            {
                ct.ThrowIfCancellationRequested();
                string normalizedRoot = Path.GetFullPath(root).TrimEnd('\\', '/');
                if (!Directory.Exists(normalizedRoot))
                {
                    _log.LogWarning("inaccessible root: {root}", normalizedRoot);
                    await channel.Writer.WriteAsync(new Result.Error(normalizedRoot, "root inaccessible"), ct);
                    stats.Errors++;
                    continue;
                }

                IEnumerable<FileEnumerator.Item> items = new FileEnumerator(_cfg).Enumerate(normalizedRoot, ct);
                await Parallel.ForEachAsync(items,
                    new ParallelOptions { MaxDegreeOfParallelism = _cfg.Parallelism, CancellationToken = ct },
                    async (item, token) =>
                    {
                        Result? result = await ProcessFile(item, normalizedRoot, known, stats, token);
                        if (result is not null)
                        {
                            await channel.Writer.WriteAsync(result, token);
                        }
                    });
            }
            channel.Writer.Complete();
        }
        catch (OperationCanceledException)
        {
            aborted = true;
            channel.Writer.Complete();
            _log.LogWarning("scan aborted (Ctrl+C)");
        }

        await writer;
        long missingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        stats.Missing = aborted ? 0 : await _catalog.MarkMissingAsync(_cfg.Roots, scanId);
        Interlocked.Add(ref stats.DbMs,
            System.Diagnostics.Stopwatch.GetElapsedTime(missingStart).Milliseconds);
        stats.ElapsedMs = elapsed.ElapsedMilliseconds;
        stats.Interrupted = aborted;
        ScanStats snapshot = stats.Snapshot();
        await _catalog.FinishScanAsync(scanId, snapshot,
            aborted ? ScanStatuses.Aborted : ScanStatuses.Ok, CancellationToken.None);
        return snapshot;
    }

    private async Task<Result?> ProcessFile(
        FileEnumerator.Item item,
        string root,
        Dictionary<string, KnownFile> known,
        MutableStats stats,
        CancellationToken ct)
    {
        if (item.Path is null)
        {
            _log.LogWarning("walk error: {err}", item.Error);
            return new Result.Error(root, item.Error ?? "unknown");
        }

        FileInfo fileInfo;
        try
        {
            fileInfo = new FileInfo(item.Path);
        }
        catch (Exception ex)
        {
            return new Result.Error(item.Path, ex.Message);
        }
        if (!fileInfo.Exists)
        {
            return null; // vanished between enumeration and stat
        }

        stats.Total++;
        string path = Path.GetFullPath(item.Path);
        string ext = fileInfo.Extension.TrimStart('.');
        long mtimeTicks = fileInfo.LastWriteTimeUtc.Ticks;

        // incremental: path+size+mtime unchanged → touch only, no rehash
        if (known.TryGetValue(path, out KnownFile? knownFile)
            && knownFile.SizeBytes == fileInfo.Length
            && knownFile.MtimeTicks == mtimeTicks
            && knownFile.Status == FileStatus.Ok)
        {
            stats.Unchanged++;
            return new Result.Touch(path);
        }

        string fileType = _classifier.Classify(path);
        bool needsHash = fileType != FileTypes.Other || _cfg.HashOther;
        bool isWebAsset = _webAssets.IsWebAsset(path);
        if (isWebAsset)
        {
            stats.WebAssets++;
        }

        byte[]? sha256 = null;
        var mismatch = false;
        try
        {
            if (SignatureVerifier.Verify(path, ext) is false)
            {
                mismatch = true;
                stats.TypeMismatch++;
                _log.LogWarning("type_mismatch: {path}", path);
            }
            if (needsHash)
            {
                long hashStart = System.Diagnostics.Stopwatch.GetTimestamp();
                sha256 = await Hasher.Sha256Async(path, ct);
                Interlocked.Add(ref stats.HashMs,
                    System.Diagnostics.Stopwatch.GetElapsedTime(hashStart).Milliseconds);
                Interlocked.Add(ref stats.HashedBytes, fileInfo.Length);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stats.Errors++;
            _log.LogWarning("file error {path}: {msg}", path, ex.Message);
            return new Result.Upsert(new FileRecord(path, root, fileInfo.Name, ext, fileType,
                fileInfo.Length, mtimeTicks, null, FileStatus.Error, false, ex.Message, isWebAsset));
        }

        if (known.ContainsKey(path))
        {
            stats.Changed++;
        }
        else
        {
            stats.New++;
        }

        return new Result.Upsert(new FileRecord(path, root, fileInfo.Name, ext, fileType,
            fileInfo.Length, mtimeTicks, sha256, FileStatus.Ok, mismatch, null, isWebAsset));
    }

    private sealed class MutableStats
    {
        public long Total;
        public long New;
        public long Changed;
        public long Unchanged;
        public long Missing;
        public long Errors;
        public long TypeMismatch;
        public long WebAssets;
        public long HashedBytes;
        public long HashMs;
        public long DbMs;
        public long ElapsedMs;
        public bool Interrupted;

        public ScanStats Snapshot() => new(Total, New, Changed, Unchanged, Missing, Errors,
            TypeMismatch, WebAssets, HashedBytes, HashMs, DbMs, ElapsedMs, Interrupted);
    }
}
