using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Dedup;

namespace DoubleBuble.Core.Names;

/// <summary>Groups catalog rows by (normalized base name, ext) — a duplicate-candidate signal.</summary>
public sealed class NameSimService(ICatalog catalog)
{
    /// <summary>Fetch ok-rows from the catalog and build name-similarity groups.</summary>
    public async Task<NameReport> LoadReportAsync(string? fileType = null, long minSize = 0,
        Keep.KeeperRules? rules = null, CancellationToken ct = default)
    {
        List<DupRow> rows = await catalog.LoadNameRowsAsync(fileType, minSize, ct);
        var reasons = new Dictionary<string, List<string>>();
        return new NameReport(GroupRows(rows, rules, reasons), Dedup.DedupService.ReasonsOf(reasons));
    }

    /// <summary>Flat rows → groups keyed by (base, ext), members ordered by path;
    /// rules re-rank members and collect keeper reasons.</summary>
    public static List<NameGroup> GroupRows(IEnumerable<DupRow> rows,
        Keep.KeeperRules? rules = null, Dictionary<string, List<string>>? reasons = null)
    {
        return rows
            .GroupBy(row => (
                Base: NameNormalizer.Normalize(row.Name),
                Ext: row.Ext.ToLowerInvariant()))
            .Where(group => group.Count() > 1)
            .Select(group => new NameGroup(
                group.Key.Base,
                group.Key.Ext,
                Keep.KeeperService.Apply(
                    group.Select(row => new NameMember(
                            row.Path, row.Name, row.Ext, row.FileType,
                            row.SizeBytes, row.TypeMismatch,
                            ExactDup: row.Sha256 != null
                                && group.Count(other => other != row
                                    && other.Sha256 != null
                                    && other.Sha256.SequenceEqual(row.Sha256)) > 0,
                            row.WebAsset, row.MtimeTicks))
                        .OrderBy(member => member.Path, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    ToInput, rules, reasons)))
            .OrderByDescending(group => group.Count)
            .ThenBy(group => group.Base, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static Keep.KeeperInput ToInput(NameMember m) =>
        new(m.Path, m.Ext, m.SizeBytes, m.MtimeTicks);
}
