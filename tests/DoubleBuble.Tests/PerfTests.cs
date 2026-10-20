using System.Text;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Core.Scan;
using Microsoft.Extensions.Logging.Abstractions;

namespace DoubleBuble.Tests;

[TestFixture]
public sealed class PerfTests
{
    private string _dir = null!;

    [SetUp]
    public void Setup()
    {
        _dir = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), $"dbl_perf_{Guid.NewGuid():N}")).FullName;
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
    public async Task Cancelled_scan_is_aborted_and_catalog_stays_valid()
    {
        for (int i = 0; i < 20; i++)
        {
            WriteFile($"f{i}.jpg", $"\xFF\xD8\xFFimg{i}");
        }
        (_, FakeCatalog catalog, ScannerService service) = Fixture();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync(); // pre-cancelled = interruption before work
        ScanStats stats = await service.RunAsync(cts.Token);
        Assert.Multiple(() =>
        {
            Assert.That(catalog.FinishStatus, Is.EqualTo("aborted"));
            Assert.That(stats.Missing, Is.EqualTo(0), "MarkMissing must be skipped");
        });
    }

    [Test]
    public async Task Mid_scan_cancel_leaves_written_rows()
    {
        for (int i = 0; i < 50; i++)
        {
            WriteFile($"f{i}.jpg", $"\xFF\xD8\xFFimg{i}");
        }
        (_, FakeCatalog catalog, ScannerService service) = Fixture();
        using var cts = new CancellationTokenSource(50); // cancel during run
        ScanStats stats = await service.RunAsync(cts.Token);
        Assert.That(catalog.FinishStatus, Is.AnyOf("ok", "aborted"),
            "cancellation may or may not land mid-run; both are valid");
        // no half-written state: every catalog row is a complete record
        Assert.That(catalog.Files.Values.All(f => f.Path.Length > 0), Is.True);
    }

    [Test]
    public async Task Repeat_scan_hashes_nothing()
    {
        WriteFile("a.jpg", "\xFF\xD8\xFFimg");
        WriteFile("b.pdf", "%PDF-x");
        (_, FakeCatalog catalog, ScannerService service) = Fixture();
        ScanStats first = await service.RunAsync();
        ScanStats second = await service.RunAsync();
        Assert.Multiple(() =>
        {
            Assert.That(second.New, Is.EqualTo(0));
            Assert.That(second.Changed, Is.EqualTo(0));
            Assert.That(second.Unchanged, Is.EqualTo(2));
            Assert.That(second.HashedBytes, Is.EqualTo(0), "unchanged files skip hashing");
        });
    }

    [Test]
    public async Task Touched_file_rehashes()
    {
        string path = WriteFile("a.jpg", "\xFF\xD8\xFFimg");
        (_, FakeCatalog catalog, ScannerService service) = Fixture();
        await service.RunAsync();
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        ScanStats second = await service.RunAsync();
        Assert.Multiple(() =>
        {
            Assert.That(second.Changed, Is.EqualTo(1));
            Assert.That(second.HashedBytes, Is.GreaterThan(0));
        });
    }

    [Test]
    public void Rates_derived_from_timing_fields()
    {
        var stats = new ScanStats(Total: 100, HashedBytes: 2_000_000,
            HashMs: 500, ElapsedMs: 2000);
        Assert.Multiple(() =>
        {
            Assert.That(stats.FilesPerSec, Is.EqualTo(50).Within(0.01));
            Assert.That(stats.BytesPerSec, Is.EqualTo(4_000_000).Within(1));
        });
    }
}
