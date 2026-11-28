using Microsoft.Extensions.DependencyInjection;
using StyleStore.Inventory.Infrastructure;
using StyleStore.Persistence;

namespace StyleStore.Inventory;

public static class InventoryModule
{
    /// <summary>Register after AddCatalog(): the model contributions are applied in registration order.</summary>
    public static IServiceCollection AddInventory(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, InventoryModelContribution>();
        services.AddScoped<IStockWriter, StockWriter>();
        return services;
    }
}
