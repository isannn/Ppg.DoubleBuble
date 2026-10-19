using DoubleBuble.Core;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Core.Dedup;
using DoubleBuble.Core.Scan;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using System.Text.Json;

string? configPath = OptionValue(args, ConfigKeys.ConfigOptionName);
string[] command = args.Where((arg, i) => arg != ConfigKeys.ConfigOptionName
    && (i == 0 || args[i - 1] != ConfigKeys.ConfigOptionName)).ToArray();
var store = new AppConfigStore(configPath);
using var loggerFactory = LoggerFactory.Create(builder => builder.AddSimpleConsole(options => options.SingleLine = true));
var log = loggerFactory.CreateLogger("doublebuble");

try
{
    return command switch
    {
        ["roots", "list"] => RootsList(store),
        ["roots", "add", var path] => RootsAdd(store, path),
        ["roots", "remove", var path] => RootsRemove(store, path),
        ["db", "init"] => DbRun(connectionString => Db.Init(connectionString), "init"),
        ["db", "migrate"] => DbRun(connectionString => Db.Migrate(connectionString), "migrate"),
        ["db", "status"] => DbStatus(),
        ["scan"] => Scan(),
        ["dedup", "list", ..] => DedupList(command),
        _ => Usage(),
    };
}
catch (Exception ex)
{
    log.LogError(ex, "command failed");
    AnsiConsole.MarkupLine($"[red]error:[/] {ex.Message.EscapeMarkup()}");
    return ExitCodes.Failure;
}

int RootsList(AppConfigStore configStore)
{
    List<string> roots = configStore.Load().Roots;
    if (roots.Count == 0)
    {
        AnsiConsole.MarkupLine("[grey](empty)[/]");
        return ExitCodes.Ok;
    }

    foreach (string root in roots)
    {
        AnsiConsole.MarkupLine($"[green]{root.EscapeMarkup()}[/]");
    }
    return ExitCodes.Ok;
}

int RootsAdd(AppConfigStore configStore, string path)
{
    string fullPath = Path.GetFullPath(path).TrimEnd('\\', '/');
    if (!Directory.Exists(fullPath))
    {
        AnsiConsole.MarkupLine($"[red]no such directory:[/] {fullPath.EscapeMarkup()}");
        return ExitCodes.UsageError;
    }

    AppConfig cfg = configStore.Load();
    if (cfg.Roots.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
    {
        AnsiConsole.MarkupLine($"[yellow]already in the list:[/] {fullPath.EscapeMarkup()}");
        return ExitCodes.Ok;
    }

    cfg.Roots.Add(fullPath);
    configStore.SaveRoots(cfg.Roots);
    AnsiConsole.MarkupLine($"[green]added:[/] {fullPath.EscapeMarkup()}");
    return ExitCodes.Ok;
}

int RootsRemove(AppConfigStore configStore, string path)
{
    AppConfig cfg = configStore.Load();
    string fullPath = Path.GetFullPath(path).TrimEnd('\\', '/');
    int removed = cfg.Roots.RemoveAll(root => string.Equals(root, fullPath, StringComparison.OrdinalIgnoreCase));
    if (removed == 0)
    {
        AnsiConsole.MarkupLine("[yellow]not found[/]");
        return ExitCodes.UsageError;
    }

    configStore.SaveRoots(cfg.Roots);
    AnsiConsole.MarkupLine("[green]removed[/]");
    return ExitCodes.Ok;
}

int DbRun(Func<string, DbUp.Engine.DatabaseUpgradeResult> run, string what)
{
    string connStr = store.Load().ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    DbUp.Engine.DatabaseUpgradeResult result = run(connStr);
    if (!result.Successful)
    {
        AnsiConsole.MarkupLine($"[red]{result.Error.Message.EscapeMarkup()}[/]");
        return ExitCodes.Failure;
    }

    AnsiConsole.MarkupLine($"[green]db {what}: ok[/]");
    return ExitCodes.Ok;
}

int DbStatus()
{
    string connStr = store.Load().ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    IReadOnlyList<string> pending = Db.PendingMigrations(connStr);
    if (pending.Count == 0)
    {
        AnsiConsole.MarkupLine("[green]schema is up to date[/]");
        return ExitCodes.Ok;
    }

    AnsiConsole.MarkupLine("[yellow]pending migrations:[/]");
    foreach (string script in pending)
    {
        AnsiConsole.MarkupLine($"  {script.EscapeMarkup()}");
    }
    return ExitCodes.UsageError;
}

/// <summary>Preflight: schema must be current before commands that touch the catalog.</summary>
bool SchemaIsCurrent(string connectionString)
{
    if (Db.PendingMigrations(connectionString).Count == 0)
    {
        return true;
    }

    AnsiConsole.MarkupLine("[yellow]schema is behind — run db migrate[/]");
    return false;
}

int Scan()
{
    AppConfig cfg = store.Load();
    string connStr = cfg.ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (cfg.Roots.Count == 0)
    {
        AnsiConsole.MarkupLine("[red]no roots configured — run roots add <path> first[/]");
        return ExitCodes.UsageError;
    }

    if (!SchemaIsCurrent(connStr))
    {
        return ExitCodes.Failure;
    }

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    ScanStats stats = new ScannerService(cfg, new PgCatalog(connStr), log)
        .RunAsync(cts.Token).GetAwaiter().GetResult();
    stopwatch.Stop();

    var table = new Table().Border(TableBorder.Rounded).Title("[bold]scan summary[/]");
    table.AddColumn("metric");
    table.AddColumn("count");
    table.AddRow("total files", stats.Total.ToString());
    table.AddRow("new", $"[green]{stats.New}[/]");
    table.AddRow("changed", $"[yellow]{stats.Changed}[/]");
    table.AddRow("unchanged", stats.Unchanged.ToString());
    table.AddRow("missing", $"[grey]{stats.Missing}[/]");
    table.AddRow("type_mismatch", stats.TypeMismatch > 0 ? $"[orange1]{stats.TypeMismatch}[/]" : "0");
    table.AddRow("errors", stats.Errors > 0 ? $"[red]{stats.Errors}[/]" : "0");
    table.AddRow("elapsed", stopwatch.Elapsed.ToString(@"mm\:ss"));
    AnsiConsole.Write(table);
    return ExitCodes.Ok;
}

int DedupList(string[] arguments)
{
    string? fileType = OptionValue(arguments, "--type");
    string minSizeText = OptionValue(arguments, "--min-size") ?? "0";
    if (!long.TryParse(minSizeText, out long minSize) || minSize < 0)
    {
        AnsiConsole.MarkupLine($"[red]bad --min-size:[/] {minSizeText.EscapeMarkup()}");
        return ExitCodes.UsageError;
    }

    bool asJson = arguments.Contains("--json");
    string connStr = store.Load().ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (!SchemaIsCurrent(connStr))
    {
        return ExitCodes.Failure;
    }

    DupReport report = new DedupService(new PgCatalog(connStr))
        .LoadReportAsync(fileType, minSize).GetAwaiter().GetResult();

    if (asJson)
    {
        Console.WriteLine(JsonSerializer.Serialize(BuildJson(report), DedupJson.Options));
        return ExitCodes.Ok;
    }

    if (report.Groups.Count == 0)
    {
        AnsiConsole.MarkupLine("[green]no exact duplicates found[/] — run scan if the catalog is empty");
        return ExitCodes.Ok;
    }

    int index = 0;
    foreach (DupGroup group in report.Groups)
    {
        index++;
        var table = new Table().Border(TableBorder.Rounded)
            .Title($"[bold]#{index}[/] {DedupService.FormatBytes(group.SizeBytes)} × {group.Count} files"
                + $" — wasted [yellow]{DedupService.FormatBytes(group.WastedBytes)}[/]"
                + $"  sha256 {group.Sha256Hex[..12]}…");
        table.AddColumn("path");
        table.AddColumn("type");
        table.AddColumn("flags");
        foreach (DupMember member in group.Members)
        {
            table.AddRow(
                member.Path.EscapeMarkup(),
                member.FileType,
                member.TypeMismatch ? "[orange1]type_mismatch[/]" : string.Empty);
        }
        AnsiConsole.Write(table);
    }

    AnsiConsole.MarkupLine(
        $"[bold]{report.Stats.Groups}[/] groups, [bold]{report.Stats.Files}[/] duplicate files,"
        + $" wasted [yellow]{DedupService.FormatBytes(report.Stats.WastedBytes)}[/]");
    return ExitCodes.Ok;
}

static object BuildJson(DupReport report)
{
    return new
    {
        generated_at = DateTimeOffset.UtcNow,
        stats = new
        {
            report.Stats.Groups,
            files = report.Stats.Files,
            wasted_bytes = report.Stats.WastedBytes,
        },
        groups = report.Groups.Select(group => new
        {
            sha256 = group.Sha256Hex,
            size_bytes = group.SizeBytes,
            count = group.Count,
            wasted_bytes = group.WastedBytes,
            members = group.Members.Select(member => new
            {
                member.Path,
                member.Name,
                member.Ext,
                file_type = member.FileType,
                member.SizeBytes,
                type_mismatch = member.TypeMismatch,
            }),
        }),
    };
}

static string? OptionValue(string[] arguments, string name)
{
    int index = Array.IndexOf(arguments, name);
    return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : null;
}

int Usage()
{
    AnsiConsole.MarkupLine("""
        [bold]doublebuble[/] — photo/video/e-book deduplicator
          roots list | roots add <path> | roots remove <path>
          db init | db migrate | db status
          scan — walk roots into the catalog
          dedup list [--type photo|video|ebook|other] [--min-size N] [--json]
            — exact duplicates by size+sha256
        options: --config <path>  (default %APPDATA%\DoubleBuble\doublebuble.json)
        PG: env DOUBLEBUBLE__ConnectionString
        """);
    return command.Length == 0 ? ExitCodes.Ok : ExitCodes.UsageError;
}

static class DedupJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };
}

/// <summary>Process exit codes: success, bad input/usage, operational failure.</summary>
static class ExitCodes
{
    public const int Ok = 0;
    public const int UsageError = 1;
    public const int Failure = 2;
}
