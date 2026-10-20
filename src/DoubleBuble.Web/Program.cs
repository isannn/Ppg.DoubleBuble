using DoubleBuble.Core;
using DoubleBuble.Core.Catalog;
using DoubleBuble.Core.Config;
using DoubleBuble.Web.Components;
using DoubleBuble.Web.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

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

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
