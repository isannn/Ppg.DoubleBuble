using System.Security.Cryptography;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;

namespace DoubleBuble.Core.Actions;

/// <summary>Safe file actions: plan → apply → undo over the operation journal.
/// Nothing is ever deleted — quarantine is a move; cross-volume move is
/// copy + sha256 verify + delete-source.</summary>
public static class QuarantineService
{
    public static string ResolveRoot(AppConfig cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.QuarantineRoot))
        {
            return Path.GetFullPath(cfg.QuarantineRoot);
        }
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DoubleBuble", "quarantine");
    }

    /// <summary>Validate inputs against the catalog; refused items carry the reason.
    /// The op id inside targets is a placeholder until Apply inserts the op row —
    /// plan prints use it as-is.</summary>
    public static async Task<ActionPlan> PlanAsync(
        ICatalog catalog, AppConfig cfg, IReadOnlyList<string> paths,
        bool allowWebAssets = false, CancellationToken ct = default)
    {
        Dictionary<string, ActionableFile> rows =
            await catalog.LoadActionableAsync(paths, ct);
        var items = new List<ActionItem>(paths.Count);
        foreach (string path in paths)
        {
            if (!rows.TryGetValue(path, out ActionableFile? row))
            {
                items.Add(new(path, null, ItemStatus.Refused, "not in catalog"));
            }
            else if (row.Status != FileStatus.Ok)
            {
                items.Add(new(path, null, ItemStatus.Refused, $"status={row.Status.ToString().ToLowerInvariant()}"));
            }
            else if (row.IsWebAsset && !allowWebAssets)
            {
                items.Add(new(path, null, ItemStatus.Refused,
                    "web_asset — use `hardlink` or --allow-web-assets"));
            }
            else
            {
                items.Add(new(path, TargetFor(cfg, "<op>", path)));
            }
        }
        return new ActionPlan(ActionKind.Quarantine, items);
    }

    /// <summary>Move pending items into quarantine; journal every outcome.</summary>
    public static async Task<OpSummary> ApplyAsync(
        ICatalog catalog, AppConfig cfg, ActionPlan plan,
        CancellationToken ct = default)
    {
        string qroot = ResolveRoot(cfg);
        (long opId, IReadOnlyList<long> itemIds) =
            await catalog.InsertOperationAsync(ActionKind.Quarantine, plan.Items, ct);

        var results = new List<ActionItem>(plan.Items.Count);
        int idx = 0;
        foreach (ActionItem item in plan.Items)
        {
            long itemId = itemIds[idx++];
            if (item.Status != ItemStatus.Pending)
            {
                results.Add(item with { Id = itemId });
                continue;
            }
            string target = TargetFor(cfg, opId.ToString(), item.Source, qroot);
            ItemStatus status; string? error = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Move(item.Source, target);
                status = ItemStatus.Moved;
            }
            catch (Exception ex)
            {
                status = ItemStatus.Failed;
                error = ex.Message;
            }
            var done = item with { Id = itemId, Target = target, Status = status, Error = error };
            await catalog.UpdateItemAsync(itemId, done, ct);
            results.Add(done);
        }

        OpStatus opStatus = OpStatusOf(results);
        await catalog.FinishOperationAsync(opId, opStatus, ct);
        return await catalog.LoadOpAsync(opId, ct)
            ?? new OpSummary(opId, nameof(ActionKind.Quarantine), opStatus.ToString().ToLowerInvariant(),
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, results);
    }

    /// <summary>Restore every moved item of an op. Occupied source slots are skipped.</summary>
    public static async Task<OpSummary?> UndoAsync(
        ICatalog catalog, AppConfig cfg, long opId, CancellationToken ct = default)
    {
        OpSummary? op = await catalog.LoadOpAsync(opId, ct);
        if (op is null)
        {
            return null;
        }

        var results = new List<ActionItem>(op.Items.Count);
        foreach (ActionItem item in op.Items)
        {
            if (item.Status != ItemStatus.Moved || item.Target is null)
            {
                results.Add(item);
                continue;
            }
            ItemStatus status; string? error = null;
            if (!File.Exists(item.Target))
            {
                status = ItemStatus.Skipped;
                error = "quarantined file missing";
            }
            else if (File.Exists(item.Source))
            {
                status = ItemStatus.Skipped;
                error = "original path occupied";
            }
            else
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(item.Source)!);
                    Move(item.Target, item.Source);
                    status = ItemStatus.Restored;
                }
                catch (Exception ex)
                {
                    status = ItemStatus.Failed;
                    error = ex.Message;
                }
            }
            var done = item with { Status = status, Error = error };
            await catalog.UpdateItemAsync(item.Id!.Value, done, ct);
            results.Add(done);
        }

        OpStatus opStatus = results.Any(i => i.Status == ItemStatus.Failed)
            ? OpStatus.Partial : OpStatus.Undone;
        await catalog.FinishOperationAsync(opId, opStatus, ct);
        return await catalog.LoadOpAsync(opId, ct);
    }

    /// <summary>Move semantics: same volume rename, else verified copy+delete.</summary>
    private static void Move(string source, string target)
    {
        string? srcRoot = Path.GetPathRoot(Path.GetFullPath(source));
        string? dstRoot = Path.GetPathRoot(Path.GetFullPath(target));
        if (string.Equals(srcRoot, dstRoot, StringComparison.OrdinalIgnoreCase))
        {
            File.Move(source, target);
            return;
        }
        MoveVerified(source, target);
    }

    /// <summary>Cross-volume move: copy → sha256 verify → delete source.
    /// Internal for tests — the same-volume branch can't be forced on one drive.</summary>
    internal static void MoveVerified(string source, string target)
    {
        File.Copy(source, target, overwrite: false);
        if (!BytesEqual(source, target))
        {
            File.Delete(target);
            throw new IOException("copy verification failed — source kept");
        }
        File.Delete(source);
    }

    private static bool BytesEqual(string a, string b)
    {
        using var ha = SHA256.Create();
        using var fa = File.OpenRead(a);
        using var fb = File.OpenRead(b);
        byte[] ha1 = ha.ComputeHash(fa);
        byte[] hb1 = ha.ComputeHash(fb);
        return ha1.AsSpan().SequenceEqual(hb1);
    }

    private static string TargetFor(AppConfig cfg, string opId, string source, string? qroot = null)
    {
        string root = qroot ?? ResolveRoot(cfg);
        string full = Path.GetFullPath(source);
        string relative = full.Replace(":", "").TrimStart(Path.DirectorySeparatorChar);
        return Path.Combine(root, opId, relative);
    }

    private static OpStatus OpStatusOf(IReadOnlyList<ActionItem> items)
    {
        int failed = items.Count(i => i.Status == ItemStatus.Failed);
        int moved = items.Count(i => i.Status == ItemStatus.Moved);
        if (failed == 0 && moved > 0)
        {
            return OpStatus.Done;
        }
        return moved > 0 ? OpStatus.Partial : OpStatus.Failed;
    }
}
