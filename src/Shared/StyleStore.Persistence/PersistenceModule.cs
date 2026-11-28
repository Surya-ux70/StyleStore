using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace StyleStore.Persistence;

public static class PersistenceModule
{
    public const string ConnectionStringName = "Default";
    public const string MigrationsAssemblyName = "StyleStore.Migrations";
    private const string ReadyTag = "ready";

    /// <summary>
    /// Registers one <see cref="NpgsqlDataSource"/> (shared by EF Core and Dapper) and
    /// <see cref="CommerceDbContext"/>. The connection string is read when first needed, so it
    /// reflects the final configuration (environment, .env, test overrides).
    /// </summary>
    public static IServiceCollection AddPersistence(this IServiceCollection services)
    {
        services.AddSingleton(sp =>
        {
            var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    $"ConnectionStrings:{ConnectionStringName} is not set. Set ConnectionStrings__{ConnectionStringName} " +
                    "in .env (see .env.example) or the environment.");
            }

            return new NpgsqlDataSourceBuilder(connectionString).Build();
        });

        services.AddSingleton<IModelContribution, ExtensionsContribution>();

        // Migrations live in StyleStore.Migrations (the composition root that references every module).
        services.AddDbContext<CommerceDbContext>((sp, options) => options
            .UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>(), o => o.MigrationsAssembly(MigrationsAssemblyName))
            .UseSnakeCaseNamingConvention()
            .UseModuleAwareModelCache());

        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("database", tags: [ReadyTag]);

        return services;
    }

    /// <summary>
    /// GET /api/health/ready: 200 when the database answers, 503 otherwise.
    /// /api/health stays a pure liveness check that never touches the database.
    /// </summary>
    public static IEndpointRouteBuilder MapReadinessCheck(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/api/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(ReadyTag),
            ResultStatusCodes =
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = StatusCodes.Status200OK,
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable,
            },
            ResponseWriter = async (context, report) =>
            {
                var healthy = report.Status != HealthStatus.Unhealthy;
                context.Response.ContentType = "application/json";
                context.Response.Headers.CacheControl = "no-store";
                await JsonSerializer.SerializeAsync(context.Response.Body, new
                {
                    status = healthy ? "ok" : "unavailable",
                    database = report.Entries.TryGetValue("database", out var db) && db.Status != HealthStatus.Unhealthy
                        ? "ok"
                        : "down",
                }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            },
        });
        return app;
    }
}
