using DoubleBuble.Core;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Dedup;

namespace DoubleBuble.Tests;

public class DedupTests
{
    private static readonly byte[] HashA = Enumerable.Repeat((byte)0xAA, 32).ToArray();
    private static readonly byte[] HashB = Enumerable.Repeat((byte)0xBB, 32).ToArray();
    private static readonly byte[] HashC = Enumerable.Repeat((byte)0xCC, 32).ToArray();

    private static FileRecord File(string path, long size, byte[]? hash,
        string fileType = FileTypes.Ebook,
        FileStatus status = FileStatus.Ok, bool mismatch = false)
    {
        return new FileRecord(
            path, @"C:\root", Path.GetFileName(path), Path.GetExtension(path).TrimStart('.'),
            fileType, size, 0, hash, status, mismatch, null);
    }

    [Test]
    public void Two_identical_files_form_one_group()
    {
        var groups = DedupService.GroupRows(
        [
            new DupRow(@"C:\book.pdf", "book.pdf", "pdf", "ebook", 100, false, HashA),
            new DupRow(@"C:\book (1).pdf", "book (1).pdf", "pdf", "ebook", 100, false, HashA),
        ]);
        Assert.Multiple(() =>
        {
            Assert.That(groups, Has.Count.EqualTo(1));
            Assert.That(groups[0].Count, Is.EqualTo(2));
            Assert.That(groups[0].WastedBytes, Is.EqualTo(100));
        });
    }

    [Test]
    public void Same_size_different_hash_not_grouped()
    {
        var groups = DedupService.GroupRows(
        [
            new DupRow(@"C:\a.pdf", "a.pdf", "pdf", "ebook", 100, false, HashA),
            new DupRow(@"C:\b.pdf", "b.pdf", "pdf", "ebook", 100, false, HashB),
        ]);
        Assert.That(groups, Is.Empty);
    }

    [Test]
    public void Groups_ordered_by_wasted_desc()
    {
        var groups = DedupService.GroupRows(
        [
            new DupRow(@"C:\a1.pdf", "a1.pdf", "pdf", "ebook", 100, false, HashA),
            new DupRow(@"C:\a2.pdf", "a2.pdf", "pdf", "ebook", 100, false, HashA),
            new DupRow(@"C:\b1.pdf", "b1.pdf", "pdf", "ebook", 900, false, HashB),
            new DupRow(@"C:\b2.pdf", "b2.pdf", "pdf", "ebook", 900, false, HashB),
        ]);
        Assert.That(groups[0].SizeBytes, Is.EqualTo(900));
    }

    [Test]
    public void Triple_copy_wastes_two_sizes()
    {
        var groups = DedupService.GroupRows(
            Enumerable.Range(1, 3)
                .Select(index => new DupRow($@"C:\copy{index}.pdf", $"copy{index}.pdf",
                    "pdf", "ebook", 50, false, HashA)));
        Assert.That(groups[0].WastedBytes, Is.EqualTo(100));
    }

    [Test]
    public void Mismatch_member_keeps_flag()
    {
        var groups = DedupService.GroupRows(
        [
            new DupRow(@"C:\real.pdf", "real.pdf", "pdf", "ebook", 10, false, HashA),
            new DupRow(@"C:\fake.pdf", "fake.pdf", "pdf", "ebook", 10, true, HashA),
        ]);
        Assert.That(groups[0].Members.Count(member => member.TypeMismatch), Is.EqualTo(1));
    }

    [Test]
    public async Task Report_excludes_missing_error_and_unhashed()
    {
        var catalog = new FakeCatalog();
        await catalog.UpsertAsync(
        [
            File(@"C:\a.pdf", 10, HashA),
            File(@"C:\b.pdf", 10, HashA),
            File(@"C:\gone.pdf", 10, HashA, status: FileStatus.Missing),
            File(@"C:\broken.pdf", 10, HashA, status: FileStatus.Error),
            File(@"C:\plain.txt", 10, hash: null, fileType: FileTypes.Other),
        ], scanId: 1);

        DupReport report = await new DedupService(catalog).LoadReportAsync();
        Assert.Multiple(() =>
        {
            Assert.That(report.Stats.Groups, Is.EqualTo(1));
            Assert.That(report.Stats.Files, Is.EqualTo(2));
            Assert.That(report.Groups[0].Members.Select(member => member.Path),
                Is.EquivalentTo(new[] { @"C:\a.pdf", @"C:\b.pdf" }));
        });
    }

    [Test]
    public async Task Report_filters_by_type_and_min_size()
    {
        var catalog = new FakeCatalog();
        await catalog.UpsertAsync(
        [
            File(@"C:\a.pdf", 10, HashA),
            File(@"C:\b.pdf", 10, HashA),
            File(@"C:\x.jpg", 5, HashB, fileType: FileTypes.Photo),
            File(@"C:\y.jpg", 5, HashB, fileType: FileTypes.Photo),
        ], scanId: 1);
        var service = new DedupService(catalog);

        DupReport ebooksOnly = await service.LoadReportAsync(fileType: FileTypes.Ebook);
        DupReport bigOnly = await service.LoadReportAsync(minSize: 10);

        Assert.Multiple(() =>
        {
            Assert.That(ebooksOnly.Stats.Groups, Is.EqualTo(1));
            Assert.That(ebooksOnly.Groups[0].Members[0].FileType, Is.EqualTo(FileTypes.Ebook));
            Assert.That(bigOnly.Stats.Groups, Is.EqualTo(1));
            Assert.That(bigOnly.Groups[0].SizeBytes, Is.EqualTo(10));
        });
    }

    [Test]
    public async Task No_duplicates_gives_empty_report()
    {
        var catalog = new FakeCatalog();
        await catalog.UpsertAsync(
        [
            File(@"C:\a.pdf", 10, HashA),
            File(@"C:\b.pdf", 20, HashB),
            File(@"C:\c.pdf", 30, HashC),
        ], scanId: 1);
        DupReport report = await new DedupService(catalog).LoadReportAsync();
        Assert.Multiple(() =>
        {
            Assert.That(report.Stats.Groups, Is.Zero);
            Assert.That(report.Stats.WastedBytes, Is.Zero);
        });
    }

    [TestCase(0, "0 B")]
    [TestCase(512, "512 B")]
    [TestCase(1024, "1.0 KB")]
    [TestCase(5 * 1024 * 1024, "5.0 MB")]
    [TestCase(1610612736, "1.5 GB")]
    public void FormatBytes_boundaries(long bytes, string expected)
    {
        Assert.That(DedupService.FormatBytes(bytes), Is.EqualTo(expected));
    }
}
