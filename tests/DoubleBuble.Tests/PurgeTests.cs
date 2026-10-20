using DoubleBuble.Core;
using DoubleBuble.Core.Catalog;

namespace DoubleBuble.Tests;

[TestFixture]
public sealed class PurgeTests
{
    private static FileRecord Row(string path, string root, FileStatus status = FileStatus.Ok)
    {
        return new FileRecord(path, root, Path.GetFileName(path), "pdf", "ebook",
            1000, 1, new byte[] { 1 }, status, false, null, false);
    }

    [Test]
    public void Orphans_detected_by_root_not_in_active_list()
    {
        var catalog = new FakeCatalog();
        catalog.Files["a"] = Row("a", @"D:\books");
        catalog.Files["b"] = Row("b", @"D:\books");
        catalog.Files["c"] = Row("c", @"C:\gone");
        catalog.Files["d"] = Row("d", @"E:\old");
        List<OrphanRoot> orphans = catalog.LoadOrphanRootsAsync([@"D:\books"])
            .GetAwaiter().GetResult();
        Assert.Multiple(() =>
        {
            Assert.That(orphans, Has.Count.EqualTo(2));
            Assert.That(orphans.Select(root => root.Root),
                Is.EqualTo(new[] { @"C:\gone", @"E:\old" }));
            Assert.That(orphans.Sum(root => root.Files), Is.EqualTo(2));
        });
    }

    [Test]
    public void Apply_marks_orphans_missing_not_active_rows()
    {
        var catalog = new FakeCatalog();
        catalog.Files["a"] = Row("a", @"D:\books");
        catalog.Files["c"] = Row("c", @"C:\gone");
        catalog.Files["d"] = Row("d", @"C:\gone", FileStatus.Missing); // already missing
        long marked = catalog.MarkOrphansMissingAsync([@"C:\gone"]).GetAwaiter().GetResult();
        Assert.Multiple(() =>
        {
            Assert.That(marked, Is.EqualTo(1));
            Assert.That(catalog.Files["a"].Status, Is.EqualTo(FileStatus.Ok));
            Assert.That(catalog.Files["c"].Status, Is.EqualTo(FileStatus.Missing));
        });
    }

    [Test]
    public void Prune_deletes_only_missing_rows()
    {
        var catalog = new FakeCatalog();
        catalog.Files["a"] = Row("a", @"D:\books");
        catalog.Files["c"] = Row("c", @"C:\gone", FileStatus.Missing);
        long pruned = catalog.PruneMissingAsync().GetAwaiter().GetResult();
        Assert.Multiple(() =>
        {
            Assert.That(pruned, Is.EqualTo(1));
            Assert.That(catalog.Files, Has.Count.EqualTo(1));
            Assert.That(catalog.Files.ContainsKey("a"), Is.True);
        });
    }

    [Test]
    public void Orphan_lifecycle_roundtrips_mark_then_resurrect()
    {
        var catalog = new FakeCatalog();
        catalog.Files["a"] = Row("a", @"C:\gone");
        catalog.LastSeen["a"] = 1;
        // purge: orphan → missing
        catalog.MarkOrphansMissingAsync([@"C:\gone"]).GetAwaiter().GetResult();
        Assert.That(catalog.Files["a"].Status, Is.EqualTo(FileStatus.Missing));
        // root re-added + rescan: TouchAsync flips missing → ok
        catalog.TouchAsync(["a"], scanId: 2).GetAwaiter().GetResult();
        Assert.That(catalog.Files["a"].Status, Is.EqualTo(FileStatus.Ok));
    }
}
