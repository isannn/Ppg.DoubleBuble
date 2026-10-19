using DoubleBuble.Core;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Dedup;
using DoubleBuble.Core.Names;

namespace DoubleBuble.Tests;

public class NameNormalizerTests
{
    [TestCase("book (1).pdf", "book")]
    [TestCase("book (2).pdf", "book")]
    [TestCase("book.pdf", "book")]
    [TestCase("img_2.jpg", "img")]
    [TestCase("img-3.jpg", "img")]
    [TestCase("doc - Copy.docx", "doc")]
    [TestCase("doc - Copy (2).docx", "doc")]
    [TestCase("doc_copy.docx", "doc")]
    [TestCase("doc - копия.docx", "doc")]
    [TestCase("doc - копия (2).docx", "doc")]
    [TestCase("UPPER (5).PDF", "UPPER")]
    [TestCase("a  b   (1).pdf", "a b")]
    [TestCase("report (2020).pdf", "report")] // year parens strip — accepted signal false-positive
    public void Strips_copy_markers(string input, string expected)
    {
        Assert.That(NameNormalizer.Normalize(input), Is.EqualTo(expected));
    }

    [Test]
    public void Mid_name_paren_counter_stripped()
    {
        Assert.That(NameNormalizer.Normalize("book (1) final.pdf"), Is.EqualTo("book final"));
    }

    [Test]
    public void Empty_after_strip_falls_back_to_original()
    {
        Assert.That(NameNormalizer.Normalize("(1).pdf"), Is.EqualTo("(1)"));
    }

    [Test]
    public void Plain_name_unchanged()
    {
        Assert.That(NameNormalizer.Normalize("regular-name.pdf"), Is.EqualTo("regular-name"));
    }
}

public class NameSimServiceTests
{
    private static readonly byte[] HashA = Enumerable.Repeat((byte)0xAA, 32).ToArray();
    private static readonly byte[] HashB = Enumerable.Repeat((byte)0xBB, 32).ToArray();

    private static DupRow Row(string path, byte[]? hash = null, string fileType = FileTypes.Ebook)
    {
        return new DupRow(
            path, Path.GetFileName(path), Path.GetExtension(path).TrimStart('.'),
            fileType, 10, false, hash);
    }

    [Test]
    public void Telegram_numbered_copies_group_together()
    {
        var groups = NameSimService.GroupRows(
        [
            Row(@"C:\book.pdf"),
            Row(@"C:\book (1).pdf"),
            Row(@"C:\book (2).pdf"),
        ]);
        Assert.Multiple(() =>
        {
            Assert.That(groups, Has.Count.EqualTo(1));
            Assert.That(groups[0].Base, Is.EqualTo("book"));
            Assert.That(groups[0].Count, Is.EqualTo(3));
        });
    }

    [Test]
    public void Different_extensions_do_not_group()
    {
        var groups = NameSimService.GroupRows(
        [
            Row(@"C:\photo.jpg"),
            Row(@"C:\photo.png"),
        ]);
        Assert.That(groups, Is.Empty);
    }

    [Test]
    public void Identical_members_flagged_exact_dup()
    {
        var groups = NameSimService.GroupRows(
        [
            Row(@"C:\a.pdf", HashA),
            Row(@"C:\a (1).pdf", HashA),
            Row(@"C:\a (2).pdf", HashB),
        ]);
        Assert.Multiple(() =>
        {
            Assert.That(groups[0].Members.Count(member => member.ExactDup), Is.EqualTo(2));
            Assert.That(groups[0].Members.Single(member => member.Name == "a (2).pdf").ExactDup, Is.False);
        });
    }

    [Test]
    public void Null_hash_never_exact_dup()
    {
        var groups = NameSimService.GroupRows(
        [
            Row(@"C:\a.pdf", hash: null),
            Row(@"C:\a (1).pdf", hash: null),
        ]);
        Assert.That(groups[0].Members.All(member => !member.ExactDup), Is.True);
    }

    [Test]
    public async Task Report_filters_and_excludes_non_ok()
    {
        var catalog = new FakeCatalog();
        await catalog.UpsertAsync(
        [
            new FileRecord(@"C:\book.pdf", @"C:\", "book.pdf", "pdf", FileTypes.Ebook, 10, 0, HashA, FileStatus.Ok, false, null),
            new FileRecord(@"C:\book (1).pdf", @"C:\", "book (1).pdf", "pdf", FileTypes.Ebook, 10, 0, HashA, FileStatus.Ok, false, null),
            new FileRecord(@"C:\book (2).pdf", @"C:\", "book (2).pdf", "pdf", FileTypes.Ebook, 10, 0, HashA, FileStatus.Missing, false, null),
            new FileRecord(@"C:\vid.mp4", @"C:\", "vid.mp4", "mp4", FileTypes.Video, 10, 0, null, FileStatus.Ok, false, null),
            new FileRecord(@"C:\vid (1).mp4", @"C:\", "vid (1).mp4", "mp4", FileTypes.Video, 10, 0, null, FileStatus.Ok, false, null),
        ], scanId: 1);

        NameReport all = await new NameSimService(catalog).LoadReportAsync();
        NameReport ebooksOnly = await new NameSimService(catalog).LoadReportAsync(fileType: FileTypes.Ebook);

        Assert.Multiple(() =>
        {
            Assert.That(all.Groups, Has.Count.EqualTo(2)); // missing row still excluded -> book pair + vid pair
            Assert.That(ebooksOnly.Groups, Has.Count.EqualTo(1));
            Assert.That(ebooksOnly.Groups[0].Base, Is.EqualTo("book"));
        });
    }

    [Test]
    public void Groups_ordered_by_count_desc()
    {
        var groups = NameSimService.GroupRows(
        [
            Row(@"C:\x.pdf"), Row(@"C:\x (1).pdf"),
            Row(@"C:\y.pdf"), Row(@"C:\y (1).pdf"), Row(@"C:\y (2).pdf"),
        ]);
        Assert.That(groups[0].Base, Is.EqualTo("y"));
    }
}
