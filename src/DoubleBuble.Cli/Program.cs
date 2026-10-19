using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using Microsoft.Extensions.Logging;

var configPath = OptValue(args, "--config");
var cmd = args.Where((a, i) => a != "--config" && (i == 0 || args[i - 1] != "--config")).ToArray();
var store = new AppConfigStore(configPath);
using var loggerFactory = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true));
var log = loggerFactory.CreateLogger("doublebuble");

try
{
    return cmd switch
    {
        ["roots", "list"] => RootsList(store),
        ["roots", "add", var p] => RootsAdd(store, p),
        ["roots", "remove", var p] => RootsRemove(store, p),
        ["db", "init"] => DbRun(cfg => Db.Init(cfg), "init"),
        ["db", "migrate"] => DbRun(cfg => Db.Migrate(cfg), "migrate"),
        ["db", "status"] => DbStatus(),
        ["scan"] => Scan(),
        _ => Usage(),
    };
}
catch (Exception ex)
{
    log.LogError(ex, "command failed");
    return 2;
}

int RootsList(AppConfigStore s)
{
    var roots = s.Load().Roots;
    if (roots.Count == 0) { Console.WriteLine("(empty)"); return 0; }
    foreach (var r in roots) Console.WriteLine(r);
    return 0;
}

int RootsAdd(AppConfigStore s, string path)
{
    var full = Path.GetFullPath(path).TrimEnd('\\', '/');
    if (!Directory.Exists(full)) { Console.Error.WriteLine($"no such directory: {full}"); return 1; }
    var cfg = s.Load();
    if (cfg.Roots.Contains(full, StringComparer.OrdinalIgnoreCase)) { Console.WriteLine($"already in the list: {full}"); return 0; }
    cfg.Roots.Add(full);
    s.SaveRoots(cfg.Roots);
    Console.WriteLine($"added: {full}");
    return 0;
}

int RootsRemove(AppConfigStore s, string path)
{
    var cfg = s.Load();
    var removed = cfg.Roots.RemoveAll(r => string.Equals(r, Path.GetFullPath(path).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
    if (removed == 0) { Console.WriteLine("not found"); return 1; }
    s.SaveRoots(cfg.Roots);
    Console.WriteLine("removed");
    return 0;
}

int DbRun(Func<string, DbUp.Engine.DatabaseUpgradeResult> run, string what)
{
    var cs = store.Load().ConnectionString ?? throw new InvalidOperationException("DOUBLEBUBLE__ConnectionString is not set");
    var res = run(cs);
    if (!res.Successful) { Console.Error.WriteLine(res.Error.Message); return 2; }
    Console.WriteLine($"db {what}: ok");
    return 0;
}

int Scan()
{
    var cfg = store.Load();
    var cs = cfg.ConnectionString ?? throw new InvalidOperationException("DOUBLEBUBLE__ConnectionString is not set");
    if (cfg.Roots.Count == 0) { Console.Error.WriteLine("no roots configured — run roots add <path> first"); return 1; }
    var pending = Db.PendingMigrations(cs);
    if (pending.Count > 0) { Console.Error.WriteLine("schema is behind — run db migrate"); return 2; }

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

    var sw = System.Diagnostics.Stopwatch.StartNew();
    var stats = new DoubleBuble.Core.Scan.ScannerService(cfg, new PgCatalog(cs), log)
        .RunAsync(cts.Token).GetAwaiter().GetResult();
    sw.Stop();

    Console.WriteLine($"""
        ── scan summary ─────────────────────────
        total files  : {stats.Total}
        new          : {stats.New}
        changed      : {stats.Changed}
        unchanged    : {stats.Unchanged}
        missing      : {stats.Missing}
        type_mismatch: {stats.TypeMismatch}
        errors       : {stats.Errors}
        elapsed      : {sw.Elapsed:mm\:ss}
        """);
    return 0;
}

int DbStatus()
{
    var cs = store.Load().ConnectionString ?? throw new InvalidOperationException("DOUBLEBUBLE__ConnectionString is not set");
    var pending = Db.PendingMigrations(cs);
    Console.WriteLine(pending.Count == 0 ? "schema is up to date" : $"pending migrations:\n{string.Join("\n", pending)}");
    return pending.Count == 0 ? 0 : 1;
}

static string? OptValue(string[] a, string name)
{
    var i = Array.IndexOf(a, name);
    return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
}

int Usage()
{
    Console.WriteLine("""
        doublebuble — photo/video/e-book deduplicator
          roots list | roots add <path> | roots remove <path>
          db init | db migrate | db status
          scan — walk roots into the catalog
        options: --config <path>  (default %APPDATA%\DoubleBuble\doublebuble.json)
        PG: env DOUBLEBUBLE__ConnectionString
        """);
    return cmd.Length == 0 ? 0 : 1;
}
