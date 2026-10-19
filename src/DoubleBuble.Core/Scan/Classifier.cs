using DoubleBuble.Core.Config;

namespace DoubleBuble.Core.Scan;

/// <summary>Классификация файла по расширению: photo | video | ebook | other.</summary>
public sealed class Classifier
{
    private readonly Dictionary<string, string> _extToType = new(StringComparer.OrdinalIgnoreCase);

    public Classifier(AppConfig cfg)
    {
        foreach (var (type, exts) in cfg.Extensions)
            foreach (var ext in exts)
                _extToType[ext.TrimStart('.')] = type;
    }

    public string Classify(string path)
    {
        var ext = Path.GetExtension(path).TrimStart('.');
        return ext.Length > 0 && _extToType.TryGetValue(ext, out var t) ? t : "other";
    }
}
