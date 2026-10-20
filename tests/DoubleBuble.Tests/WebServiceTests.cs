using DoubleBuble.Core.Config;
using DoubleBuble.Web.Services;
using NUnit.Framework;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace DoubleBuble.Tests;

[TestFixture]
public class SelectionStateTests
{
    [Test]
    public void Toggle_adds_and_removes()
    {
        var sel = new SelectionState();
        Assert.Multiple(() =>
        {
            Assert.That(sel.Toggle("/a"), Is.True);
            Assert.That(sel.Count, Is.EqualTo(1));
            Assert.That(sel.Toggle("/a"), Is.False);
            Assert.That(sel.Count, Is.EqualTo(0));
        });
    }

    [Test]
    public void SelectAllButFirst_skips_first_only()
    {
        var sel = new SelectionState();
        int added = sel.SelectAllButFirst(["/a", "/b", "/c"]);
        Assert.Multiple(() =>
        {
            Assert.That(added, Is.EqualTo(2));
            Assert.That(sel.Contains("/a"), Is.False);
            Assert.That(sel.Contains("/b"), Is.True);
            Assert.That(sel.Contains("/c"), Is.True);
        });
    }

    [Test]
    public void Changed_fires_on_mutation_not_on_noop()
    {
        var sel = new SelectionState();
        int fired = 0;
        sel.Changed += () => fired++;
        sel.Toggle("/a");
        sel.Set("/a", true);   // no-op — already in
        sel.Set("/b", false);  // no-op — not present
        sel.Clear();
        sel.Clear();           // no-op — already empty
        Assert.That(fired, Is.EqualTo(2)); // Toggle + Clear only
    }
}

[TestFixture]
public class ThumbServiceTests
{
    private string _dir = string.Empty;

    [SetUp]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "dbl_thumbs_" + Guid.NewGuid().ToString("N")[..8]);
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

    private AppConfig Cfg => new() { Roots = [_dir] };

    private string WriteJpg(string name, int w = 400, int h = 300)
    {
        string path = Path.Combine(_dir, name);
        using var img = new Image<Rgba32>(w, h);
        img.SaveAsJpeg(path);
        return path;
    }

    [Test]
    public void Allowed_for_photo_inside_root()
    {
        string path = WriteJpg("ok.jpg");
        Assert.That(new ThumbService(Cfg).IsAllowed(path), Is.True);
    }

    [Test]
    public void Rejected_outside_roots()
    {
        string outside = Path.Combine(Path.GetTempPath(), $"outside_{Guid.NewGuid():N}.jpg");
        using (var img = new Image<Rgba32>(10, 10))
        {
            img.SaveAsJpeg(outside);
        }
        try
        {
            Assert.That(new ThumbService(Cfg).IsAllowed(outside), Is.False);
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Test]
    public void Rejected_traversal_and_missing()
    {
        var svc = new ThumbService(Cfg);
        Assert.Multiple(() =>
        {
            Assert.That(svc.IsAllowed(_dir + "/../../etc/passwd"), Is.False);
            Assert.That(svc.IsAllowed(Path.Combine(_dir, "missing.jpg")), Is.False);
            Assert.That(svc.IsAllowed(Path.Combine(_dir, "doc.pdf")), Is.False); // non-photo ext
        });
    }

    [Test]
    public async Task Render_resizes_large_and_jpeg()
    {
        string path = WriteJpg("big.jpg", 1024, 768);
        var svc = new ThumbService(Cfg);
        MemoryStream? jpeg = await svc.RenderAsync(path);
        Assert.That(jpeg, Is.Not.Null);
        Assert.That(jpeg!.Length, Is.GreaterThan(0));
        using var decoded = Image.Load(jpeg);
        Assert.That(Math.Max(decoded.Width, decoded.Height), Is.LessThanOrEqualTo(ThumbService.MaxSize));
    }
}
