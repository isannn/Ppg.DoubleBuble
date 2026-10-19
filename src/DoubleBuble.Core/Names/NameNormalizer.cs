using System.Text.RegularExpressions;

namespace DoubleBuble.Core.Names;

/// <summary>Strips copy markers from a file stem: "(1)", "- Copy", "_2", " - копия".</summary>
public static partial class NameNormalizer
{
    [GeneratedRegex(@"\s*\(\d+\)")]
    private static partial Regex ParenCounter();

    [GeneratedRegex(@"\s*-\s*(?:copy|копия)(?:\s*\(\d+\))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex CopySuffix();

    [GeneratedRegex(@"\s*_copy\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex UnderscoreCopy();

    [GeneratedRegex(@"[_\-]\s*\d+\s*$")]
    private static partial Regex TrailingCounter();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>Base name for grouping: stem without copy markers, whitespace-collapsed.</summary>
    public static string Normalize(string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string original = stem;
        string previous;
        do
        {
            previous = stem;
            stem = ParenCounter().Replace(stem, "");
            stem = CopySuffix().Replace(stem, "");
            stem = UnderscoreCopy().Replace(stem, "");
            stem = TrailingCounter().Replace(stem, "");
            stem = stem.Trim();
        }
        while (stem != previous);

        stem = Whitespace().Replace(stem, " ");
        return stem.Length == 0 ? original : stem;
    }
}
