using StyleStore.Identity.Admin;
using StyleStore.Identity.Domain;

namespace StyleStore.UnitTests;

public class AdminPasswordsTests
{
    [Theory]
    [InlineData("correct horse battery", null)]
    [InlineData("Tr0ub4dor&3xyz", null)]
    [InlineData("short", "at least 12")]
    [InlineData("", "at least 12")]
    [InlineData(null, "at least 12")]
    [InlineData("aaaaaaaaaaaaaaaaaaaa", "mix of characters")]
    [InlineData("abababababababab", "mix of characters")]
    [InlineData("owner@example.com", "email")]
    [InlineData(" OWNER@example.com ", "email")]
    public void The_policy_explains_what_is_wrong(string? password, string? problem)
    {
        var result = AdminPasswords.Problem(password, "owner@example.com");

        if (problem is null)
        {
            Assert.Null(result);
        }
        else
        {
            Assert.Contains(problem, result);
        }
    }

    [Fact]
    public void Passwords_longer_than_128_characters_are_refused()
    {
        Assert.Contains("at most", AdminPasswords.Problem(string.Concat(Enumerable.Repeat("abcdefgh", 17)), "a@b.com"));
    }

    [Fact]
    public void A_hash_verifies_only_its_own_password_and_is_salted()
    {
        var admin = new AdminUser { Email = "a@b.com" };
        var first = AdminPasswords.Hash(admin, "correct horse battery");
        var second = AdminPasswords.Hash(admin, "correct horse battery");

        Assert.NotEqual(first, second);
        admin.PasswordHash = first;
        Assert.True(AdminPasswords.Verify(admin, "correct horse battery", out var rehash));
        Assert.False(rehash);
        Assert.False(AdminPasswords.Verify(admin, "correct horse batterY", out _));
    }

    [Fact]
    public void An_unknown_admin_or_an_admin_without_a_password_never_verifies()
    {
        Assert.False(AdminPasswords.Verify(null, "anything at all", out _));
        Assert.False(AdminPasswords.Verify(new AdminUser { Email = "invited@b.com" }, "anything at all", out _));
        Assert.False(AdminPasswords.Verify(new AdminUser { Email = "a@b.com", PasswordHash = "x" }, null, out _));
    }
}
