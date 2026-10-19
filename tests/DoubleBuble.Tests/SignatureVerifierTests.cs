using System.IO.Compression;
using System.Text;
using DoubleBuble.Core.Scan;

namespace DoubleBuble.Tests;

public class SignatureVerifierTests
{
    private string _dir = null!;

    [SetUp]
    public void Setup() => _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"dbl_test_{Guid.NewGuid():N}")).FullName;

    [TearDown]
    public void Teardown() => Directory.Delete(_dir, true);

    private string Write(string name, byte[] bytes)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    private string Write(string name, string text) => Write(name, Encoding.UTF8.GetBytes(text));

    [Test]
    public void Real_pdf_passes() =>
        Assert.That(SignatureVerifier.Verify(Write("a.pdf", "%PDF-1.7 fake body"), "pdf"), Is.True);

    [Test]
    public void Txt_renamed_to_pdf_is_mismatch() =>
        Assert.That(SignatureVerifier.Verify(Write("fake.pdf", "just a text file"), "pdf"), Is.False);

    [Test]
    public void Png_passes() =>
        Assert.That(SignatureVerifier.Verify(Write("a.png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]), "png"), Is.True);

    [Test]
    public void Mp4_needs_ftyp()
    {
        var good = new byte[16]; Array.Copy(Encoding.ASCII.GetBytes("....ftypisom").ToArray(), 0, good, 0, 12); good[3] = 0;
        var h = Encoding.ASCII.GetBytes("xxxxftypisom");
        Assert.That(SignatureVerifier.Verify(Write("a.mp4", h), "mp4"), Is.True);
        Assert.That(SignatureVerifier.Verify(Write("b.mp4", "not a video"), "mp4"), Is.False);
    }

    [Test]
    public void Djvu_passes()
    {
        var h = new byte[64];
        Encoding.ASCII.GetBytes("AT&TFORM").CopyTo(h, 0);
        Encoding.ASCII.GetBytes("DJVU").CopyTo(h, 12);
        Assert.That(SignatureVerifier.Verify(Write("a.djvu", h), "djvu"), Is.True);
    }

    [Test]
    public void Fb2_xml_passes() =>
        Assert.That(SignatureVerifier.Verify(Write("a.fb2", "<?xml version=\"1.0\"?><FictionBook/>"), "fb2"), Is.True);

    [Test]
    public void Mobi_passes()
    {
        var h = new byte[80];
        Encoding.ASCII.GetBytes("BOOKMOBI").CopyTo(h, 60);
        Assert.That(SignatureVerifier.Verify(Write("a.mobi", h), "mobi"), Is.True);
    }

    [Test]
    public void Epub_zip_with_mimetype_passes()
    {
        var p = Path.Combine(_dir, "a.epub");
        using (var zip = new ZipArchive(File.Create(p), ZipArchiveMode.Create))
        {
            // mimetype must be the first entry, uncompressed
            var e = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
            using var w = new StreamWriter(e.Open());
            w.Write("application/epub+zip");
        }
        Assert.That(SignatureVerifier.Verify(p, "epub"), Is.True);
    }

    [Test]
    public void Unknown_signature_returns_null() =>
        Assert.That(SignatureVerifier.Verify(Write("a.nef", "whatever"), "nef"), Is.Null);
}
