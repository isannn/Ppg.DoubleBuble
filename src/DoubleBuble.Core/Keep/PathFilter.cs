using System.Text.RegularExpressions;

namespace DoubleBuble.Core.Keep;

/// <summary>Include/exclude glob filter over member paths — same wildcard
/// semantics as scanner exclusions (matches full path or file name).</summary>
public sealed class PathFilter
{
    private readonly IReadOnlyList<Regex> _include;
    private readonly IReadOnlyList<Regex> _exclude;

    public PathFilter(IReadOnlyList<string> include, IReadOnlyList<string> exclude)
    {
        _include = include.Select(Wildcard).ToList();
        _exclude = exclude.Select(Wildcard).ToList();
    }

    public bool Allows(string path)
    {
        bool inc = _include.Count == 0
            || _include.Any(rx => rx.IsMatch(path) || rx.IsMatch(Path.GetFileName(path)));
        bool exc = _exclude.Any(rx => rx.IsMatch(path) || rx.IsMatch(Path.GetFileName(path)));
        return inc && !exc;
    }

    public List<T> Apply<T>(IReadOnlyList<T> members, Func<T, string> pathOf)
    {
        return members.Where(m => Allows(pathOf(m))).ToList();
    }

    public bool IsActive => _include.Count > 0 || _exclude.Count > 0;

    private static Regex Wildcard(string pattern) => new(
        "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
}
