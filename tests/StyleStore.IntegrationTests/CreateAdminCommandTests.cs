using Microsoft.EntityFrameworkCore;
using StyleStore.Api.Admin;
using StyleStore.Identity.Admin;
using StyleStore.Identity.Domain;
using StyleStore.Migrations;

namespace StyleStore.IntegrationTests;

/// <summary>The create-admin command, run for real against throwaway databases.</summary>
public class CreateAdminCommandTests
{
    private const string GoodPassword = "correct horse battery";

    private static async Task<(int? Code, string Out, string Err)> Run(
        TempDatabase database, string[] args, string? envPassword = GoodPassword, string? stdin = null)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        string[] full = [.. args, "--connection", database.ConnectionString];
        var code = await CreateAdminCommand.TryRunAsync(
            full, stdout, stderr, new StringReader(stdin ?? ""),
            name => name == CreateAdminCommand.PasswordVariable ? envPassword : null,
            interactive: false);
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Theory]
    [InlineData]
    [InlineData("seed")]
    [InlineData("--urls", "http://localhost:5080")]
    public async Task Other_arguments_are_left_for_the_web_host(params string[] args)
    {
        Assert.Null(await CreateAdminCommand.TryRunAsync(args));
    }

    [Fact]
    public async Task It_migrates_an_empty_database_and_creates_an_owner_with_a_hashed_password()
    {
        await using var database = await TempDatabase.CreateAsync();

        var (code, output, error) = await Run(database, ["create-admin", "--email", " Owner@Example.com "]);

        Assert.True(code == 0, error);
        Assert.Contains("Created owner owner@example.com", output);
        Assert.DoesNotContain(GoodPassword, output + error);
        await using var context = CommerceDbContextFactory.Create(database.ConnectionString);
        var admin = await context.Set<AdminUser>().SingleAsync();
        Assert.Equal("owner@example.com", admin.Email);
        Assert.Equal(AdminRole.Owner, admin.Role);
        Assert.True(admin.IsActive);
        Assert.Null(admin.TotpSecret); // two-factor is set up on first login
        Assert.NotEqual(GoodPassword, admin.PasswordHash);
        Assert.True(AdminPasswords.Verify(admin, GoodPassword, out _));
        Assert.False(AdminPasswords.Verify(admin, "something else entirely", out _));
    }

    [Fact]
    public async Task It_writes_an_audit_row_without_any_secret()
    {
        await using var database = await TempDatabase.CreateAsync();

        await Run(database, ["create-admin", "--email", "audit@example.com", "--role", "support"]);

        var row = (await TestDb.QueryAsync(database.ConnectionString,
            "SELECT actor, action, entity, after::text FROM platform.audit_log",
            r => (Actor: r.GetString(0), Action: r.GetString(1), Entity: r.GetString(2), After: r.GetString(3)))).Single();
        Assert.Equal(("cli", "admin.created", "admin_user"), (row.Actor, row.Action, row.Entity));
        Assert.Contains("audit@example.com", row.After);
        Assert.Contains("Support", row.After);
        Assert.DoesNotContain(GoodPassword, row.After);
    }

    [Fact]
    public async Task The_password_can_come_from_standard_input_when_the_variable_is_not_set()
    {
        await using var database = await TempDatabase.CreateAsync();

        var (code, _, error) = await Run(database, ["create-admin", "--email", "stdin@example.com"], envPassword: null, stdin: GoodPassword + "\n");

        Assert.True(code == 0, error);
        await using var context = CommerceDbContextFactory.Create(database.ConnectionString);
        Assert.True(AdminPasswords.Verify(await context.Set<AdminUser>().SingleAsync(), GoodPassword, out _));
    }

    [Theory]
    [InlineData("short")]
    [InlineData("aaaaaaaaaaaaaaaa")]
    [InlineData("weak@example.com")]
    public async Task Weak_passwords_are_refused_and_nothing_is_created(string password)
    {
        await using var database = await TempDatabase.CreateAsync();

        var (code, _, error) = await Run(database, ["create-admin", "--email", "weak@example.com"], envPassword: password);

        Assert.Equal(1, code);
        Assert.Contains("Password not accepted", error);
        Assert.True(await TestDb.ScalarAsync<bool>(database.ConnectionString, "SELECT to_regclass('identity.admin_users') IS NULL"),
            "A refused password must not even migrate the database.");
    }

    [Fact]
    public async Task An_existing_email_is_refused()
    {
        await using var database = await TempDatabase.CreateAsync();
        await Run(database, ["create-admin", "--email", "twice@example.com"]);

        var (code, _, error) = await Run(database, ["create-admin", "--email", "twice@example.com", "--role", "Merchandiser"]);

        Assert.Equal(1, code);
        Assert.Contains("already exists", error);
        Assert.Equal(1, await TestDb.ScalarAsync<long>(database.ConnectionString, "SELECT count(*) FROM identity.admin_users"));
    }

    [Theory]
    [InlineData("create-admin")]
    [InlineData("create-admin", "--email")]
    [InlineData("create-admin", "--email", "not-an-email")]
    [InlineData("create-admin", "--email", "a@b.com", "--role", "Boss")]
    [InlineData("create-admin", "--email", "a@b.com", "--password", "x")]
    public async Task Bad_options_show_the_usage_and_change_nothing(params string[] args)
    {
        await using var database = await TempDatabase.CreateAsync();

        var (code, _, error) = await Run(database, args);

        Assert.Equal(1, code);
        Assert.Contains("Usage: create-admin", error);
    }

    [Theory]
    [InlineData("Owner", AdminRole.Owner)]
    [InlineData("merchandiser", AdminRole.Merchandiser)]
    [InlineData("FULFILMENT", AdminRole.Fulfilment)]
    [InlineData("Support", AdminRole.Support)]
    public async Task Any_role_can_be_given(string role, AdminRole expected)
    {
        await using var database = await TempDatabase.CreateAsync();

        var (code, _, error) = await Run(database, ["create-admin", "--email", "role@example.com", "--role", role]);

        Assert.True(code == 0, error);
        await using var context = CommerceDbContextFactory.Create(database.ConnectionString);
        Assert.Equal(expected, (await context.Set<AdminUser>().SingleAsync()).Role);
    }
}
