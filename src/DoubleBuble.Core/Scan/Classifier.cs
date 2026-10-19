using DoubleBuble.Core.Config;

namespace DoubleBuble.Core.Scan;

/// <summary>File classification by extension: photo | video | ebook | other.</summary>
public sealed class Classifier
{
    private readonly Dictionary<string, string> _extToType = new(StringComparer.OrdinalIgnoreCase);

    public Classifier(AppConfig cfg)
    {
        foreach ((string type, List<string> exts) in cfg.Extensions)
        {
            foreach (string ext in exts)
            {
                _extToType[ext.TrimStart('.')] = type;
            }
        }
    }

    public string Classify(string path)
    {
        string ext = Path.GetExtension(path).TrimStart('.');
        return ext.Length > 0 && _extToType.TryGetValue(ext, out string? type)
            ? type
            : FileTypes.Other;
    }
}
