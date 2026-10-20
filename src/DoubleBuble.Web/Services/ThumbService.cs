using DoubleBuble.Core.Config;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;

namespace DoubleBuble.Web.Services;

/// <summary>Photo thumbnails: bounded to configured scan roots + photo exts,
/// resized to ≤256px jpeg in memory. Returns null on any refusal/failure.</summary>
public sealed class ThumbService
{
    public const int MaxSize = 256;

    private static readonly HashSet<string> ThumbExts = new(StringComparer.OrdinalIgnoreCase)
        { "jpg", "jpeg", "png", "gif", "webp", "bmp", "tiff", "tif" };

    private readonly AppConfig _config;

    public ThumbService(AppConfig config)
    {
        _config = config;
    }

    /// <summary>Path allowed: inside a configured root, photo ext, exists.</summary>
    public bool IsAllowed(string path)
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
        string ext = Path.GetExtension(full).TrimStart('.');
        if (!ThumbExts.Contains(ext) || !File.Exists(full))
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

    /// <summary>Decode + resize + jpeg-encode; null on decode failure.</summary>
    public async Task<MemoryStream?> RenderAsync(string path, CancellationToken ct = default)
    {
        try
        {
            using var image = await Image.LoadAsync(path, ct);
            if (image.Width > MaxSize || image.Height > MaxSize)
            {
                image.Mutate(x => x.Resize(new ResizeOptions
                {
                    Mode = ResizeMode.Max,
                    Size = new Size(MaxSize),
                }));
            }
            var ms = new MemoryStream();
            await image.SaveAsJpegAsync(ms, new JpegEncoder { Quality = 80 }, ct);
            ms.Position = 0;
            return ms;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
