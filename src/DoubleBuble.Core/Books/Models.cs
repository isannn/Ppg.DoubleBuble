namespace DoubleBuble.Core.Books;

/// <summary>Extracted ebook metadata (container-level, may be partial).</summary>
public sealed record BookMeta(string? Title, string? Author, int? Year, int? Words);

/// <summary>Persisted per-file fingerprint: metadata + MinHash signature over text shingles.</summary>
public sealed record BookSig(
    string Path,
    BookMeta Meta,
    long[] Signature);

/// <summary>Catalog ebook row carrying metadata + fingerprint.</summary>
public sealed record BookRow(
    string Path, string Name, string Ext,
    long SizeBytes, long MtimeTicks,
    string? Title, string? Author, int? Year, int? Words,
    long[] Signature,
    bool TypeMismatch, bool WebAsset);

/// <summary>Books similar by MinHash Jaccard or equal normalized (title, author), 2+ members.</summary>
public sealed record BookGroup(
    double MaxSimilarity,
    IReadOnlyList<BookRow> Members)
{
    public int Count => Members.Count;
    public long WastedBytes => Members.Sum(m => m.SizeBytes) - Members.Max(m => m.SizeBytes);
}

/// <summary>Book near-dup report (threshold as Jaccard 0..1).</summary>
public sealed record BookReport(
    IReadOnlyList<BookGroup> Groups, double Threshold, int TotalFiles,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Reasons = null)
{
    public int TotalGrouped => Groups.Sum(g => g.Count);
}

/// <summary>Outcome of the book fingerprint fill pass.</summary>
public sealed record BookFillResult(int Extracted, int Failed);

/// <summary>Raised when a book file cannot be opened/extracted (file → failed, scan continues).</summary>
public sealed class BookExtractException(string path, string reason)
    : Exception($"cannot extract {path}: {reason}");
