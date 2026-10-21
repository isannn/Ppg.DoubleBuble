using DoubleBuble.Core.Config;

namespace DoubleBuble.Web.Services;

/// <summary>Root-membership check for file-serving endpoints (/thumb, /preview):
/// path must resolve inside a configured scan root and exist on disk.</summary>
public sealed class PathGuard
{
    private readonly AppConfig _config;

    public PathGuard(AppConfig config)
    {
        _config = config;
    }

    public bool IsUnderRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return false;
        }
        if (!File.Exists(full))
        {
            return false;
        }
        return _config.Roots.Any(root =>
        {
            string rootFull = Path.GetFullPath(root)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
        });
    }
}
