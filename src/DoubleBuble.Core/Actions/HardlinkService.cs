using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;

namespace DoubleBuble.Core.Actions;

/// <summary>Byte-identical files → hardlinks: first path per sha256-group is kept,
/// the rest are relinked to it. Crash-safe via .hardlink-tmp rename dance.
/// NTFS/Windows only — CreateHardLink failures mark items, never crash.</summary>
public static class HardlinkService
{
    /// <summary>Group inputs by sha256; items refused when not in catalog,
    /// not ok-status, or sha256 missing/unique (nothing to link to).</summary>
    public static async Task<ActionPlan> PlanAsync(
        ICatalog catalog, AppConfig cfg, IReadOnlyList<string> paths,
        CancellationToken ct = default)
    {
        Dictionary<string, ActionableFile> rows = await catalog.LoadActionableAsync(paths, ct);
        var byHash = rows
            .Where(pair => pair.Value.Sha256 is not null && pair.Value.Status == FileStatus.Ok)
            .GroupBy(pair => Convert.ToHexString(pair.Value.Sha256!), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .ToDictionary(group => group.Key, StringComparer.OrdinalIgnoreCase);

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
            else if (row.Sha256 is null)
            {
                items.Add(new(path, null, ItemStatus.Refused, "no sha256"));
            }
            else
            {
                string hex = Convert.ToHexString(row.Sha256);
                if (!byHash.TryGetValue(hex, out var group))
                {
                    items.Add(new(path, null, ItemStatus.Refused, "unique content"));
                }
                else
                {
                    string keeper = group.Select(pair => pair.Key)
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).First();
                    items.Add(path == keeper
                        ? new ActionItem(path, null, ItemStatus.Skipped, "keeper")
                        : new ActionItem(path, keeper));
                }
            }
        }
        return new ActionPlan(ActionKind.Hardlink, items);
    }

    /// <summary>Relink pending items to their keeper via tmp-rename + CreateHardLink.</summary>
    public static async Task<OpSummary> ApplyAsync(
        ICatalog catalog, AppConfig cfg, ActionPlan plan,
        CancellationToken ct = default)
    {
        (long opId, IReadOnlyList<long> itemIds) =
            await catalog.InsertOperationAsync(ActionKind.Hardlink, plan.Items, ct);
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
            ItemStatus status; string? error = null;
            try
            {
                Relink(item.Source, item.Target!);
                status = ItemStatus.Linked;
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

        OpStatus opStatus = results.Any(i => i.Status == ItemStatus.Failed)
            ? OpStatus.Partial : OpStatus.Done;
        await catalog.FinishOperationAsync(opId, opStatus, ct);
        return await catalog.LoadOpAsync(opId, ct)
            ?? new OpSummary(opId, nameof(ActionKind.Hardlink), opStatus.ToString().ToLowerInvariant(),
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, results);
    }

    /// <summary>source → hardlink to keeper. tmp-name dance keeps the
    /// duplicate's bytes recoverable if link creation fails.</summary>
    internal static void Relink(string dupPath, string keeperPath)
    {
        string tmp = dupPath + ".hardlink-tmp";
        File.Move(dupPath, tmp);
        try
        {
            if (!CreateHardLink(dupPath, keeperPath, IntPtr.Zero))
            {
                throw new IOException($"CreateHardLink failed (win32 {Marshal.GetLastWin32Error()})");
            }
            File.Delete(tmp);
        }
        catch
        {
            if (!File.Exists(dupPath) && File.Exists(tmp))
            {
                File.Move(tmp, dupPath); // restore the original dup
            }
            throw;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}
