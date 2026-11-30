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

namespace StyleStore.Worker;

/// <summary>Everything the worker runs, in one place so a test can build it and catch a missing registration before a deploy does.</summary>
public static class WorkerServices
{
    public static IServiceCollection AddWorkerServices(this IServiceCollection services)
    {
        services.AddSingleton<IClock, SystemClock>();

        // Same registration order as the API (see Program.cs there): Catalog before Inventory.
        services.AddPersistence();
        services.AddCatalog();
        services.AddInventory();
        services.AddPlatform();
        services.AddIdentity();
        services.AddContent();
        services.AddShipping();
        services.AddPricing();
        services.AddCart();
        services.AddOrders();
        services.AddPayments();
        services.AddSmsSending();
        services.AddOutboxDispatcher();
        services.AddJobRunner();
        services.AddNotifications();
        services.AddObjectStorage();
        services.AddImaging();

        services.AddHostedService<HeartbeatService>();
        services.AddHostedService<OutboxDispatcherService>();
        services.AddHostedService<JobRunnerService>();
        return services;
    }
}
