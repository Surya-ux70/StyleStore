using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Persistence;
using StyleStore.Pricing.Domain;
using StyleStore.SharedKernel;

namespace StyleStore.Pricing.Admin;

/// <summary>A coupon as the admin list shows it. <see cref="Status"/>: active, paused, scheduled, expired or used_up.</summary>
public sealed record AdminCoupon(
    string Code, string Kind, int Value, int? Buy, int? Get, string Description, long? MinCartMinor, long? MaxDiscountMinor,
    DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, int? UsageLimit, int? PerCustomerLimit, int UsedCount, bool IsActive, string Status,
    DateTimeOffset CreatedAt);

/// <summary>POST /admin/coupons. Value is percent for percent and buy-x-get-y codes, paise for flat codes, ignored for free delivery.</summary>
public sealed record CouponInput(
    string? Code, string? Kind, int? Value, int? Buy, int? Get, long? MinCartMinor, long? MaxDiscountMinor, DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt, int? UsageLimit, int? PerCustomerLimit);

public sealed record CouponStatusInput(bool? IsActive);

public sealed record CouponUse(Guid OrderId, string? OrderNumber, Guid CustomerId, long DiscountMinor, DateTimeOffset RedeemedAt);

/// <summary>GET /admin/coupons/{code}/usage: totals and the latest 200 orders that used the code.</summary>
public sealed record CouponUsage(string Code, int UsedCount, long DiscountTotalMinor, IReadOnlyList<CouponUse> Orders);

public enum CouponAdminOutcome
{
    Ok,
    Created,
    NotFound,
    Invalid,
}

public sealed record CouponAdminResult<T>(CouponAdminOutcome Outcome, T? Value = default, IDictionary<string, string[]>? Errors = null);

/// <summary>The admin coupons page (Build Plan M5: list, create, pause, usage report). Every write is audited.</summary>
public sealed class CouponAdmin(CommerceDbContext db, IAuditLog audit, IPricingEngine pricing, NpgsqlDataSource dataSource, IClock clock)
{
    public async Task<IReadOnlyList<AdminCoupon>> ListAsync(CancellationToken cancellationToken = default)
    {
        var coupons = await db.Set<Coupon>().AsNoTracking().OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Code).ToListAsync(cancellationToken);
        return coupons.Select(View).ToList();
    }

    public async Task<CouponAdminResult<AdminCoupon>> CreateAsync(Guid actorId, CouponInput? input, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        void Error(string field, string message) => errors[field] = [message];

        var code = pricing.NormaliseCode(input?.Code);
        if (code is null)
        {
            Error("code", "Use 3 to 30 letters, numbers or dashes, starting with a letter or number.");
        }
        else if (await db.Set<Coupon>().AnyAsync(c => c.Code == code, cancellationToken))
        {
            Error("code", "A coupon with this code already exists.");
        }

        var kind = input?.Kind;
        var value = input?.Value ?? 0;
        if (kind is null || !CouponKinds.All.Contains(kind))
        {
            Error("kind", "Choose percent, flat, free_shipping or bxgy.");
        }
        else if (kind == CouponKinds.Percent && value is < 1 or > 90)
        {
            Error("value", "Enter a percentage from 1 to 90.");
        }
        else if (kind == CouponKinds.Flat && value < 100)
        {
            Error("value", "Enter an amount of at least ₹1.");
        }
        else if (kind == CouponKinds.BuyXGetY)
        {
            if (value is < 1 or > 100)
            {
                Error("value", "Enter the discount on the free items, 1 to 100 percent (100 = free).");
            }

            if (input!.Buy is not (>= 1 and <= 10) || input.Get is not (>= 1 and <= 10))
            {
                Error("buy", "Enter how many to buy and how many to get, 1 to 10 each.");
            }
        }

        if (input?.MinCartMinor is < 0 or > 100_000_000)
        {
            Error("minCartMinor", "Enter a minimum from ₹0 to ₹10,00,000.");
        }

        if (input?.MaxDiscountMinor is { } cap && (cap < 100 || kind != CouponKinds.Percent))
        {
            Error("maxDiscountMinor", "A maximum discount applies to percent codes only, and must be at least ₹1.");
        }

        if (input?.StartsAt is { } starts && input.EndsAt is { } ends && ends <= starts)
        {
            Error("endsAt", "The end must be after the start.");
        }

        if (input?.UsageLimit is < 1 || input?.PerCustomerLimit is < 1)
        {
            Error("usageLimit", "Limits must be at least 1, or left empty for no limit.");
        }

        if (errors.Count > 0)
        {
            return new CouponAdminResult<AdminCoupon>(CouponAdminOutcome.Invalid, Errors: errors);
        }

        var coupon = new Coupon
        {
            Code = code!,
            Kind = kind!,
            Value = kind == CouponKinds.FreeShipping ? 0 : value,
            MinCartMinor = input!.MinCartMinor is > 0 ? input.MinCartMinor : null,
            MaxDiscountMinor = input.MaxDiscountMinor,
            StartsAt = input.StartsAt,
            EndsAt = input.EndsAt,
            UsageLimit = input.UsageLimit,
            PerCustomerLimit = input.PerCustomerLimit,
            RulesJson = kind == CouponKinds.BuyXGetY ? $$"""{"buy": {{input.Buy}}, "get": {{input.Get}}}""" : null,
            IsActive = true,
            CreatedAt = Microseconds(clock.UtcNow),
        };
        db.Add(coupon);
        var view = View(coupon);
        audit.Record(Actor(actorId), "coupon.created", "coupon", coupon.Code, null, view);
        await db.SaveChangesAsync(cancellationToken);
        return new CouponAdminResult<AdminCoupon>(CouponAdminOutcome.Created, view);
    }

    /// <summary>Pauses or resumes a code. A paused code is refused in bags and at checkout.</summary>
    public async Task<CouponAdminResult<AdminCoupon>> SetActiveAsync(Guid actorId, string code, CouponStatusInput? input, CancellationToken cancellationToken = default)
    {
        if (input?.IsActive is not { } active)
        {
            return new CouponAdminResult<AdminCoupon>(CouponAdminOutcome.Invalid, Errors: new Dictionary<string, string[]> { ["isActive"] = ["Send isActive true or false."] });
        }

        var coupon = await db.Set<Coupon>().FirstOrDefaultAsync(c => c.Code == code.ToUpperInvariant(), cancellationToken);
        if (coupon is null)
        {
            return new CouponAdminResult<AdminCoupon>(CouponAdminOutcome.NotFound);
        }

        var before = new { coupon.IsActive };
        coupon.IsActive = active;
        audit.Record(Actor(actorId), active ? "coupon.resumed" : "coupon.paused", "coupon", coupon.Code, before, new { coupon.IsActive });
        await db.SaveChangesAsync(cancellationToken);
        return new CouponAdminResult<AdminCoupon>(CouponAdminOutcome.Ok, View(coupon));
    }

    public async Task<CouponUsage?> UsageAsync(string code, CancellationToken cancellationToken = default)
    {
        code = code.ToUpperInvariant();
        var coupon = await db.Set<Coupon>().AsNoTracking().FirstOrDefaultAsync(c => c.Code == code, cancellationToken);
        if (coupon is null)
        {
            return null;
        }

        var total = await db.Set<CouponRedemption>().Where(r => r.Code == code).SumAsync(r => (long?)r.DiscountMinor, cancellationToken) ?? 0;
        var uses = await db.Set<CouponRedemption>().AsNoTracking().Where(r => r.Code == code)
            .OrderByDescending(r => r.RedeemedAt).ThenByDescending(r => r.Id).Take(200).ToListAsync(cancellationToken);
        var numbers = await OrderNumbersAsync(uses.Select(u => u.OrderId).ToArray(), cancellationToken);
        return new CouponUsage(code, coupon.UsedCount, total, uses.Select(u => new CouponUse(
            u.OrderId, numbers.GetValueOrDefault(u.OrderId), u.CustomerId, u.DiscountMinor, u.RedeemedAt)).ToList());
    }

    internal static string Actor(Guid actorId) => $"admin:{actorId}";

    private AdminCoupon View(Coupon c)
    {
        var terms = CouponTerms.From(c);
        var now = clock.UtcNow;
        var status = !c.IsActive ? "paused"
            : c.EndsAt is { } ends && now >= ends ? "expired"
            : c.UsageLimit is { } limit && c.UsedCount >= limit ? "used_up"
            : c.StartsAt is { } starts && now < starts ? "scheduled"
            : "active";
        return new AdminCoupon(
            c.Code, c.Kind, c.Value, c.Kind == CouponKinds.BuyXGetY ? terms.Buy : null, c.Kind == CouponKinds.BuyXGetY ? terms.Get : null,
            terms.Describe(), c.MinCartMinor, c.MaxDiscountMinor, c.StartsAt, c.EndsAt, c.UsageLimit, c.PerCustomerLimit, c.UsedCount, c.IsActive,
            status, c.CreatedAt);
    }

    /// <summary>Order numbers for the usage report, read from orders.orders when that table exists (it arrives later in M5).</summary>
    private async Task<Dictionary<Guid, string>> OrderNumbersAsync(Guid[] orderIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, string>();
        if (orderIds.Length == 0)
        {
            return result;
        }

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var exists = new NpgsqlCommand("SELECT to_regclass('orders.orders') IS NOT NULL", conn);
        if (await exists.ExecuteScalarAsync(cancellationToken) is not true)
        {
            return result;
        }

        await using var cmd = new NpgsqlCommand("SELECT id, number FROM orders.orders WHERE id = ANY(@ids)", conn);
        cmd.Parameters.AddWithValue("ids", orderIds);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetGuid(0)] = reader.GetString(1);
        }

        return result;
    }

    private static DateTimeOffset Microseconds(DateTimeOffset value) => value.AddTicks(-(value.Ticks % 10));
}
