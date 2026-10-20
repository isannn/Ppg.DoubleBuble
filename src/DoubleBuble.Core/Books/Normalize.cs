using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DoubleBuble.Core.Books;

/// <summary>Canonicalization for book metadata and text fingerprinting.</summary>
public static partial class Normalize
{
    /// <summary>Canonical metadata key: NFKD diacritics stripped, lowercase,
    /// punctuation removed, whitespace collapsed.</summary>
    public static string Meta(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string decomposed = value.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(' ');
            }
        }
        return Collapse().Replace(sb.ToString(), " ").Trim();
    }

    /// <summary>Word tokens of normalized text (for shingles). Skips
    /// 1-char tokens and pure punctuation.</summary>
    public static IEnumerable<string> Words(string text)
    {
        string norm = Meta(text);
        foreach (string word in norm.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length > 1)
            {
                yield return word;
            }
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Collapse();
}
