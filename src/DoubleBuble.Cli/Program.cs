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
        _ => Usage(),
    };
}
catch (Exception ex)
{
    log.LogError(ex, "ошибка выполнения");
    return 2;
}

int RootsList(AppConfigStore s)
{
    var roots = s.Load().Roots;
    if (roots.Count == 0) { Console.WriteLine("(пусто)"); return 0; }
    foreach (var r in roots) Console.WriteLine(r);
    return 0;
}

int RootsAdd(AppConfigStore s, string path)
{
    var full = Path.GetFullPath(path).TrimEnd('\\', '/');
    if (!Directory.Exists(full)) { Console.Error.WriteLine($"нет такой папки: {full}"); return 1; }
    var cfg = s.Load();
    if (cfg.Roots.Contains(full, StringComparer.OrdinalIgnoreCase)) { Console.WriteLine($"уже в списке: {full}"); return 0; }
    cfg.Roots.Add(full);
    s.SaveRoots(cfg.Roots);
    Console.WriteLine($"добавлено: {full}");
    return 0;
}

int RootsRemove(AppConfigStore s, string path)
{
    var cfg = s.Load();
    var removed = cfg.Roots.RemoveAll(r => string.Equals(r, Path.GetFullPath(path).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
    if (removed == 0) { Console.WriteLine("не найдено"); return 1; }
    s.SaveRoots(cfg.Roots);
    Console.WriteLine("удалено");
    return 0;
}

int DbRun(Func<string, DbUp.Engine.DatabaseUpgradeResult> run, string what)
{
    var cs = store.Load().ConnectionString ?? throw new InvalidOperationException("нет DOUBLEBUBLE__ConnectionString");
    var res = run(cs);
    if (!res.Successful) { Console.Error.WriteLine(res.Error.Message); return 2; }
    Console.WriteLine($"db {what}: ok");
    return 0;
}

int DbStatus()
{
    var cs = store.Load().ConnectionString ?? throw new InvalidOperationException("нет DOUBLEBUBLE__ConnectionString");
    var pending = Db.PendingMigrations(cs);
    Console.WriteLine(pending.Count == 0 ? "схема актуальна" : $"ожидают миграции:\n{string.Join("\n", pending)}");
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
        doublebuble — дедупликатор фото/видео/книг
          roots list | roots add <path> | roots remove <path>
          db init | db migrate | db status
        опции: --config <path>  (дефолт %APPDATA%\DoubleBuble\doublebuble.json)
        PG: env DOUBLEBUBLE__ConnectionString
        """);
    return cmd.Length == 0 ? 0 : 1;
}
