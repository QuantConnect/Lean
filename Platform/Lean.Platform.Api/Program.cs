using QuantConnect.Lean.Platform.Api;
using QuantConnect.Lean.Platform.Api.Data;
using QuantConnect.Lean.Platform.Api.Jobs;
using QuantConnect.Lean.Platform.Api.Middleware;
using QuantConnect.Lean.Platform.Api.Policy;
using QuantConnect.Lean.Platform.Api.Repositories;
using QuantConnect.Lean.Platform.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Text;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;

// Data access (PostgreSQL via Npgsql; connection string from config/user-secrets/env)
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(configuration.GetConnectionString("PlatformDb")));

// Repositories
builder.Services.AddScoped<IUserRepository, EfUserRepository>();
builder.Services.AddScoped<IWorkspaceRepository, EfWorkspaceRepository>();
builder.Services.AddScoped<IApiKeyRepository, EfApiKeyRepository>();
builder.Services.AddScoped<IJobRepository, EfJobRepository>();
builder.Services.AddScoped<IJobLogRepository, EfJobLogRepository>();

// Job execution
builder.Services.AddScoped<IJobRunner, LeanEngineJobRunner>();
builder.Services.AddScoped<IJobService, LeanJobService>();

// Security services
builder.Services.AddSingleton<IPasswordHasher, PasswordHasher>();
builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();
builder.Services.AddSingleton<ICredentialVault, CredentialVault>();

// JWT authentication
var jwtSection = configuration.GetSection("Jwt");
var signingKey = jwtSection["SigningKey"] ?? Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtSection["Issuer"] ?? "lean-platform",
            ValidateAudience = true,
            ValidAudience = jwtSection["Audience"] ?? "lean-platform",
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero
        };
    });

// Authorization policies
builder.Services.AddAuthorization(options => AuthorizationPolicies.Register(options));

builder.Services.AddSingleton<PlatformOverviewProvider>();
builder.Services.AddControllers();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// API key authentication middleware (X-Api-Key header) runs before auth so
// service-to-service calls can authenticate with a stored API key.
app.UseMiddleware<ApiKeyAuthMiddleware>();

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/api/health", () => Results.Ok(new { status = "healthy", service = "LEAN Platform API" }));
app.MapGet("/api/platform/overview", (PlatformOverviewProvider provider) => Results.Ok(provider.GetOverview()));
app.MapControllers();
app.MapFallbackToFile("index.html");

app.Run();
public partial class Program { }
