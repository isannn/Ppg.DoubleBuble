using System.Collections.Concurrent;
using DoubleBuble.Core.Books;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Core.Dedup;
using DoubleBuble.Core.Phash;
using DoubleBuble.Core.Video;

namespace DoubleBuble.Web.Services;

/// <summary>App-wide memoized report builder: grouping runs once,
/// then every page/circuit reuses it until the TTL expires or a
/// mutation (quarantine apply/undo) calls Invalidate(). Singleton —
/// the in-memory grouping over a large catalog is too expensive to
/// rebuild per circuit.</summary>
public sealed class ReportCache
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);

    private readonly IServiceScopeFactory _scopes;
    private readonly AppConfig _config;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    private sealed record CacheEntry(object Report, DateTimeOffset Expires);

    public ReportCache(IServiceScopeFactory scopes, AppConfig config)
    {
        _scopes = scopes;
        _config = config;
    }

    public Task<DupReport> DuplicatesAsync(CancellationToken ct = default) =>
        GetOrBuildAsync("dup", async c =>
        {
            List<DupRow> rows = await c.LoadDuplicatesAsync(ct: ct);
            var reasons = new Dictionary<string, List<string>>();
            List<DupGroup> groups = DedupService.GroupRows(rows, _config.Keeper, reasons);
            return new DupReport(groups,
                new DupStats(groups.Count, groups.Sum(g => g.Count), groups.Sum(g => g.WastedBytes)),
                DedupService.ReasonsOf(reasons));
        }, ct);

    public Task<SimReport> PhotosAsync(CancellationToken ct = default) =>
        GetOrBuildAsync("photo", async c => SimilarityService.BuildReport(
            await c.LoadPhotoRowsAsync(ct: ct), _config.PhotoHashThreshold, _config.Keeper), ct);

    public Task<VideoReport> VideosAsync(CancellationToken ct = default) =>
        GetOrBuildAsync("video", async c => VideoSimilarityService.BuildVideoReport(
            await c.LoadVideoRowsAsync(ct: ct), _config.VideoHashThreshold, _config.Keeper), ct);

    public Task<BookReport> BooksAsync(CancellationToken ct = default) =>
        GetOrBuildAsync("book", async c => BookSimilarityService.BuildBookReport(
            await c.LoadBookRowsAsync(ct: ct), _config.BookSimThreshold, _config.Keeper), ct);

    public void Invalidate() => _cache.Clear();

    private async Task<T> GetOrBuildAsync<T>(string key,
        Func<ICatalog, Task<T>> build, CancellationToken ct) where T : notnull
    {
        if (_cache.TryGetValue(key, out CacheEntry? entry)
            && entry.Expires > DateTimeOffset.UtcNow)
        {
            return (T)entry.Report;
        }
        await _gate.WaitAsync(ct);
        try
        {
            if (_cache.TryGetValue(key, out entry) && entry.Expires > DateTimeOffset.UtcNow)
            {
                return (T)entry.Report;
            }
            await using var scope = _scopes.CreateAsyncScope();
            var catalog = scope.ServiceProvider.GetRequiredService<ICatalog>();
            T report = await build(catalog);
            _cache[key] = new CacheEntry(report, DateTimeOffset.UtcNow + Ttl);
            return report;
        }
        finally
        {
            _gate.Release();
        }
    }
}
