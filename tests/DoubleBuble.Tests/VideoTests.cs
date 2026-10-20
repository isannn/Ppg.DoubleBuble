using DoubleBuble.Core;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Video;

namespace DoubleBuble.Tests;

public class VideoSimilarityTests
{
    private static long[] Print(long baseBits)
    {
        return [baseBits, baseBits + 1, baseBits + 2, baseBits + 3];
    }

    private static VideoRow Row(string path, double duration, long[] hashes, long size = 100, long mtime = 0)
    {
        return new VideoRow(path, Path.GetFileName(path), ".mp4", size, mtime,
            duration, "1920x1080", "h264", hashes,
            TypeMismatch: false, WebAsset: false);
    }

    [Test]
    public void Same_clip_reencoded_groups()
    {
        // Same frames (identical slot hashes), tiny duration drift — a re-encode signature.
        List<VideoRow> rows = [Row("a", 100.0, Print(0)), Row("b", 100.5, Print(0))];
        Assert.That(VideoSimilarityService.BuildVideoReport(rows, 10).Groups, Has.Count.EqualTo(1));
    }

    [Test]
    public void Unrelated_clip_does_not_group()
    {
        List<VideoRow> rows = [Row("a", 100.0, Print(0)), Row("b", 100.0, Print(unchecked((long)0xF0F0_0F0F_0F0F_0F0F)))];
        Assert.That(VideoSimilarityService.BuildVideoReport(rows, 10).Groups, Is.Empty);
    }

    [Test]
    public void Duration_tolerance_edges()
    {
        // min duration 100s → slack = max(2s, 2s) = 2s
        Assert.Multiple(() =>
        {
            Assert.That(VideoSimilarityService.AreSimilar(
                Row("a", 100.0, Print(0)), Row("b", 102.0, Print(0)), 10), Is.True);
            Assert.That(VideoSimilarityService.AreSimilar(
                Row("a", 100.0, Print(0)), Row("b", 102.1, Print(0)), 10), Is.False);
            // long clip: 2% of 1000s = 20s slack
            Assert.That(VideoSimilarityService.AreSimilar(
                Row("a", 1000.0, Print(0)), Row("b", 1019.0, Print(0)), 10), Is.True);
            Assert.That(VideoSimilarityService.AreSimilar(
                Row("a", 1000.0, Print(0)), Row("b", 1021.0, Print(0)), 10), Is.False);
        });
    }

    [Test]
    public void Three_of_four_slots_is_the_threshold()
    {
        // exactly 3 slots within threshold, 1 far → similar
        long[] near = [0, 1, 2, unchecked((long)0xFFFF_FFFF_FFFF_FFFF)];
        Assert.Multiple(() =>
        {
            Assert.That(VideoSimilarityService.AreSimilar(
                Row("a", 100.0, [0, 0, 0, 0]), Row("b", 100.0, near), 10), Is.True);
            // only 2 matching → not similar
            long[] two = [0, 1, unchecked((long)0xFFFF_FFFF_FFFF_FFFF), unchecked((long)0xFFFF_FFFF_FFFF_FFFF)];
            Assert.That(VideoSimilarityService.AreSimilar(
                Row("a", 100.0, [0, 0, 0, 0]), Row("b", 100.0, two), 10), Is.False);
        });
    }

    [Test]
    public void Slots_compare_positionally_no_cross_slot()
    {
        // b's hashes equal a's but shifted one slot — slot-vs-slot must not match
        long[] shifted = [1, 2, 3, unchecked((long)0x7FFF_FFFF_FFFF_FFFF)];
        List<VideoRow> rows = [Row("a", 100.0, [0, 1, 2, 3]), Row("b", 100.0, shifted)];
        // slot distances: |0^1|=1, |1^2|=3, |2^3|=1, |3^max|=huge → 3 of 4 within 10
        Assert.That(VideoSimilarityService.BuildVideoReport(rows, 10).Groups, Has.Count.EqualTo(1));
        // harder shift: all slots far
        List<VideoRow> far = [Row("a", 100.0, [0, 0, 0, 0]),
            Row("b", 100.0, Enumerable.Repeat(unchecked((long)0xFFFF_FFFF_FFFF_FFFF), 4).ToArray())];
        Assert.That(VideoSimilarityService.BuildVideoReport(far, 10).Groups, Is.Empty);
    }

    [Test]
    public void Transitive_merge_via_union_find()
    {
        List<VideoRow> rows =
        [
            Row("a", 100.0, [0, 0, 0, 0]),
            Row("b", 100.5, [1, 1, 1, 1]),
            Row("c", 101.0, [2, 2, 2, 2]),
        ];
        Assert.That(VideoSimilarityService.BuildVideoReport(rows, 3).Groups[0].Members, Has.Count.EqualTo(3));
    }

    [Test]
    public void Members_sorted_oldest_first()
    {
        List<VideoRow> rows =
        [
            Row("new", 100.0, Print(0), mtime: 200),
            Row("old", 100.0, Print(0), mtime: 100),
        ];
        VideoGroup group = VideoSimilarityService.BuildVideoReport(rows, 10).Groups[0];
        Assert.That(group.Members.Select(m => m.Path), Is.EqualTo(new[] { "old", "new" }));
    }
}

public class VideoProbeJsonTests
{
    private const string SampleJson = """
        {
          "streams": [
            { "codec_type": "audio", "codec_name": "aac" },
            { "codec_type": "video", "codec_name": "h264", "width": 1920, "height": 1080,
              "nb_frames": "2400", "r_frame_rate": "24000/1001" }
          ],
          "format": { "duration": "100.042000" }
        }
        """;

    [Test]
    public void Parses_first_video_stream_and_duration()
    {
        VideoProbe.ProbeMeta? meta = VideoProbe.ParseProbeJson(SampleJson);
        Assert.Multiple(() =>
        {
            Assert.That(meta!.DurationSeconds, Is.EqualTo(100.042).Within(0.001));
            Assert.That(meta.Width, Is.EqualTo(1920));
            Assert.That(meta.Height, Is.EqualTo(1080));
            Assert.That(meta.Codec, Is.EqualTo("h264"));
            Assert.That(meta.FrameCount, Is.EqualTo(2400));
        });
    }

    [Test]
    public void Missing_duration_returns_null()
    {
        Assert.That(VideoProbe.ParseProbeJson("""{"format":{},"streams":[]}"""), Is.Null);
    }

    [Test]
    public void Missing_nb_frames_is_null_framecount()
    {
        string json = """{"streams":[{"codec_type":"video","codec_name":"hevc","width":640,"height":480}],"format":{"duration":"12.5"}}""";
        Assert.That(VideoProbe.ParseProbeJson(json)!.FrameCount, Is.Null);
    }
}

public class VideoE2ETests
{
    private FakeCatalog _catalog = null!;
    private string _dir = null!;

    [SetUp]
    public void Setup()
    {
        _catalog = new FakeCatalog();
        _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"dbl_vid_{Guid.NewGuid():N}")).FullName;
    }

    [TearDown]
    public void Teardown()
    {
        Directory.Delete(_dir, true);
    }

    private void AddVideo(string name)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, "fake");
        _catalog.Files[path] = new FileRecord(
            path, _dir, name, ".mp4", FileTypes.Video,
            4, DateTime.UtcNow.Ticks, null,
            FileStatus.Ok, TypeMismatch: false, ErrorMessage: null);
    }

    [Test]
    public async Task Pending_then_saved_then_report_rows()
    {
        AddVideo("a.mp4");
        Assert.That(await _catalog.LoadPendingVideoPathsAsync(100), Has.Count.EqualTo(1));

        var print = new VideoPrint(Path.Combine(_dir, "a.mp4"), 100.0, 1920, 1080, "h264", [1, 2, 3, 4]);
        await _catalog.SaveVideoPrintsAsync([print], []);
        Assert.That(await _catalog.LoadPendingVideoPathsAsync(100), Is.Empty);

        List<VideoRow> rows = await _catalog.LoadVideoRowsAsync();
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(1));
            Assert.That(rows[0].Resolution, Is.EqualTo("1920x1080"));
            Assert.That(rows[0].Hashes, Is.EqualTo(new long[] { 1, 2, 3, 4 }));
        });
    }

    [Test]
    public async Task Failed_print_marks_attempt_and_is_not_repended()
    {
        AddVideo("bad.mp4");
        await _catalog.SaveVideoPrintsAsync([], [Path.Combine(_dir, "bad.mp4")]);
        Assert.That(await _catalog.LoadPendingVideoPathsAsync(100), Is.Empty);
    }

    [Test]
    public async Task Rescan_requeues_fingerprint()
    {
        AddVideo("a.mp4");
        await _catalog.SaveVideoPrintsAsync([], [Path.Combine(_dir, "a.mp4")]);
        // upsert (file changed) clears the attempt marker
        _catalog.UpsertAsync([_catalog.Files[Path.Combine(_dir, "a.mp4")]], scanId: 2);
        Assert.That(await _catalog.LoadPendingVideoPathsAsync(100), Has.Count.EqualTo(1));
    }
}
