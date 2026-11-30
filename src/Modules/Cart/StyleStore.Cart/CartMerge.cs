using Dapper;
using Npgsql;
using StyleStore.SharedKernel;

namespace StyleStore.Cart;

/// <summary>
/// After sign-in, the guest bag joins the customer's bag (LLD: "merges guest cart"). With no customer bag the guest bag is
/// simply claimed. Otherwise lines are added together (at most 10 of a variant) and the guest coupon is kept if the
/// customer's bag has none; the guest bag is then deleted. Stock is not checked here: the bag shows any line that can no
/// longer be bought and checkout re-checks everything.
/// </summary>
public sealed class CartMerge(NpgsqlDataSource dataSource, IClock clock) : ICustomerSignInHandler
{
    public async Task OnSignedInAsync(Guid customerId, string? guestCartToken, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(guestCartToken, out var guestId))
        {
            return;
        }

        var now = clock.UtcNow;
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken);

        // Lock the guest bag so two sign-ins with the same cookie cannot both merge it.
        var guest = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            "SELECT id FROM cart.carts WHERE id = @guestId AND customer_id IS NULL AND expires_at > @now FOR UPDATE",
            new { guestId, now }, tx, cancellationToken: cancellationToken));
        if (guest is null)
        {
            return;
        }

        var expires = now + CartRules.CustomerLifetime;
        var mine = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            "SELECT id FROM cart.carts WHERE customer_id = @customerId FOR UPDATE", new { customerId }, tx, cancellationToken: cancellationToken));
        if (mine is null)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE cart.carts SET customer_id = @customerId, updated_at = @now, expires_at = @expires WHERE id = @guestId",
                new { customerId, now, expires, guestId }, tx, cancellationToken: cancellationToken));
        }
        else
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO cart.cart_lines (id, cart_id, variant_id, quantity, added_at)
                SELECT gen_random_uuid(), @mine, g.variant_id, g.quantity, g.added_at FROM cart.cart_lines g WHERE g.cart_id = @guestId
                ON CONFLICT (cart_id, variant_id) DO UPDATE SET quantity = LEAST(@max, cart.cart_lines.quantity + EXCLUDED.quantity);

                UPDATE cart.carts m SET coupon_code = coalesce(m.coupon_code, g.coupon_code), updated_at = @now, expires_at = @expires
                  FROM cart.carts g WHERE m.id = @mine AND g.id = @guestId;

                DELETE FROM cart.carts WHERE id = @guestId;
                """, new { mine, guestId, now, expires, max = CartRules.MaxQuantity }, tx, cancellationToken: cancellationToken));
        }

        await tx.CommitAsync(cancellationToken);
    }
}
