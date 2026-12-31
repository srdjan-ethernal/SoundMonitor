using SoundMonitor.Core;
using SoundMonitor.Web;
using SoundMonitor.Web.Components;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton<SiteStore>();
builder.Services.AddSingleton<HistoryStore>();
builder.Services.AddSingleton<Station>();
builder.Services.AddSingleton<TrialStore>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<ModelStore>();
builder.Services.AddHttpClient<ElevationService>(c => c.Timeout = TimeSpan.FromSeconds(12));

var app = builder.Build();
if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error", createScopeForErrors: true);
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
