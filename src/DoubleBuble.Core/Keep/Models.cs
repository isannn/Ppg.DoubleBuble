namespace DoubleBuble.Core.Keep;

/// <summary>Configurable keeper-preference rules — all optional, order = priority.</summary>
public sealed record KeeperRules
{
    /// <summary>Ordered path prefixes — earlier prefix wins over later/absent.</summary>
    public IReadOnlyList<string> PreferRoots { get; init; } = [];
    /// <summary>Ordered extensions (dot-less) — earlier wins; only compared when both listed.</summary>
    public IReadOnlyList<string> PreferExts { get; init; } = [];
    /// <summary>oldest | newest — on exif ?? mtime.</summary>
    public string? Prefer { get; init; }
    /// <summary>highest | lowest — pixel count, photo/video only.</summary>
    public string? PreferResolution { get; init; }
    /// <summary>largest | smallest — final size tie-break.</summary>
    public string? PreferSize { get; init; }

    public bool IsEmpty => PreferRoots.Count == 0 && PreferExts.Count == 0
        && Prefer is null && PreferResolution is null && PreferSize is null;
}

/// <summary>Normalized per-member scoring view — every row type maps into this.</summary>
public sealed record KeeperInput(
    string Path, string Ext, long SizeBytes, long MtimeTicks,
    DateTimeOffset? ExifDate = null, int? Width = null, int? Height = null)
{
    public long DateTicks => (ExifDate ?? new DateTimeOffset(new DateTime(MtimeTicks, DateTimeKind.Utc))).UtcTicks;
    public long? Pixels => Width is int w && Height is int h ? (long)w * h : null;
}

/// <summary>Ranked member: original row + keeper flag + human-readable reasons.</summary>
public sealed record KeeperScored<T>(T Member, bool IsKeeper, IReadOnlyList<string> Reasons);
