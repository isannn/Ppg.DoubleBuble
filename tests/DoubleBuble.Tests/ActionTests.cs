using DoubleBuble.Core;
using DoubleBuble.Core.Actions;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Core.Scan;

namespace DoubleBuble.Tests;

[TestFixture]
public sealed class ActionTests
{
    private string _root = string.Empty;
    private string _qroot = string.Empty;
    private AppConfig _cfg = new();
    private FakeCatalog _catalog = new();

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), $"db-act-{Guid.NewGuid():N}");
        _qroot = Path.Combine(_root, "quarantine");
        Directory.CreateDirectory(_root);
        _cfg = new AppConfig { QuarantineRoot = _qroot, Roots = [_root] };
        _catalog = new FakeCatalog();
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string Seed(string name, string content = "data", bool webAsset = false)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        _catalog.Files[path] = Rec(path, webAsset);
        return path;
    }

    private FileRecord Rec(string path, bool webAsset = false) => new(
        path, _root, Path.GetFileName(path), Path.GetExtension(path).TrimStart('.'),
        FileTypes.Other, new FileInfo(path).Length, File.GetLastWriteTimeUtc(path).Ticks,
        System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)),
        FileStatus.Ok, false, null, webAsset);

    [Test]
    public async Task Plan_no_fs_changes()
    {
        string path = Seed("a.jpg");
        ActionPlan plan = await QuarantineService.PlanAsync(_catalog, _cfg, [path]);
        Assert.Multiple(() =>
        {
            Assert.That(plan.OkCount, Is.EqualTo(1));
            Assert.That(File.Exists(path), Is.True);
            Assert.That(Directory.Exists(_qroot), Is.False);
            Assert.That(_catalog.Ops, Is.Empty);
        });
    }

    [Test]
    public async Task Plan_refuses_unknown_and_webasset()
    {
        string ok = Seed("a.jpg");
        string web = Seed("page_files/x.css", webAsset: true);
        string absent = Path.Combine(_root, "ghost.jpg");
        ActionPlan plan = await QuarantineService.PlanAsync(_catalog, _cfg, [ok, web, absent]);
        Assert.Multiple(() =>
        {
            Assert.That(plan.Items[0].Status, Is.EqualTo(ItemStatus.Pending));
            Assert.That(plan.Items[1].Status, Is.EqualTo(ItemStatus.Refused));
            Assert.That(plan.Items[1].Error, Does.Contain("web_asset"));
            Assert.That(plan.Items[2].Status, Is.EqualTo(ItemStatus.Refused));
        });
    }

    [Test]
    public async Task Plan_webasset_allowed_with_flag()
    {
        string web = Seed("page_files/x.css", webAsset: true);
        ActionPlan plan = await QuarantineService.PlanAsync(
            _catalog, _cfg, [web], allowWebAssets: true);
        Assert.That(plan.Items[0].Status, Is.EqualTo(ItemStatus.Pending));
    }

    [Test]
    public async Task Apply_moves_and_journals()
    {
        string path = Seed(Path.Combine("sub", "dir", "a.jpg"));
        ActionPlan plan = await QuarantineService.PlanAsync(_catalog, _cfg, [path]);
        OpSummary op = await QuarantineService.ApplyAsync(_catalog, _cfg, plan);
        Assert.Multiple(() =>
        {
            Assert.That(op.Status, Is.EqualTo("done"));
            Assert.That(File.Exists(path), Is.False);
            Assert.That(op.Items[0].Target, Is.Not.Null);
            Assert.That(File.Exists(op.Items[0].Target!), Is.True);
            Assert.That(op.Items[0].Target, Does.Contain($"{Path.DirectorySeparatorChar}{op.Id}{Path.DirectorySeparatorChar}"));
            Assert.That(File.ReadAllText(op.Items[0].Target!), Is.EqualTo("data"));
        });
    }

    [Test]
    public async Task Apply_missing_source_marks_failed()
    {
        string path = Seed("a.jpg");
        ActionPlan plan = await QuarantineService.PlanAsync(_catalog, _cfg, [path]);
        File.Delete(path); // vanishes between plan and apply
        OpSummary op = await QuarantineService.ApplyAsync(_catalog, _cfg, plan);
        Assert.Multiple(() =>
        {
            Assert.That(op.Items[0].Status, Is.EqualTo(ItemStatus.Failed));
            Assert.That(op.Status, Is.EqualTo("failed"));
        });
    }

    [Test]
    public async Task Undo_restores_by_journal()
    {
        string path = Seed("a.jpg", "restore me");
        ActionPlan plan = await QuarantineService.PlanAsync(_catalog, _cfg, [path]);
        OpSummary op = await QuarantineService.ApplyAsync(_catalog, _cfg, plan);
        OpSummary? undone = await QuarantineService.UndoAsync(_catalog, _cfg, op.Id);
        Assert.Multiple(() =>
        {
            Assert.That(undone, Is.Not.Null);
            Assert.That(undone!.Status, Is.EqualTo("undone"));
            Assert.That(File.Exists(path), Is.True);
            Assert.That(File.ReadAllText(path), Is.EqualTo("restore me"));
            Assert.That(undone.Items[0].Status, Is.EqualTo(ItemStatus.Restored));
        });
    }

    [Test]
    public async Task Undo_never_overwrites_occupied_slot()
    {
        string path = Seed("a.jpg", "original");
        ActionPlan plan = await QuarantineService.PlanAsync(_catalog, _cfg, [path]);
        OpSummary op = await QuarantineService.ApplyAsync(_catalog, _cfg, plan);
        File.WriteAllText(path, "new file on the slot");
        OpSummary? undone = await QuarantineService.UndoAsync(_catalog, _cfg, op.Id);
        Assert.Multiple(() =>
        {
            Assert.That(undone!.Items[0].Status, Is.EqualTo(ItemStatus.Skipped));
            Assert.That(File.ReadAllText(path), Is.EqualTo("new file on the slot"));
            Assert.That(File.Exists(undone.Items[0].Target!), Is.True, "quarantined copy kept");
        });
    }

    [Test]
    public void MoveVerified_copy_verify_delete()
    {
        string src = Seed("a.jpg", "payload");
        string dst = Path.Combine(_root, "elsewhere", "a.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        QuarantineService.MoveVerified(src, dst);
        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(src), Is.False);
            Assert.That(File.ReadAllText(dst), Is.EqualTo("payload"));
        });
    }

    [Test]
    public async Task Hardlink_plan_groups_by_sha()
    {
        string a = Seed("a.bin", "same-bytes");
        string b = Seed("b.bin", "same-bytes");
        string c = Seed("c.bin", "different");
        ActionPlan plan = await HardlinkService.PlanAsync(_catalog, _cfg, [a, b, c]);
        Assert.Multiple(() =>
        {
            Assert.That(plan.Items.Count(i => i.Status == ItemStatus.Pending), Is.EqualTo(1));
            Assert.That(plan.Items.Count(i => i.Status == ItemStatus.Skipped), Is.EqualTo(1));
            Assert.That(plan.Items.First(i => i.Source == c).Status, Is.EqualTo(ItemStatus.Refused));
        });
    }

    [Test]
    public void Relink_creates_hardlink()
    {
        string keeper = Seed("keeper.bin", "shared");
        string dup = Seed("dup.bin", "shared");
        HardlinkService.Relink(dup, keeper);
        File.AppendAllText(keeper, "+more");
        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(dup), Is.EqualTo("shared+more"),
                "write through keeper visible via dup — same inode");
            Assert.That(File.Exists(dup + ".hardlink-tmp"), Is.False);
        });
    }

    [Test]
    public void Relink_failure_restores_dup()
    {
        string dup = Seed("dup.bin", "orig");
        string missingKeeper = Path.Combine(_root, "no-such.bin");
        Assert.Throws<IOException>(() => HardlinkService.Relink(dup, missingKeeper));
        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(dup), Is.EqualTo("orig"));
            Assert.That(File.Exists(dup + ".hardlink-tmp"), Is.False);
        });
    }

    [Test]
    public void Scanner_excludes_quarantine_root()
    {
        Seed("visible.jpg");
        Directory.CreateDirectory(_qroot);
        File.WriteAllText(Path.Combine(_qroot, "hidden.jpg"), "x");
        var enumerator = new FileEnumerator(_cfg);
        var items = enumerator.Enumerate(_root).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(items.Count(i => i.Path is not null), Is.EqualTo(1));
            Assert.That(items.Any(i => i.Path == Path.Combine(_qroot, "hidden.jpg")), Is.False);
        });
    }
}
