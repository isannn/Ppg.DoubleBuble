using System.Text.RegularExpressions;
using DoubleBuble.Core.Config;

namespace DoubleBuble.Core.Scan;

/// <summary>Recursive root walk with exclusions; access errors surface as Err items.</summary>
public sealed class FileEnumerator
{
    public sealed record Item(string? Path, string Root, string? Error);

    private readonly IReadOnlyList<Regex> _exclusions;
    private readonly string _quarantineRoot;

    public FileEnumerator(AppConfig cfg)
    {
        _exclusions = cfg.Exclusions.Select(Wildcard).ToList();
        _quarantineRoot = Actions.QuarantineService.ResolveRoot(cfg);
    }

    private static Regex Wildcard(string pattern) => new(
        "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private bool Excluded(string pathOrName) =>
        pathOrName.StartsWith(_quarantineRoot, StringComparison.OrdinalIgnoreCase)
        || _exclusions.Any(rx => rx.IsMatch(pathOrName) || rx.IsMatch(Path.GetFileName(pathOrName)));

    /// <summary>Lazy stream of files and walk errors (Item.Path null → Error carries the message).</summary>
    public IEnumerable<Item> Enumerate(string root, CancellationToken ct = default)
    {
        var dirs = new Stack<string>();
        dirs.Push(root);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint, // don't follow junctions/symlinks — loop guard
        };

        while (dirs.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string dir = dirs.Pop();

            List<string> files;
            List<string> subdirs;
            string? enumError = null;
            try
            {
                files = Directory.EnumerateFiles(dir, "*", options).ToList();
                subdirs = Directory.EnumerateDirectories(dir, "*", options).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                files = [];
                subdirs = [];
                enumError = $"{dir}: {ex.Message}";
            }

            if (enumError is not null)
            {
                yield return new Item(null, root, enumError);
                continue;
            }

            foreach (string file in files)
            {
                ct.ThrowIfCancellationRequested();
                if (!Excluded(file))
                {
                    yield return new Item(file, root, null);
                }
            }

            foreach (string subdir in subdirs)
            {
                if (!Excluded(subdir))
                {
                    dirs.Push(subdir);
                }
            }
        }
    }
}
