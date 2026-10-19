using System.IO.Compression;
using System.Text;
using DoubleBuble.Core.Scan;

namespace DoubleBuble.Tests;

public class SignatureVerifierTests
{
    private string _dir = null!;

    [SetUp]
    public void Setup()
    {
        _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"dbl_test_{Guid.NewGuid():N}")).FullName;
    }

    [TearDown]
    public void Teardown()
    {
        Directory.Delete(_dir, true);
    }

    private string WriteBytes(string name, byte[] bytes)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string WriteText(string name, string text)
    {
        return WriteBytes(name, Encoding.UTF8.GetBytes(text));
    }

    [Test]
    public void Real_pdf_passes()
    {
        Assert.That(SignatureVerifier.Verify(WriteText("a.pdf", "%PDF-1.7 fake body"), "pdf"), Is.True);
    }

    [Test]
    public void Txt_renamed_to_pdf_is_mismatch()
    {
        Assert.That(SignatureVerifier.Verify(WriteText("fake.pdf", "just a text file"), "pdf"), Is.False);
    }

    [Test]
    public void Png_passes()
    {
        Assert.That(SignatureVerifier.Verify(
            WriteBytes("a.png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]), "png"), Is.True);
    }

    [Test]
    public void Mp4_needs_ftyp()
    {
        byte[] good = Encoding.ASCII.GetBytes("xxxxftypisom");
        Assert.Multiple(() =>
        {
            Assert.That(SignatureVerifier.Verify(WriteBytes("a.mp4", good), "mp4"), Is.True);
            Assert.That(SignatureVerifier.Verify(WriteText("b.mp4", "not a video"), "mp4"), Is.False);
        });
    }

    [Test]
    public void Djvu_passes()
    {
        var head = new byte[64];
        Encoding.ASCII.GetBytes("AT&TFORM").CopyTo(head, 0);
        Encoding.ASCII.GetBytes("DJVU").CopyTo(head, 12);
        Assert.That(SignatureVerifier.Verify(WriteBytes("a.djvu", head), "djvu"), Is.True);
    }

    [Test]
    public void Fb2_xml_passes()
    {
        Assert.That(SignatureVerifier.Verify(
            WriteText("a.fb2", "<?xml version=\"1.0\"?><FictionBook/>"), "fb2"), Is.True);
    }

    [Test]
    public void Mobi_passes()
    {
        var head = new byte[80];
        Encoding.ASCII.GetBytes("BOOKMOBI").CopyTo(head, 60);
        Assert.That(SignatureVerifier.Verify(WriteBytes("a.mobi", head), "mobi"), Is.True);
    }

    [Test]
    public void Epub_zip_with_mimetype_passes()
    {
        string path = Path.Combine(_dir, "a.epub");
        using (var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
        {
            // mimetype must be the first entry, uncompressed
            ZipArchiveEntry entry = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
            using var writer = new StreamWriter(entry.Open());
            writer.Write("application/epub+zip");
        }
        Assert.That(SignatureVerifier.Verify(path, "epub"), Is.True);
    }

    [Test]
    public void Unknown_signature_returns_null()
    {
        Assert.That(SignatureVerifier.Verify(WriteText("a.nef", "whatever"), "nef"), Is.Null);
    }
}
