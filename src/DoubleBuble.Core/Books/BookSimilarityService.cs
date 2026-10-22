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
        return HasInformativeTitle(a) && HasInformativeTitle(b)
            && Normalize.Meta(a.Title) == Normalize.Meta(b.Title)
            && Normalize.Meta(a.Author) == Normalize.Meta(b.Author);
    }

    /// <summary>Meta-only match requires a title carrying ≥2 words beyond the
    /// author's name — self-published PDFs often store "First Last" as Title,
    /// which would fuse every book by that author into one group.</summary>
    internal static bool HasInformativeTitle(BookRow row)
    {
        string title = Normalize.Meta(row.Title);
        string author = Normalize.Meta(row.Author);
        if (title.Length < MinTitleLength || author.Length == 0 || title == author)
        {
            return false;
        }
        var authorTokens = new HashSet<string>(
            author.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return title.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Count(t => !authorTokens.Contains(t)) >= 2;
    }

    /// <summary>Union-find clustering over the similarity predicate.
    /// Candidate pairs come from LSH banding (32 bands × 4 rows) plus equal
    /// normalized (title, author) buckets — not an O(n²) sweep.</summary>
    public static BookReport BuildBookReport(IReadOnlyList<BookRow> rows, double threshold,
        Keep.KeeperRules? rules = null)
    {
        var reasons = new Dictionary<string, List<string>>();
        var clustering = new Clustering(rows.Count);
        foreach ((int i, int j) in CandidatePairs(rows))
        {
            if (AreSimilar(rows[i], rows[j], threshold))
            {
                double similarity = EstimatedSimilarity(rows[i], rows[j]);
                clustering.Union(i, j, (int)((1.0 - similarity) * 1000));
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

    /// <summary>LSH banding (32×4) over MinHash signatures + exact
    /// (title,author) buckets for meta-only matches. Yields each pair once.</summary>
    internal static IEnumerable<(int, int)> CandidatePairs(IReadOnlyList<BookRow> rows)
    {
        const int Bands = 32;
        const int RowsPerBand = MinHash.SignatureLength / Bands; // 4

        var pairs = new HashSet<(int, int)>();
        var buckets = new Dictionary<ulong, List<int>>();

        for (int i = 0; i < rows.Count; i++)
        {
            long[] sig = rows[i].Signature;
            if (sig.Length != MinHash.SignatureLength)
            {
                continue;
            }
            for (int b = 0; b < Bands; b++)
            {
                ulong key = BucketHash(sig, b, RowsPerBand);
                if (!buckets.TryGetValue(key, out List<int>? bucket))
                {
                    buckets[key] = bucket = [];
                }
                foreach (int j in bucket)
                {
                    pairs.Add(j < i ? (j, i) : (i, j));
                }
                bucket.Add(i);
            }
        }

        // exact (title, author) equality — covers books without signatures too
        var metaBuckets = new Dictionary<(string, string), List<int>>();
        for (int i = 0; i < rows.Count; i++)
        {
            if (!HasInformativeTitle(rows[i]))
            {
                continue;
            }
            string title = Normalize.Meta(rows[i].Title);
            string author = Normalize.Meta(rows[i].Author);
            var key = (title, author);
            if (!metaBuckets.TryGetValue(key, out List<int>? bucket))
            {
                metaBuckets[key] = bucket = [];
            }
            foreach (int j in bucket)
            {
                pairs.Add(j < i ? (j, i) : (i, j));
            }
            bucket.Add(i);
        }

        return pairs;
    }

    private static ulong BucketHash(long[] sig, int band, int rowsPerBand)
    {
        unchecked
        {
            ulong h = 14695981039346656037UL ^ (ulong)band;
            for (int r = 0; r < rowsPerBand; r++)
            {
                h = (h ^ (ulong)sig[band * rowsPerBand + r]) * 1099511628211UL;
            }
            return h;
        }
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
