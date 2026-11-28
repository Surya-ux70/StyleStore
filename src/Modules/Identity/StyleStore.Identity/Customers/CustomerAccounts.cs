using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Identity.Customers;

/// <summary>What the signed-in shopper sees about themselves (GET /me).</summary>
public sealed record CustomerProfile(Guid Id, string Phone, string? Name, string? Email, JsonElement SavedSizes);

public sealed record ProfileUpdateResult(CustomerProfile? Profile, bool EmailInUse);

/// <summary>Customers: created on first sign-in, found by phone after that, and edited by their owner.</summary>
public sealed class CustomerAccounts(CommerceDbContext db, IClock clock)
{
    /// <summary>
    /// The customer for this phone, created if new, with last sign-in updated. Two sign-ins racing for a brand-new
    /// phone end up with one customer: the loser of the unique index re-reads the winner's row.
    /// </summary>
    public async Task<Customer> FindOrCreateAsync(string phone, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var customer = await db.Set<Customer>().FirstOrDefaultAsync(c => c.Phone == phone, cancellationToken);
        if (customer is null)
        {
            customer = new Customer { Id = Guid.CreateVersion7(), Phone = phone, CreatedAt = now, LastLoginAt = now };
            db.Add(customer);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return customer;
            }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex))
            {
                db.ChangeTracker.Clear();
                customer = await db.Set<Customer>().FirstAsync(c => c.Phone == phone, cancellationToken);
            }
        }

        customer.LastLoginAt = now;
        await db.SaveChangesAsync(cancellationToken);
        return customer;
    }

    public async Task<CustomerProfile?> GetProfileAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var customer = await db.Set<Customer>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        return customer is null ? null : ToProfile(customer);
    }

    public async Task<ProfileUpdateResult> UpdateProfileAsync(Guid id, ProfileChanges changes, CancellationToken cancellationToken = default)
    {
        var customer = await db.Set<Customer>().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (customer is null)
        {
            return new ProfileUpdateResult(null, false);
        }

        if (changes.NameSet)
        {
            customer.Name = changes.Name;
        }

        if (changes.EmailSet)
        {
            customer.Email = changes.Email;
        }

        if (changes.SizesSet)
        {
            customer.SavedSizesJson = JsonSerializer.Serialize(changes.SavedSizes);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            db.ChangeTracker.Clear();
            return new ProfileUpdateResult(null, true);
        }

        return new ProfileUpdateResult(ToProfile(customer), false);
    }

    public static CustomerProfile ToProfile(Customer customer)
    {
        using var sizes = JsonDocument.Parse(string.IsNullOrWhiteSpace(customer.SavedSizesJson) ? "{}" : customer.SavedSizesJson);
        return new CustomerProfile(customer.Id, customer.Phone, customer.Name, customer.Email, sizes.RootElement.Clone());
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
