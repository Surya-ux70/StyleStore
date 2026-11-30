extern alias worker;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StyleStore.Persistence;
using worker::StyleStore.Worker;

namespace StyleStore.IntegrationTests;

/// <summary>
/// The worker builds with every service it needs (the API's tests cannot catch a registration only the worker misses,
/// such as the SMS sender for order messages), and every job type it is told to run has a handler.
/// </summary>
[Collection(PostgresCollection.Name)]
public class WorkerStartupTests(PostgresFixture db)
{
    private IHost Build()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Development" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = db.ConnectionString,
            ["Sms:Provider"] = "Console",
            ["Email:Provider"] = "Console",
            ["Storage:Provider"] = "Local",
        });
        builder.Services.AddWorkerServices();
        return builder.Build(); // Development validates every registration on build
    }

    [Fact]
    public void Every_worker_service_can_be_constructed()
    {
        using var host = Build();
        using var scope = host.Services.CreateScope();

        foreach (var handler in scope.ServiceProvider.GetServices<IOutboxHandler>())
        {
            Assert.NotNull(handler);
        }
    }

    [Fact]
    public void Every_recurring_job_and_checkout_job_has_a_handler()
    {
        using var host = Build();
        var handled = host.Services.GetServices<JobHandlerRegistration>().Select(r => r.JobType).ToHashSet();
        var recurring = host.Services.GetServices<RecurringJob>().Select(r => r.JobType).ToList();

        Assert.All(recurring, type => Assert.Contains(type, handled));
        Assert.Contains(SharedJobs.FinalizeCheckout, handled);
        Assert.Contains(SharedJobs.SendSms, handled);
        Assert.Contains("ReleaseExpiredReservations", recurring);
        Assert.Contains("ReconcilePayments", recurring);
        Assert.Contains("CancelUnconfirmedCod", recurring);
        Assert.Contains("CleanupExpiredCarts", recurring);
    }
}
