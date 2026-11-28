using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StyleStore.Catalog;
using StyleStore.Identity;
using StyleStore.Inventory;
using StyleStore.Migrations;
using StyleStore.Notifications;
using StyleStore.Persistence;
using StyleStore.Platform;
using StyleStore.Platform.Outbox;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Email;

namespace StyleStore.IntegrationTests;

/// <summary>Queued emails delivered by the real dispatcher, wired as the worker wires it, with a recording sender.</summary>
public class EmailOutboxTests
{
    private sealed class RecordingSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];

        public bool Fail { get; set; }

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                throw new HttpRequestException("Resend is down");
            }

            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "worker";

        public string ContentRootPath { get; set; } = "/";

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private static async Task<(TempDatabase Database, ServiceProvider Services, RecordingSender Sender)> WorkerAsync()
    {
        var database = await TempDatabase.CreateAsync();
        await using (var context = CommerceDbContextFactory.Create(database.ConnectionString))
        {
            await context.Database.MigrateAsync();
        }

        var sender = new RecordingSender();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = database.ConnectionString }).Build());
        services.AddSingleton<IHostEnvironment>(new Environment("Testing"));
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.None));
        services.AddSingleton<IClock, SystemClock>();
        services.AddPersistence();
        services.AddCatalog();
        services.AddInventory();
        services.AddPlatform();
        services.AddIdentity();
        services.AddOutboxDispatcher();
        services.AddNotifications();
        services.RemoveAll<IEmailSender>();
        services.AddSingleton<IEmailSender>(sender);
        return (database, services.BuildServiceProvider(), sender);
    }

    private static async Task QueueAsync(ServiceProvider services, EmailMessage message)
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IOutbox>().Enqueue(EmailOutbox.EventType, message);
        await scope.ServiceProvider.GetRequiredService<CommerceDbContext>().SaveChangesAsync();
    }

    [Fact]
    public async Task A_queued_email_is_sent_once_and_its_payload_is_erased()
    {
        var (database, services, sender) = await WorkerAsync();
        await using var _ = database;
        await using var __ = services;
        var message = new EmailMessage("owner@example.com", "Reset your password", "https://store/admin/reset-password?token=secret-token");
        await QueueAsync(services, message);

        await services.GetRequiredService<OutboxDispatcher>().DrainAsync(default);
        await services.GetRequiredService<OutboxDispatcher>().DrainAsync(default);

        Assert.Equal(message, Assert.Single(sender.Sent));
        var row = (await TestDb.QueryAsync(database.ConnectionString,
            "SELECT payload::text, processed_at IS NOT NULL, error FROM platform.outbox_messages",
            r => (Payload: r.GetString(0), Done: r.GetBoolean(1), Error: r.IsDBNull(2) ? null : r.GetString(2)))).Single();
        Assert.True(row.Done);
        Assert.Null(row.Error);
        Assert.Equal("{}", row.Payload);
        Assert.DoesNotContain("secret-token", row.Payload);
    }

    [Fact]
    public async Task A_failed_send_keeps_the_payload_and_is_retried()
    {
        var (database, services, sender) = await WorkerAsync();
        await using var _ = database;
        await using var __ = services;
        await QueueAsync(services, new EmailMessage("owner@example.com", "Hello", "text"));
        sender.Fail = true;

        await services.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(default);

        var failed = (await TestDb.QueryAsync(database.ConnectionString,
            "SELECT payload::text, processed_at IS NULL, attempts FROM platform.outbox_messages",
            r => (Payload: r.GetString(0), Pending: r.GetBoolean(1), Attempts: r.GetInt32(2)))).Single();
        Assert.True(failed.Pending);
        Assert.Equal(1, failed.Attempts);
        Assert.Contains("owner@example.com", failed.Payload);

        sender.Fail = false;
        await services.GetRequiredService<OutboxDispatcher>().DrainAsync(default);
        Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task Other_event_types_keep_their_payload()
    {
        var (database, services, _) = await WorkerAsync();
        await using var __ = database;
        await using var ___ = services;
        await TestDb.ExecAsync(database.ConnectionString,
            "INSERT INTO platform.outbox_messages (id, type, payload, occurred_at) VALUES (gen_random_uuid(), 'SomethingElse', '{\"keep\":true}', now())");

        await services.GetRequiredService<OutboxDispatcher>().DrainAsync(default);

        Assert.Contains("keep", await TestDb.ScalarAsync<string>(database.ConnectionString, "SELECT payload::text FROM platform.outbox_messages"));
    }
}
