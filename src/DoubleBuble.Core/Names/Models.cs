namespace DoubleBuble.Core.Names;

/// <summary>One file in a name-similarity group; ExactDup = shares sha256 with a sibling.</summary>
public sealed record NameMember(
    string Path, string Name, string Ext, string FileType,
    long SizeBytes, bool TypeMismatch, bool ExactDup, bool WebAsset = false);

/// <summary>Files sharing a normalized base name + extension (2+ members).</summary>
public sealed record NameGroup(string Base, string Ext, IReadOnlyList<NameMember> Members)
{
    public int Count => Members.Count;
}

/// <summary>Name-similarity report: groups + totals for the summary line.</summary>
public sealed record NameReport(IReadOnlyList<NameGroup> Groups)
{
    public int Files => Groups.Sum(group => group.Count);
}
