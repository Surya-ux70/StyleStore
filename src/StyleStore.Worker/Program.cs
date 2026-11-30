using StyleStore.SharedKernel;
using StyleStore.Worker;

// The worker follows the same environment variable as the API (ASPNETCORE_ENVIRONMENT, which Docker Compose and .env set);
// the generic host would otherwise read only DOTNET_ENVIRONMENT and quietly run as Production.
static string? EnvironmentName() =>
    Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");

// Local development only: load the repo's .env so `dotnet run` matches Docker Compose.
if (EnvironmentName() is null or "Development")
{
    DotEnv.LoadNearest(Directory.GetCurrentDirectory());
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, EnvironmentName = EnvironmentName() });

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);
// The outbox is polled every second; logging each SQL command would bury everything else.
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);

builder.Services.AddWorkerServices();

builder.Build().Run();
