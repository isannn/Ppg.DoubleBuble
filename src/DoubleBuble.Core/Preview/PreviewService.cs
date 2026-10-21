using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DoubleBuble.Core.Books;

namespace DoubleBuble.Core.Preview;

public enum PreviewKind { Image, Pdf, Photo, Meta }

public sealed record PreviewResult(
    PreviewKind Kind,
    byte[]? Bytes = null,
    string? ContentType = null,
    string? Title = null,
    string? Author = null,
    int? Year = null);

/// <summary>First-page / cover preview for book, photo and video files.
/// Unknown/unsupported formats degrade to a metadata card (Kind=Meta).</summary>
public static partial class PreviewService
{
    private static readonly HashSet<string> PhotoExts = new(StringComparer.OrdinalIgnoreCase)
        { "jpg", "jpeg", "png", "gif", "webp", "bmp", "tiff", "tif" };

    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
        { "mp4", "mkv", "avi", "mov", "wmv", "flv", "webm", "m4v", "ts", "mpg", "mpeg" };

    /// <summary>Extracts a preview. Never throws — failures degrade to Meta.</summary>
    public static async Task<PreviewResult> GetAsync(string path, string ext, CancellationToken ct = default)
    {
        try
        {
            string e = ext.TrimStart('.');
            if (e.Equals("pdf", StringComparison.OrdinalIgnoreCase))
            {
                byte[]? png = await RenderPdfFirstPageAsync(path, ct).ConfigureAwait(false);
                if (png is not null)
                {
                    return new PreviewResult(PreviewKind.Image, png, "image/png");
                }
                return new PreviewResult(PreviewKind.Pdf, await File.ReadAllBytesAsync(path, ct), "application/pdf");
            }
            if (e.Equals("epub", StringComparison.OrdinalIgnoreCase))
            {
                (byte[]? bytes, string? mime) = EpubCover(path);
                if (bytes is not null)
                {
                    return new PreviewResult(PreviewKind.Image, bytes, mime ?? "image/jpeg");
                }
                (BookMeta meta, _) = TextExtract.Extract(path, e);
                return new PreviewResult(PreviewKind.Meta, Title: meta.Title, Author: meta.Author, Year: meta.Year);
            }
            if (e.Equals("fb2", StringComparison.OrdinalIgnoreCase))
            {
                byte[]? cover = Fb2Cover(path);
                if (cover is not null)
                {
                    return new PreviewResult(PreviewKind.Image, cover, "image/jpeg");
                }
                (BookMeta meta, _) = TextExtract.Extract(path, e);
                return new PreviewResult(PreviewKind.Meta, Title: meta.Title, Author: meta.Author, Year: meta.Year);
            }
            if (PhotoExts.Contains(e))
            {
                return new PreviewResult(PreviewKind.Photo);
            }
            if (VideoExts.Contains(e))
            {
                byte[]? frame = await VideoFrameAsync(path, ct).ConfigureAwait(false);
                if (frame is not null)
                {
                    return new PreviewResult(PreviewKind.Image, frame, "image/jpeg");
                }
            }
        }
        catch (Exception)
        {
            // fall through to meta
        }

        try
        {
            (BookMeta m, _) = TextExtract.Extract(path, ext.TrimStart('.'));
            return new PreviewResult(PreviewKind.Meta, Title: m.Title, Author: m.Author, Year: m.Year);
        }
        catch (Exception)
        {
            return new PreviewResult(PreviewKind.Meta,
                Title: Path.GetFileNameWithoutExtension(path));
        }
    }

    /// <summary>Rasterize PDF page 1 → PNG via Telerik Documents Fixed.</summary>
    private static async Task<byte[]?> RenderPdfFirstPageAsync(string path, CancellationToken ct)
    {
        try
        {
            var provider = new Telerik.Windows.Documents.Fixed.FormatProviders.Pdf.PdfFormatProvider();
            Telerik.Windows.Documents.Fixed.Model.RadFixedDocument doc;
            await using (FileStream fs = File.OpenRead(path))
            {
                doc = provider.Import(fs);
            }
            if (doc.Pages.Count == 0)
            {
                return null;
            }
            var img = new Telerik.Documents.Fixed.FormatProviders.Image.Skia.SkiaImageFormatProvider();
            using var ms = new MemoryStream();
            await img.ExportAsync(doc.Pages[0], ms).ConfigureAwait(false);
            return ms.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>EPUB cover: OPF cover-image item / meta name=cover / largest image entry.</summary>
    private static (byte[]? Bytes, string? Mime) EpubCover(string path)
    {
        try
        {
            using var zs = File.OpenRead(path);
            using var zip = new ZipArchive(zs, ZipArchiveMode.Read);
            var container = zip.GetEntry("META-INF/container.xml");
            if (container is null)
            {
                return (null, null);
            }
            XDocument containerDoc;
            using (var s = container.Open())
            {
                containerDoc = XDocument.Load(s);
            }
            string? opfPath = containerDoc.Descendants()
                .FirstOrDefault(x => x.Name.LocalName == "rootfile")
                ?.Attribute("full-path")?.Value;
            if (opfPath is null)
            {
                return (null, null);
            }
            var opfEntry = zip.GetEntry(opfPath);
            if (opfEntry is null)
            {
                return (null, null);
            }
            XDocument opf;
            using (var s = opfEntry.Open())
            {
                opf = XDocument.Load(s);
            }
            string opfDir = opfPath.Contains('/') ? opfPath[..opfPath.LastIndexOf('/')] + "/" : string.Empty;

            // manifest items: id → href
            var manifest = opf.Descendants().Where(x => x.Name.LocalName == "item")
                .Select(x => new
                {
                    Id = x.Attribute("id")?.Value ?? string.Empty,
                    Href = x.Attribute("href")?.Value ?? string.Empty,
                    Media = x.Attribute("media-type")?.Value ?? string.Empty,
                    Props = x.Attribute("properties")?.Value ?? string.Empty,
                }).ToList();

            string? href = manifest
                .FirstOrDefault(i => i.Props.Contains("cover-image"))?.Href;
            if (href is null)
            {
                string? coverId = opf.Descendants()
                    .FirstOrDefault(x => x.Name.LocalName == "meta"
                        && x.Attribute("name")?.Value == "cover")
                    ?.Attribute("content")?.Value;
                if (coverId is not null)
                {
                    href = manifest.FirstOrDefault(i => i.Id == coverId)?.Href;
                }
            }
            ZipArchiveEntry? entry = null;
            if (href is not null)
            {
                entry = zip.GetEntry(opfDir + Uri.UnescapeDataString(href))
                    ?? zip.GetEntry(Uri.UnescapeDataString(href));
            }
            if (entry is null)
            {
                entry = zip.Entries
                    .Where(x => x.FullName.Contains("cover", StringComparison.OrdinalIgnoreCase)
                        || x.FullName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                        || x.FullName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(x => x.Length)
                    .FirstOrDefault();
            }
            if (entry is null)
            {
                return (null, null);
            }
            using var es = entry.Open();
            using var ms = new MemoryStream();
            es.CopyTo(ms);
            string mime = entry.FullName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                ? "image/png" : "image/jpeg";
            return (ms.ToArray(), mime);
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    /// <summary>FB2 cover: first &lt;binary&gt; whose id matches coverpage image ref.</summary>
    private static byte[]? Fb2Cover(string path)
    {
        try
        {
            XDocument doc = XDocument.Load(path);
            string? coverRef = doc.Descendants()
                .FirstOrDefault(x => x.Name.LocalName == "coverpage")
                ?.Descendants().FirstOrDefault(x => x.Name.LocalName == "image")
                ?.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value
                ?.TrimStart('#');
            var binaries = doc.Descendants().Where(x => x.Name.LocalName == "binary");
            XElement? bin = coverRef is not null
                ? binaries.FirstOrDefault(x => x.Attribute("id")?.Value == coverRef)
                : binaries.FirstOrDefault();
            if (bin is null)
            {
                return null;
            }
            string b64 = WhiteSpace().Replace(bin.Value, string.Empty);
            return Convert.FromBase64String(b64);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Single video frame at t=1s via ffmpeg → jpeg pipe.</summary>
    private static async Task<byte[]?> VideoFrameAsync(string path, CancellationToken ct)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("ffmpeg")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = false,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-loglevel"); psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-ss"); psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(path);
            psi.ArgumentList.Add("-frames:v"); psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("-f"); psi.ArgumentList.Add("image2pipe");
            psi.ArgumentList.Add("-vcodec"); psi.ArgumentList.Add("mjpeg");
            psi.ArgumentList.Add("-");
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null)
            {
                return null;
            }
            using var ms2 = new MemoryStream();
            await p.StandardOutput.BaseStream.CopyToAsync(ms2, ct).ConfigureAwait(false);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            return ms2.Length > 100 ? ms2.ToArray() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();
}
