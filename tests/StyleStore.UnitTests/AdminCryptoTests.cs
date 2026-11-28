using System.Security.Cryptography;
using System.Text;
using StyleStore.Identity.Admin;
using StyleStore.Identity.Domain;

namespace StyleStore.UnitTests;

public class TotpTests
{
    // RFC 6238 appendix B, SHA-1, secret "12345678901234567890"; the RFC lists 8 digits, authenticators show the last 6.
    private static readonly byte[] RfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1111111111, "050471")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    [InlineData(20000000000, "353130")]
    public void Codes_match_the_RFC_6238_test_vectors(long unixSeconds, string expected)
    {
        Assert.Equal(expected, Totp.Code(RfcSecret, Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(unixSeconds))));
    }

    [Fact]
    public void The_current_step_and_one_either_side_are_accepted_for_clock_drift()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var step = Totp.StepAt(now);

        Assert.Equal(step, Totp.Match(RfcSecret, Totp.Code(RfcSecret, step), now, null));
        Assert.Equal(step - 1, Totp.Match(RfcSecret, Totp.Code(RfcSecret, step - 1), now, null));
        Assert.Equal(step + 1, Totp.Match(RfcSecret, Totp.Code(RfcSecret, step + 1), now, null));
        Assert.Null(Totp.Match(RfcSecret, Totp.Code(RfcSecret, step - 2), now, null));
        Assert.Null(Totp.Match(RfcSecret, Totp.Code(RfcSecret, step + 2), now, null));
    }

    [Fact]
    public void A_code_from_an_already_used_step_or_earlier_is_never_accepted_again()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var step = Totp.StepAt(now);
        var code = Totp.Code(RfcSecret, step);

        Assert.Null(Totp.Match(RfcSecret, code, now, lastUsedStep: step));
        Assert.Null(Totp.Match(RfcSecret, Totp.Code(RfcSecret, step - 1), now, lastUsedStep: step));
        Assert.Equal(step + 1, Totp.Match(RfcSecret, Totp.Code(RfcSecret, step + 1), now, lastUsedStep: step));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345a")]
    [InlineData("١٢٣٤٥٦")]
    public void Anything_that_is_not_six_ASCII_digits_never_matches(string? code)
    {
        Assert.Null(Totp.Match(RfcSecret, code, DateTimeOffset.UtcNow, null));
    }

    [Fact]
    public void The_setup_link_carries_the_secret_issuer_and_parameters()
    {
        var secret = Totp.NewSecret();

        var uri = Totp.Uri("owner@example.com", secret);

        Assert.StartsWith("otpauth://totp/StyleStore:owner%40example.com?", uri);
        Assert.Contains("secret=" + Base32.Encode(secret), uri);
        Assert.Contains("issuer=StyleStore", uri);
        Assert.Contains("digits=6", uri);
        Assert.Contains("period=30", uri);
        Assert.Equal(20, secret.Length);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("f", "MY")]
    [InlineData("fo", "MZXQ")]
    [InlineData("foo", "MZXW6")]
    [InlineData("foob", "MZXW6YQ")]
    [InlineData("fooba", "MZXW6YTB")]
    [InlineData("foobar", "MZXW6YTBOI")]
    public void Base32_matches_RFC_4648_and_round_trips(string plain, string encoded)
    {
        Assert.Equal(encoded, Base32.Encode(Encoding.ASCII.GetBytes(plain)));
        Assert.Equal(plain, Encoding.ASCII.GetString(Base32.Decode(encoded)));
        Assert.Equal(plain, Encoding.ASCII.GetString(Base32.Decode(encoded.ToLowerInvariant() + "==")));
    }

    [Fact]
    public void Base32_refuses_characters_outside_its_alphabet()
    {
        Assert.Throws<FormatException>(() => Base32.Decode("MZXW1"));
    }
}

public class SecretBoxTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

    [Fact]
    public void A_secret_round_trips_and_is_different_every_time_it_is_encrypted()
    {
        var box = new SecretBox(Key);
        var secret = Totp.NewSecret();

        var a = box.Encrypt(secret, "totp:1");
        var b = box.Encrypt(secret, "totp:1");

        Assert.NotEqual(a, b);
        Assert.Equal(secret, box.Decrypt(a, "totp:1"));
        Assert.DoesNotContain(Convert.ToHexString(secret), Convert.ToHexString(a));
    }

    [Fact]
    public void It_does_not_open_for_another_owner_a_changed_box_or_another_key()
    {
        var box = new SecretBox(Key);
        var sealedSecret = box.Encrypt([1, 2, 3, 4], "totp:alice");
        var tampered = (byte[])sealedSecret.Clone();
        tampered[^1] ^= 0xFF;

        Assert.ThrowsAny<CryptographicException>(() => box.Decrypt(sealedSecret, "totp:bob"));
        Assert.ThrowsAny<CryptographicException>(() => box.Decrypt(tampered, "totp:alice"));
        Assert.ThrowsAny<CryptographicException>(() => new SecretBox(RandomNumberGenerator.GetBytes(32)).Decrypt(sealedSecret, "totp:alice"));
        Assert.ThrowsAny<CryptographicException>(() => box.Decrypt([1, 2, 3], "totp:alice"));
    }
}

public class RecoveryCodeAndTokenTests
{
    [Fact]
    public void Ten_distinct_codes_in_the_easy_to_read_format()
    {
        var codes = RecoveryCodes.New();

        Assert.Equal(10, codes.Count);
        Assert.Equal(10, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches("^[abcdefghjkmnpqrstuvwxyz23456789]{5}-[abcdefghjkmnpqrstuvwxyz23456789]{5}$", c));
    }

    [Fact]
    public void A_code_typed_in_capitals_or_without_the_dash_is_the_same_code()
    {
        Assert.Equal(RecoveryCodes.Hash("k7m2p-x9q4t"), RecoveryCodes.Hash("K7M2PX9Q4T"));
        Assert.Equal(RecoveryCodes.Hash("k7m2p-x9q4t"), RecoveryCodes.Hash(" k7m2p x9q4t "));
        Assert.NotEqual(RecoveryCodes.Hash("k7m2p-x9q4t"), RecoveryCodes.Hash("k7m2p-x9q4u"));
    }

    [Fact]
    public void Tokens_are_random_url_safe_and_only_their_hash_is_kept()
    {
        var a = SecureTokens.New();
        var b = SecureTokens.New();

        Assert.NotEqual(a, b);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", a);
        Assert.True(SecureTokens.LooksValid(a));
        Assert.Equal(32, SecureTokens.Hash(a).Length);
        Assert.False(SecureTokens.LooksValid("short"));
        Assert.False(SecureTokens.LooksValid(new string('a', 500)));
        Assert.False(SecureTokens.LooksValid(null));
    }
}

public class AdminPermissionsTests
{
    [Fact]
    public void The_owner_holds_every_permission()
    {
        Assert.Equal(AdminPermissions.All.Order(), AdminPermissions.For(AdminRole.Owner).Order());
    }

    [Theory]
    [InlineData(AdminRole.Merchandiser, "catalog.write", true)]
    [InlineData(AdminRole.Merchandiser, "media.write", true)]
    [InlineData(AdminRole.Merchandiser, "inventory.write", true)]
    [InlineData(AdminRole.Merchandiser, "content.write", true)]
    [InlineData(AdminRole.Merchandiser, "orders.read", false)]
    [InlineData(AdminRole.Merchandiser, "admins.manage", false)]
    [InlineData(AdminRole.Fulfilment, "orders.write", true)]
    [InlineData(AdminRole.Fulfilment, "returns.write", true)]
    [InlineData(AdminRole.Fulfilment, "inventory.write", true)]
    [InlineData(AdminRole.Fulfilment, "catalog.write", false)]
    [InlineData(AdminRole.Support, "orders.read", true)]
    [InlineData(AdminRole.Support, "customers.read", true)]
    [InlineData(AdminRole.Support, "returns.create", true)]
    [InlineData(AdminRole.Support, "orders.notes", true)]
    [InlineData(AdminRole.Support, "catalog.write", false)] // M2 acceptance: Support cannot edit a product price
    [InlineData(AdminRole.Support, "returns.write", false)]
    [InlineData(AdminRole.Support, "orders.write", false)]
    [InlineData(AdminRole.Support, "customers.credit", false)]
    public void Each_role_has_exactly_the_plan_s_rights(AdminRole role, string permission, bool allowed)
    {
        Assert.Equal(allowed, AdminPermissions.Has(role, permission));
    }

    [Theory]
    [InlineData("admins.manage")]
    [InlineData("settings.write")]
    [InlineData("customers.credit")]
    [InlineData("audit.read")]
    [InlineData("reports.read")]
    public void Owner_only_areas_belong_to_the_owner_alone(string permission)
    {
        Assert.Equal(new[] { AdminRole.Owner }, Enum.GetValues<AdminRole>().Where(r => AdminPermissions.Has(r, permission)));
    }
}
