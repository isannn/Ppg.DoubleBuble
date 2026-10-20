using DoubleBuble.Core;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Phash;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace DoubleBuble.Tests;

public class PHashTests
{
    private string _dir = null!;

    [SetUp]
    public void Setup()
    {
        _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"dbl_ph_{Guid.NewGuid():N}")).FullName;
    }

    [TearDown]
    public void Teardown()
    {
        Directory.Delete(_dir, true);
    }

    /// <summary>Deterministic photo-like image: smooth gradient base (dominant
    /// low frequencies — resize-stable) overlaid with colored blocks.</summary>
    internal static Image<Rgba32> MakeTexture(int width, int height, int seed = 42)
    {
        var rng = new Random(seed);
        var image = new Image<Rgba32>(width, height);
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                Span<Rgba32> row = accessor.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                {
                    row[x] = new Rgba32(
                        (byte)(x * 255 / width),
                        (byte)(y * 255 / height),
                        (byte)((x + y) * 255 / (width + height)));
                }
            }
        });
        for (int i = 0; i < 20; i++)
        {
            var color = new Rgba32((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));
            int bx = rng.Next(width - 16);
            int by = rng.Next(height - 16);
            int bw = Math.Min(width - bx, 4 + rng.Next(20));
            int bh = Math.Min(height - by, 4 + rng.Next(20));
            image.ProcessPixelRows(accessor =>
            {
                for (int y = by; y < by + bh; y++)
                {
                    Span<Rgba32> row = accessor.GetRowSpan(y);
                    for (int x = bx; x < bx + bw; x++)
                    {
                        row[x] = color;
                    }
                }
            });
        }
        return image;
    }

    private string SaveJpeg(Image<Rgba32> image, string name, int quality = 90)
    {
        string path = Path.Combine(_dir, name);
        image.SaveAsJpeg(path, new JpegEncoder { Quality = quality });
        return path;
    }

    [Test]
    public void Same_file_gives_same_hash()
    {
        using Image<Rgba32> image = MakeTexture(96, 96);
        string path = SaveJpeg(image, "a.jpg");
        long first = PHashService.Compute(path).Hash!.Value;
        long second = PHashService.Compute(path).Hash!.Value;
        Assert.That(second, Is.EqualTo(first));
    }

    [Test]
    public void Resized_copy_stays_within_threshold()
    {
        using Image<Rgba32> image = MakeTexture(192, 128);
        string bigPath = SaveJpeg(image, "big.jpg");
        using Image<Rgba32> small = image.Clone(ctx => ctx.Resize(48, 32));
        string smallPath = SaveJpeg(small, "small.jpg");

        long big = PHashService.Compute(bigPath).Hash!.Value;
        long smallHash = PHashService.Compute(smallPath).Hash!.Value;
        Assert.That(PHashService.Hamming(big, smallHash), Is.LessThanOrEqualTo(10));
    }

    [Test]
    public void Recompressed_copy_stays_within_threshold()
    {
        using Image<Rgba32> image = MakeTexture(128, 128);
        string goodPath = SaveJpeg(image, "q90.jpg", quality: 90);
        string poorPath = SaveJpeg(image, "q40.jpg", quality: 40);

        long good = PHashService.Compute(goodPath).Hash!.Value;
        long poor = PHashService.Compute(poorPath).Hash!.Value;
        Assert.That(PHashService.Hamming(good, poor), Is.LessThanOrEqualTo(10));
    }

    [Test]
    public void Unrelated_images_differ()
    {
        using Image<Rgba32> first = MakeTexture(96, 96, seed: 1);
        using Image<Rgba32> second = MakeTexture(96, 96, seed: 777);
        long firstHash = PHashService.Compute(SaveJpeg(first, "f1.jpg")).Hash!.Value;
        long secondHash = PHashService.Compute(SaveJpeg(second, "f2.jpg")).Hash!.Value;
        Assert.That(PHashService.Hamming(firstHash, secondHash), Is.GreaterThan(10));
    }

    [Test]
    public void Corrupt_file_gives_null_hash()
    {
        string path = Path.Combine(_dir, "broken.jpg");
        File.WriteAllBytes(path, [0xFF, 0xD8, 0x00, 0x11, 0x22, 0x33]);
        Assert.That(PHashService.Compute(path).Hash, Is.Null);
    }

    [Test]
    public void Exif_date_and_camera_are_read()
    {
        string path = Path.Combine(_dir, "exif.jpg");
        using (var image = new Image<Rgba32>(32, 32, new Rgba32(10, 20, 30)))
        {
            image.Metadata.ExifProfile = new ExifProfile();
            image.Metadata.ExifProfile.SetValue(ExifTag.DateTimeOriginal, "2020:05:04 03:02:01");
            image.Metadata.ExifProfile.SetValue(ExifTag.Model, "TestCam 3000");
            image.SaveAsJpeg(path);
        }
        PhashResult result = PHashService.Compute(path);
        Assert.Multiple(() =>
        {
            Assert.That(result.Hash, Is.Not.Null);
            Assert.That(result.ExifDate!.Value.Year, Is.EqualTo(2020));
            Assert.That(result.ExifCamera, Is.EqualTo("TestCam 3000"));
        });
    }

    [Test]
    public void Hamming_counts_bits()
    {
        Assert.That(PHashService.Hamming(0, 0), Is.EqualTo(0));
        Assert.That(PHashService.Hamming(0b1010, 0b0101), Is.EqualTo(4));
        Assert.That(PHashService.Hamming(-1, 0), Is.EqualTo(64));
    }
}

public class SimilarityTests
{
    private static PhotoRow Row(string path, long phash, long size = 100, long mtime = 0, DateTimeOffset? exif = null)
    {
        return new PhotoRow(path, Path.GetFileName(path), ".jpg", size, mtime, phash,
            exif, null, TypeMismatch: false, WebAsset: false);
    }

    [Test]
    public void Chains_merge_via_union_find()
    {
        // a~b distance 1, b~c distance 1, a~c distance 2 > threshold
        List<PhotoRow> rows = [Row("a", 0b00), Row("b", 0b01), Row("c", 0b11)];
        SimReport report = SimilarityService.BuildReport(rows, threshold: 1);
        Assert.That(report.Groups, Has.Count.EqualTo(1));
        Assert.That(report.Groups[0].Members, Has.Count.EqualTo(3));
    }

    [Test]
    public void Threshold_edge_is_inclusive()
    {
        List<PhotoRow> rows = [Row("a", 0), Row("b", 0b1111)]; // distance 4
        Assert.That(SimilarityService.BuildReport(rows, 4).Groups, Has.Count.EqualTo(1));
        Assert.That(SimilarityService.BuildReport(rows, 3).Groups, Is.Empty);
    }

    [Test]
    public void Singletons_are_dropped()
    {
        List<PhotoRow> rows = [Row("a", 0), Row("b", -1), Row("c", 0b1)];
        SimReport report = SimilarityService.BuildReport(rows, 2);
        Assert.That(report.Groups, Has.Count.EqualTo(1));
        Assert.That(report.Groups[0].Members.Select(m => m.Path), Is.EquivalentTo(new[] { "a", "c" }));
    }

    [Test]
    public void Members_sorted_by_exif_then_mtime_oldest_first()
    {
        var older = new DateTimeOffset(2019, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var newer = new DateTimeOffset(2021, 1, 1, 0, 0, 0, TimeSpan.Zero);
        List<PhotoRow> rows =
        [
            Row("new.jpg", 0, mtime: 0, exif: newer),
            Row("old.jpg", 1, mtime: 0, exif: older),
            Row("mid.jpg", 2, mtime: new DateTime(2020, 6, 1, 0, 0, 0, DateTimeKind.Utc).Ticks),
        ];
        SimGroup group = SimilarityService.BuildReport(rows, 2).Groups[0];
        Assert.That(group.Members.Select(m => m.Path), Is.EqualTo(new[] { "old.jpg", "mid.jpg", "new.jpg" }));
    }

    [Test]
    public void Groups_sorted_by_count_then_wasted()
    {
        List<PhotoRow> rows =
        [
            Row("small1", 0, size: 10), Row("small2", 1, size: 10),
            Row("big1", -1, size: 500), Row("big2", -2, size: 400),
            Row("big3", -4, size: 300),
        ];
        SimReport report = SimilarityService.BuildReport(rows, 2);
        Assert.That(report.Groups[0].Count, Is.EqualTo(3)); // bigger group first
    }
}

public class SimilarityE2ETests
{
    private string _dir = null!;
    private FakeCatalog _catalog = null!;

    [SetUp]
    public void Setup()
    {
        _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"dbl_sim_{Guid.NewGuid():N}")).FullName;
        _catalog = new FakeCatalog();
    }

    [TearDown]
    public void Teardown()
    {
        Directory.Delete(_dir, true);
    }

    private void AddPhoto(string name, int seed, int quality = 90)
    {
        string path = Path.Combine(_dir, name);
        using (Image<Rgba32> image = PHashTests.MakeTexture(96, 96, seed))
        {
            image.SaveAsJpeg(path, new JpegEncoder { Quality = quality });
        }
        _catalog.Files[path] = new FileRecord(
            path, _dir, name, ".jpg", FileTypes.Photo,
            new FileInfo(path).Length, DateTime.UtcNow.Ticks, null,
            FileStatus.Ok, TypeMismatch: false, ErrorMessage: null);
    }

    [Test]
    public async Task Fill_then_group_e2e()
    {
        AddPhoto("a.jpg", seed: 5, quality: 90);
        AddPhoto("b.jpg", seed: 5, quality: 40); // same image, recompressed
        AddPhoto("c.jpg", seed: 999);            // unrelated

        PhashFillResult fill = await SimilarityService.EnsureHashesAsync(_catalog);
        Assert.That(fill.Hashed, Is.EqualTo(3));

        // Second run: nothing pending — incremental cache hit.
        PhashFillResult again = await SimilarityService.EnsureHashesAsync(_catalog);
        Assert.That(again.Hashed, Is.EqualTo(0));

        List<PhotoRow> rows = await _catalog.LoadPhotoRowsAsync();
        Assert.That(rows, Has.Count.EqualTo(3));

        SimReport report = SimilarityService.BuildReport(rows, threshold: 10);
        Assert.That(report.Groups, Has.Count.EqualTo(1));
        Assert.That(report.Groups[0].Members.Select(m => Path.GetFileName(m.Path)),
            Is.EquivalentTo(new[] { "a.jpg", "b.jpg" }));
    }

    [Test]
    public async Task Corrupt_photo_counts_as_failed_and_pass_continues()
    {
        AddPhoto("good.jpg", seed: 5);
        string bad = Path.Combine(_dir, "bad.jpg");
        File.WriteAllBytes(bad, [1, 2, 3, 4]);
        _catalog.Files[bad] = new FileRecord(
            bad, _dir, "bad.jpg", ".jpg", FileTypes.Photo,
            4, DateTime.UtcNow.Ticks, null,
            FileStatus.Ok, TypeMismatch: false, ErrorMessage: null);

        PhashFillResult fill = await SimilarityService.EnsureHashesAsync(_catalog);
        Assert.Multiple(() =>
        {
            Assert.That(fill.Hashed, Is.EqualTo(1));
            Assert.That(fill.Failed, Is.EqualTo(1));
        });
    }
}
