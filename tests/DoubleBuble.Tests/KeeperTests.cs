using DoubleBuble.Core.Dedup;
using DoubleBuble.Core.Keep;

namespace DoubleBuble.Tests;

[TestFixture]
public sealed class KeeperTests
{
    private static KeeperInput In(string path, long size = 10,
        long mtime = 0, DateTimeOffset? exif = null,
        int? w = null, int? h = null)
    {
        return new KeeperInput(path, Path.GetExtension(path).TrimStart('.'),
            size, mtime, exif, w, h);
    }

    [Test]
    public void Empty_rules_keep_incoming_order()
    {
        var members = new List<KeeperInput> { In(@"C:\b.jpg"), In(@"C:\a.jpg") };
        IReadOnlyList<KeeperScored<KeeperInput>> ranked =
            KeeperService.Rank(members, x => x, new KeeperRules());
        Assert.Multiple(() =>
        {
            Assert.That(ranked[0].Member.Path, Is.EqualTo(@"C:\b.jpg"));
            Assert.That(ranked[0].IsKeeper, Is.True);
        });
    }

    [Test]
    public void Prefer_oldest_picks_earlier_exif()
    {
        var rules = new KeeperRules { Prefer = "oldest" };
        var older = In(@"C:\new.jpg", exif: new DateTimeOffset(2010, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var newer = In(@"C:\old.jpg", exif: new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var ranked = KeeperService.Rank<KeeperInput>([newer, older], x => x, rules);
        Assert.Multiple(() =>
        {
            Assert.That(ranked[0].Member, Is.SameAs(older));
            Assert.That(ranked[0].Reasons, Does.Contain("older"));
        });
    }

    [Test]
    public void Prefer_roots_beats_date()
    {
        var rules = new KeeperRules
        {
            PreferRoots = [@"D:\originals"],
            Prefer = "oldest",
        };
        // preferred root wins even though it's the NEWER file
        var preferred = In(@"D:\originals\x.jpg", mtime: 5_000_000);
        var elsewhere = In(@"E:\stuff\x.jpg", mtime: 1);
        var ranked = KeeperService.Rank<KeeperInput>([elsewhere, preferred], x => x, rules);
        Assert.Multiple(() =>
        {
            Assert.That(ranked[0].Member.Path, Is.EqualTo(@"D:\originals\x.jpg"));
            Assert.That(ranked[0].Reasons, Does.Contain("preferred root"));
        });
    }

    [Test]
    public void Resolution_then_size_then_path_fallback()
    {
        var rules = new KeeperRules { PreferResolution = "highest", PreferSize = "largest" };
        var small = In(@"C:\b.jpg", size: 100, w: 100, h: 100);
        var big = In(@"C:\a.jpg", size: 10, w: 4000, h: 3000);
        var ranked = KeeperService.Rank<KeeperInput>([small, big], x => x, rules);
        Assert.Multiple(() =>
        {
            Assert.That(ranked[0].Member, Is.SameAs(big));
            Assert.That(ranked[0].Reasons, Does.Contain("higher resolution"));
        });
    }

    [Test]
    public void Deterministic_across_runs()
    {
        var rules = new KeeperRules { Prefer = "oldest", PreferSize = "largest" };
        var members = new List<KeeperInput>
        {
            In(@"C:\z.jpg", size: 1, mtime: 3),
            In(@"C:\a.jpg", size: 1, mtime: 3),
            In(@"C:\m.jpg", size: 2, mtime: 3),
        };
        var first = KeeperService.Rank(members, x => x, rules).Select(r => r.Member.Path);
        var second = KeeperService.Rank(members, x => x, rules).Select(r => r.Member.Path);
        Assert.That(first, Is.EqualTo(second));
    }

    [Test]
    public void Reasons_capped_at_max()
    {
        var rules = new KeeperRules
        {
            PreferRoots = [@"D:\o"], PreferExts = ["png"],
            Prefer = "oldest", PreferResolution = "highest", PreferSize = "largest",
        };
        var winner = In(@"D:\o\a.png", size: 99, mtime: 1, w: 10, h: 10);
        var loser = In(@"E:\z\a.jpg", size: 1, mtime: 9, w: 1, h: 1);
        var ranked = KeeperService.Rank<KeeperInput>([loser, winner], x => x, rules);
        Assert.That(ranked[0].Reasons.Count, Is.LessThanOrEqualTo(KeeperService.MaxReasons));
        Assert.That(ranked[0].Reasons.Count, Is.GreaterThan(0));
    }

    [Test]
    public void PathFilter_include_exclude()
    {
        var filter = new PathFilter([@"*_files\*", "*.jpg"], [@"*_files\*"]);
        Assert.Multiple(() =>
        {
            Assert.That(filter.Allows(@"C:\page_files\a.css"), Is.False);
            Assert.That(filter.Allows(@"C:\photos\b.jpg"), Is.True);
            Assert.That(filter.Allows(@"C:\photos\b.png"), Is.False);
        });
        var inactive = new PathFilter([], []);
        Assert.That(inactive.Allows(@"C:\anything"), Is.True);
    }

    [Test]
    public void Dedup_groups_rerank_with_rules()
    {
        var members = new List<DupMember>
        {
            new(@"E:\junk\a.jpg", "a", "jpg", "photo", 10, false, false, 9),
            new(@"D:\originals\a.jpg", "a", "jpg", "photo", 10, false, false, 1),
        };
        var rules = new KeeperRules { PreferRoots = [@"D:\originals"] };
        var reasons = new Dictionary<string, List<string>>();
        List<DupMember> ordered = KeeperService.Apply(members, DedupService.ToInput, rules, reasons);
        Assert.Multiple(() =>
        {
            Assert.That(ordered[0].Path, Is.EqualTo(@"D:\originals\a.jpg"));
            Assert.That(reasons[@"D:\originals\a.jpg"], Does.Contain("preferred root"));
        });
    }
}
