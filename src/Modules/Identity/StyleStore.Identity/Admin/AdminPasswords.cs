using Microsoft.AspNetCore.Identity;
using StyleStore.Identity.Domain;

namespace StyleStore.Identity.Admin;

/// <summary>
/// Admin passwords: at least 12 characters (M2 plan), at most 128, and not the email address. Hashed with ASP.NET Core
/// Identity's PasswordHasher (PBKDF2, salted, versioned so old hashes can be upgraded on sign-in).
/// </summary>
public static class AdminPasswords
{
    public const int MinLength = 12;
    public const int MaxLength = 128;

    private static readonly PasswordHasher<AdminUser> Hasher = new();

    /// <summary>A hash of a password nobody has, so checking an unknown email costs the same time as checking a real one.</summary>
    private static readonly string DummyHash = Hasher.HashPassword(new AdminUser { Email = "nobody" }, Guid.NewGuid().ToString());

    /// <summary>Null when acceptable, otherwise the reason in plain words.</summary>
    public static string? Problem(string? password, string email)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
        {
            return $"Use at least {MinLength} characters.";
        }

        if (password.Length > MaxLength)
        {
            return $"Use at most {MaxLength} characters.";
        }

        if (string.Equals(password.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return "The password cannot be your email address.";
        }

        if (password.Distinct().Count() < 4)
        {
            return "Use a mix of characters, not one or two repeated.";
        }

        return null;
    }

    public static string Hash(AdminUser admin, string password) => Hasher.HashPassword(admin, password);

    /// <summary>Checks a password. <paramref name="rehash"/> is set when the stored hash should be upgraded.</summary>
    public static bool Verify(AdminUser? admin, string? password, out bool rehash)
    {
        rehash = false;
        if (admin?.PasswordHash is null || string.IsNullOrEmpty(password))
        {
            // Spend the same effort as a real check, so response times do not reveal which emails exist.
            Hasher.VerifyHashedPassword(new AdminUser { Email = "nobody" }, DummyHash, password ?? "");
            return false;
        }

        var result = Hasher.VerifyHashedPassword(admin, admin.PasswordHash, password);
        rehash = result == PasswordVerificationResult.SuccessRehashNeeded;
        return result is PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded;
    }
}
