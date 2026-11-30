using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Identity.Customers;

/// <summary>An address as the API returns it. <see cref="Phone"/> is the ten-digit mobile number.</summary>
public sealed record AddressView(
    Guid Id, string Name, string Phone, string Line1, string? Line2, string? Landmark, string City, string StateCode, string State, string Pincode,
    bool IsDefault);

/// <summary>POST and PUT /account/addresses. <see cref="IsDefault"/> true makes it the default; the first address always is.</summary>
public sealed record AddressInput(
    string? Name, string? Phone, string? Line1, string? Line2, string? Landmark, string? City, string? StateCode, string? Pincode, bool? IsDefault);

public enum AddressOutcome
{
    Ok,
    Created,
    NotFound,
    Invalid,
    Full,
}

public sealed record AddressResult(AddressOutcome Outcome, AddressView? Value = null, IDictionary<string, string[]>? Errors = null);

/// <summary>
/// Saved delivery addresses (LLD: GET/POST/PUT/DELETE /account/addresses). Validates the 6-digit pincode and 10-digit mobile
/// number (Build Plan M5); keeps exactly one default while any address exists.
/// </summary>
public sealed partial class Addresses(CommerceDbContext db, IClock clock)
{
    public const int MaxAddresses = 20;

    public async Task<IReadOnlyList<AddressView>> ListAsync(Guid customerId, CancellationToken cancellationToken = default) =>
        (await db.Set<Address>().AsNoTracking().Where(a => a.CustomerId == customerId)
            .OrderByDescending(a => a.IsDefault).ThenBy(a => a.CreatedAt).ThenBy(a => a.Id).ToListAsync(cancellationToken))
        .Select(View).ToList();

    /// <summary>One of the customer's addresses, or null (also used by checkout).</summary>
    public async Task<AddressView?> FindAsync(Guid customerId, Guid id, CancellationToken cancellationToken = default) =>
        await db.Set<Address>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.CustomerId == customerId, cancellationToken) is { } a ? View(a) : null;

    public async Task<AddressResult> CreateAsync(Guid customerId, AddressInput? input, CancellationToken cancellationToken = default)
    {
        if (Validate(input, out var clean) is { } errors)
        {
            return new AddressResult(AddressOutcome.Invalid, Errors: errors);
        }

        var count = await db.Set<Address>().CountAsync(a => a.CustomerId == customerId, cancellationToken);
        if (count >= MaxAddresses)
        {
            return new AddressResult(AddressOutcome.Full);
        }

        var address = clean!;
        address.Id = Guid.NewGuid();
        address.CustomerId = customerId;
        address.CreatedAt = clock.UtcNow.AddTicks(-(clock.UtcNow.Ticks % 10));
        var makeDefault = count == 0 || input!.IsDefault == true;

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        if (makeDefault)
        {
            await ClearDefaultAsync(customerId, cancellationToken);
        }

        address.IsDefault = makeDefault;
        db.Add(address);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new AddressResult(AddressOutcome.Created, View(address));
    }

    public async Task<AddressResult> UpdateAsync(Guid customerId, Guid id, AddressInput? input, CancellationToken cancellationToken = default)
    {
        var address = await db.Set<Address>().FirstOrDefaultAsync(a => a.Id == id && a.CustomerId == customerId, cancellationToken);
        if (address is null)
        {
            return new AddressResult(AddressOutcome.NotFound);
        }

        if (Validate(input, out var clean) is { } errors)
        {
            return new AddressResult(AddressOutcome.Invalid, Errors: errors);
        }

        (address.Name, address.Phone, address.Line1, address.Line2, address.Landmark, address.City, address.StateCode, address.Pincode) =
            (clean!.Name, clean.Phone, clean.Line1, clean.Line2, clean.Landmark, clean.City, clean.StateCode, clean.Pincode);

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        // Unticking the default is ignored: some address must stay the default, so the shopper picks another one instead.
        if (input!.IsDefault == true && !address.IsDefault)
        {
            await ClearDefaultAsync(customerId, cancellationToken);
            address.IsDefault = true;
        }

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new AddressResult(AddressOutcome.Ok, View(address));
    }

    /// <summary>Deletes the address; when it was the default, the oldest remaining address becomes the default.</summary>
    public async Task<bool> DeleteAsync(Guid customerId, Guid id, CancellationToken cancellationToken = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var address = await db.Set<Address>().FirstOrDefaultAsync(a => a.Id == id && a.CustomerId == customerId, cancellationToken);
        if (address is null)
        {
            return false;
        }

        db.Remove(address);
        await db.SaveChangesAsync(cancellationToken);
        if (address.IsDefault)
        {
            var next = await db.Set<Address>().Where(a => a.CustomerId == customerId).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).FirstOrDefaultAsync(cancellationToken);
            if (next is not null)
            {
                next.IsDefault = true;
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        await tx.CommitAsync(cancellationToken);
        return true;
    }

    private Task<int> ClearDefaultAsync(Guid customerId, CancellationToken cancellationToken) =>
        db.Set<Address>().Where(a => a.CustomerId == customerId && a.IsDefault).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDefault, false), cancellationToken);

    private static AddressView View(Address a) => new(
        a.Id, a.Name, a.Phone.StartsWith("+91", StringComparison.Ordinal) ? a.Phone[3..] : a.Phone, a.Line1, a.Line2, a.Landmark, a.City, a.StateCode,
        IndianStates.Name(a.StateCode) ?? a.StateCode, a.Pincode, a.IsDefault);

    private static Dictionary<string, string[]>? Validate(AddressInput? input, out Address? clean)
    {
        clean = null;
        var errors = new Dictionary<string, string[]>();
        string? Text(string field, string? value, int min, int max, string message, bool required = true)
        {
            var trimmed = string.IsNullOrWhiteSpace(value) ? null : Spaces().Replace(value.Trim(), " ");
            if ((trimmed is null && required) || (trimmed is not null && (trimmed.Length < min || trimmed.Length > max)))
            {
                errors[field] = [message];
            }

            return trimmed;
        }

        var name = Text("name", input?.Name, 2, 60, "Enter the receiver's name (2 to 60 characters).");
        var line1 = Text("line1", input?.Line1, 3, 120, "Enter the house number and street (3 to 120 characters).");
        var line2 = Text("line2", input?.Line2, 1, 120, "Keep this under 120 characters.", required: false);
        var landmark = Text("landmark", input?.Landmark, 1, 120, "Keep this under 120 characters.", required: false);
        var city = Text("city", input?.City, 2, 60, "Enter the town or city.");
        var pincode = input?.Pincode?.Trim();
        if (pincode is null || !PincodePattern().IsMatch(pincode))
        {
            errors["pincode"] = ["Enter a 6-digit pincode."];
        }

        var state = input?.StateCode?.Trim().ToUpperInvariant();
        if (IndianStates.Name(state) is null)
        {
            errors["stateCode"] = ["Choose a state."];
        }

        if (!PhoneNumber.TryNormalise(input?.Phone, out var phone))
        {
            errors["phone"] = ["Enter a 10-digit mobile number."];
        }

        if (errors.Count > 0)
        {
            return errors;
        }

        clean = new Address { Name = name!, Phone = phone, Line1 = line1!, Line2 = line2, Landmark = landmark, City = city!, StateCode = state!, Pincode = pincode! };
        return null;
    }

    [GeneratedRegex("^[1-9][0-9]{5}$")]
    private static partial Regex PincodePattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
