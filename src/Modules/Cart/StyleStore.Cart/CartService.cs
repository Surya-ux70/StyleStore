using Dapper;
using Npgsql;
using StyleStore.SharedKernel;

namespace StyleStore.Cart;

public static class CartRules
{
    /// <summary>Most units of one variant in a bag (also the database CHECK).</summary>
    public const int MaxQuantity = 10;

    /// <summary>Most different lines in one bag.</summary>
    public const int MaxLines = 30;

    public static readonly TimeSpan GuestLifetime = TimeSpan.FromDays(30);

    public static readonly TimeSpan CustomerLifetime = TimeSpan.FromDays(180);
}

/// <summary>Whose bag a request is about: a signed-in customer, or a guest with (maybe) a bag id from the cookie.</summary>
public sealed record CartOwner(Guid? CustomerId, Guid? GuestCartId);

public enum CartError
{
    None,

    /// <summary>Quantity outside 1–10, or the line would go over 10.</summary>
    InvalidQuantity,

    /// <summary>The variant does not exist or is not for sale.</summary>
    UnknownVariant,

    /// <summary>Not enough stock; the result says how many are available.</summary>
    OutOfStock,

    /// <summary>The bag already has <see cref="CartRules.MaxLines"/> lines.</summary>
    Full,

    /// <summary>No such line in this bag.</summary>
    LineNotFound,
}

/// <param name="Available">For <see cref="CartError.OutOfStock"/>: units that can still be bought.</param>
/// <param name="CreatedCartId">Set when a new guest bag was created, so the endpoint can set the cookie.</param>
public sealed record CartChange(CartError Error, int Available = 0, Guid? CreatedCartId = null, Guid? CartId = null);

/// <summary>
/// Bag changes (LLD section 6: GET /cart, POST /cart/items, PATCH and DELETE /cart/items/{lineId}). Every change checks the
/// variant is for sale and that stock covers the new quantity; prices are never taken from the browser.
/// </summary>
public sealed class CartService(NpgsqlDataSource dataSource, IClock clock)
{
    /// <summary>The bag's id, or null when the owner has none (a guest without a cookie, or one whose bag expired).</summary>
    public async Task<Guid?> FindAsync(CartOwner owner, CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        return await FindAsync(conn, owner, clock.UtcNow, cancellationToken);
    }

    internal static Task<Guid?> FindAsync(NpgsqlConnection conn, CartOwner owner, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (owner.CustomerId is { } customerId)
        {
            return conn.ExecuteScalarAsync<Guid?>(new CommandDefinition(
                "SELECT id FROM cart.carts WHERE customer_id = @customerId", new { customerId }, cancellationToken: cancellationToken));
        }

        if (owner.GuestCartId is { } cartId)
        {
            // A guest cookie only ever opens a guest bag: once a bag belongs to a customer, signing out hides it.
            return conn.ExecuteScalarAsync<Guid?>(new CommandDefinition(
                "SELECT id FROM cart.carts WHERE id = @cartId AND customer_id IS NULL AND expires_at > @now",
                new { cartId, now }, cancellationToken: cancellationToken));
        }

        return Task.FromResult<Guid?>(null);
    }

    public async Task<CartChange> AddAsync(CartOwner owner, Guid variantId, int quantity, CancellationToken cancellationToken = default)
    {
        if (quantity is < 1 or > CartRules.MaxQuantity)
        {
            return new CartChange(CartError.InvalidQuantity);
        }

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var available = await AvailableAsync(conn, variantId, cancellationToken);
        if (available is null)
        {
            return new CartChange(CartError.UnknownVariant);
        }

        var now = clock.UtcNow;
        var cartId = await FindAsync(conn, owner, now, cancellationToken);
        var existing = cartId is null ? 0 : await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT coalesce((SELECT quantity FROM cart.cart_lines WHERE cart_id = @cartId AND variant_id = @variantId), 0)",
            new { cartId, variantId }, cancellationToken: cancellationToken));

        var wanted = existing + quantity;
        if (wanted > CartRules.MaxQuantity)
        {
            return new CartChange(CartError.InvalidQuantity);
        }

        if (wanted > available)
        {
            return new CartChange(CartError.OutOfStock, Math.Max(available.Value - existing, 0));
        }

        if (existing == 0 && cartId is not null && await LineCountAsync(conn, cartId.Value, cancellationToken) >= CartRules.MaxLines)
        {
            return new CartChange(CartError.Full);
        }

        Guid? created = null;
        if (cartId is null)
        {
            cartId = await CreateAsync(conn, owner.CustomerId, now, cancellationToken);
            created = owner.CustomerId is null ? cartId : null;
        }

        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO cart.cart_lines (id, cart_id, variant_id, quantity, added_at) VALUES (@id, @cartId, @variantId, @wanted, @now)
            ON CONFLICT (cart_id, variant_id) DO UPDATE SET quantity = @wanted
            """, new { id = Guid.NewGuid(), cartId, variantId, wanted, now }, cancellationToken: cancellationToken));
        await TouchAsync(conn, cartId.Value, owner.CustomerId, now, cancellationToken);
        return new CartChange(CartError.None, CreatedCartId: created, CartId: cartId);
    }

    /// <summary>
    /// Changes a line's quantity and, when <paramref name="variantId"/> is given, its size (another variant of the same
    /// colour). Changing to a size already in the bag merges the two lines.
    /// </summary>
    public async Task<CartChange> UpdateAsync(CartOwner owner, Guid lineId, int? quantity, Guid? variantId, CancellationToken cancellationToken = default)
    {
        if (quantity is < 1 or > CartRules.MaxQuantity)
        {
            return new CartChange(CartError.InvalidQuantity);
        }

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var now = clock.UtcNow;
        var cartId = await FindAsync(conn, owner, now, cancellationToken);
        var line = cartId is null ? null : await conn.QuerySingleOrDefaultAsync<LineRow>(new CommandDefinition(
            """
            SELECT l.variant_id AS VariantId, l.quantity AS Quantity, v.colour_id AS ColourId
              FROM cart.cart_lines l JOIN catalog.variants v ON v.id = l.variant_id
             WHERE l.id = @lineId AND l.cart_id = @cartId
            """, new { lineId, cartId }, cancellationToken: cancellationToken));
        if (line is null)
        {
            return new CartChange(CartError.LineNotFound);
        }

        var target = variantId ?? line.VariantId;
        var wanted = quantity ?? line.Quantity;
        if (target == line.VariantId)
        {
            var available = await AvailableAsync(conn, target, cancellationToken) ?? 0;
            // Lowering the quantity is always allowed, even when stock has since fallen below it.
            if (wanted > line.Quantity && wanted > available)
            {
                return new CartChange(CartError.OutOfStock, available);
            }

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE cart.cart_lines SET quantity = @wanted WHERE id = @lineId", new { wanted, lineId }, cancellationToken: cancellationToken));
        }
        else
        {
            var sameColour = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM catalog.variants WHERE id = @target AND colour_id = @colourId)",
                new { target, colourId = line.ColourId }, cancellationToken: cancellationToken));
            var available = sameColour ? await AvailableAsync(conn, target, cancellationToken) : null;
            if (available is null)
            {
                return new CartChange(CartError.UnknownVariant);
            }

            var other = await conn.QuerySingleOrDefaultAsync<OtherLine>(new CommandDefinition(
                "SELECT id AS Id, quantity AS Quantity FROM cart.cart_lines WHERE cart_id = @cartId AND variant_id = @target",
                new { cartId, target }, cancellationToken: cancellationToken));
            var total = wanted + (other?.Quantity ?? 0);
            if (total > CartRules.MaxQuantity)
            {
                return new CartChange(CartError.InvalidQuantity);
            }

            if (total > available)
            {
                return new CartChange(CartError.OutOfStock, available.Value);
            }

            await using var tx = await conn.BeginTransactionAsync(cancellationToken);
            if (other is not null)
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE cart.cart_lines SET quantity = @total WHERE id = @id; DELETE FROM cart.cart_lines WHERE id = @lineId",
                    new { total, id = other.Id, lineId }, tx, cancellationToken: cancellationToken));
            }
            else
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE cart.cart_lines SET variant_id = @target, quantity = @wanted WHERE id = @lineId",
                    new { target, wanted, lineId }, tx, cancellationToken: cancellationToken));
            }

            await tx.CommitAsync(cancellationToken);
        }

        await TouchAsync(conn, cartId!.Value, owner.CustomerId, now, cancellationToken);
        return new CartChange(CartError.None, CartId: cartId);
    }

    public async Task<CartChange> RemoveAsync(CartOwner owner, Guid lineId, CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var now = clock.UtcNow;
        var cartId = await FindAsync(conn, owner, now, cancellationToken);
        var removed = cartId is null ? 0 : await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM cart.cart_lines WHERE id = @lineId AND cart_id = @cartId", new { lineId, cartId }, cancellationToken: cancellationToken));
        if (removed == 0)
        {
            return new CartChange(CartError.LineNotFound);
        }

        await TouchAsync(conn, cartId!.Value, owner.CustomerId, now, cancellationToken);
        return new CartChange(CartError.None, CartId: cartId);
    }

    /// <summary>Units that can be bought now, or null when the variant is not for sale.</summary>
    private static Task<int?> AvailableAsync(NpgsqlConnection conn, Guid variantId, CancellationToken cancellationToken) =>
        conn.ExecuteScalarAsync<int?>(new CommandDefinition(
            """
            SELECT coalesce(s.on_hand - s.reserved, 0)
              FROM catalog.variants v
              JOIN catalog.products p ON p.id = v.product_id AND p.status = 'active'
              LEFT JOIN inventory.stock s ON s.variant_id = v.id
             WHERE v.id = @variantId AND v.is_active
            """, new { variantId }, cancellationToken: cancellationToken));

    private static Task<int> LineCountAsync(NpgsqlConnection conn, Guid cartId, CancellationToken cancellationToken) =>
        conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT count(*) FROM cart.cart_lines WHERE cart_id = @cartId", new { cartId }, cancellationToken: cancellationToken));

    private static async Task<Guid> CreateAsync(NpgsqlConnection conn, Guid? customerId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var expires = now + (customerId is null ? CartRules.GuestLifetime : CartRules.CustomerLifetime);
        // Two first adds racing for one customer: the unique index keeps one bag and both use it.
        return await conn.ExecuteScalarAsync<Guid>(new CommandDefinition(
            """
            WITH ins AS (
              INSERT INTO cart.carts (id, customer_id, updated_at, expires_at) VALUES (@id, @customerId, @now, @expires)
              ON CONFLICT (customer_id) WHERE customer_id IS NOT NULL DO NOTHING
              RETURNING id)
            SELECT id FROM ins UNION ALL SELECT id FROM cart.carts WHERE customer_id = @customerId LIMIT 1
            """, new { id, customerId, now, expires }, cancellationToken: cancellationToken));
    }

    private static Task TouchAsync(NpgsqlConnection conn, Guid cartId, Guid? customerId, DateTimeOffset now, CancellationToken cancellationToken) =>
        conn.ExecuteAsync(new CommandDefinition(
            "UPDATE cart.carts SET updated_at = @now, expires_at = @expires WHERE id = @cartId",
            new { cartId, now, expires = now + (customerId is null ? CartRules.GuestLifetime : CartRules.CustomerLifetime) },
            cancellationToken: cancellationToken));

    private sealed class LineRow
    {
        public Guid VariantId { get; set; }

        public int Quantity { get; set; }

        public Guid ColourId { get; set; }
    }

    private sealed class OtherLine
    {
        public Guid Id { get; set; }

        public int Quantity { get; set; }
    }
}
