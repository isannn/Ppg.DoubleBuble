using System.Collections.Concurrent;
using DoubleBuble.Core.Catalog;

namespace DoubleBuble.Core.Phash;

/// <summary>Fills missing pHashes and groups hashed photos by Hamming distance.</summary>
public sealed class SimilarityService
{
    public const int DefaultBatchSize = 500;

    private static readonly ParallelOptions HashParallel = new()
    {
        MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2)
    };

    /// <summary>
    /// Computes pHashes for catalog photos that lack them, batch by
    /// batch. progress (optional) reports cumulative processed count.
    /// </summary>
    public static async Task<PhashFillResult> EnsureHashesAsync(
        ICatalog catalog,
        IProgress<int>? progress = null,
        int batchSize = DefaultBatchSize,
        CancellationToken ct = default)
    {
        int hashed = 0;
        int failed = 0;
        int done = 0;

        while (true)
        {
            List<string> pending = await catalog.LoadPendingPhotoPathsAsync(batchSize, ct);
            if (pending.Count == 0)
            {
                break;
            }

            var saves = new ConcurrentBag<PhashSave>();
            var failures = new ConcurrentBag<string>();

            await Parallel.ForEachAsync(pending, HashParallel, (path, _) =>
            {
                PhashResult result = PHashService.Compute(path);
                if (result.Hash is long hash)
                {
                    saves.Add(new PhashSave(path, hash, result.ExifDate, result.ExifCamera));
                }
                else
                {
                    failures.Add(path);
                }
                progress?.Report(Interlocked.Increment(ref done));
                return ValueTask.CompletedTask;
            });

            await catalog.SavePhashesAsync(saves.ToList(), failures.ToList(), ct);
            hashed += saves.Count;
            failed += failures.Count;
        }

        return new PhashFillResult(hashed, failed, AlreadyDone: 0);
    }

    /// <summary>Union-find clustering over pairwise Hamming distance.</summary>
    public static SimReport BuildReport(IReadOnlyList<PhotoRow> rows, int threshold)
    {
        int[] parent = new int[rows.Count];
        int[] maxDist = new int[rows.Count];
        for (int i = 0; i < parent.Length; i++)
        {
            parent[i] = i;
        }

        for (int i = 0; i < rows.Count; i++)
        {
            for (int j = i + 1; j < rows.Count; j++)
            {
                int distance = PHashService.Hamming(rows[i].Phash, rows[j].Phash);
                if (distance <= threshold)
                {
                    Union(parent, maxDist, i, j, distance);
                }
            }
        }

        List<SimGroup> groups = rows
            .Select((row, i) => (row, root: Find(parent, i)))
            .GroupBy(pair => pair.root, pair => pair.row)
            .Where(group => group.Count() > 1)
            .Select(group => new SimGroup(
                maxDist[Find(parent, group.Key)],
                group
                    .OrderBy(row => SortKey(row))
                    .ThenBy(row => row.Path, StringComparer.OrdinalIgnoreCase)
                    .ToList()))
            .OrderByDescending(group => group.Count)
            .ThenByDescending(group => group.WastedBytes)
            .ToList();

        return new SimReport(groups, threshold, rows.Count);
    }

    /// <summary>Probable-original ordering: EXIF date, else file mtime.</summary>
    private static DateTimeOffset SortKey(PhotoRow row)
    {
        return row.ExifDate
            ?? new DateTimeOffset(new DateTime(row.MtimeTicks, DateTimeKind.Utc));
    }

    private static int Find(int[] parent, int i)
    {
        while (parent[i] != i)
        {
            parent[i] = parent[parent[i]];
            i = parent[i];
        }
        return i;
    }

    private static void Union(int[] parent, int[] maxDist, int a, int b, int distance)
    {
        int ra = Find(parent, a);
        int rb = Find(parent, b);
        if (ra == rb)
        {
            maxDist[ra] = Math.Max(maxDist[ra], distance);
            return;
        }
        parent[rb] = ra;
        maxDist[ra] = Math.Max(Math.Max(maxDist[ra], maxDist[rb]), distance);
    }
}
