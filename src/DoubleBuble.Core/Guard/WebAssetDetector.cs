using System.Collections.Concurrent;

namespace DoubleBuble.Core.Guard;

/// <summary>
/// Web-asset detection: file inside a <name>_files / .fld / .data satellite
/// directory that has a sibling <name>.htm/.html page.
/// </summary>
public sealed class WebAssetDetector
{
    private static readonly string[] SatelliteSuffixes = ["_files", ".fld", ".data"];
    private static readonly string[] PageExtensions = [".htm", ".html"];

    private readonly bool _enabled;
    private readonly ConcurrentDictionary<string, bool> _dirCache = new(StringComparer.OrdinalIgnoreCase);

    public WebAssetDetector(bool enabled = true)
    {
        _enabled = enabled;
    }

    /// <summary>True when the file lives in a satellite dir of a saved web page.</summary>
    public bool IsWebAsset(string filePath)
    {
        if (!_enabled)
        {
            return false;
        }

        string? dirPath = Path.GetDirectoryName(filePath);
        return dirPath != null && _dirCache.GetOrAdd(dirPath, IsSatelliteDir);
    }

    private static bool IsSatelliteDir(string dirPath)
    {
        string dirName = Path.GetFileName(dirPath.TrimEnd('\\', '/'));
        string? baseName = null;
        foreach (string suffix in SatelliteSuffixes)
        {
            if (dirName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                baseName = dirName[..^suffix.Length];
                break;
            }
        }
        if (string.IsNullOrEmpty(baseName))
        {
            return false;
        }

        string? parent = Path.GetDirectoryName(dirPath);
        return parent != null
            && PageExtensions.Any(ext => File.Exists(Path.Combine(parent, baseName + ext)));
    }
}
