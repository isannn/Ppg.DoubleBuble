using DoubleBuble.Core.Catalog;

namespace DoubleBuble.Core.Actions;

/// <summary>Shared plan validation for file actions: only cataloged
/// status=ok files are actionable, web assets refuse unless allowed.
/// Targets come from the caller (quarantine path, recycle-bin, keeper).</summary>
internal static class ActionPlanner
{
    public static async Task<ActionPlan> PlanAsync(
        ICatalog catalog, IReadOnlyList<string> paths, bool allowWebAssets,
        Func<string, string?> targetFor, ActionKind kind, CancellationToken ct = default)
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
                items.Add(new(path, targetFor(path)));
            }
        }
        return new ActionPlan(kind, items);
    }
}
