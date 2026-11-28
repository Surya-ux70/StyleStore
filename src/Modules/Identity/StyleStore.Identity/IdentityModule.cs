using Microsoft.Extensions.DependencyInjection;
using StyleStore.Identity.Infrastructure;
using StyleStore.Persistence;

namespace StyleStore.Identity;

public static class IdentityModule
{
    /// <summary>Register after AddPlatform(): the model contributions are applied in registration order.</summary>
    public static IServiceCollection AddIdentity(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, IdentityModelContribution>();
        return services;
    }
}
