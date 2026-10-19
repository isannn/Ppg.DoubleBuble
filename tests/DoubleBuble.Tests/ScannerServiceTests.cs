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
        public readonly List<(string path, string message)> Errors = [];
        public ScanStats? Finished;
        public string? FinishStatus;

        public Task<long> BeginScanAsync(CancellationToken ct = default)
        {
            return Task.FromResult(NextId++);
        }

        public Task<Dictionary<string, KnownFile>> LoadKnownAsync(IReadOnlyList<string> roots, CancellationToken ct = default)
        {
            return Task.FromResult(
                Files
                    .Where(pair => roots.Any(root => pair.Key.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
                    .ToDictionary(
                        pair => pair.Key,
                        pair => new KnownFile(pair.Value.SizeBytes, pair.Value.MtimeTicks, pair.Value.Sha256, pair.Value.Status),
                        StringComparer.OrdinalIgnoreCase));
        }

        public Task UpsertAsync(IReadOnlyList<FileRecord> files, long scanId, CancellationToken ct = default)
        {
            foreach (FileRecord file in files)
            {
                Files[file.Path] = file;
                LastSeen[file.Path] = scanId;
            }
            return Task.CompletedTask;
        }

        public Task TouchAsync(IReadOnlyList<string> paths, long scanId, CancellationToken ct = default)
        {
            foreach (string path in paths)
            {
                LastSeen[path] = scanId;
                if (Files.TryGetValue(path, out FileRecord? file))
                {
                    Files[path] = file with { Status = FileStatus.Ok };
                }
            }
            return Task.CompletedTask;
        }

        public Task<long> MarkMissingAsync(IReadOnlyList<string> roots, long scanId, CancellationToken ct = default)
        {
            var missed = Files.Values
                .Where(file => roots.Any(root => file.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    && file.Status != FileStatus.Missing
                    && LastSeen.GetValueOrDefault(file.Path) < scanId)
                .ToList();
            foreach (FileRecord file in missed)
            {
                Files[file.Path] = file with { Status = FileStatus.Missing };
            }
            return Task.FromResult((long)missed.Count);
        }

        public Task LogErrorAsync(long scanId, string path, string message, CancellationToken ct = default)
        {
            Errors.Add((path, message));
            return Task.CompletedTask;
        }

        public Task FinishScanAsync(long scanId, ScanStats stats, string status, CancellationToken ct = default)
        {
            Finished = stats;
            FinishStatus = status;
            return Task.CompletedTask;
        }
    }

    [SetUp]
    public void Setup()
    {
        _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"dbl_e2e_{Guid.NewGuid():N}")).FullName;
    }

    [TearDown]
    public void Teardown()
    {
        Directory.Delete(_dir, true);
    }

    private string WriteFile(string name, string content)
    {
        string path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(content));
        return path;
    }

    private (AppConfig, FakeCatalog, ScannerService) Fixture()
    {
        var cfg = new AppConfig { Roots = [_dir], Parallelism = 2 };
        var catalog = new FakeCatalog();
        return (cfg, catalog, new ScannerService(cfg, catalog, NullLogger.Instance));
    }

    [Test]
    public async Task First_scan_catalogs_all_files()
    {
        WriteFile("book.pdf", "%PDF-x");
        WriteFile("book (1).pdf", "%PDF-x");
        WriteFile("n.txt", "text");
        WriteFile("p.jpg", "\xFF\xD8\xFFimg");
        (_, FakeCatalog catalog, ScannerService service) = Fixture();
        ScanStats stats = await service.RunAsync();
        Assert.Multiple(() =>
        {
            Assert.That(stats.Total, Is.EqualTo(4));
            Assert.That(stats.New, Is.EqualTo(4));
            Assert.That(catalog.Files.Count, Is.EqualTo(4));
            Assert.That(catalog.Files.Values.Count(file => file.FileType == "ebook"), Is.EqualTo(2));
            Assert.That(catalog.Files.Values.First(file => file.Name == "n.txt").Sha256, Is.Null); // other — no hash
            Assert.That(catalog.Files.Values.First(file => file.Name == "p.jpg").Sha256, Is.Not.Null);
        });
    }

    [Test]
    public async Task Second_scan_marks_all_unchanged()
    {
        WriteFile("a.pdf", "%PDF-1");
        (_, _, ScannerService service) = Fixture();
        await service.RunAsync();
        ScanStats stats = await service.RunAsync();
        Assert.Multiple(() =>
        {
            Assert.That(stats.Unchanged, Is.EqualTo(1));
            Assert.That(stats.New, Is.Zero);
        });
    }

    [Test]
    public async Task Modified_file_is_changed_deleted_is_missing()
    {
        string modifiedPath = WriteFile("a.pdf", "%PDF-1");
        WriteFile("b.pdf", "%PDF-2");
        (_, _, ScannerService service) = Fixture();
        await service.RunAsync();
        File.AppendAllText(modifiedPath, "more");
        File.SetLastWriteTimeUtc(modifiedPath, DateTime.UtcNow.AddMinutes(1));
        File.Delete(Path.Combine(_dir, "b.pdf"));
        ScanStats stats = await service.RunAsync();
        Assert.Multiple(() =>
        {
            Assert.That(stats.Changed, Is.EqualTo(1));
            Assert.That(stats.Missing, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Mislabeled_file_gets_type_mismatch()
    {
        WriteFile("fake.pdf", "plain text, not a pdf");
        (_, FakeCatalog catalog, ScannerService service) = Fixture();
        await service.RunAsync();
        FileRecord file = catalog.Files.Values.Single();
        Assert.Multiple(() =>
        {
            Assert.That(file.TypeMismatch, Is.True);
            Assert.That(file.Sha256, Is.Not.Null); // hash still computed
        });
    }

    [Test]
    public async Task Inaccessible_root_logged_not_fatal()
    {
        var cfg = new AppConfig { Roots = [Path.Combine(_dir, "nope"), _dir] };
        WriteFile("a.pdf", "%PDF-1");
        var catalog = new FakeCatalog();
        ScanStats stats = await new ScannerService(cfg, catalog, NullLogger.Instance).RunAsync();
        Assert.Multiple(() =>
        {
            Assert.That(stats.Errors, Is.GreaterThanOrEqualTo(1));
            Assert.That(stats.New, Is.EqualTo(1));
            Assert.That(catalog.Errors, Is.Not.Empty);
        });
    }

    [Test]
    public async Task Excluded_dirs_skipped()
    {
        WriteFile("keep.pdf", "%PDF-1");
        WriteFile(Path.Combine("node_modules", "skip.pdf"), "%PDF-2");
        var cfg = new AppConfig { Roots = [_dir], Exclusions = ["node_modules"] };
        var catalog = new FakeCatalog();
        ScanStats stats = await new ScannerService(cfg, catalog, NullLogger.Instance).RunAsync();
        Assert.That(stats.New, Is.EqualTo(1));
    }
}
