namespace DoubleBuble.Core.Video;

/// <summary>Computed video fingerprint: container metadata + 4 slot frame hashes.</summary>
public sealed record VideoPrint(
    string Path,
    double DurationSeconds,
    int Width,
    int Height,
    string? Codec,
    long[] Hashes)
{
    public string Resolution => $"{Width}x{Height}";
}

/// <summary>Catalog video row carrying a fingerprint.</summary>
public sealed record VideoRow(
    string Path, string Name, string Ext,
    long SizeBytes, long MtimeTicks,
    double DurationSeconds, string Resolution, string? Codec,
    long[] Hashes,
    bool TypeMismatch, bool WebAsset);

/// <summary>Videos similar by duration + ≥3/4 slot hashes, 2+ members.</summary>
public sealed record VideoGroup(
    int MaxSlotDistance,
    double DurationSpreadSeconds,
    IReadOnlyList<VideoRow> Members)
{
    public int Count => Members.Count;
    public long WastedBytes => Members.Sum(m => m.SizeBytes) - Members.Max(m => m.SizeBytes);
}

/// <summary>Video near-dup report.</summary>
public sealed record VideoReport(
    IReadOnlyList<VideoGroup> Groups, int Threshold, int TotalFiles,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Reasons = null)
{
    public int TotalGrouped => Groups.Sum(g => g.Count);
}

/// <summary>Outcome of the video fingerprint fill pass.</summary>
public sealed record VideoFillResult(int Probed, int Failed);

/// <summary>Raised when ffmpeg/ffprobe is not on PATH.</summary>
public sealed class ToolMissingException(string tool) : Exception($"required tool not found on PATH: {tool}")
{
    public string Tool { get; } = tool;
}
