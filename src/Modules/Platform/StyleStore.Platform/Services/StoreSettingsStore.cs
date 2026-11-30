using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StyleStore.Persistence;
using StyleStore.Platform.Domain;
using StyleStore.SharedKernel;

namespace StyleStore.Platform.Services;

/// <summary><see cref="IStoreSettings"/> over platform.settings, with camelCase JSON values.</summary>
public sealed class StoreSettingsStore(CommerceDbContext db, IClock clock) : IStoreSettings
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<T> GetAsync<T>(string key, T fallback, CancellationToken cancellationToken = default) where T : class
    {
        var json = await db.Set<StoreSetting>().AsNoTracking().Where(s => s.Key == key).Select(s => s.ValueJson).FirstOrDefaultAsync(cancellationToken);
        return json is null ? fallback : JsonSerializer.Deserialize<T>(json, Json) ?? fallback;
    }

    public async Task SetAsync<T>(string key, T value, CancellationToken cancellationToken = default) where T : class
    {
        var json = JsonSerializer.Serialize(value, Json);
        var now = clock.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO platform.settings (key, value, updated_at) VALUES ({key}, {json}::jsonb, {now})
            ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = EXCLUDED.updated_at
            """, cancellationToken);
    }
}
