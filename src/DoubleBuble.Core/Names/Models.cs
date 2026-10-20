namespace DoubleBuble.Core.Names;

/// <summary>One file in a name-similarity group; ExactDup = shares sha256 with a sibling.</summary>
public sealed record NameMember(
    string Path, string Name, string Ext, string FileType,
    long SizeBytes, bool TypeMismatch, bool ExactDup, bool WebAsset = false,
    long MtimeTicks = 0);

/// <summary>Files sharing a normalized base name + extension (2+ members).</summary>
public sealed record NameGroup(string Base, string Ext, IReadOnlyList<NameMember> Members)
{
    public int Count => Members.Count;
}

/// <summary>Name-similarity report: groups + totals for the summary line.
/// Reasons maps member path → keeper-score reasons (null when no rules).</summary>
public sealed record NameReport(IReadOnlyList<NameGroup> Groups,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Reasons = null)
{
    public int Files => Groups.Sum(group => group.Count);
}
