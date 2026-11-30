using Microsoft.EntityFrameworkCore;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Identity.Customers;

/// <summary><see cref="ICustomerDirectory"/>: a customer's saved address and contact details for checkout.</summary>
public sealed class CustomerDirectory(CommerceDbContext db) : ICustomerDirectory
{
    public async Task<DeliveryAddress?> FindAddressAsync(Guid customerId, Guid addressId, CancellationToken cancellationToken = default) =>
        await db.Set<Address>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == addressId && a.CustomerId == customerId, cancellationToken) is { } a
            ? new DeliveryAddress(a.Name, a.Phone, a.Line1, a.Line2, a.Landmark, a.City, a.StateCode, IndianStates.Name(a.StateCode) ?? a.StateCode, a.Pincode)
            : null;

    public async Task<CustomerContact?> GetContactAsync(Guid customerId, CancellationToken cancellationToken = default) =>
        await db.Set<Customer>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, cancellationToken) is { } c
            ? new CustomerContact(c.Phone, c.Name, c.Email)
            : null;
}
