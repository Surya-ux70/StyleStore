using StyleStore.Catalog;
using StyleStore.Identity;
using StyleStore.Inventory;
using StyleStore.Persistence;
using StyleStore.Platform;
using StyleStore.SharedKernel;
using StyleStore.Worker;

// Local development only: load the repo's .env so `dotnet run` matches Docker Compose.
if (Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") is null or "Development")
{
    DotEnv.LoadNearest(Directory.GetCurrentDirectory());
}

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);

builder.Services.AddSingleton<IClock, SystemClock>();

// Same registration order as the API (see Program.cs there): Catalog before Inventory.
builder.Services.AddPersistence();
builder.Services.AddCatalog();
builder.Services.AddInventory();
builder.Services.AddPlatform();
builder.Services.AddIdentity();
builder.Services.AddOutboxDispatcher();

builder.Services.AddHostedService<HeartbeatService>();
builder.Services.AddHostedService<OutboxDispatcherService>();

builder.Build().Run();
