using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace StyleStore.Persistence;

/// <summary>Opens a connection and runs SELECT 1, with a short timeout. Never leaks connection details.</summary>
internal sealed class DatabaseHealthCheck(NpgsqlDataSource dataSource) : IHealthCheck
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(Timeout);
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(cts.Token);
            await using var command = new NpgsqlCommand("SELECT 1", connection);
            await command.ExecuteScalarAsync(cts.Token);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Exception type only: messages can contain host names.
            return HealthCheckResult.Unhealthy("Database unreachable", data: new Dictionary<string, object>
            {
                ["error"] = ex.GetType().Name,
            });
        }
    }
}
