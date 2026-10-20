using System.Text.Json;
using System.Text.Json.Nodes;

namespace DoubleBuble.Core.Config;

public sealed class AppConfig
{
    public List<string> Roots { get; set; } = [];
    public int Parallelism { get; set; } = Environment.ProcessorCount;
    public List<string> Exclusions { get; set; } = [];
    public bool HashOther { get; set; }
    /// <summary>Detect saved-web-page satellite folders (page_files/ next to page.html).</summary>
    public bool WebAssets { get; set; } = true;
    /// <summary>Max Hamming distance (of 64 bits) for photo near-dup grouping.</summary>
    public int PhotoHashThreshold { get; set; } = 10;
    /// <summary>Max per-slot Hamming distance for video frame-hash matching.</summary>
    public int VideoHashThreshold { get; set; } = 10;
    /// <summary>Min estimated Jaccard similarity (0..1) for book near-dup matching.</summary>
    public double BookSimThreshold { get; set; } = 0.5;
    /// <summary>Quarantine target root — files are moved here, never deleted.
    /// Auto-excluded from scans. Default: %LOCALAPPDATA%/DoubleBuble/quarantine.</summary>
    public string? QuarantineRoot { get; set; }
    /// <summary>Keeper-preference rules — which group member to keep (FR-010).</summary>
    public Keep.KeeperRules? Keeper { get; set; }
    /// <summary>ffmpeg/ffprobe executables — names on PATH or absolute paths.</summary>
    public string FfmpegPath { get; set; } = "ffmpeg";
    public string FfprobePath { get; set; } = "ffprobe";
    public Dictionary<string, List<string>> Extensions { get; set; } = DefaultExtensions();

    /// <summary>PG connection string — from env only, never stored in json.</summary>
    public string? ConnectionString =>
        Environment.GetEnvironmentVariable(ConfigKeys.ConnectionStringEnv);

    public static Dictionary<string, List<string>> DefaultExtensions()
    {
        return new()
        {
            [FileTypes.Photo] = ["jpg", "jpeg", "png", "gif", "webp", "tiff", "tif", "heic", "heif", "bmp", "cr2", "nef", "arw", "dng"],
            [FileTypes.Video] = ["mp4", "mkv", "avi", "mov", "wmv", "flv", "webm", "m4v", "mpg", "mpeg", "ts", "m2ts", "3gp"],
            [FileTypes.Ebook] = ["pdf", "epub", "djvu", "djv", "fb2", "mobi", "azw", "azw3", "cbr", "cbz"],
        };
    }
}

/// <summary>Loads/saves doublebuble.json (roots edited via JsonNode — other fields untouched).</summary>
public sealed class AppConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public string ConfigPath { get; }

    public AppConfigStore(string? path = null)
    {
        ConfigPath = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            ConfigKeys.DefaultConfigDir, ConfigKeys.DefaultConfigFile);
    }

    public AppConfig Load()
    {
        if (!File.Exists(ConfigPath))
        {
            return new AppConfig();
        }

        JsonNode node = JsonNode.Parse(File.ReadAllText(ConfigPath))!;
        return node.Deserialize<AppConfig>(JsonOpts) ?? new AppConfig();
    }

    public void SaveRoots(IEnumerable<string> roots)
    {
        JsonNode node = File.Exists(ConfigPath)
            ? JsonNode.Parse(File.ReadAllText(ConfigPath))!
            : new JsonObject();
        node["roots"] = new JsonArray(roots.Select(root => (JsonNode)JsonValue.Create(root)!).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, node.ToJsonString(JsonOpts));
    }
}
