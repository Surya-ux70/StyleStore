using System.Net.Mail;
using System.Text;
using Microsoft.EntityFrameworkCore;
using StyleStore.Identity.Admin;
using StyleStore.Identity.Domain;
using StyleStore.Migrations;
using StyleStore.Platform.Services;
using StyleStore.SharedKernel;

namespace StyleStore.Api.Admin;

/// <summary>
/// `dotnet run --project src/StyleStore.Api -- create-admin --email owner@example.com [--role Owner]`.
/// Creates an admin, normally the first owner (later admins are invited from the admin panel). The password is read from
/// the ADMIN_PASSWORD environment variable or a hidden prompt, never from the command line, where it would end up in
/// shell history. Two-factor sign-in is set up on the first login. Works in every environment, including Production.
/// </summary>
public static class CreateAdminCommand
{
    public const string PasswordVariable = "ADMIN_PASSWORD";

    private static readonly string Usage =
        "Usage: create-admin --email <email> [--role Owner|Merchandiser|Fulfilment|Support] [--connection <npgsql connection string>]\n" +
        $"  The password comes from {PasswordVariable}, or is asked for (twice) when run in a terminal.";

    /// <summary>Returns null when <paramref name="args"/> is not this command; otherwise the process exit code.</summary>
    public static async Task<int?> TryRunAsync(
        string[] args,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        TextReader? stdin = null,
        Func<string, string?>? environment = null,
        bool? interactive = null,
        IClock? clock = null,
        CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || !string.Equals(args[0], "create-admin", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        stdout ??= Console.Out;
        stderr ??= Console.Error;
        environment ??= Environment.GetEnvironmentVariable;
        clock ??= new SystemClock();

        if (!TryParse(args[1..], out var email, out var role, out var connection, out var error))
        {
            await stderr.WriteLineAsync($"{error}\n{Usage}");
            return 1;
        }

        connection ??= environment("ConnectionStrings__Default");
        if (string.IsNullOrWhiteSpace(connection))
        {
            await stderr.WriteLineAsync("No connection string. Set ConnectionStrings__Default in .env or pass --connection.");
            return 1;
        }

        var password = environment(PasswordVariable);
        if (string.IsNullOrEmpty(password))
        {
            password = (interactive ?? !Console.IsInputRedirected)
                ? PromptTwice(stdout, stderr)
                : (stdin ?? Console.In).ReadLine();
        }

        if (password is null)
        {
            await stderr.WriteLineAsync("The passwords did not match.");
            return 1;
        }

        if (AdminPasswords.Problem(password, email) is { } weak)
        {
            await stderr.WriteLineAsync($"Password not accepted: {weak}");
            return 1;
        }

        try
        {
            await using var db = CommerceDbContextFactory.Create(connection);
            await db.Database.MigrateAsync(cancellationToken);

            if (await db.Set<AdminUser>().AnyAsync(a => a.Email == email, cancellationToken))
            {
                await stderr.WriteLineAsync($"An admin with the email {email} already exists. Use the admin panel to manage them.");
                return 1;
            }

            var now = clock.UtcNow;
            var admin = new AdminUser { Id = Guid.CreateVersion7(), Email = email, Role = role, CreatedAt = now, PasswordChangedAt = now };
            admin.PasswordHash = AdminPasswords.Hash(admin, password);
            db.Add(admin);
            new EfAuditLog(db, clock).Record("cli", "admin.created", "admin_user", admin.Id.ToString(), after: new { email, role = role.ToString() });
            await db.SaveChangesAsync(cancellationToken);

            await stdout.WriteLineAsync(
                $"Created {role.ToString().ToLowerInvariant()} {email}. Sign in at /admin; two-factor sign-in is set up on the first login.");
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await stderr.WriteLineAsync($"create-admin failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static bool TryParse(string[] args, out string email, out AdminRole role, out string? connection, out string? error)
    {
        email = "";
        role = AdminRole.Owner;
        connection = null;
        error = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--email" when i + 1 < args.Length:
                    email = args[++i].Trim().ToLowerInvariant();
                    break;
                case "--role" when i + 1 < args.Length && Enum.TryParse(args[i + 1], true, out AdminRole parsed) && Enum.IsDefined(parsed):
                    role = parsed;
                    i++;
                    break;
                case "--connection" when i + 1 < args.Length:
                    connection = args[++i];
                    break;
                default:
                    error = $"Unknown or incomplete option: {args[i]}";
                    return false;
            }
        }

        if (email.Length == 0)
        {
            error = "--email is required.";
            return false;
        }

        if (email.Length > 254 || !MailAddress.TryCreate(email, out var parsedEmail) || parsedEmail.Address != email || !email.Contains('.', StringComparison.Ordinal))
        {
            error = $"'{email}' is not a valid email address.";
            return false;
        }

        return true;
    }

    /// <summary>Reads the password twice without echoing it. Returns null when the two differ.</summary>
    private static string? PromptTwice(TextWriter stdout, TextWriter stderr)
    {
        stdout.Write("Password (at least 12 characters): ");
        var first = ReadHidden();
        stdout.Write("Repeat password: ");
        var second = ReadHidden();
        return first == second ? first : null;
    }

    private static string ReadHidden()
    {
        var text = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return text.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (text.Length > 0)
                {
                    text.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                text.Append(key.KeyChar);
            }
        }
    }
}
