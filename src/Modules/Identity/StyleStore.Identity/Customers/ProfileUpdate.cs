using System.Net.Mail;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StyleStore.Identity.Customers;

/// <summary>What a PATCH /me asked to change. A field that was not in the request is left alone; an explicit null clears it.</summary>
public sealed record ProfileChanges(
    bool NameSet, string? Name,
    bool EmailSet, string? Email,
    bool SizesSet, IReadOnlyDictionary<string, string> SavedSizes);

/// <summary>
/// Strict validation of the profile PATCH body: only name, email and savedSizes exist (so a request that tries to change
/// the phone, or has a typo, is refused instead of silently ignored), and every value is checked.
/// </summary>
public static partial class ProfileUpdate
{
    public const int MaxNameLength = 100;
    public const int MaxEmailLength = 254;
    public const int MaxSizeEntries = 10;

    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,19}$")]
    private static partial Regex SizeKey();

    [GeneratedRegex(@"^[A-Za-z0-9 ./-]{1,10}$")]
    private static partial Regex SizeValue();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailShape();

    /// <summary>Returns the changes, or null with <paramref name="errors"/> filled in (field name to messages).</summary>
    public static ProfileChanges? Parse(JsonElement body, out Dictionary<string, string[]> errors)
    {
        errors = [];
        if (body.ValueKind != JsonValueKind.Object)
        {
            errors["body"] = ["Send a JSON object."];
            return null;
        }

        bool nameSet = false, emailSet = false, sizesSet = false;
        string? name = null, email = null;
        IReadOnlyDictionary<string, string> sizes = new Dictionary<string, string>();

        foreach (var property in body.EnumerateObject())
        {
            switch (property.Name.ToLowerInvariant())
            {
                case "name":
                    nameSet = true;
                    name = ParseName(property.Value, errors);
                    break;
                case "email":
                    emailSet = true;
                    email = ParseEmail(property.Value, errors);
                    break;
                case "savedsizes":
                    sizesSet = true;
                    sizes = ParseSizes(property.Value, errors);
                    break;
                default:
                    errors[property.Name] = ["This field does not exist or cannot be changed."];
                    break;
            }
        }

        return errors.Count > 0 ? null : new ProfileChanges(nameSet, name, emailSet, email, sizesSet, sizes);
    }

    private static string? ParseName(JsonElement value, Dictionary<string, string[]> errors)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            errors["name"] = ["name must be text or null."];
            return null;
        }

        var name = value.GetString()!.Trim();
        if (name.Length > MaxNameLength || name.Any(char.IsControl))
        {
            errors["name"] = [$"name must be at most {MaxNameLength} characters and contain no control characters."];
            return null;
        }

        return name.Length == 0 ? null : name;
    }

    private static string? ParseEmail(JsonElement value, Dictionary<string, string[]> errors)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            errors["email"] = ["email must be text or null."];
            return null;
        }

        var email = value.GetString()!.Trim().ToLowerInvariant();
        if (email.Length == 0)
        {
            return null;
        }

        var valid = email.Length <= MaxEmailLength
            && !email.Any(c => char.IsControl(c) || c > 127) // plain ASCII addresses only: they are what the database lower-cases reliably
            && EmailShape().IsMatch(email)
            && MailAddress.TryCreate(email, out var parsed) && parsed.Address == email;
        if (!valid)
        {
            errors["email"] = ["Enter a valid email address."];
            return null;
        }

        return email;
    }

    private static Dictionary<string, string> ParseSizes(JsonElement value, Dictionary<string, string[]> errors)
    {
        var sizes = new Dictionary<string, string>();
        if (value.ValueKind == JsonValueKind.Null)
        {
            return sizes;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            errors["savedSizes"] = ["savedSizes must be an object such as {\"shirt\":\"M\",\"jeans\":\"32\"}, or null."];
            return sizes;
        }

        foreach (var entry in value.EnumerateObject())
        {
            if (sizes.Count >= MaxSizeEntries)
            {
                errors["savedSizes"] = [$"At most {MaxSizeEntries} saved sizes."];
                return [];
            }

            if (!SizeKey().IsMatch(entry.Name))
            {
                errors["savedSizes"] = ["Size names are lower case letters, digits and underscores, up to 20 characters (for example \"shirt\")."];
                return [];
            }

            var size = entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString()!.Trim() : null;
            if (size is null || !SizeValue().IsMatch(size))
            {
                errors["savedSizes"] = ["Each size is 1 to 10 characters: letters, digits, space, dot, slash or dash (for example \"M\", \"32\", \"UK 9\")."];
                return [];
            }

            sizes[entry.Name] = size;
        }

        return sizes;
    }
}
