using System.Collections.Concurrent;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Core.Phash;

namespace DoubleBuble.Core.Video;

/// <summary>Fills video fingerprints and groups videos by duration + frame-hash similarity.</summary>
public static class VideoSimilarityService
{
    public const int DefaultBatchSize = 200;
    public const int MinSlotMatches = 3;

    private static readonly ParallelOptions ProbeParallel = new()
    {
        MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2)
    };

    /// <summary>Probe pending videos (incremental; failures marked via vphash_at).</summary>
    public static async Task<VideoFillResult> EnsurePrintsAsync(
        ICatalog catalog, AppConfig config,
        IProgress<int>? progress = null,
        int batchSize = DefaultBatchSize,
        CancellationToken ct = default)
    {
        int probed = 0;
        int failed = 0;
        int done = 0;

        while (true)
        {
            List<string> pending = await catalog.LoadPendingVideoPathsAsync(batchSize, ct);
            if (pending.Count == 0)
            {
                break;
            }

            var prints = new ConcurrentBag<VideoPrint>();
            var failures = new ConcurrentBag<string>();

            await Parallel.ForEachAsync(pending, ProbeParallel, async (path, token) =>
            {
                VideoPrint? print = await VideoProbe.ProbeAsync(
                    path, config.FfprobePath, config.FfmpegPath, token);
                if (print is not null)
                {
                    prints.Add(print);
                }
                else
                {
                    failures.Add(path);
                }
                progress?.Report(Interlocked.Increment(ref done));
            });

            await catalog.SaveVideoPrintsAsync(prints.ToList(), failures.ToList(), ct);
            probed += prints.Count;
            failed += failures.Count;
        }

        return new VideoFillResult(probed, failed);
    }

    /// <summary>Similar when duration is within 2 % (±2 s slack) AND ≥3/4 slots match.</summary>
    public static bool AreSimilar(VideoRow a, VideoRow b, int threshold)
    {
        double slack = Math.Max(2.0, Math.Min(a.DurationSeconds, b.DurationSeconds) * 0.02);
        if (Math.Abs(a.DurationSeconds - b.DurationSeconds) > slack)
        {
            return false;
        }

        int matches = 0;
        for (int slot = 0; slot < a.Hashes.Length && slot < b.Hashes.Length; slot++)
        {
            if (PHashService.Hamming(a.Hashes[slot], b.Hashes[slot]) <= threshold)
            {
                matches++;
            }
        }
        return matches >= MinSlotMatches;
    }

    /// <summary>Union-find clustering over the similarity predicate.</summary>
    public static VideoReport BuildVideoReport(IReadOnlyList<VideoRow> rows, int threshold,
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
                    clustering.Union(i, j, MaxSlotDistance(rows[i], rows[j]));
                }
            }
        }

        List<VideoGroup> groups = clustering.Components(rows.Count)
            .Where(component => component.Count() > 1)
            .Select(component =>
            {
                List<VideoRow> members = Keep.KeeperService.Apply(
                    component
                        .Select(i => rows[i])
                        .OrderBy(row => row.MtimeTicks)
                        .ThenBy(row => row.Path, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    ToInput, rules, reasons);
                double spread = members.Max(m => m.DurationSeconds) - members.Min(m => m.DurationSeconds);
                return new VideoGroup(clustering.MaxDistance(component.Key), spread, members);
            })
            .OrderByDescending(group => group.Count)
            .ThenByDescending(group => group.WastedBytes)
            .ToList();

        return new VideoReport(groups, threshold, rows.Count, Dedup.DedupService.ReasonsOf(reasons));
    }

    internal static Keep.KeeperInput ToInput(VideoRow row)
    {
        string[] parts = row.Resolution.Split('x');
        int? w = parts.Length == 2 && int.TryParse(parts[0], out int pw) ? pw : null;
        int? h = parts.Length == 2 && int.TryParse(parts[1], out int ph) ? ph : null;
        return new Keep.KeeperInput(row.Path, row.Ext, row.SizeBytes, row.MtimeTicks, null, w, h);
    }

    /// <summary>Worst per-slot distance — the group's closeness metric.</summary>
    private static int MaxSlotDistance(VideoRow a, VideoRow b)
    {
        int worst = 0;
        for (int slot = 0; slot < a.Hashes.Length && slot < b.Hashes.Length; slot++)
        {
            worst = Math.Max(worst, PHashService.Hamming(a.Hashes[slot], b.Hashes[slot]));
        }
        return worst;
    }
}
