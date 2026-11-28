using System.Diagnostics;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using StyleStore.Api.Seeding;
using StyleStore.Catalog;
using StyleStore.Inventory;
using StyleStore.Persistence;
using StyleStore.Platform;
using StyleStore.SharedKernel;

// Local development only: load the repo's .env so `dotnet run` matches Docker Compose.
// Real environment variables win, and nothing is loaded in Staging or Production.
if (Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") is null or "Development")
{
    DotEnv.LoadNearest(Directory.GetCurrentDirectory());
}

// `-- seed ...` runs the seed command and exits without starting the web host.
if (await SeedCommand.TryRunAsync(args) is { } seedExitCode)
{
    Environment.ExitCode = seedExitCode;
    return;
}

var builder = WebApplication.CreateBuilder(args);

// Structured JSON logs (one JSON object per line) for easy shipping later.
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);

var webOrigin = builder.Configuration["App:StoreBaseUrl"] ?? "http://localhost:3000";

builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddProblemDetails();
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.WithOrigins(webOrigin).AllowCredentials().AllowAnyHeader().AllowAnyMethod()));

// Global limiter: RateLimit:PermitPerMinute (default 120) requests per minute per client IP. Stricter per-route limits come with auth (M2).
builder.Services.AddRateLimiter(o => o.RejectionStatusCode = StatusCodes.Status429TooManyRequests);
builder.Services.AddOptions<RateLimiterOptions>().Configure<IConfiguration>((o, config) =>
{
    // Read when the limiter is first built, so it reflects the final configuration (tests override it).
    var permitPerMinute = config.GetValue("RateLimit:PermitPerMinute", 120);
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permitPerMinute, Window = TimeSpan.FromMinutes(1) }));
});

// Order matters for the EF model: Inventory points at a Catalog entity, so AddCatalog comes first.
builder.Services.AddPersistence();
builder.Services.AddCatalog();
builder.Services.AddInventory();
builder.Services.AddPlatform();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

// Correlation ID: reuse the caller's header or create one, return it, and attach it to every log line.
app.Use(async (ctx, next) =>
{
    var id = ctx.Request.Headers["X-Correlation-Id"].FirstOrDefault() ?? Guid.NewGuid().ToString("n");
    ctx.Response.Headers["X-Correlation-Id"] = id;
    var logger = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Request");
    using (logger.BeginScope(new Dictionary<string, object> { ["correlationId"] = id }))
    {
        var sw = Stopwatch.StartNew();
        await next();
        logger.LogInformation("{Method} {Path} -> {Status} in {Ms} ms",
            ctx.Request.Method, ctx.Request.Path, ctx.Response.StatusCode, sw.ElapsedMilliseconds);
    }
});

app.UseCors();
app.UseRateLimiter();

// Liveness: never touches the database. Readiness (database check) is /api/health/ready.
app.MapReadinessCheck();
app.MapGet("/api/health", (IClock clock) => Results.Ok(new
{
    status = "ok",
    service = "stylestore-api",
    time = clock.UtcNow,
}));

app.MapCatalog();

app.Run();

// Needed so integration tests can reference the entry point.
public partial class Program;
