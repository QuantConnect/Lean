using QuantConnect.Lean.Platform.Api;
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<PlatformOverviewProvider>();
var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/health", () => Results.Ok(new { status = "healthy", service = "LEAN Platform API" }));
app.MapGet("/api/platform/overview", (PlatformOverviewProvider provider) => Results.Ok(provider.GetOverview()));
app.MapFallbackToFile("index.html");
app.Run();
public partial class Program { }
