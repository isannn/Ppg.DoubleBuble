using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;

namespace DoubleBuble.Core.Actions;

/// <summary>Physical delete via the Windows Recycle Bin — journaled like
/// quarantine, but there is no undo (restoration is manual, via Explorer).
/// Anything the shell can't recycle is a per-item failure — never a
/// silent fallback to permanent delete.</summary>
public static class DeleteService
{
    /// <summary>Item target written into the journal for delete ops.</summary>
    public const string RecycleBinTarget = "recycle-bin";

    /// <summary>Same validation as quarantine; pending targets are the
    /// recycle-bin marker since the shell decides where files land.</summary>
    public static Task<ActionPlan> PlanAsync(
        ICatalog catalog, IReadOnlyList<string> paths,
        bool allowWebAssets = false, CancellationToken ct = default)
    {
        return ActionPlanner.PlanAsync(catalog, paths, allowWebAssets,
            _ => RecycleBinTarget, ActionKind.Delete, ct);
    }

    /// <summary>Send pending items to the Recycle Bin; journal every
    /// outcome and mark deleted catalog rows missing right away.</summary>
    public static Task<OpSummary> ApplyAsync(
        ICatalog catalog, ActionPlan plan, CancellationToken ct = default)
    {
        return ApplyAsync(catalog, plan, new RecycleBinFileDeleter(), ct);
    }

    /// <summary>Injectable variant for tests — never reaches for the real bin.</summary>
    internal static async Task<OpSummary> ApplyAsync(
        ICatalog catalog, ActionPlan plan, IFileDeleter deleter,
        CancellationToken ct = default)
    {
        IFileDeleter bin = deleter;
        (long opId, IReadOnlyList<long> itemIds) =
            await catalog.InsertOperationAsync(ActionKind.Delete, plan.Items, ct);

        var results = new List<ActionItem>(plan.Items.Count);
        var deleted = new List<string>(plan.Items.Count);
        int idx = 0;
        foreach (ActionItem item in plan.Items)
        {
            long itemId = itemIds[idx++];
            if (item.Status != ItemStatus.Pending)
            {
                results.Add(item with { Id = itemId });
                continue;
            }
            ItemStatus status; string? error = null;
            try
            {
                bin.DeleteToRecycleBin(item.Source);
                status = ItemStatus.Deleted;
                deleted.Add(item.Source);
            }
            catch (Exception ex)
            {
                status = ItemStatus.Failed;
                error = ex.Message;
            }
            var done = item with { Id = itemId, Status = status, Error = error };
            await catalog.UpdateItemAsync(itemId, done, ct);
            results.Add(done);
        }

        OpStatus opStatus = OpStatusOf(results);
        await catalog.FinishOperationAsync(opId, opStatus, ct);
        if (deleted.Count > 0)
        {
            await catalog.MarkPathsMissingAsync(deleted, ct);
        }
        return await catalog.LoadOpAsync(opId, ct)
            ?? new OpSummary(opId, nameof(ActionKind.Delete), opStatus.ToString().ToLowerInvariant(),
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, results);
    }

    private static OpStatus OpStatusOf(IReadOnlyList<ActionItem> items)
    {
        int failed = items.Count(i => i.Status == ItemStatus.Failed);
        int deleted = items.Count(i => i.Status == ItemStatus.Deleted);
        if (failed == 0 && deleted > 0)
        {
            return OpStatus.Done;
        }
        return deleted > 0 ? OpStatus.Partial : OpStatus.Failed;
    }
}
