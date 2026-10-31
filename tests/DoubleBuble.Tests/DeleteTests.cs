using DoubleBuble.Core;
using DoubleBuble.Core.Actions;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;

namespace DoubleBuble.Tests;

[TestFixture]
public sealed class DeleteTests
{
    private string _root = string.Empty;
    private AppConfig _cfg = new();
    private FakeCatalog _catalog = new();
    private FakeDeleter _deleter = new();

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), $"db-del-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _cfg = new AppConfig { Roots = [_root] };
        _catalog = new FakeCatalog();
        _deleter = new FakeDeleter();
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string Seed(string name, bool webAsset = false, FileStatus status = FileStatus.Ok)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "data");
        _catalog.Files[path] = new FileRecord(
            path, _root, Path.GetFileName(path), Path.GetExtension(path).TrimStart('.'),
            FileTypes.Other, new FileInfo(path).Length, File.GetLastWriteTimeUtc(path).Ticks,
            System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)),
            status, false, null, webAsset);
        return path;
    }

    /// <summary>Simulates the shell recycle: success removes the file,
    /// entries in <see cref="ThrowOn"/> fail like a non-recyclable path.</summary>
    private sealed class FakeDeleter : IFileDeleter
    {
        public readonly List<string> Calls = [];
        public readonly HashSet<string> ThrowOn = new(StringComparer.OrdinalIgnoreCase);

        public void DeleteToRecycleBin(string path)
        {
            Calls.Add(path);
            if (ThrowOn.Contains(path))
            {
                throw new IOException("simulated shell failure");
            }
            File.Delete(path);
        }
    }

    [Test]
    public async Task Plan_no_fs_changes()
    {
        string path = Seed("a.jpg");
        ActionPlan plan = await DeleteService.PlanAsync(_catalog, [path]);
        Assert.Multiple(() =>
        {
            Assert.That(plan.Kind, Is.EqualTo(ActionKind.Delete));
            Assert.That(plan.OkCount, Is.EqualTo(1));
            Assert.That(plan.Items[0].Target, Is.EqualTo(DeleteService.RecycleBinTarget));
            Assert.That(File.Exists(path), Is.True);
            Assert.That(_catalog.Ops, Is.Empty);
            Assert.That(_deleter.Calls, Is.Empty);
        });
    }

    [Test]
    public async Task Plan_refuses_unknown_and_webasset()
    {
        string ok = Seed("a.jpg");
        string web = Seed("page_files/x.css", webAsset: true);
        string absent = Path.Combine(_root, "ghost.jpg");
        ActionPlan plan = await DeleteService.PlanAsync(_catalog, [ok, web, absent]);
        Assert.Multiple(() =>
        {
            Assert.That(plan.Items[0].Status, Is.EqualTo(ItemStatus.Pending));
            Assert.That(plan.Items[1].Status, Is.EqualTo(ItemStatus.Refused));
            Assert.That(plan.Items[1].Error, Does.Contain("web_asset"));
            Assert.That(plan.Items[2].Status, Is.EqualTo(ItemStatus.Refused));
            Assert.That(plan.Items[2].Error, Does.Contain("not in catalog"));
        });
    }

    [Test]
    public async Task Plan_webasset_allowed_with_flag()
    {
        string web = Seed("page_files/x.css", webAsset: true);
        ActionPlan plan = await DeleteService.PlanAsync(_catalog, [web], allowWebAssets: true);
        Assert.That(plan.Items[0].Status, Is.EqualTo(ItemStatus.Pending));
    }

    [Test]
    public async Task Plan_refuses_non_ok_status()
    {
        string err = Seed("bad.jpg", status: FileStatus.Error);
        ActionPlan plan = await DeleteService.PlanAsync(_catalog, [err]);
        Assert.Multiple(() =>
        {
            Assert.That(plan.Items[0].Status, Is.EqualTo(ItemStatus.Refused));
            Assert.That(plan.Items[0].Error, Does.Contain("status=error"));
        });
    }

    [Test]
    public async Task Apply_deletes_journals_and_marks_missing()
    {
        string first = Seed("a.jpg");
        string second = Seed(Path.Combine("sub", "b.jpg"));
        ActionPlan plan = await DeleteService.PlanAsync(_catalog, [first, second]);
        OpSummary op = await DeleteService.ApplyAsync(_catalog, plan, _deleter);
        Assert.Multiple(() =>
        {
            Assert.That(op.Kind, Is.EqualTo("delete"));
            Assert.That(op.Status, Is.EqualTo("done"));
            Assert.That(op.Items.All(i => i.Status == ItemStatus.Deleted), Is.True);
            Assert.That(op.Items.All(i => i.Target == DeleteService.RecycleBinTarget), Is.True);
            Assert.That(File.Exists(first), Is.False);
            Assert.That(File.Exists(second), Is.False);
            Assert.That(_catalog.Files[first].Status, Is.EqualTo(FileStatus.Missing));
            Assert.That(_catalog.Files[second].Status, Is.EqualTo(FileStatus.Missing));
            Assert.That(_catalog.MarkedMissingPaths, Is.EquivalentTo(new[] { first, second }));
        });
    }

    [Test]
    public async Task Apply_shell_failure_is_per_item_failed()
    {
        string ok = Seed("a.jpg");
        string unc = Seed(Path.Combine("net", "share.jpg"));
        _deleter.ThrowOn.Add(unc);
        ActionPlan plan = await DeleteService.PlanAsync(_catalog, [ok, unc]);
        OpSummary op = await DeleteService.ApplyAsync(_catalog, plan, _deleter);
        Assert.Multiple(() =>
        {
            Assert.That(op.Status, Is.EqualTo("partial"));
            Assert.That(op.Items[0].Status, Is.EqualTo(ItemStatus.Deleted));
            Assert.That(op.Items[1].Status, Is.EqualTo(ItemStatus.Failed));
            Assert.That(op.Items[1].Error, Does.Contain("simulated shell failure"));
            Assert.That(File.Exists(ok), Is.False);
            Assert.That(File.Exists(unc), Is.True); // failure → source untouched
            Assert.That(_catalog.Files[ok].Status, Is.EqualTo(FileStatus.Missing));
            Assert.That(_catalog.Files[unc].Status, Is.EqualTo(FileStatus.Ok));
        });
    }

    [Test]
    public async Task Apply_all_refused_makes_failed_op()
    {
        string absent = Path.Combine(_root, "ghost.jpg");
        ActionPlan plan = await DeleteService.PlanAsync(_catalog, [absent]);
        OpSummary op = await DeleteService.ApplyAsync(_catalog, plan, _deleter);
        Assert.Multiple(() =>
        {
            Assert.That(op.Status, Is.EqualTo("failed"));
            Assert.That(_deleter.Calls, Is.Empty);
            Assert.That(_catalog.MarkedMissingPaths, Is.Empty);
        });
    }

    [Test]
    public async Task Journal_records_delete_op_for_ops_page()
    {
        string path = Seed("a.jpg");
        ActionPlan plan = await DeleteService.PlanAsync(_catalog, [path]);
        OpSummary applied = await DeleteService.ApplyAsync(_catalog, plan, _deleter);
        OpSummary? loaded = await _catalog.LoadOpAsync(applied.Id);
        Assert.Multiple(() =>
        {
            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded!.Kind, Is.EqualTo("delete"));
            Assert.That(loaded.Items[0].Source, Is.EqualTo(path));
            Assert.That(loaded.Items[0].Status, Is.EqualTo(ItemStatus.Deleted));
        });
    }
}
