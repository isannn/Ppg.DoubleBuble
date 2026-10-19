using DoubleBuble.Core;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Core.Dedup;
using DoubleBuble.Core.Names;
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

CliResult result;
try
{
    result = command switch
    {
        ["roots", "list"] => RootsList(store),
        ["roots", "add", var path] => RootsAdd(store, path),
        ["roots", "remove", var path] => RootsRemove(store, path),
        ["db", "init"] => DbRun(connectionString => Db.Init(connectionString), "init"),
        ["db", "migrate"] => DbRun(connectionString => Db.Migrate(connectionString), "migrate"),
        ["db", "status"] => DbStatus(),
        ["scan"] => Scan(),
        ["dedup", "list", ..] => DedupList(command),
        ["names", ..] => NamesList(command),
        _ => Usage(),
    };
}
catch (Exception ex)
{
    log.LogError(ex, "command failed");
    result = CliResult.Fail($"error: {ex.Message}");
}

PrintResult(result);
return result.Code;

/// <summary>Single place that renders a result message with severity-based color.</summary>
void PrintResult(CliResult cliResult)
{
    if (cliResult.Message is null)
    {
        return;
    }

    string color = cliResult.Severity switch
    {
        CliSeverity.Error => "red",
        CliSeverity.Warn => "yellow",
        _ => "green",
    };
    AnsiConsole.MarkupLine($"[{color}]{cliResult.Message.EscapeMarkup()}[/]");
}

CliResult RootsList(AppConfigStore configStore)
{
    List<string> roots = configStore.Load().Roots;
    if (roots.Count == 0)
    {
        return CliResult.Ok with { Message = "(empty)" };
    }

    foreach (string root in roots)
    {
        AnsiConsole.MarkupLine($"[green]{root.EscapeMarkup()}[/]");
    }
    return CliResult.Ok;
}

CliResult RootsAdd(AppConfigStore configStore, string path)
{
    string fullPath = Path.GetFullPath(path).TrimEnd('\\', '/');
    if (!Directory.Exists(fullPath))
    {
        return CliResult.Usage($"no such directory: {fullPath}");
    }

    AppConfig cfg = configStore.Load();
    if (cfg.Roots.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
    {
        return CliResult.Warn($"already in the list: {fullPath}");
    }

    cfg.Roots.Add(fullPath);
    configStore.SaveRoots(cfg.Roots);
    return CliResult.Info($"added: {fullPath}");
}

CliResult RootsRemove(AppConfigStore configStore, string path)
{
    AppConfig cfg = configStore.Load();
    string fullPath = Path.GetFullPath(path).TrimEnd('\\', '/');
    int removed = cfg.Roots.RemoveAll(root => string.Equals(root, fullPath, StringComparison.OrdinalIgnoreCase));
    if (removed == 0)
    {
        return CliResult.Usage("root not found");
    }

    configStore.SaveRoots(cfg.Roots);
    return CliResult.Info("removed");
}

CliResult DbRun(Func<string, DbUp.Engine.DatabaseUpgradeResult> run, string what)
{
    string connStr = store.Load().ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    DbUp.Engine.DatabaseUpgradeResult upgradeResult = run(connStr);
    return upgradeResult.Successful
        ? CliResult.Info($"db {what}: ok")
        : CliResult.Fail(upgradeResult.Error.Message);
}

CliResult DbStatus()
{
    string connStr = store.Load().ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    IReadOnlyList<string> pending = Db.PendingMigrations(connStr);
    if (pending.Count == 0)
    {
        return CliResult.Info("schema is up to date");
    }

    AnsiConsole.MarkupLine("[yellow]pending migrations:[/]");
    foreach (string script in pending)
    {
        AnsiConsole.MarkupLine($"  {script.EscapeMarkup()}");
    }
    return new CliResult(ExitCodes.UsageError);
}

/// <summary>Preflight: schema must be current before commands that touch the catalog.</summary>
CliResult? SchemaError(string connectionString)
{
    return Db.PendingMigrations(connectionString).Count == 0
        ? null
        : CliResult.Warn("schema is behind — run db migrate", ExitCodes.Failure);
}

CliResult Scan()
{
    AppConfig cfg = store.Load();
    string connStr = cfg.ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (cfg.Roots.Count == 0)
    {
        return CliResult.Usage("no roots configured — run roots add <path> first");
    }

    if (SchemaError(connStr) is CliResult schemaError)
    {
        return schemaError;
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
    table.AddRow("web_assets", stats.WebAssets > 0 ? $"[blue]{stats.WebAssets}[/]" : "0");
    table.AddRow("errors", stats.Errors > 0 ? $"[red]{stats.Errors}[/]" : "0");
    table.AddRow("elapsed", stopwatch.Elapsed.ToString(@"mm\:ss"));
    AnsiConsole.Write(table);
    return CliResult.Ok;
}

CliResult DedupList(string[] arguments)
{
    string? fileType = OptionValue(arguments, "--type");
    string minSizeText = OptionValue(arguments, "--min-size") ?? "0";
    if (!long.TryParse(minSizeText, out long minSize) || minSize < 0)
    {
        return CliResult.Usage($"bad --min-size: {minSizeText}");
    }

    bool asJson = arguments.Contains("--json");
    string connStr = store.Load().ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (SchemaError(connStr) is CliResult schemaError)
    {
        return schemaError;
    }

    DupReport report = new DedupService(new PgCatalog(connStr))
        .LoadReportAsync(fileType, minSize).GetAwaiter().GetResult();

    if (asJson)
    {
        Console.WriteLine(JsonSerializer.Serialize(BuildJson(report), DedupJson.Options));
        return CliResult.Ok;
    }

    if (report.Groups.Count == 0)
    {
        return CliResult.Info("no exact duplicates found — run scan if the catalog is empty");
    }

    int index = 0;
    foreach (DupGroup group in report.Groups)
    {
        index++;
        var table = new Table().Border(TableBorder.Rounded)
            .Title($"[bold]#{index}[/] {DedupService.FormatBytes(group.SizeBytes)} × {group.Count} files"
                + $" — wasted [yellow]{DedupService.FormatBytes(group.WastedBytes)}[/]"
                + $"  sha256 {group.Sha256Hex[..CliMarkup.HashPrefixLength]}…");
        table.AddColumn(CliMarkup.ColPath);
        table.AddColumn(CliMarkup.ColType);
        table.AddColumn(CliMarkup.ColFlags);
        foreach (DupMember member in group.Members)
        {
            table.AddRow(member.Path.EscapeMarkup(), member.FileType, JoinFlags(
                member.TypeMismatch ? CliMarkup.FlagMismatch : null,
                member.WebAsset ? CliMarkup.FlagWebAsset : null));
        }
        AnsiConsole.Write(table);
    }

    AnsiConsole.MarkupLine(
        $"[bold]{report.Stats.Groups}[/] groups, [bold]{report.Stats.Files}[/] duplicate files,"
        + $" wasted [yellow]{DedupService.FormatBytes(report.Stats.WastedBytes)}[/]");
    return CliResult.Ok;
}

CliResult NamesList(string[] arguments)
{
    string? fileType = OptionValue(arguments, "--type");
    string minSizeText = OptionValue(arguments, "--min-size") ?? "0";
    if (!long.TryParse(minSizeText, out long minSize) || minSize < 0)
    {
        return CliResult.Usage($"bad --min-size: {minSizeText}");
    }

    bool asJson = arguments.Contains("--json");
    string connStr = store.Load().ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (SchemaError(connStr) is CliResult schemaError)
    {
        return schemaError;
    }

    NameReport report = new NameSimService(new PgCatalog(connStr))
        .LoadReportAsync(fileType, minSize).GetAwaiter().GetResult();

    if (asJson)
    {
        Console.WriteLine(JsonSerializer.Serialize(BuildNamesJson(report), DedupJson.Options));
        return CliResult.Ok;
    }

    if (report.Groups.Count == 0)
    {
        return CliResult.Info("no similar names found — run scan if the catalog is empty");
    }

    int index = 0;
    foreach (NameGroup group in report.Groups)
    {
        index++;
        var table = new Table().Border(TableBorder.Rounded)
            .Title($"[bold]#{index}[/] \"{group.Base.EscapeMarkup()}.{group.Ext}\" × {group.Count} files");
        table.AddColumn(CliMarkup.ColPath);
        table.AddColumn(CliMarkup.ColType);
        table.AddColumn(CliMarkup.ColFlags);
        foreach (NameMember member in group.Members)
        {
            table.AddRow(member.Path.EscapeMarkup(), member.FileType, JoinFlags(
                member.ExactDup ? CliMarkup.FlagExact : null,
                member.TypeMismatch ? CliMarkup.FlagMismatch : null,
                member.WebAsset ? CliMarkup.FlagWebAsset : null));
        }
        AnsiConsole.Write(table);
    }

    AnsiConsole.MarkupLine(
        $"[bold]{report.Groups.Count}[/] name-similar groups, [bold]{report.Files}[/] files");
    return CliResult.Ok;
}

static object BuildNamesJson(NameReport report)
{
    return new
    {
        generated_at = DateTimeOffset.UtcNow,
        stats = new
        {
            groups = report.Groups.Count,
            report.Files,
        },
        groups = report.Groups.Select(group => new
        {
            @base = group.Base,
            ext = group.Ext,
            count = group.Count,
            members = group.Members.Select(member => new
            {
                member.Path,
                member.Name,
                member.Ext,
                file_type = member.FileType,
                member.SizeBytes,
                type_mismatch = member.TypeMismatch,
                exact_dup = member.ExactDup,
                web_asset = member.WebAsset,
            }),
        }),
    };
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
                web_asset = member.WebAsset,
            }),
        }),
    };
}

static string JoinFlags(params string?[] parts)
{
    return string.Join(" ", parts.Where(part => !string.IsNullOrEmpty(part)));
}

static string? OptionValue(string[] arguments, string name)
{
    int index = Array.IndexOf(arguments, name);
    return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : null;
}

CliResult Usage()
{
    AnsiConsole.MarkupLine("""
        [bold]doublebuble[/] — photo/video/e-book deduplicator
          roots list | roots add <path> | roots remove <path>
          db init | db migrate | db status
          scan — walk roots into the catalog
          dedup list [--type photo|video|ebook|other] [--min-size N] [--json]
            — exact duplicates by size+sha256
          names [same options] — same-base-name candidate groups
        options: --config <path>  (default %APPDATA%\DoubleBuble\doublebuble.json)
        PG: env DOUBLEBUBLE__ConnectionString
        """);
    return new CliResult(command.Length == 0 ? ExitCodes.Ok : ExitCodes.UsageError);
}

/// <summary>Message severity → console color.</summary>
enum CliSeverity { Info, Warn, Error }

/// <summary>Command outcome: exit code + optional status message.</summary>
readonly record struct CliResult(int Code, string? Message = null, CliSeverity Severity = CliSeverity.Info)
{
    public static readonly CliResult Ok = new(ExitCodes.Ok);

    public static CliResult Info(string message, int code = ExitCodes.Ok)
    {
        return new CliResult(code, message, CliSeverity.Info);
    }

    public static CliResult Warn(string message, int code = ExitCodes.Ok)
    {
        return new CliResult(code, message, CliSeverity.Warn);
    }

    /// <summary>Bad input/usage (exit 1).</summary>
    public static CliResult Usage(string message)
    {
        return new CliResult(ExitCodes.UsageError, message, CliSeverity.Error);
    }

    /// <summary>Operational failure (exit 2).</summary>
    public static CliResult Fail(string message)
    {
        return new CliResult(ExitCodes.Failure, message, CliSeverity.Error);
    }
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

/// <summary>Spectre markup fragments: member flag tags, table columns, hash prefix width.</summary>
static class CliMarkup
{
    public const string FlagMismatch = "[orange1]type_mismatch[/]";
    public const string FlagWebAsset = "[blue]web_asset[/]";
    public const string FlagExact = "[green]= exact[/]";
    public const string ColPath = "path";
    public const string ColType = "type";
    public const string ColFlags = "flags";
    public const int HashPrefixLength = 12;
}
