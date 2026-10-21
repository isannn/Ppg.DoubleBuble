using DoubleBuble.Core;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Web.Components;
using DoubleBuble.Web.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddTelerikBlazor();

AppConfig appConfig = new AppConfigStore().Load();
builder.Services.AddSingleton(appConfig);
builder.Services.AddScoped<ICatalog>(_ =>
{
    string connStr = appConfig.ConnectionString
        ?? throw new InvalidOperationException($"{ConfigKeys.ConnectionStringEnv} is not set");
    return new PgCatalog(connStr);
});
builder.Services.AddScoped<SelectionState>();
builder.Services.AddSingleton<ThumbService>();
builder.Services.AddSingleton<PathGuard>();
builder.Services.AddSingleton<PreviewCache>();
builder.Services.AddSingleton<ReportCache>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseAntiforgery();
app.MapStaticAssets();

app.MapGet("/thumb", async (string path, ThumbService thumbs, CancellationToken ct) =>
{
    if (!thumbs.IsAllowed(path))
    {
        return File.Exists(path) ? Results.StatusCode(403) : Results.NotFound();
    }
    MemoryStream? jpeg = await thumbs.RenderAsync(path, ct);
    return jpeg is null ? Results.NotFound() : Results.File(jpeg, "image/jpeg");
});

app.MapGet("/preview/data", async (string path, PathGuard guard, PreviewCache cache,
    CancellationToken ct) =>
{
    if (!guard.IsUnderRoot(path))
    {
        return File.Exists(path) ? Results.StatusCode(403) : Results.NotFound();
    }
    if (!cache.TryGet(path, out DoubleBuble.Core.Preview.PreviewResult? result))
    {
        string ext = Path.GetExtension(path).TrimStart('.');
        result = await DoubleBuble.Core.Preview.PreviewService.GetAsync(path, ext, ct);
        cache.Put(path, result);
    }
    if (result.Bytes is null || result.ContentType is null
        || result.Kind == DoubleBuble.Core.Preview.PreviewKind.Meta
        || result.Kind == DoubleBuble.Core.Preview.PreviewKind.Photo)
    {
        return Results.NotFound();
    }
    return Results.File(result.Bytes, result.ContentType,
        enableRangeProcessing: true);
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
