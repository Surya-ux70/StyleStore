using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StyleStore.Persistence;
using StyleStore.SharedKernel;
using StyleStore.Shipping.Domain;

namespace StyleStore.Shipping.Serviceability;

/// <summary>
/// Response of GET /shipping/serviceability (LLD: {serviceable, cod, etaFrom, etaTo, city, state}) plus the pincode and the
/// state's two-letter code, which address forms use for auto-fill. Delivery dates are calendar days counted from today in
/// India (IST); they and <see cref="Cod"/> are null or false when the pincode is not serviceable.
/// </summary>
public sealed record ServiceabilityResult(
    string Pincode, bool Serviceable, bool Cod, DateOnly? EtaFrom, DateOnly? EtaTo, string? City, string? State, string? StateCode);

public enum ServiceabilityOutcome
{
    Ok,
    Invalid,
    Unavailable,
}

/// <summary>
/// The pincode check on the product page and at checkout (LLD section 13): answers from shipping.pincodes and asks the
/// provider again when the row is missing or older than <see cref="MaxAge"/>. If the provider is down, a stale row still
/// answers; with no row at all the caller gets <see cref="ServiceabilityOutcome.Unavailable"/>.
/// </summary>
public sealed class ServiceabilityService(CommerceDbContext db, IServiceabilityProvider provider, IClock clock, ILogger<ServiceabilityService> logger)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    /// <summary>India has one time zone and no daylight saving: IST is UTC+05:30 all year.</summary>
    public static readonly TimeSpan Ist = TimeSpan.FromMinutes(330);

    public static bool IsValid(string? pincode) =>
        pincode is { Length: 6 } && pincode.All(char.IsAsciiDigit) && pincode[0] != '0';

    public async Task<(ServiceabilityOutcome Outcome, ServiceabilityResult? Result)> CheckAsync(string? input, CancellationToken cancellationToken = default)
    {
        var pincode = input?.Trim();
        if (!IsValid(pincode))
        {
            return (ServiceabilityOutcome.Invalid, null);
        }

        var now = clock.UtcNow;
        var row = await db.Set<Pincode>().AsNoTracking().FirstOrDefaultAsync(p => p.Code == pincode, cancellationToken);
        if (row is null || now - row.RefreshedAt > MaxAge)
        {
            try
            {
                var answer = await provider.CheckAsync(pincode!, cancellationToken);
                row = ToRow(pincode!, answer, now);
                await SaveAsync(row, cancellationToken);
            }
            catch (Exception ex) when (ex is ShippingProviderUnavailableException or HttpRequestException or TimeoutException
                                           || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                logger.LogWarning(ex, "Serviceability lookup failed for a pincode; {Fallback}", row is null ? "no saved answer" : "using the saved answer");
                if (row is null)
                {
                    return (ServiceabilityOutcome.Unavailable, null);
                }
            }
        }

        return (ServiceabilityOutcome.Ok, ToResult(row, now));
    }

    internal static Pincode ToRow(string pincode, ProviderAnswer? answer, DateTimeOffset now) => new()
    {
        Code = pincode,
        City = answer?.City,
        StateCode = answer?.StateCode,
        Serviceable = answer?.Serviceable ?? false,
        Cod = answer is { Serviceable: true, Cod: true },
        EtaDaysMin = answer is { Serviceable: true } ? answer.EtaDaysMin : null,
        EtaDaysMax = answer is { Serviceable: true } ? answer.EtaDaysMax ?? answer.EtaDaysMin : null,
        RefreshedAt = now,
    };

    internal static ServiceabilityResult ToResult(Pincode row, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.ToOffset(Ist).DateTime);
        var deliverable = row is { Serviceable: true, EtaDaysMin: not null };
        return new ServiceabilityResult(
            row.Code,
            row.Serviceable,
            row.Serviceable && row.Cod,
            deliverable ? today.AddDays(row.EtaDaysMin!.Value) : null,
            deliverable ? today.AddDays(row.EtaDaysMax ?? row.EtaDaysMin!.Value) : null,
            row.City,
            IndianStates.Name(row.StateCode),
            row.StateCode);
    }

    /// <summary>Insert or refresh in one statement, so two shoppers checking a new pincode at once do not collide. RTO rate is kept.</summary>
    private Task<int> SaveAsync(Pincode row, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO shipping.pincodes (pincode, city, state_code, serviceable, cod, eta_days_min, eta_days_max, refreshed_at)
            VALUES ({row.Code}, {row.City}, {row.StateCode}, {row.Serviceable}, {row.Cod}, {row.EtaDaysMin}, {row.EtaDaysMax}, {row.RefreshedAt})
            ON CONFLICT (pincode) DO UPDATE SET city = excluded.city, state_code = excluded.state_code, serviceable = excluded.serviceable,
                cod = excluded.cod, eta_days_min = excluded.eta_days_min, eta_days_max = excluded.eta_days_max, refreshed_at = excluded.refreshed_at
            """,
            cancellationToken);
}
