using System.Collections.Concurrent;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Core.Phash;

namespace DoubleBuble.Core.Books;

/// <summary>Fills ebook metadata/signatures and groups books by MinHash Jaccard
/// or equal normalized (title, author).</summary>
public static class BookSimilarityService
{
    public const int DefaultBatchSize = 100;
    public const int MinTitleLength = 3;

    /// <summary>Pending ebooks get metadata + MinHash signature (incremental,
    /// failures marked via bsig_at).</summary>
    public static async Task<BookFillResult> EnsureSigsAsync(
        ICatalog catalog, AppConfig config,
        IProgress<int>? progress = null,
        int batchSize = DefaultBatchSize,
        CancellationToken ct = default)
    {
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, config.Parallelism) };
        int extracted = 0;
        int failed = 0;
        int done = 0;

        while (true)
        {
            List<string> pending = await catalog.LoadPendingBookPathsAsync(batchSize, ct);
            if (pending.Count == 0)
            {
                break;
            }

            var sigs = new ConcurrentBag<BookSig>();
            var failures = new ConcurrentBag<string>();
            string markerPath = Path.Combine(Path.GetTempPath(), "dbl_extract_marker.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
            await Parallel.ForEachAsync(pending, parallel, (path, token) =>
            {
                try
                {
                    // crash forensics: last appended paths identify files that kill the
                    // process (StackOverflow etc. — uncatchable), so they can be skipped
                    File.AppendAllText(markerPath, path + "\n");
                }
                catch (Exception)
                {
                    // marker is best-effort diagnostics, never fatal
                }
                try
                {
                    string ext = Path.GetExtension(path).TrimStart('.');
                    (BookMeta meta, string? text) = TextExtract.Extract(path, ext);
                    long[] sig = text is null
                        ? []
                        : MinHash.Signature(Normalize.Words(text).ToList());
                    sigs.Add(new BookSig(path, meta, sig));
                }
                catch (Exception)
                {
                    failures.Add(path);
                }
                progress?.Report(Interlocked.Increment(ref done));
                return ValueTask.CompletedTask;
            });

            await catalog.SaveBookSigsAsync(sigs.ToList(), failures.ToList(), ct);
            extracted += sigs.Count;
            failed += failures.Count;
        }

        return new BookFillResult(extracted, failed);
    }

    /// <summary>Near-dup when both signatures meet Jaccard ≥ threshold, or
    /// normalized (title, author) are equal and non-trivial.</summary>
    public static bool AreSimilar(BookRow a, BookRow b, double threshold)
    {
        if (a.Signature.Length > 0 && a.Signature.Length == b.Signature.Length
            && MinHash.Jaccard(a.Signature, b.Signature) >= threshold)
        {
            return true;
        }
        return Normalize.Meta(a.Title).Length >= MinTitleLength
            && Normalize.Meta(a.Title) == Normalize.Meta(b.Title)
            && Normalize.Meta(a.Author).Length > 0
            && Normalize.Meta(a.Author) == Normalize.Meta(b.Author);
    }

    /// <summary>Union-find clustering over the similarity predicate.</summary>
    public static BookReport BuildBookReport(IReadOnlyList<BookRow> rows, double threshold,
        Keep.KeeperRules? rules = null)
    {
        var reasons = new Dictionary<string, List<string>>();
        var clustering = new Clustering(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            for (int j = i + 1; j < rows.Count; j++)
            {
                if (AreSimilar(rows[i], rows[j], threshold))
                {
                    double similarity = EstimatedSimilarity(rows[i], rows[j]);
                    clustering.Union(i, j, (int)((1.0 - similarity) * 1000));
                }
            }
        }

        List<BookGroup> groups = clustering.Components(rows.Count)
            .Where(component => component.Count() > 1)
            .Select(component =>
            {
                List<BookRow> members = Keep.KeeperService.Apply(
                    component
                        .Select(i => rows[i])
                        .OrderByDescending(row => row.SizeBytes)
                        .ThenBy(row => row.Path, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    ToInput, rules, reasons);
                double maxSimilarity = 1.0 - clustering.MaxDistance(component.Key) / 1000.0;
                return new BookGroup(maxSimilarity, members);
            })
            .OrderByDescending(group => group.Count)
            .ThenByDescending(group => group.WastedBytes)
            .ToList();

        return new BookReport(groups, threshold, rows.Count, Dedup.DedupService.ReasonsOf(reasons));
    }

    internal static Keep.KeeperInput ToInput(BookRow row) =>
        new(row.Path, row.Ext, row.SizeBytes, row.MtimeTicks);

    private static double EstimatedSimilarity(BookRow a, BookRow b)
    {
        if (a.Signature.Length > 0 && a.Signature.Length == b.Signature.Length)
        {
            return MinHash.Jaccard(a.Signature, b.Signature);
        }
        // metadata-only match — no content estimate; display as 1.0 (titles equal)
        return 1.0;
    }
}
