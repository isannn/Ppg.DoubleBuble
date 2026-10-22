using System.IO.Compression;
using DoubleBuble.Core.Books;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Core.Scan;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace DoubleBuble.Tests;

[TestFixture]
public class BookNormalizeTests
{
    [Test]
    public void Meta_strips_diacritics_and_punctuation()
    {
        Assert.That(Normalize.Meta("Börís: The Dûne—Messiah!"), Is.EqualTo("boris the dune messiah"));
    }

    [Test]
    public void Meta_collapses_whitespace_and_case()
    {
        Assert.That(Normalize.Meta("  Great\t BOOK  "), Is.EqualTo("great book"));
    }

    [Test]
    public void Meta_null_and_empty_give_empty()
    {
        Assert.That(Normalize.Meta(null), Is.EqualTo(string.Empty));
        Assert.That(Normalize.Meta("   "), Is.EqualTo(string.Empty));
    }

    [Test]
    public void Words_skips_single_char_tokens()
    {
        Assert.That(Normalize.Words("a big red cat").ToList(),
            Is.EqualTo(new[] { "big", "red", "cat" }));
    }
}

[TestFixture]
public class MinHashTests
{
    private static List<string> WordsOf(string text) => Normalize.Words(text).ToList();

    [Test]
    public void Signature_empty_when_fewer_words_than_shingle()
    {
        Assert.That(MinHash.Signature(WordsOf("one two three")), Is.Empty);
    }

    [Test]
    public void Identical_text_jaccard_is_one()
    {
        string text = string.Join(' ', Enumerable.Range(0, 200).Select(i => $"word{i}"));
        long[] a = MinHash.Signature(WordsOf(text));
        long[] b = MinHash.Signature(WordsOf(text));
        Assert.That(a, Has.Length.EqualTo(MinHash.SignatureLength));
        Assert.That(MinHash.Jaccard(a, b), Is.EqualTo(1.0));
    }

    [Test]
    public void Disjoint_text_jaccard_near_zero()
    {
        long[] a = MinHash.Signature(WordsOf(string.Join(' ', Enumerable.Range(0, 200).Select(i => $"alpha{i}"))));
        long[] b = MinHash.Signature(WordsOf(string.Join(' ', Enumerable.Range(0, 200).Select(i => $"omega{i}"))));
        Assert.That(MinHash.Jaccard(a, b), Is.LessThan(0.1));
    }

    [Test]
    public void Half_overlap_jaccard_in_between()
    {
        var shared = Enumerable.Range(0, 200).Select(i => $"shared{i}").ToList();
        var onlyA = Enumerable.Range(0, 200).Select(i => $"onlya{i}");
        var onlyB = Enumerable.Range(0, 200).Select(i => $"onlyb{i}");
        long[] a = MinHash.Signature(WordsOf(string.Join(' ', shared.Concat(onlyA))));
        long[] b = MinHash.Signature(WordsOf(string.Join(' ', shared.Concat(onlyB))));
        double j = MinHash.Jaccard(a, b);
        Assert.That(j, Is.GreaterThan(0.2).And.LessThan(0.9));
    }
}

[TestFixture]
public class BookExtractTests
{
    private string _dir = string.Empty;

    [SetUp]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "dbl_books_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    public const string SampleText =
        "the quick brown fox jumps over the lazy dog again and again " +
        "while the curious cat watches silently from the warm windowsill nearby";

    public static string WriteEpub(string dir, string name, string title, string author, string bodyText)
    {
        string path = Path.Combine(dir, name);
        using (var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
        {
            Write(zip, "META-INF/container.xml", """
                <?xml version="1.0"?>
                <container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0">
                  <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
                </container>
                """);
            Write(zip, "OEBPS/content.opf", $"""
                <?xml version="1.0"?>
                <package xmlns="http://www.idpf.org/2007/opf"
                         xmlns:dc="http://purl.org/dc/elements/1.1/" version="3.0">
                  <metadata>
                    <dc:title>{title}</dc:title>
                    <dc:creator>{author}</dc:creator>
                    <dc:date>2020-05-01</dc:date>
                  </metadata>
                  <manifest><item id="c1" href="chap1.xhtml" media-type="application/xhtml+xml"/></manifest>
                  <spine><itemref idref="c1"/></spine>
                </package>
                """);
            Write(zip, "OEBPS/chap1.xhtml", $"""
                <html xmlns="http://www.w3.org/1999/xhtml"><body><p>{bodyText}</p></body></html>
                """);
        }
        return path;
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var w = new StreamWriter(entry.Open());
        w.Write(content);
    }

    public static string WriteFb2(string dir, string name, string title, string first, string last, string bodyText)
    {
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0">
              <description><title-info>
                <author><first-name>{first}</first-name><last-name>{last}</last-name></author>
                <book-title>{title}</book-title>
                <date>2021</date>
              </title-info></description>
              <body><section><p>{bodyText}</p></section></body>
            </FictionBook>
            """);
        return path;
    }

    [Test]
    public void Epub_extracts_metadata_and_text()
    {
        string path = WriteEpub(_dir, "a.epub", "Dune", "Frank Herbert", SampleText);
        (BookMeta meta, string? text) = TextExtract.Extract(path, "epub");
        Assert.Multiple(() =>
        {
            Assert.That(meta.Title, Is.EqualTo("Dune"));
            Assert.That(meta.Author, Is.EqualTo("Frank Herbert"));
            Assert.That(meta.Year, Is.EqualTo(2020));
            Assert.That(text, Does.Contain("quick brown fox"));
        });
    }

    [Test]
    public void Fb2_extracts_metadata_and_text()
    {
        string path = WriteFb2(_dir, "a.fb2", "Dune", "Frank", "Herbert", SampleText);
        (BookMeta meta, string? text) = TextExtract.Extract(path, "fb2");
        Assert.Multiple(() =>
        {
            Assert.That(meta.Title, Is.EqualTo("Dune"));
            Assert.That(meta.Author, Is.EqualTo("Frank Herbert"));
            Assert.That(meta.Year, Is.EqualTo(2021));
            Assert.That(text, Does.Contain("lazy dog"));
        });
    }

    [Test]
    public void Metaonly_ext_parses_filename()
    {
        string path = Path.Combine(_dir, "Frank Herbert - Dune (2020).djvu");
        File.WriteAllText(path, "not really a djvu");
        (BookMeta meta, string? text) = TextExtract.Extract(path, "djvu");
        Assert.Multiple(() =>
        {
            Assert.That(meta.Title, Is.EqualTo("Dune"));
            Assert.That(meta.Author, Is.EqualTo("Frank Herbert"));
            Assert.That(meta.Year, Is.EqualTo(2020));
            Assert.That(text, Is.Null);
        });
    }

    [Test]
    public void Corrupt_epub_throws_extract_exception()
    {
        string path = Path.Combine(_dir, "broken.epub");
        File.WriteAllText(path, "not a zip at all");
        Assert.Throws<BookExtractException>(() => TextExtract.Extract(path, "epub"));
    }

    [Test]
    public void Cross_format_same_text_signatures_match()
    {
        string epub = WriteEpub(_dir, "a.epub", "T", "A", SampleText + " " + SampleText);
        string fb2 = WriteFb2(_dir, "a.fb2", "T", "F", "A", SampleText + " " + SampleText);
        long[] s1 = MinHash.Signature(Normalize.Words(TextExtract.Extract(epub, "epub").Text!).ToList());
        long[] s2 = MinHash.Signature(Normalize.Words(TextExtract.Extract(fb2, "fb2").Text!).ToList());
        Assert.That(MinHash.Jaccard(s1, s2), Is.GreaterThanOrEqualTo(0.5));
    }
}

[TestFixture]
public class BookSimilarityTests
{
    private static BookRow Row(string path, string title, string author,
        long[] sig, long size = 1000)
    {
        return new BookRow(path, Path.GetFileName(path), Path.GetExtension(path).TrimStart('.'),
            size, 0, title, author, null, 100, sig, false, false);
    }

    private static long[] SigOf(string seedWords)
    {
        return MinHash.Signature(Normalize.Words(seedWords).ToList());
    }

    [Test]
    public void Same_text_different_format_groups()
    {
        string text = string.Join(' ', Enumerable.Range(0, 300).Select(i => $"novel{i}"));
        var a = Row("a/book.pdf", "Novel", "Writer", SigOf(text), 5000);
        var b = Row("b/book.epub", "Novel", "Writer", SigOf(text), 3000);
        Assert.That(BookSimilarityService.AreSimilar(a, b, 0.5), Is.True);
        BookReport report = BookSimilarityService.BuildBookReport([a, b], 0.5);
        Assert.That(report.Groups, Has.Count.EqualTo(1));
        Assert.That(report.Groups[0].Members[0].Path, Is.EqualTo("a/book.pdf")); // largest first
    }

    [Test]
    public void Metadata_rule_groups_when_no_signature()
    {
        var a = Row("x/Dune.epub", "Dune Messiah", "Frank Herbert", []);
        var b = Row("y/Dune.djvu", "Dune Messiah", "Frank Herbert", []);
        Assert.That(BookSimilarityService.AreSimilar(a, b, 0.5), Is.True);
    }

    [Test]
    public void Different_author_does_not_group()
    {
        var a = Row("x/Dune.epub", "Dune Messiah", "Frank Herbert", []);
        var b = Row("y/Dune.epub", "Dune Messiah", "Someone Else", []);
        Assert.That(BookSimilarityService.AreSimilar(a, b, 0.5), Is.False);
    }

    [Test]
    public void Author_name_as_title_does_not_fuse_different_books()
    {
        // self-pub PDFs put "First Last" into Title — all books by the author
        // then share (title,author) and would fuse into one mega-group
        var a = Row("x/js_galleries.pdf", "Валерий Янцев", "Валерий",
            SigOf(string.Join(' ', Enumerable.Range(0, 200).Select(i => $"aa{i}"))));
        var b = Row("y/js_editors.pdf", "Валерий Янцев", "Валерий",
            SigOf(string.Join(' ', Enumerable.Range(0, 200).Select(i => $"bb{i}"))));
        var c = Row("z/python_web.pdf", "Валерий Янцев", "Валерий",
            SigOf(string.Join(' ', Enumerable.Range(0, 200).Select(i => $"cc{i}"))));
        Assert.That(BookSimilarityService.AreSimilar(a, b, 0.5), Is.False);
        BookReport report = BookSimilarityService.BuildBookReport([a, b, c], 0.5);
        Assert.That(report.Groups, Is.Empty);
    }

    [Test]
    public void Same_book_dups_still_group_when_title_is_author_name()
    {
        // same text content must still merge even though the meta rule rejects
        string text = string.Join(' ', Enumerable.Range(0, 300).Select(i => $"same{i}"));
        var a = Row("x/book.pdf", "Валерий Янцев", "Валерий", SigOf(text));
        var b = Row("y/book (2).pdf", "Валерий Янцев", "Валерий", SigOf(text));
        Assert.That(BookSimilarityService.AreSimilar(a, b, 0.5), Is.True);
        Assert.That(BookSimilarityService.BuildBookReport([a, b], 0.5).Groups,
            Has.Count.EqualTo(1));
    }

    [Test]
    public void Single_word_title_relies_on_signature_not_meta()
    {
        var a = Row("x/d.epub", "Dune", "Frank Herbert", []);
        var b = Row("y/d.djvu", "Dune", "Frank Herbert", []);
        Assert.That(BookSimilarityService.AreSimilar(a, b, 0.5), Is.False);
    }

    [Test]
    public void Unrelated_books_do_not_group()
    {
        var a = Row("a/1.epub", "Alpha", "A1", SigOf(string.Join(' ', Enumerable.Range(0, 200).Select(i => $"xx{i}"))));
        var b = Row("b/2.epub", "Beta", "B1", SigOf(string.Join(' ', Enumerable.Range(0, 200).Select(i => $"yy{i}"))));
        BookReport report = BookSimilarityService.BuildBookReport([a, b], 0.5);
        Assert.That(report.Groups, Is.Empty);
    }

    [Test]
    public async Task End_to_end_fill_and_group_via_fake_catalog()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dbl_e2e_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string body = string.Join(' ', Enumerable.Repeat(BookExtractTests.SampleText, 6));
            string epub = BookExtractTests.WriteEpub(dir, "dune.epub", "Dune", "Frank Herbert", body);
            string fb2 = BookExtractTests.WriteFb2(dir, "dune.fb2", "Dune", "Frank", "Herbert", body);
            string other = BookExtractTests.WriteEpub(dir, "other.epub", "Other", "Nobody",
                string.Join(' ', Enumerable.Range(0, 300).Select(i => $"zzz{i}")));
            File.WriteAllText(Path.Combine(dir, "corrupt.epub"), "garbage");

            var catalog = new FakeCatalog();
            var scan = new ScannerService(
                new AppConfig { Roots = [dir] }, catalog, NullLogger.Instance);
            await scan.RunAsync();

            BookFillResult fill = await BookSimilarityService.EnsureSigsAsync(catalog, new AppConfig());
            Assert.That(fill.Extracted, Is.EqualTo(3));
            Assert.That(fill.Failed, Is.EqualTo(1)); // corrupt.epub

            List<BookRow> rows = await catalog.LoadBookRowsAsync();
            BookReport report = BookSimilarityService.BuildBookReport(rows, 0.5);
            Assert.That(report.Groups, Has.Count.EqualTo(1));
            Assert.That(report.Groups[0].Members.Select(m => m.Ext),
                Is.EquivalentTo(new[] { "epub", "fb2" })); // cross-format pair

            // incremental: second fill does nothing
            BookFillResult again = await BookSimilarityService.EnsureSigsAsync(catalog, new AppConfig());
            Assert.That(again.Extracted, Is.EqualTo(0));
            Assert.That(again.Failed, Is.EqualTo(0));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
