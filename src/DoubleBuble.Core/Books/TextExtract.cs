using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UglyToad.PdfPig;

namespace DoubleBuble.Core.Books;

/// <summary>Per-format ebook text/metadata extraction. Throws BookExtractException on failure.</summary>
public static partial class TextExtract
{
    private static readonly HashSet<string> MetaOnly = new(StringComparer.OrdinalIgnoreCase)
        { "djvu", "djv", "mobi", "azw", "azw3", "cbr", "cbz" };

    /// <summary>Extract metadata + normalized text. Metadata-only formats return text = null.</summary>
    public static (BookMeta Meta, string? Text) Extract(string path, string ext)
    {
        try
        {
            return ext.ToLowerInvariant() switch
            {
                "pdf" => FromPdf(path),
                "epub" => FromEpub(path),
                "fb2" => FromFb2(path),
                _ when MetaOnly.Contains(ext) => (MetaFromFileName(path), null),
                _ => (MetaFromFileName(path), null),
            };
        }
        catch (BookExtractException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new BookExtractException(path, ex.Message);
        }
    }

    private static (BookMeta, string) FromPdf(string path)
    {
        using PdfDocument doc = PdfDocument.Open(path);
        var sb = new StringBuilder();
        foreach (var page in doc.GetPages())
        {
            sb.Append(page.Text).Append(' ');
        }
        var info = doc.Information;
        int? year = ParseYear(info.CreationDate) ?? ParseYear(info.ModifiedDate);
        string text = string.Join(' ', Normalize.Words(sb.ToString()));
        return (new BookMeta(info.Title, info.Author, year, text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length), text);
    }

    private static (BookMeta, string) FromEpub(string path)
    {
        using var stream = File.OpenRead(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

        // container.xml → OPF path
        var container = zip.GetEntry("META-INF/container.xml")
            ?? throw new BookExtractException(path, "no META-INF/container.xml");
        XDocument containerDoc;
        using (var s = container.Open())
        {
            containerDoc = XDocument.Load(s);
        }
        string? opfPath = containerDoc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "rootfile")
            ?.Attribute("full-path")?.Value
            ?? throw new BookExtractException(path, "no OPF rootfile");

        var opfEntry = zip.GetEntry(opfPath)
            ?? throw new BookExtractException(path, $"OPF not found: {opfPath}");
        XDocument opf;
        using (var s = opfEntry.Open())
        {
            opf = XDocument.Load(s);
        }

        string Dc(string name) => opf.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? string.Empty;
        string? title = NullIf(Dc("title"));
        string? author = NullIf(Dc("creator"));
        int? year = ParseYear(Dc("date"));

        // text: all xhtml/html entries, tags stripped
        string opfDir = opfPath.Contains('/') ? opfPath[..opfPath.LastIndexOf('/')] + "/" : string.Empty;
        var sb = new StringBuilder();
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName;
            if (!name.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase)
                && !name.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                && !name.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            using var s = entry.Open();
            using var reader = new StreamReader(s, Encoding.UTF8);
            sb.Append(' ').Append(StripTags(reader.ReadToEnd()));
        }

        string text = string.Join(' ', Normalize.Words(sb.ToString()));
        return (new BookMeta(title, author, year, WordCount(text)), text);
    }

    private static (BookMeta, string) FromFb2(string path)
    {
        XDocument doc = XDocument.Load(path);
        string InfoVal(string local) => doc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == local)?.Value.Trim() ?? string.Empty;

        string? title = NullIf(InfoVal("book-title"));
        string first = InfoVal("first-name");
        string last = InfoVal("last-name");
        string? author = NullIf($"{first} {last}".Trim());
        int? year = ParseYear(InfoVal("date"));

        var sb = new StringBuilder();
        foreach (var p in doc.Descendants().Where(e => e.Name.LocalName == "p"))
        {
            sb.Append(' ').Append(p.Value);
        }
        string text = string.Join(' ', Normalize.Words(sb.ToString()));
        return (new BookMeta(title, author, year, WordCount(text)), text);
    }

    /// <summary>Heuristic meta from "Author - Title (Year).ext" style names.</summary>
    private static BookMeta MetaFromFileName(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        int? year = null;
        var m = YearSuffix().Match(stem);
        if (m.Success)
        {
            year = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            stem = stem[..m.Index].Trim();
        }
        string[] parts = stem.Split(" - ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string? author = parts.Length > 1 ? parts[0] : null;
        string? title = parts.Length > 1 ? string.Join(" - ", parts.Skip(1)) : stem;
        return new BookMeta(NullIf(title), NullIf(author), year, 0);
    }

    private static string StripTags(string html)
    {
        string noTags = Tag().Replace(html, " ");
        return Entity().Replace(noTags, " ");
    }

    private static int? WordCount(string text)
    {
        int n = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return n > 0 ? n : null;
    }

    private static int? ParseYear(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        var m = Regex.Match(raw, @"(\d{4})");
        return m.Success && int.TryParse(m.Groups[1].Value, out int y) && y >= 1400 && y <= 2200 ? y : null;
    }

    private static string? NullIf(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"&[a-zA-Z#0-9]+;")]
    private static partial Regex Entity();

    [GeneratedRegex(@"\((\d{4})\)\s*$")]
    private static partial Regex YearSuffix();
}
