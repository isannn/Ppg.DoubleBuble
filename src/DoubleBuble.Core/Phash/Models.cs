namespace DoubleBuble.Core.Phash;

/// <summary>Result of hashing one file: 64-bit pHash + optional EXIF.</summary>
public sealed record PhashResult(long? Hash, DateTimeOffset? ExifDate, string? ExifCamera);

/// <summary>One computed hash ready to persist (keyed by catalog path).</summary>
public sealed record PhashSave(string Path, long Hash, DateTimeOffset? ExifDate, string? ExifCamera);

/// <summary>Catalog photo row carrying a perceptual hash.</summary>
public sealed record PhotoRow(
    string Path, string Name, string Ext,
    long SizeBytes, long MtimeTicks, long Phash,
    DateTimeOffset? ExifDate, string? ExifCamera,
    bool TypeMismatch, bool WebAsset);

/// <summary>Photos within Hamming distance (transitively merged), 2+ members.</summary>
public sealed record SimGroup(int MaxDistance, IReadOnlyList<PhotoRow> Members)
{
    public int Count => Members.Count;

    /// <summary>Bytes that would be freed keeping the largest member.</summary>
    public long WastedBytes => Members.Sum(m => m.SizeBytes) - Members.Max(m => m.SizeBytes);
}

/// <summary>Near-duplicate report: groups + context.</summary>
public sealed record SimReport(
    IReadOnlyList<SimGroup> Groups, int Threshold, int TotalFiles,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Reasons = null)
{
    public int TotalGrouped => Groups.Sum(g => g.Count);
}

/// <summary>Outcome of the incremental hash-fill pass.</summary>
public sealed record PhashFillResult(int Hashed, int Failed, int AlreadyDone);
