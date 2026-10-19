namespace DoubleBuble.Core.Dedup;

/// <summary>Flat catalog row: one file belonging to a duplicate group.</summary>
public sealed record DupRow(
    string Path, string Name, string Ext, string FileType,
    long SizeBytes, bool TypeMismatch, byte[]? Sha256,
    bool WebAsset = false);

/// <summary>One member of an exact-duplicate group.</summary>
public sealed record DupMember(
    string Path, string Name, string Ext, string FileType,
    long SizeBytes, bool TypeMismatch, bool WebAsset = false);

/// <summary>Files with identical size_bytes + sha256 (2+ members).</summary>
public sealed record DupGroup(long SizeBytes, string Sha256Hex, IReadOnlyList<DupMember> Members)
{
    public int Count => Members.Count;
    public long WastedBytes => SizeBytes * (Count - 1);
}

/// <summary>Totals across all groups.</summary>
public sealed record DupStats(int Groups, int Files, long WastedBytes);

/// <summary>Groups + totals — the whole dedup-list result.</summary>
public sealed record DupReport(IReadOnlyList<DupGroup> Groups, DupStats Stats);
