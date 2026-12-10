using DoubleBuble.Core;
using DoubleBuble.Core.Actions;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Core.Dedup;
using DoubleBuble.Core.Keep;
using DoubleBuble.Core.Names;
using DoubleBuble.Core.Phash;
using DoubleBuble.Core.Books;
using DoubleBuble.Core.Scan;
using DoubleBuble.Core.Video;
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
        ["scan", ..] => Scan(command),
        ["dedup", "list", ..] => DedupList(command),
        ["names", ..] => NamesList(command),
        ["similar", ..] => SimilarList(command),
        ["quarantine", ..] => QuarantineRun(command),
        ["delete", ..] => DeleteRun(command),
        ["undo", ..] => UndoRun(command),
        ["ops"] => OpsList(),
        ["catalog", "purge", ..] => CatalogPurge(command),
        ["hardlink", ..] => HardlinkRun(command),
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
    string? connStr = cfg.ConnectionString;
    if (connStr is not null)
    {
        var catalog = new PgCatalog(connStr);
        List<OrphanRoot> orphans = catalog.LoadOrphanRootsAsync(cfg.Roots)
            .GetAwaiter().GetResult()
            .Where(root => string.Equals(root.Root, fullPath, StringComparison.OrdinalIgnoreCase))
            .ToList();
        long remaining = orphans.Sum(root => root.Files);
        if (remaining > 0)
        {
            AnsiConsole.MarkupLine(
                $"[grey]hint: {remaining} catalog rows remain — run \"catalog purge\" to clean[/]");
        }
    }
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

CliResult Scan(string[] arguments)
{
    bool asJson = arguments.Contains("--json");
    bool benchmark = arguments.Contains("--benchmark");
    AppConfig cfg = store.Load();
    string? parallelText = OptionValue(arguments, "--parallel");
    if (parallelText is not null)
    {
        if (!int.TryParse(parallelText, out int parallel) || parallel <= 0)
        {
            return CliResult.Usage($"bad --parallel: {parallelText}");
        }
        cfg.Parallelism = parallel;
    }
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

    ScanStats stats = new ScannerService(cfg, new PgCatalog(connStr), log)
        .RunAsync(cts.Token).GetAwaiter().GetResult();

    if (benchmark && asJson)
    {
        PrintScanJson(stats, cfg.Parallelism);
        return stats.Interrupted ? CliResult.Warn("scan interrupted", ExitCodes.Ok) : CliResult.Ok;
    }

    var table = new Table().Border(TableBorder.Rounded).Title("[bold]scan summary[/]");
    table.AddColumn("metric");
    table.AddColumn("count");
    table.AddRow("status", stats.Interrupted ? "[orange1]interrupted[/]" : "[green]ok[/]");
    table.AddRow("total files", stats.Total.ToString());
    table.AddRow("new", $"[green]{stats.New}[/]");
    table.AddRow("changed", $"[yellow]{stats.Changed}[/]");
    table.AddRow("unchanged", stats.Unchanged.ToString());
    table.AddRow("missing", $"[grey]{stats.Missing}[/]");
    table.AddRow("type_mismatch", stats.TypeMismatch > 0 ? $"[orange1]{stats.TypeMismatch}[/]" : "0");
    table.AddRow("web_assets", stats.WebAssets > 0 ? $"[blue]{stats.WebAssets}[/]" : "0");
    table.AddRow("errors", stats.Errors > 0 ? $"[red]{stats.Errors}[/]" : "0");
    table.AddRow("elapsed", TimeSpan.FromMilliseconds(stats.ElapsedMs).ToString(@"mm\:ss"));
    if (benchmark)
    {
        table.AddRow("parallelism", cfg.Parallelism.ToString());
        table.AddRow("hashed bytes", stats.HashedBytes.ToString("N0"));
        table.AddRow("hash phase", $"{stats.HashMs} ms");
        table.AddRow("db phase", $"{stats.DbMs} ms");
        table.AddRow("files/sec", stats.FilesPerSec.ToString("F1"));
        table.AddRow("bytes/sec", stats.BytesPerSec.ToString("N0"));
    }
    AnsiConsole.Write(table);
    return stats.Interrupted
        ? CliResult.Warn("scan interrupted", ExitCodes.Ok)
        : CliResult.Ok;
}

void PrintScanJson(ScanStats stats, int parallelism)
{
    var payload = new
    {
        status = stats.Interrupted ? "interrupted" : "ok",
        total = stats.Total,
        @new = stats.New,
        changed = stats.Changed,
        unchanged = stats.Unchanged,
        missing = stats.Missing,
        errors = stats.Errors,
        type_mismatch = stats.TypeMismatch,
        web_assets = stats.WebAssets,
        hashed_bytes = stats.HashedBytes,
        hash_ms = stats.HashMs,
        db_ms = stats.DbMs,
        elapsed_ms = stats.ElapsedMs,
        parallelism,
        files_per_sec = Math.Round(stats.FilesPerSec, 2),
        bytes_per_sec = Math.Round(stats.BytesPerSec, 0),
    };
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(payload,
        new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
}

CliResult CatalogPurge(string[] arguments)
{
    AppConfig cfg = store.Load();
    string connStr = cfg.ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (SchemaError(connStr) is CliResult schemaError)
    {
        return schemaError;
    }

    bool apply = arguments.Contains("--apply");
    bool prune = arguments.Contains("--prune");
    bool asJson = arguments.Contains("--json");

    var catalog = new PgCatalog(connStr);
    List<OrphanRoot> orphans = catalog.LoadOrphanRootsAsync(cfg.Roots)
        .GetAwaiter().GetResult();

    if (orphans.Count == 0)
    {
        if (asJson)
        {
            Console.WriteLine("""{"roots":[],"marked":0,"pruned":0}""");
            return CliResult.Ok;
        }
        return CliResult.Warn("catalog is clean — no orphan roots", ExitCodes.Ok);
    }

    long pruned = 0;
    long marked = 0;
    if (apply)
    {
        pruned = prune ? catalog.PruneMissingAsync().GetAwaiter().GetResult() : 0;
        marked = catalog.MarkOrphansMissingAsync(
            orphans.Select(root => root.Root).ToList()).GetAwaiter().GetResult();
    }

    if (asJson)
    {
        var payload = new
        {
            roots = orphans.Select(root => new { root.Root, root.Files, root.Bytes }),
            marked,
            pruned,
        };
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(payload,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        return CliResult.Ok;
    }

    var table = new Table().Border(TableBorder.Rounded)
        .Title($"[bold]orphan roots{(apply ? "" : " — dry-run")}[/]");
    table.AddColumn("root");
    table.AddColumn("files");
    table.AddColumn("size");
    foreach (OrphanRoot root in orphans)
    {
        table.AddRow(root.Root, root.Files.ToString("N0"), DedupService.FormatBytes(root.Bytes));
    }
    AnsiConsole.Write(table);
    if (!apply)
    {
        return CliResult.Warn("dry-run — pass --apply to mark orphans missing", ExitCodes.Ok);
    }
    return CliResult.Warn(
        $"marked {marked} rows missing" + (prune ? $", pruned {pruned}" : ""), ExitCodes.Ok);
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
    AppConfig cfg = store.Load();
    string connStr = cfg.ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (SchemaError(connStr) is CliResult schemaError)
    {
        return schemaError;
    }

    DupReport report = new DedupService(new PgCatalog(connStr))
        .LoadReportAsync(fileType, minSize, BuildKeeperRules(cfg, arguments))
        .GetAwaiter().GetResult();
    PathFilter? pathFilter = BuildPathFilter(arguments);
    List<DupGroup> groups = pathFilter?.IsActive == true
        ? report.Groups
            .Select(g => g with { Members = pathFilter.Apply(g.Members, m => m.Path) })
            .Where(g => g.Count >= 2).ToList()
        : [.. report.Groups];

    if (asJson)
    {
        Console.WriteLine(JsonSerializer.Serialize(BuildJson(report, groups), DedupJson.Options));
        return CliResult.Ok;
    }

    if (groups.Count == 0)
    {
        return CliResult.Info("no exact duplicates found — run scan if the catalog is empty");
    }

    int index = 0;
    foreach (DupGroup group in groups)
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
                member == group.Members[0] ? CliMarkup.FlagKeep : null,
                member.TypeMismatch ? CliMarkup.FlagMismatch : null,
                member.WebAsset ? CliMarkup.FlagWebAsset : null));
        }
        AnsiConsole.Write(table);
    }

    AnsiConsole.MarkupLine(
        $"[bold]{groups.Count}[/] groups, [bold]{groups.Sum(g => g.Count)}[/] duplicate files,"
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
    AppConfig cfg = store.Load();
    string connStr = cfg.ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (SchemaError(connStr) is CliResult schemaError)
    {
        return schemaError;
    }

    NameReport report = new NameSimService(new PgCatalog(connStr))
        .LoadReportAsync(fileType, minSize, BuildKeeperRules(cfg, arguments))
        .GetAwaiter().GetResult();
    PathFilter? pathFilter = BuildPathFilter(arguments);
    List<NameGroup> groups = pathFilter?.IsActive == true
        ? report.Groups
            .Select(g => g with { Members = pathFilter.Apply(g.Members, m => m.Path) })
            .Where(g => g.Count >= 2).ToList()
        : [.. report.Groups];

    if (asJson)
    {
        Console.WriteLine(JsonSerializer.Serialize(BuildNamesJson(report, groups), DedupJson.Options));
        return CliResult.Ok;
    }

    if (groups.Count == 0)
    {
        return CliResult.Info("no similar names found — run scan if the catalog is empty");
    }

    int index = 0;
    foreach (NameGroup group in groups)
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
                member == group.Members[0] ? CliMarkup.FlagKeep : null,
                member.ExactDup ? CliMarkup.FlagExact : null,
                member.TypeMismatch ? CliMarkup.FlagMismatch : null,
                member.WebAsset ? CliMarkup.FlagWebAsset : null));
        }
        AnsiConsole.Write(table);
    }

    AnsiConsole.MarkupLine(
        $"[bold]{groups.Count}[/] name-similar groups, [bold]{groups.Sum(g => g.Count)}[/] files");
    return CliResult.Ok;
}

CliResult SimilarList(string[] arguments)
{
    AppConfig cfg = store.Load();
    int threshold = cfg.PhotoHashThreshold;
    string? thresholdText = OptionValue(arguments, "--threshold");
    if (thresholdText != null
        && (!int.TryParse(thresholdText, out threshold) || threshold < 0 || threshold > 64))
    {
        return CliResult.Usage($"bad --threshold: {thresholdText}");
    }

    string minSizeText = OptionValue(arguments, "--min-size") ?? "0";
    if (!long.TryParse(minSizeText, out long minSize) || minSize < 0)
    {
        return CliResult.Usage($"bad --min-size: {minSizeText}");
    }

    double bookThreshold = cfg.BookSimThreshold;
    string? bookThresholdText = OptionValue(arguments, "--book-threshold");
    if (bookThresholdText != null)
    {
        if (!double.TryParse(bookThresholdText, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double pct)
            || pct < 0 || pct > 100)
        {
            return CliResult.Usage($"bad --book-threshold: {bookThresholdText}");
        }
        bookThreshold = pct / 100.0;
    }

    bool asJson = arguments.Contains("--json");
    string connStr = cfg.ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (SchemaError(connStr) is CliResult schemaError)
    {
        return schemaError;
    }

    var catalog = new PgCatalog(connStr);

    // stage 1: photos
    int photoPending = catalog.LoadPendingPhotoPathsAsync(int.MaxValue).GetAwaiter().GetResult().Count;
    PhashFillResult photoFill = new(0, 0, 0);
    if (photoPending > 0)
    {
        AnsiConsole.MarkupLine($"[grey]hashing {photoPending} photo(s)…[/]");
        photoFill = SimilarityService.EnsureHashesAsync(catalog).GetAwaiter().GetResult();
    }
    KeeperRules? rules = BuildKeeperRules(cfg, arguments);
    PathFilter? pathFilter = BuildPathFilter(arguments);
    List<PhotoRow> photoRows = catalog.LoadPhotoRowsAsync(minSize).GetAwaiter().GetResult();
    if (pathFilter?.IsActive == true)
    {
        photoRows = photoRows.Where(row => pathFilter.Allows(row.Path)).ToList();
    }
    SimReport photoReport = SimilarityService.BuildReport(photoRows, threshold, rules);

    // stage 2: videos — tools required only when there is something to probe
    int videoPending = catalog.LoadPendingVideoPathsAsync(int.MaxValue).GetAwaiter().GetResult().Count;
    VideoFillResult videoFill = new(0, 0);
    if (videoPending > 0)
    {
        try
        {
            VideoProbe.CheckToolsAsync(cfg.FfprobePath, cfg.FfmpegPath).GetAwaiter().GetResult();
        }
        catch (ToolMissingException ex)
        {
            return CliResult.Fail($"{ex.Message} — install it or set ffmpegPath/ffprobePath in the config");
        }
        AnsiConsole.MarkupLine($"[grey]probing {videoPending} video(s)…[/]");
        videoFill = VideoSimilarityService.EnsurePrintsAsync(catalog, cfg).GetAwaiter().GetResult();
    }
    List<VideoRow> videoRows = catalog.LoadVideoRowsAsync(minSize).GetAwaiter().GetResult();
    if (pathFilter?.IsActive == true)
    {
        videoRows = videoRows.Where(row => pathFilter.Allows(row.Path)).ToList();
    }
    VideoReport videoReport = VideoSimilarityService.BuildVideoReport(videoRows, threshold, rules);

    // stage 3: books
    int bookPending = catalog.LoadPendingBookPathsAsync(int.MaxValue).GetAwaiter().GetResult().Count;
    BookFillResult bookFill = new(0, 0);
    if (bookPending > 0)
    {
        AnsiConsole.MarkupLine($"[grey]extracting {bookPending} book(s)…[/]");
        bookFill = BookSimilarityService.EnsureSigsAsync(catalog, cfg).GetAwaiter().GetResult();
    }
    List<BookRow> bookRows = catalog.LoadBookRowsAsync(minSize).GetAwaiter().GetResult();
    if (pathFilter?.IsActive == true)
    {
        bookRows = bookRows.Where(row => pathFilter.Allows(row.Path)).ToList();
    }
    BookReport bookReport = BookSimilarityService.BuildBookReport(bookRows, bookThreshold, rules);

    if (asJson)
    {
        Console.WriteLine(JsonSerializer.Serialize(
            BuildSimJson(photoReport, photoFill, videoReport, videoFill, bookReport, bookFill),
            DedupJson.Options));
        return CliResult.Ok;
    }

    if (photoReport.Groups.Count == 0 && videoReport.Groups.Count == 0 && bookReport.Groups.Count == 0)
    {
        return CliResult.Info($"no similar files (threshold {threshold},"
            + $" {photoReport.TotalFiles} photos + {videoReport.TotalFiles} videos"
            + $" + {bookReport.TotalFiles} books)");
    }

    int index = 0;
    foreach (SimGroup group in photoReport.Groups)
    {
        index++;
        var table = new Table().Border(TableBorder.Rounded)
            .Title($"[bold]#{index}[/] {group.Count} photos — max distance [yellow]{group.MaxDistance}[/]"
                + $" — wasted [yellow]{DedupService.FormatBytes(group.WastedBytes)}[/]");
        table.AddColumn(CliMarkup.ColPath);
        table.AddColumn(CliMarkup.ColSize);
        table.AddColumn(CliMarkup.ColDate);
        table.AddColumn(CliMarkup.ColFlags);
        foreach (PhotoRow member in group.Members)
        {
            table.AddRow(member.Path.EscapeMarkup(),
                DedupService.FormatBytes(member.SizeBytes),
                MemberDate(member),
                JoinFlags(
                    member == group.Members[0] ? CliMarkup.FlagKeep : null,
                    member.TypeMismatch ? CliMarkup.FlagMismatch : null,
                    member.WebAsset ? CliMarkup.FlagWebAsset : null));
        }
        AnsiConsole.Write(table);
    }

    int videoIndex = 0;
    foreach (VideoGroup group in videoReport.Groups)
    {
        videoIndex++;
        var table = new Table().Border(TableBorder.Rounded)
            .Title($"[bold]V{videoIndex}[/] {group.Count} videos — max slot dist [yellow]{group.MaxSlotDistance}[/]"
                + $" — dur spread {group.DurationSpreadSeconds:F1}s"
                + $" — wasted [yellow]{DedupService.FormatBytes(group.WastedBytes)}[/]");
        table.AddColumn(CliMarkup.ColPath);
        table.AddColumn(CliMarkup.ColSize);
        table.AddColumn(CliMarkup.ColDuration);
        table.AddColumn(CliMarkup.ColRes);
        table.AddColumn(CliMarkup.ColCodec);
        table.AddColumn(CliMarkup.ColFlags);
        foreach (VideoRow member in group.Members)
        {
            table.AddRow(member.Path.EscapeMarkup(),
                DedupService.FormatBytes(member.SizeBytes),
                FormatDuration(member.DurationSeconds),
                member.Resolution,
                member.Codec ?? "-",
                JoinFlags(
                    member == group.Members[0] ? CliMarkup.FlagKeep : null,
                    member.TypeMismatch ? CliMarkup.FlagMismatch : null,
                    member.WebAsset ? CliMarkup.FlagWebAsset : null));
        }
        AnsiConsole.Write(table);
    }

    int bookIndex = 0;
    foreach (BookGroup group in bookReport.Groups)
    {
        bookIndex++;
        var table = new Table().Border(TableBorder.Rounded)
            .Title($"[bold]B{bookIndex}[/] {group.Count} books — sim [yellow]{group.MaxSimilarity:P0}[/]"
                + $" — wasted [yellow]{DedupService.FormatBytes(group.WastedBytes)}[/]");
        table.AddColumn(CliMarkup.ColPath);
        table.AddColumn(CliMarkup.ColSize);
        table.AddColumn(CliMarkup.ColExt);
        table.AddColumn(CliMarkup.ColTitle);
        table.AddColumn(CliMarkup.ColFlags);
        foreach (BookRow member in group.Members)
        {
            string label = member.Title is null ? "-" : member.Author is null
                ? member.Title : $"{member.Author} — {member.Title}";
            table.AddRow(member.Path.EscapeMarkup(),
                DedupService.FormatBytes(member.SizeBytes),
                member.Ext.EscapeMarkup(),
                label.EscapeMarkup(),
                JoinFlags(
                    member == group.Members[0] ? CliMarkup.FlagKeep : null,
                    member.TypeMismatch ? CliMarkup.FlagMismatch : null,
                    member.WebAsset ? CliMarkup.FlagWebAsset : null));
        }
        AnsiConsole.Write(table);
    }

    AnsiConsole.MarkupLine(
        $"[bold]{photoReport.Groups.Count}[/] photo groups, [bold]{photoReport.TotalGrouped}[/] files"
        + $" | [bold]{videoReport.Groups.Count}[/] video groups, [bold]{videoReport.TotalGrouped}[/] files"
        + $" | [bold]{bookReport.Groups.Count}[/] book groups, [bold]{bookReport.TotalGrouped}[/] files"
        + $" (threshold {threshold}/jaccard {bookThreshold:0.##}"
        + (photoFill.Hashed + photoFill.Failed > 0 ? $", photos +{photoFill.Hashed}/-{photoFill.Failed}" : string.Empty)
        + (videoFill.Probed + videoFill.Failed > 0 ? $", videos +{videoFill.Probed}/-{videoFill.Failed}" : string.Empty)
        + (bookFill.Extracted + bookFill.Failed > 0 ? $", books +{bookFill.Extracted}/-{bookFill.Failed}" : string.Empty)
        + ")");
    return CliResult.Ok;
}

/// <summary>quarantine &lt;path…&gt; [--apply] [--allow-web-assets] — move files into
/// the quarantine root; dry-run by default.</summary>
CliResult QuarantineRun(string[] arguments)
{
    AppConfig cfg = store.Load();
    string connStr = cfg.ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (SchemaError(connStr) is CliResult schemaError)
    {
        return schemaError;
    }

    bool apply = arguments.Contains("--apply");
    bool allowWebAssets = arguments.Contains("--allow-web-assets");
    List<string> paths = PositionalPaths(arguments);
    if (paths.Count == 0)
    {
        return CliResult.Usage("no paths — quarantine <path…> [--apply] [--allow-web-assets]");
    }

    var catalog = new PgCatalog(connStr);
    ActionPlan plan = QuarantineService.PlanAsync(catalog, cfg, paths, allowWebAssets)
        .GetAwaiter().GetResult();
    RenderPlan(plan, $"quarantine → {QuarantineService.ResolveRoot(cfg)}");

    if (!apply)
    {
        return CliResult.Warn(
            $"dry-run: {plan.OkCount} to quarantine, {plan.RefusedCount} refused — rerun with --apply");
    }
    if (plan.OkCount == 0)
    {
        return CliResult.Warn("nothing to quarantine");
    }

    OpSummary op = QuarantineService.ApplyAsync(catalog, cfg, plan).GetAwaiter().GetResult();
    RenderOpResult(op);
    return op.Status == "done"
        ? CliResult.Info($"op #{op.Id} — done; `undo {op.Id}` to restore")
        : CliResult.Warn($"op #{op.Id} — {op.Status}; see `ops` for details");
}

/// <summary>delete &lt;path…&gt; [--apply] [--allow-web-assets] — send files to the
/// Recycle Bin; dry-run by default, no undo (restore via Explorer).</summary>
CliResult DeleteRun(string[] arguments)
{
    AppConfig cfg = store.Load();
    string connStr = cfg.ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (SchemaError(connStr) is CliResult schemaError)
    {
        return schemaError;
    }

    bool apply = arguments.Contains("--apply");
    bool allowWebAssets = arguments.Contains("--allow-web-assets");
    List<string> paths = PositionalPaths(arguments);
    if (paths.Count == 0)
    {
        return CliResult.Usage("no paths — delete <path…> [--apply] [--allow-web-assets]");
    }

    var catalog = new PgCatalog(connStr);
    ActionPlan plan = DeleteService.PlanAsync(catalog, paths, allowWebAssets)
        .GetAwaiter().GetResult();
    RenderPlan(plan, "delete → Recycle Bin");

    if (!apply)
    {
        return CliResult.Warn(
            $"dry-run: {plan.OkCount} to delete, {plan.RefusedCount} refused — rerun with --apply");
    }
    if (plan.OkCount == 0)
    {
        return CliResult.Warn("nothing to delete");
    }

    OpSummary op = DeleteService.ApplyAsync(catalog, plan).GetAwaiter().GetResult();
    RenderOpResult(op);
    return op.Status == "done"
        ? CliResult.Info($"op #{op.Id} — done; restore via the Recycle Bin if needed")
        : CliResult.Warn($"op #{op.Id} — {op.Status}; see `ops` for details");
}

/// <summary>undo &lt;op-id&gt; — restore moved files by journal, never overwrites.</summary>
CliResult UndoRun(string[] arguments)
{
    AppConfig cfg = store.Load();
    string connStr = cfg.ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (SchemaError(connStr) is CliResult schemaError)
    {
        return schemaError;
    }

    string? idText = arguments.Skip(1).FirstOrDefault(arg => !arg.StartsWith("--"));
    if (!long.TryParse(idText, out long opId))
    {
        return CliResult.Usage("undo <op-id>");
    }

    var catalog = new PgCatalog(connStr);
    OpSummary? op = QuarantineService.UndoAsync(catalog, cfg, opId).GetAwaiter().GetResult();
    if (op is null)
    {
        return CliResult.Fail($"no such op: {opId}");
    }
    RenderOpResult(op);
    int restored = op.Items.Count(item => item.Status == ItemStatus.Restored);
    int skipped = op.Items.Count(item => item.Status == ItemStatus.Skipped);
    return CliResult.Info($"op #{op.Id} — {restored} restored, {skipped} skipped");
}

/// <summary>ops — append-only journal of file actions.</summary>
CliResult OpsList()
{
    string connStr = store.Load().ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (SchemaError(connStr) is CliResult schemaError)
    {
        return schemaError;
    }

    List<OpSummary> ops = new PgCatalog(connStr).LoadOpsAsync().GetAwaiter().GetResult();
    if (ops.Count == 0)
    {
        return CliResult.Info("no operations yet");
    }

    var table = new Table().Border(TableBorder.Rounded).Title("[bold]operations[/]");
    table.AddColumn("op");
    table.AddColumn("kind");
    table.AddColumn("status");
    table.AddColumn("started");
    table.AddColumn("items");
    foreach (OpSummary op in ops)
    {
        string color = op.Status switch
        {
            "done" => "green",
            "undone" => "grey",
            "failed" => "red",
            _ => "yellow",
        };
        table.AddRow($"#{op.Id}", op.Kind,
            $"[{color}]{op.Status}[/]",
            op.StartedAt.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            op.Items.Count.ToString());
    }
    AnsiConsole.Write(table);
    return CliResult.Ok;
}

/// <summary>hardlink &lt;path…&gt; [--apply] — relink byte-identical dups to their keeper.</summary>
CliResult HardlinkRun(string[] arguments)
{
    AppConfig cfg = store.Load();
    string connStr = cfg.ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    if (SchemaError(connStr) is CliResult schemaError)
    {
        return schemaError;
    }

    bool apply = arguments.Contains("--apply");
    List<string> paths = PositionalPaths(arguments);
    if (paths.Count == 0)
    {
        return CliResult.Usage("no paths — hardlink <path…> [--apply]");
    }

    var catalog = new PgCatalog(connStr);
    ActionPlan plan = HardlinkService.PlanAsync(catalog, cfg, paths).GetAwaiter().GetResult();
    RenderPlan(plan, "hardlink → keeper");

    if (!apply)
    {
        return CliResult.Warn(
            $"dry-run: {plan.OkCount} to link, {plan.RefusedCount} refused — rerun with --apply");
    }
    if (plan.OkCount == 0)
    {
        return CliResult.Warn("nothing to link");
    }

    OpSummary op = HardlinkService.ApplyAsync(catalog, cfg, plan).GetAwaiter().GetResult();
    RenderOpResult(op);
    return op.Status == "done"
        ? CliResult.Info($"op #{op.Id} — linked")
        : CliResult.Warn($"op #{op.Id} — {op.Status}");
}

/// <summary>Positional args: after the verb, skipping --flags and --opt value pairs.</summary>
static List<string> PositionalPaths(string[] arguments)
{
    return arguments.Skip(1)
        .Where(arg => !arg.StartsWith("--"))
        .Select(Path.GetFullPath)
        .ToList();
}

static void RenderPlan(ActionPlan plan, string action)
{
    var table = new Table().Border(TableBorder.Rounded).Title($"[bold]{action.EscapeMarkup()}[/]");
    table.AddColumn("source");
    table.AddColumn("target / reason");
    foreach (ActionItem item in plan.Items)
    {
        string right = item.Status == ItemStatus.Refused
            ? $"[red]refused:[/] {(item.Error ?? string.Empty).EscapeMarkup()}"
            : item.Status == ItemStatus.Skipped
                ? $"[grey]{(item.Error ?? "skipped").EscapeMarkup()}[/]"
                : $"[green]{item.Target?.EscapeMarkup() ?? string.Empty}[/]";
        table.AddRow(item.Source.EscapeMarkup(), right);
    }
    AnsiConsole.Write(table);
}

static void RenderOpResult(OpSummary op)
{
    var table = new Table().Border(TableBorder.Rounded)
        .Title($"[bold]op #{op.Id} {op.Kind.EscapeMarkup()} — {op.Status.EscapeMarkup()}[/]");
    table.AddColumn("source");
    table.AddColumn("status");
    table.AddColumn("target / error");
    foreach (ActionItem item in op.Items)
    {
        string color = item.Status switch
        {
            ItemStatus.Moved or ItemStatus.Linked or ItemStatus.Restored or ItemStatus.Deleted => "green",
            ItemStatus.Failed or ItemStatus.Refused => "red",
            _ => "grey",
        };
        table.AddRow(item.Source.EscapeMarkup(),
            $"[{color}]{item.Status.ToString().ToLowerInvariant()}[/]",
            (item.Error ?? item.Target ?? string.Empty).EscapeMarkup());
    }
    AnsiConsole.Write(table);
}

static string FormatDuration(double seconds)
{
    return TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture);
}

static string MemberDate(PhotoRow member)
{
    return (member.ExifDate
        ?? new DateTimeOffset(new DateTime(member.MtimeTicks, DateTimeKind.Utc)))
        .ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}

static object BuildSimJson(SimReport report, PhashFillResult fill,
    VideoReport videoReport, VideoFillResult videoFill,
    BookReport bookReport, BookFillResult bookFill)
{
    return new
    {
        generated_at = DateTimeOffset.UtcNow,
        report.Threshold,
        total_groups = report.Groups.Count,
        total_files = report.TotalFiles,
        hashed_now = fill.Hashed,
        failed = fill.Failed,
        groups = report.Groups.Select(group => new
        {
            max_distance = group.MaxDistance,
            count = group.Count,
            wasted_bytes = group.WastedBytes,
            members = group.Members.Select((member, i) => new
            {
                member.Path,
                member.Name,
                member.Ext,
                size_bytes = member.SizeBytes,
                phash = member.Phash,
                member.ExifDate,
                member.ExifCamera,
                keeper = i == 0,
                reasons = report.Reasons?.GetValueOrDefault(member.Path),
                type_mismatch = member.TypeMismatch,
                web_asset = member.WebAsset,
            }),
        }),
        video_total_groups = videoReport.Groups.Count,
        video_total_files = videoReport.TotalFiles,
        video_probed_now = videoFill.Probed,
        video_failed = videoFill.Failed,
        video_groups = videoReport.Groups.Select(group => new
        {
            max_slot_distance = group.MaxSlotDistance,
            duration_spread_seconds = group.DurationSpreadSeconds,
            count = group.Count,
            wasted_bytes = group.WastedBytes,
            members = group.Members.Select((member, i) => new
            {
                member.Path,
                member.Name,
                member.Ext,
                size_bytes = member.SizeBytes,
                duration_seconds = member.DurationSeconds,
                member.Resolution,
                member.Codec,
                vphash = member.Hashes,
                keeper = i == 0,
                reasons = videoReport.Reasons?.GetValueOrDefault(member.Path),
                type_mismatch = member.TypeMismatch,
                web_asset = member.WebAsset,
            }),
        }),
        book_threshold = bookReport.Threshold,
        book_total_groups = bookReport.Groups.Count,
        book_total_files = bookReport.TotalFiles,
        book_extracted_now = bookFill.Extracted,
        book_failed = bookFill.Failed,
        book_groups = bookReport.Groups.Select(group => new
        {
            max_similarity = group.MaxSimilarity,
            count = group.Count,
            wasted_bytes = group.WastedBytes,
            members = group.Members.Select((member, i) => new
            {
                member.Path,
                member.Name,
                member.Ext,
                size_bytes = member.SizeBytes,
                title = member.Title,
                author = member.Author,
                year = member.Year,
                words = member.Words,
                keeper = i == 0,
                reasons = bookReport.Reasons?.GetValueOrDefault(member.Path),
                type_mismatch = member.TypeMismatch,
                web_asset = member.WebAsset,
            }),
        }),
    };
}

static object BuildNamesJson(NameReport report, List<NameGroup> groups)
{
    return new
    {
        generated_at = DateTimeOffset.UtcNow,
        stats = new
        {
            groups = groups.Count,
            files = groups.Sum(g => g.Count),
        },
        groups = groups.Select(group => new
        {
            @base = group.Base,
            ext = group.Ext,
            count = group.Count,
            members = group.Members.Select((member, i) => new
            {
                member.Path,
                member.Name,
                member.Ext,
                file_type = member.FileType,
                member.SizeBytes,
                keeper = i == 0,
                reasons = report.Reasons?.GetValueOrDefault(member.Path),
                type_mismatch = member.TypeMismatch,
                exact_dup = member.ExactDup,
                web_asset = member.WebAsset,
            }),
        }),
    };
}

static object BuildJson(DupReport report, List<DupGroup> groups)
{
    return new
    {
        generated_at = DateTimeOffset.UtcNow,
        stats = new
        {
            groups = groups.Count,
            files = groups.Sum(g => g.Count),
            wasted_bytes = groups.Sum(g => g.WastedBytes),
        },
        groups = groups.Select(group => new
        {
            sha256 = group.Sha256Hex,
            size_bytes = group.SizeBytes,
            count = group.Count,
            wasted_bytes = group.WastedBytes,
            members = group.Members.Select((member, i) => new
            {
                member.Path,
                member.Name,
                member.Ext,
                file_type = member.FileType,
                member.SizeBytes,
                keeper = i == 0,
                reasons = report.Reasons?.GetValueOrDefault(member.Path),
                type_mismatch = member.TypeMismatch,
                web_asset = member.WebAsset,
            }),
        }),
    };
}

/// <summary>Merge config keeper rules with CLI overrides; null when nothing configured.</summary>
static KeeperRules? BuildKeeperRules(AppConfig cfg, string[] arguments)
{
    List<string> roots = OptionValues(arguments, "--prefer-root");
    string? prefer = OptionValue(arguments, "--prefer");
    string? preferRes = OptionValue(arguments, "--prefer-res");
    string? preferSize = OptionValue(arguments, "--prefer-size");
    if (prefer is not null && prefer is not ("oldest" or "newest"))
    {
        prefer = "oldest";
    }
    var merged = new KeeperRules
    {
        PreferRoots = roots.Count > 0 ? roots : (cfg.Keeper?.PreferRoots ?? []),
        PreferExts = cfg.Keeper?.PreferExts ?? [],
        Prefer = prefer ?? cfg.Keeper?.Prefer,
        PreferResolution = preferRes ?? cfg.Keeper?.PreferResolution,
        PreferSize = preferSize ?? cfg.Keeper?.PreferSize,
    };
    return merged.IsEmpty ? null : merged;
}

/// <summary>--include/--exclude glob filters; null when absent.</summary>
static PathFilter? BuildPathFilter(string[] arguments)
{
    var filter = new PathFilter(
        OptionValues(arguments, "--include"), OptionValues(arguments, "--exclude"));
    return filter.IsActive ? filter : null;
}

/// <summary>All values of a repeatable --opt (unlike OptionValue's first-hit).</summary>
static List<string> OptionValues(string[] arguments, string name)
{
    var values = new List<string>();
    for (int i = 0; i < arguments.Length - 1; i++)
    {
        if (arguments[i] == name)
        {
            values.Add(arguments[i + 1]);
        }
    }
    return values;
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
    AnsiConsole.Markup(UsageText.Load());
    return new CliResult(command.Length == 0 ? ExitCodes.Ok : ExitCodes.UsageError);
}

/// <summary>Help text lives in the embedded resource, not in code.</summary>
static class UsageText
{
    private const string ResourceName = "DoubleBuble.Cli.Resources.usage.txt";

    public static string Load()
    {
        using Stream stream = typeof(UsageText).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"missing embedded resource {ResourceName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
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
    public const string FlagKeep = "[green]keep[/]";
    public const string FlagMismatch = "[orange1]type_mismatch[/]";
    public const string FlagWebAsset = "[blue]web_asset[/]";
    public const string FlagExact = "[green]= exact[/]";
    public const string ColPath = "path";
    public const string ColType = "type";
    public const string ColSize = "size";
    public const string ColDate = "date";
    public const string ColDuration = "dur";
    public const string ColRes = "res";
    public const string ColCodec = "codec";
    public const string ColExt = "ext";
    public const string ColTitle = "title — author";
    public const string ColFlags = "flags";
    public const int HashPrefixLength = 12;
}
