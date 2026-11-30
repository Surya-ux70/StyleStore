using StyleStore.Cart;
using StyleStore.Catalog;
using StyleStore.Content;
using StyleStore.Identity;
using StyleStore.Imaging;
using StyleStore.Inventory;
using StyleStore.Notifications;
using StyleStore.Orders;
using StyleStore.Payments;
using StyleStore.Persistence;
using StyleStore.Platform;
using StyleStore.Pricing;
using StyleStore.SharedKernel;
using StyleStore.Shipping;
using StyleStore.Storage;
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

builder.Services.AddSingleton<IClock, SystemClock>();

// Same registration order as the API (see Program.cs there): Catalog before Inventory.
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
builder.Services.AddOutboxDispatcher();
builder.Services.AddJobRunner();
builder.Services.AddNotifications();
builder.Services.AddObjectStorage();
builder.Services.AddImaging();

builder.Services.AddHostedService<HeartbeatService>();
builder.Services.AddHostedService<OutboxDispatcherService>();
builder.Services.AddHostedService<JobRunnerService>();

builder.Build().Run();
