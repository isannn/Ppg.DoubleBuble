using System.IO.Compression;
using DoubleBuble.Core.Preview;
using NUnit.Framework;

namespace DoubleBuble.Tests;

[TestFixture]
public class PreviewServiceTests
{
    private string _dir = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "db_prev_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Test]
    public async Task Epub_with_cover_returns_image()
    {
        // tiny valid png (1x1)
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        string path = Path.Combine(_dir, "cov.epub");
        using (var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
        {
            Add(zip, "META-INF/container.xml", """
                <?xml version="1.0"?>
                <container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0">
                  <rootfiles><rootfile full-path="content.opf" media-type="application/oebps-package+xml"/></rootfiles>
                </container>
                """);
            Add(zip, "content.opf", """
                <?xml version="1.0"?>
                <package xmlns="http://www.idpf.org/2007/opf"
                         xmlns:dc="http://purl.org/dc/elements/1.1/" version="3.0">
                  <metadata><dc:title>T</dc:title></metadata>
                  <manifest>
                    <item id="cov" href="cover.png" media-type="image/png" properties="cover-image"/>
                    <item id="c1" href="ch.xhtml" media-type="application/xhtml+xml"/>
                  </manifest>
                </package>
                """);
            Add(zip, "ch.xhtml", "<html><body><p>text</p></body></html>");
            var e = zip.CreateEntry("cover.png");
            using var es = e.Open();
            es.Write(png, 0, png.Length);
        }

        PreviewResult r = await PreviewService.GetAsync(path, "epub");
        Assert.That(r.Kind, Is.EqualTo(PreviewKind.Image));
        Assert.That(r.Bytes, Is.Not.Null.And.Length.GreaterThan(50));
        Assert.That(r.ContentType, Is.EqualTo("image/png"));
    }

    [Test]
    public async Task Epub_without_cover_falls_back_to_meta()
    {
        string path = BookExtractTests.WriteEpub(_dir, "nocov.epub", "Dune", "Frank Herbert", "body");
        PreviewResult r = await PreviewService.GetAsync(path, "epub");
        Assert.That(r.Kind, Is.EqualTo(PreviewKind.Meta));
        Assert.That(r.Title, Is.EqualTo("Dune"));
        Assert.That(r.Author, Is.EqualTo("Frank Herbert"));
    }

    [Test]
    public async Task Fb2_cover_binary_decodes()
    {
        byte[] jpeg = new byte[300];
        new Random(1).NextBytes(jpeg);
        jpeg[0] = 0xFF; jpeg[1] = 0xD8;
        string path = Path.Combine(_dir, "b.fb2");
        File.WriteAllText(path, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0"
                         xmlns:l="http://www.w3.org/1999/xlink">
              <description><title-info>
                <book-title>Cover Book</book-title>
                <coverpage><image l:href="#cover.jpg"/></coverpage>
              </title-info></description>
              <body><section><p>x</p></section></body>
              <binary id="cover.jpg" content-type="image/jpeg">{Convert.ToBase64String(jpeg)}</binary>
            </FictionBook>
            """);

        PreviewResult r = await PreviewService.GetAsync(path, "fb2");
        Assert.That(r.Kind, Is.EqualTo(PreviewKind.Image));
        Assert.That(r.Bytes, Is.EqualTo(jpeg));
    }

    [Test]
    public async Task Unknown_ext_returns_meta_card()
    {
        string path = Path.Combine(_dir, "book.djvu");
        File.WriteAllText(path, "djvu bytes");
        PreviewResult r = await PreviewService.GetAsync(path, "djvu");
        Assert.That(r.Kind, Is.EqualTo(PreviewKind.Meta));
        Assert.That(r.Bytes, Is.Null);
    }

    [Test]
    public async Task Photo_ext_returns_photo_kind()
    {
        string path = Path.Combine(_dir, "pic.jpg");
        File.WriteAllBytes(path, new byte[10]);
        PreviewResult r = await PreviewService.GetAsync(path, "jpg");
        Assert.That(r.Kind, Is.EqualTo(PreviewKind.Photo));
    }

    [Test]
    public async Task Corrupt_epub_never_throws()
    {
        string path = Path.Combine(_dir, "broken.epub");
        File.WriteAllText(path, "not a zip");
        PreviewResult r = await PreviewService.GetAsync(path, "epub");
        Assert.That(r.Kind, Is.EqualTo(PreviewKind.Meta));
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        var e = zip.CreateEntry(name);
        using var s = e.Open();
        using var w = new StreamWriter(s);
        w.Write(content);
    }
}
