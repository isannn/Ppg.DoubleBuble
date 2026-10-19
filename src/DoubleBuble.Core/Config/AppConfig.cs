using System.Text.Json;
using System.Text.Json.Nodes;

namespace DoubleBuble.Core.Config;

public sealed class AppConfig
{
    public List<string> Roots { get; set; } = [];
    public int Parallelism { get; set; } = Environment.ProcessorCount;
    public List<string> Exclusions { get; set; } = [];
    public bool HashOther { get; set; }
    public Dictionary<string, List<string>> Extensions { get; set; } = DefaultExtensions();

    /// <summary>Строка подключения PG — только из env, не хранится в json.</summary>
    public string? ConnectionString =>
        Environment.GetEnvironmentVariable("DOUBLEBUBLE__ConnectionString");

    public static Dictionary<string, List<string>> DefaultExtensions() => new()
    {
        ["photo"] = ["jpg", "jpeg", "png", "gif", "webp", "tiff", "tif", "heic", "heif", "bmp", "cr2", "nef", "arw", "dng"],
        ["video"] = ["mp4", "mkv", "avi", "mov", "wmv", "flv", "webm", "m4v", "mpg", "mpeg", "ts", "m2ts", "3gp"],
        ["ebook"] = ["pdf", "epub", "djvu", "djv", "fb2", "mobi", "azw", "azw3", "cbr", "cbz"],
    };
}

/// <summary>Загрузка/сохранение doublebuble.json (правка roots через JsonNode — остальные поля не трогаем).</summary>
public sealed class AppConfigStore
{
    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public string ConfigPath { get; }

    public AppConfigStore(string? path = null)
    {
        ConfigPath = path ?? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DoubleBuble", "doublebuble.json");
    }

    public AppConfig Load()
    {
        if (!File.Exists(ConfigPath))
            return new AppConfig();
        var node = JsonNode.Parse(File.ReadAllText(ConfigPath))!;
        return node.Deserialize<AppConfig>(JsonOpts) ?? new AppConfig();
    }

    public void SaveRoots(IEnumerable<string> roots)
    {
        var node = File.Exists(ConfigPath)
            ? JsonNode.Parse(File.ReadAllText(ConfigPath))!
            : new JsonObject();
        node["roots"] = new JsonArray(roots.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray());
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, node.ToJsonString(JsonOpts));
    }
}
