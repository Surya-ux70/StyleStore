using System.Diagnostics;
using StyleStore.Api.Admin;
using StyleStore.Api.Seeding;
using StyleStore.Cart;
using StyleStore.Catalog;
using StyleStore.Content;
using StyleStore.Identity;
using StyleStore.Inventory;
using StyleStore.Orders;
using StyleStore.Payments;
using StyleStore.Persistence;
using StyleStore.Platform;
using StyleStore.Pricing;
using StyleStore.SharedKernel;
using StyleStore.Shipping;
using StyleStore.Storage;
using StyleStore.Web;

// Local development only: load the repo's .env so `dotnet run` matches Docker Compose.
// Real environment variables win, and nothing is loaded in Staging or Production.
if (Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") is null or "Development")
{
    DotEnv.LoadNearest(Directory.GetCurrentDirectory());
}

// `-- create-admin ...` creates an admin and exits without starting the web host.
if (await CreateAdminCommand.TryRunAsync(args) is { } adminExitCode)
{
    Environment.ExitCode = adminExitCode;
    return;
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
builder.Services.AddApiProblems();
builder.Services.AddPublicRateLimiting();
builder.Services.AddPublicCaching();
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.WithOrigins(webOrigin).AllowCredentials().AllowAnyHeader().AllowAnyMethod()));

// Order matters for the EF model: Inventory points at a Catalog entity, so AddCatalog comes first.
builder.Services.AddPersistence();
builder.Services.AddCatalog();
builder.Services.AddInventory();
builder.Services.AddPlatform();
builder.Services.AddIdentity();
builder.Services.AddContent();
builder.Services.AddShipping();
builder.Services.AddPricing();
builder.Services.AddCart();
builder.Services.AddOrders();
builder.Services.AddPayments();
builder.Services.AddIdentityAuth();
builder.Services.AddObjectStorage();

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
app.UsePublicCaching();
app.UseIdentityAuth();

// Liveness: never touches the database. Readiness (database check) is /api/health/ready.
app.MapReadinessCheck();
app.MapGet("/api/health", (IClock clock) => Results.Ok(new
{
    status = "ok",
    service = "stylestore-api",
    time = clock.UtcNow,
}));

app.MapCatalog();
app.MapInventory();
app.MapIdentity();
app.MapPlatform();
app.MapContent();
app.MapShipping();
app.MapPricing();
app.MapCart();
app.MapOrders();
app.MapPayments();
app.MapDevStorage();

app.Run();

// Needed so integration tests can reference the entry point.
public partial class Program;
