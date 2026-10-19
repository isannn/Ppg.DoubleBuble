using System.Text;
using DoubleBuble.Core;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Core.Guard;
using DoubleBuble.Core.Scan;
using Microsoft.Extensions.Logging.Abstractions;

namespace DoubleBuble.Tests;

public class WebAssetDetectorTests
{
    private string _dir = null!;
    private readonly WebAssetDetector _detector = new();

    [SetUp]
    public void Setup()
    {
        _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"dbl_wa_{Guid.NewGuid():N}")).FullName;
    }

    [TearDown]
    public void Teardown()
    {
        Directory.Delete(_dir, true);
    }

    private string WriteFile(string relativePath, string content = "x")
    {
        string path = Path.Combine(_dir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [TestCase("site/page_files/jquery.js", "site/page.html")]
    [TestCase("site/page.fld/img.gif", "site/page.htm")]
    [TestCase("site/doc.data/res.css", "site/doc.html")]
    [TestCase("SITE/PAGE_FILES/x.js", "SITE/page.HTML")] // case-insensitive
    public void File_in_satellite_dir_is_web_asset(string assetPath, string pagePath)
    {
        WriteFile(pagePath);
        string asset = WriteFile(assetPath);
        Assert.That(_detector.IsWebAsset(asset), Is.True);
    }

    [Test]
    public void Satellite_dir_without_sibling_page_not_flagged()
    {
        string asset = WriteFile("stuff_files/img.png");
        Assert.That(_detector.IsWebAsset(asset), Is.False);
    }

    [Test]
    public void Page_itself_not_flagged()
    {
        string page = WriteFile("site/page.html");
        WriteFile("site/page_files/jquery.js");
        Assert.That(_detector.IsWebAsset(page), Is.False);
    }

    [Test]
    public void File_next_to_page_but_not_in_satellite_not_flagged()
    {
        WriteFile("site/page.html");
        string loose = WriteFile("site/logo.png");
        Assert.That(_detector.IsWebAsset(loose), Is.False);
    }

    [Test]
    public void Disabled_detector_flags_nothing()
    {
        WriteFile("site/page.html");
        string asset = WriteFile("site/page_files/jquery.js");
        Assert.That(new WebAssetDetector(enabled: false).IsWebAsset(asset), Is.False);
    }
}

public class WebAssetScanTests
{
    private string _dir = null!;

    [SetUp]
    public void Setup()
    {
        _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"dbl_was_{Guid.NewGuid():N}")).FullName;
    }

    [TearDown]
    public void Teardown()
    {
        Directory.Delete(_dir, true);
    }

    private void WriteFile(string relativePath, string content = "x")
    {
        string path = Path.Combine(_dir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(content));
    }

    [Test]
    public async Task Scan_flags_web_assets_and_counts_them()
    {
        WriteFile("page.html", "<html/>");
        WriteFile(Path.Combine("page_files", "a.js"), "js");
        WriteFile(Path.Combine("page_files", "b.css"), "css");
        WriteFile("book.pdf", "%PDF-1");

        var catalog = new FakeCatalog();
        var cfg = new AppConfig { Roots = [_dir] };
        ScanStats stats = await new ScannerService(cfg, catalog, NullLogger.Instance).RunAsync();

        Assert.Multiple(() =>
        {
            Assert.That(stats.WebAssets, Is.EqualTo(2));
            Assert.That(catalog.Files[Path.Combine(_dir, "page_files", "a.js")].IsWebAsset, Is.True);
            Assert.That(catalog.Files[Path.Combine(_dir, "page.html")].IsWebAsset, Is.False);
            Assert.That(catalog.Files[Path.Combine(_dir, "book.pdf")].IsWebAsset, Is.False);
        });
    }

    [Test]
    public async Task Disabled_config_flags_nothing()
    {
        WriteFile("page.html", "<html/>");
        WriteFile(Path.Combine("page_files", "a.js"), "js");

        var catalog = new FakeCatalog();
        var cfg = new AppConfig { Roots = [_dir], WebAssets = false };
        await new ScannerService(cfg, catalog, NullLogger.Instance).RunAsync();

        Assert.That(catalog.Files.Values.All(file => !file.IsWebAsset), Is.True);
    }
}
