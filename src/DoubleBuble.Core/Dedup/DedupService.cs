using DoubleBuble.Core.Catalog;

namespace DoubleBuble.Core.Dedup;

/// <summary>Exact-duplicate grouping on top of the catalog.</summary>
public sealed class DedupService(ICatalog catalog)
{
    private static readonly string[] SizeUnits = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>Load member rows from the catalog and group them.</summary>
    public async Task<DupReport> LoadReportAsync(string? fileType = null, long minSize = 0,
        CancellationToken ct = default)
    {
        List<DupRow> rows = await catalog.LoadDuplicatesAsync(fileType, minSize, ct);
        List<DupGroup> groups = GroupRows(rows);
        var stats = new DupStats(
            Groups: groups.Count,
            Files: groups.Sum(group => group.Count),
            WastedBytes: groups.Sum(group => group.WastedBytes));
        return new DupReport(groups, stats);
    }

    /// <summary>Flat rows → groups ordered by wasted space desc.</summary>
    public static List<DupGroup> GroupRows(IEnumerable<DupRow> rows)
    {
        return rows
            .Where(row => row.Sha256 != null)
            .GroupBy(row => (row.SizeBytes, Sha256Hex: Convert.ToHexString(row.Sha256)))
            .Where(group => group.Count() > 1)
            .Select(group => new DupGroup(
                group.Key.SizeBytes,
                group.Key.Sha256Hex,
                group.Select(row => new DupMember(
                        row.Path, row.Name, row.Ext, row.FileType,
                        row.SizeBytes, row.TypeMismatch, row.WebAsset))
                    .OrderBy(member => member.Path, StringComparer.OrdinalIgnoreCase)
                    .ToList()))
            .OrderByDescending(group => group.WastedBytes)
            .ThenBy(group => group.Members[0].Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Int64-exact human size: 0 → "0 B", 1024 → "1.0 KB".</summary>
    public static string FormatBytes(long bytes)
    {
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < SizeUnits.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{bytes} B"
            : $"{value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} {SizeUnits[unit]}";
    }
}
