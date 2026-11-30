using System.Globalization;
using Microsoft.EntityFrameworkCore;
using StyleStore.Persistence;

namespace StyleStore.Orders;

/// <summary>Order numbers from the orders.order_number_seq sequence, as "SS-" plus at least six digits (LLD section 9).</summary>
public sealed class OrderNumbers(CommerceDbContext db)
{
    public async Task<string> NextAsync(CancellationToken cancellationToken = default)
    {
        var value = await db.Database.SqlQueryRaw<long>("SELECT nextval('orders.order_number_seq') AS \"Value\"").SingleAsync(cancellationToken);
        return Format(value);
    }

    public static string Format(long value) => "SS-" + value.ToString("000000", CultureInfo.InvariantCulture);
}
