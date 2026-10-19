using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;

namespace DoubleBuble.Core.Scan;

/// <summary>
/// Scan pipeline: walk roots → diff vs catalog → parallel sha256 →
/// batched upsert → missing → summary. A failing file never aborts the scan.
/// </summary>
public sealed class ScannerService
{
    private const int FlushThreshold = 500;

    private readonly AppConfig _cfg;
    private readonly ICatalog _catalog;
    private readonly Classifier _classifier;
    private readonly ILogger _log;

    public ScannerService(AppConfig cfg, ICatalog catalog, ILogger log)
    {
        _cfg = cfg;
        _catalog = catalog;
        _classifier = new Classifier(cfg);
        _log = log;
    }

    private abstract record Result
    {
        public sealed record Rec(FileRecord File) : Result;
        public sealed record Touch(string Path) : Result;
        public sealed record Err(string Path, string Message) : Result;
    }

    public async Task<ScanStats> RunAsync(CancellationToken ct = default)
    {
        var scanId = await _catalog.BeginScanAsync(ct);
        var stats = new MutableStats();
        var chan = Channel.CreateBounded<Result>(new BoundedChannelOptions(10_000) { SingleReader = true });
        var aborted = false;

        var writer = Task.Run(async () =>
        {
            var upserts = new List<FileRecord>();
            var touches = new List<string>();
            await foreach (var r in chan.Reader.ReadAllAsync(CancellationToken.None))
            {
                switch (r)
                {
                    case Result.Rec x: upserts.Add(x.File); break;
                    case Result.Touch x: touches.Add(x.Path); break;
                    case Result.Err x: await _catalog.LogErrorAsync(scanId, x.Path, x.Message); break;
                }
                if (upserts.Count >= FlushThreshold)
                { await _catalog.UpsertAsync(upserts, scanId); upserts.Clear(); }
                if (touches.Count >= FlushThreshold)
                { await _catalog.TouchAsync(touches, scanId); touches.Clear(); }
            }
            if (upserts.Count > 0) await _catalog.UpsertAsync(upserts, scanId);
            if (touches.Count > 0) await _catalog.TouchAsync(touches, scanId);
        });

        try
        {
            var known = await _catalog.LoadKnownAsync(_cfg.Roots, ct);

            foreach (var root in _cfg.Roots)
            {
                ct.ThrowIfCancellationRequested();
                var normRoot = Path.GetFullPath(root).TrimEnd('\\', '/');
                if (!Directory.Exists(normRoot))
                {
                    _log.LogWarning("корень недоступен: {root}", normRoot);
                    await chan.Writer.WriteAsync(new Result.Err(normRoot, "root inaccessible"), ct);
                    stats.Errors++;
                    continue;
                }

                var items = new FileEnumerator(_cfg).Enumerate(normRoot, ct);
                await Parallel.ForEachAsync(items,
                    new ParallelOptions { MaxDegreeOfParallelism = _cfg.Parallelism, CancellationToken = ct },
                    async (item, token) =>
                    {
                        var res = await ProcessFile(item, normRoot, known, stats, token);
                        if (res is not null) await chan.Writer.WriteAsync(res, token);
                    });
            }
            chan.Writer.Complete();
        }
        catch (OperationCanceledException)
        {
            aborted = true;
            chan.Writer.Complete();
            _log.LogWarning("скан прерван (Ctrl+C)");
        }

        await writer;
        stats.Missing = aborted ? 0 : await _catalog.MarkMissingAsync(_cfg.Roots, scanId);
        var s = stats.Snapshot();
        await _catalog.FinishScanAsync(scanId, s, aborted ? "aborted" : "ok", CancellationToken.None);
        return s;
    }

    private async Task<Result?> ProcessFile(
        FileEnumerator.Item item, string root,
        Dictionary<string, KnownFile> known, MutableStats stats, CancellationToken ct)
    {
        if (item.Path is null)
        {
            _log.LogWarning("ошибка обхода: {err}", item.Error);
            return new Result.Err(root, item.Error ?? "?");
        }

        var path = item.Path;
        FileInfo fi;
        try { fi = new FileInfo(path); }
        catch (Exception ex) { return new Result.Err(path, ex.Message); }
        if (!fi.Exists) return null; // vanished between enumeration and stat

        stats.Total++;
        var norm = Path.GetFullPath(path);
        var ext = fi.Extension.TrimStart('.');
        var mtime = fi.LastWriteTimeUtc.Ticks;

        // incremental: path+size+mtime unchanged → touch only, no rehash
        if (known.TryGetValue(norm, out var k)
            && k.SizeBytes == fi.Length && k.MtimeTicks == mtime && k.Status == FileStatus.Ok)
        {
            stats.Unchanged++;
            return new Result.Touch(norm);
        }

        var type = _classifier.Classify(norm);
        var needHash = type != "other" || _cfg.HashOther;

        byte[]? sha = null;
        var mismatch = false;
        try
        {
            if (SignatureVerifier.Verify(norm, ext) is false)
            {
                mismatch = true;
                stats.TypeMismatch++;
                _log.LogWarning("type_mismatch: {path}", norm);
            }
            if (needHash)
                sha = await Hasher.Sha256Async(norm, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stats.Errors++;
            _log.LogWarning("ошибка файла {path}: {msg}", norm, ex.Message);
            return new Result.Rec(new FileRecord(norm, root, fi.Name, ext, type, fi.Length,
                mtime, null, FileStatus.Error, false, ex.Message));
        }

        if (known.ContainsKey(norm)) stats.Changed++; else stats.New++;
        return new Result.Rec(new FileRecord(norm, root, fi.Name, ext, type, fi.Length,
            mtime, sha, FileStatus.Ok, mismatch, null));
    }

    private sealed class MutableStats
    {
        public long Total, New, Changed, Unchanged, Missing, Errors, TypeMismatch;
        public ScanStats Snapshot() => new(Total, New, Changed, Unchanged, Missing, Errors, TypeMismatch);
    }
}
