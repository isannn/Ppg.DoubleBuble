using System.Text;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Core.Scan;
using Microsoft.Extensions.Logging.Abstractions;

namespace DoubleBuble.Tests;

public class ScannerServiceTests
{
    private string _dir = null!;

    private sealed class FakeCatalog : ICatalog
    {
        public long NextId = 1;
        public readonly Dictionary<string, FileRecord> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, long> LastSeen = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<(string path, string msg)> Errors = [];
        public ScanStats? Finished; public string? FinishStatus;

        public Task<long> BeginScanAsync(CancellationToken ct = default) => Task.FromResult(NextId++);
        public Task<Dictionary<string, KnownFile>> LoadKnownAsync(IReadOnlyList<string> roots, CancellationToken ct = default) =>
            Task.FromResult(Files.Where(kv => roots.Any(r => kv.Key.StartsWith(r, StringComparison.OrdinalIgnoreCase)))
                .ToDictionary(kv => kv.Key, kv => new KnownFile(kv.Value.SizeBytes, kv.Value.MtimeTicks, kv.Value.Sha256, kv.Value.Status), StringComparer.OrdinalIgnoreCase));
        public Task UpsertAsync(IReadOnlyList<FileRecord> files, long scanId, CancellationToken ct = default)
        { foreach (var f in files) { Files[f.Path] = f; LastSeen[f.Path] = scanId; } return Task.CompletedTask; }
        public Task TouchAsync(IReadOnlyList<string> paths, long scanId, CancellationToken ct = default)
        { foreach (var p in paths) { LastSeen[p] = scanId; if (Files.TryGetValue(p, out var f)) Files[p] = f with { Status = FileStatus.Ok }; } return Task.CompletedTask; }
        public Task<long> MarkMissingAsync(IReadOnlyList<string> roots, long scanId, CancellationToken ct = default)
        {
            var missed = Files.Values.Where(f => roots.Any(r => f.Path.StartsWith(r, StringComparison.OrdinalIgnoreCase))
                && f.Status != FileStatus.Missing && LastSeen.GetValueOrDefault(f.Path) < scanId).ToList();
            foreach (var f in missed) Files[f.Path] = f with { Status = FileStatus.Missing };
            return Task.FromResult((long)missed.Count);
        }
        public Task LogErrorAsync(long scanId, string path, string message, CancellationToken ct = default)
        { Errors.Add((path, message)); return Task.CompletedTask; }
        public Task FinishScanAsync(long scanId, ScanStats stats, string status, CancellationToken ct = default)
        { Finished = stats; FinishStatus = status; return Task.CompletedTask; }
    }

    [SetUp]
    public void Setup() => _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"dbl_e2e_{Guid.NewGuid():N}")).FullName;

    [TearDown]
    public void Teardown() => Directory.Delete(_dir, true);

    private string W(string name, string content)
    {
        var p = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, Encoding.UTF8.GetBytes(content));
        return p;
    }

    private (AppConfig, FakeCatalog, ScannerService) Fixture()
    {
        var cfg = new AppConfig { Roots = [_dir], Parallelism = 2 };
        var cat = new FakeCatalog();
        return (cfg, cat, new ScannerService(cfg, cat, NullLogger.Instance));
    }

    [Test]
    public async Task First_scan_catalogs_all_files()
    {
        W("book.pdf", "%PDF-x"); W("book (1).pdf", "%PDF-x"); W("n.txt", "text"); W("p.jpg", "\xFF\xD8\xFFimg");
        var (_, cat, svc) = Fixture();
        var s = await svc.RunAsync();
        Assert.Multiple(() =>
        {
            Assert.That(s.Total, Is.EqualTo(4));
            Assert.That(s.New, Is.EqualTo(4));
            Assert.That(cat.Files.Count, Is.EqualTo(4));
            Assert.That(cat.Files.Values.Count(f => f.FileType == "ebook"), Is.EqualTo(2));
            Assert.That(cat.Files.Values.First(f => f.Name == "n.txt").Sha256, Is.Null); // other — без хэша
            Assert.That(cat.Files.Values.First(f => f.Name == "p.jpg").Sha256, Is.Not.Null);
        });
    }

    [Test]
    public async Task Second_scan_marks_all_unchanged()
    {
        W("a.pdf", "%PDF-1");
        var (_, cat, svc) = Fixture();
        await svc.RunAsync();
        var s2 = await svc.RunAsync();
        Assert.That(s2.Unchanged, Is.EqualTo(1));
        Assert.That(s2.New, Is.Zero);
    }

    [Test]
    public async Task Modified_file_is_changed_deleted_is_missing()
    {
        var p = W("a.pdf", "%PDF-1"); W("b.pdf", "%PDF-2");
        var (_, cat, svc) = Fixture();
        await svc.RunAsync();
        File.AppendAllText(p, "more");
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(1));
        File.Delete(Path.Combine(_dir, "b.pdf"));
        var s = await svc.RunAsync();
        Assert.Multiple(() =>
        {
            Assert.That(s.Changed, Is.EqualTo(1));
            Assert.That(s.Missing, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Mislabeled_file_gets_type_mismatch()
    {
        W("fake.pdf", "plain text, not a pdf");
        var (_, cat, svc) = Fixture();
        await svc.RunAsync();
        var f = cat.Files.Values.Single();
        Assert.That(f.TypeMismatch, Is.True);
        Assert.That(f.Sha256, Is.Not.Null); // хэш всё равно посчитан
    }

    [Test]
    public async Task Inaccessible_root_logged_not_fatal()
    {
        var cfg = new AppConfig { Roots = [Path.Combine(_dir, "nope"), _dir] };
        W("a.pdf", "%PDF-1");
        var cat = new FakeCatalog();
        var s = await new ScannerService(cfg, cat, NullLogger.Instance).RunAsync();
        Assert.That(s.Errors, Is.GreaterThanOrEqualTo(1));
        Assert.That(s.New, Is.EqualTo(1));
        Assert.That(cat.Errors, Is.Not.Empty);
    }

    [Test]
    public async Task Excluded_dirs_skipped()
    {
        W("keep.pdf", "%PDF-1");
        W(Path.Combine("node_modules", "skip.pdf"), "%PDF-2");
        var cfg = new AppConfig { Roots = [_dir], Exclusions = ["node_modules"] };
        var cat = new FakeCatalog();
        var s = await new ScannerService(cfg, cat, NullLogger.Instance).RunAsync();
        Assert.That(s.New, Is.EqualTo(1));
    }
}
