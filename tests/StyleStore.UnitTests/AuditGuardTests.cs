using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StyleStore.Persistence;
using StyleStore.Web;

namespace StyleStore.UnitTests;

public class AuditGuardTests
{
    private sealed class CountingAudit(int recorded) : IAuditLog
    {
        public int RecordedCount { get; } = recorded;

        public void Record(string actor, string action, string entity, string? entityId, object? before = null, object? after = null)
        {
        }
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "api";

        public string ContentRootPath { get; set; } = "/";

        public IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private static ValueTask<object?> Run(string method, IResult result, int? recorded, string environment = "Testing")
    {
        var services = new ServiceCollection().AddLogging().AddSingleton<IHostEnvironment>(new Env(environment));
        if (recorded is { } count)
        {
            services.AddSingleton<IAuditLog>(new CountingAudit(count));
        }

        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        http.Request.Method = method;
        return AuditGuard.InvokeAsync(EndpointFilterInvocationContext.Create(http), _ => ValueTask.FromResult<object?>(result));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PATCH")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task A_successful_write_without_an_audit_row_fails_loudly_in_tests(string method)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Run(method, Results.Ok(), recorded: 0));

        Assert.Contains("audit", ex.Message);
    }

    [Fact]
    public async Task A_write_that_recorded_an_audit_row_passes()
    {
        var result = Results.NoContent();

        Assert.Same(result, await Run("POST", result, recorded: 1));
    }

    [Fact]
    public async Task Reads_and_failed_writes_need_no_audit_row()
    {
        Assert.NotNull(await Run("GET", Results.Ok(), recorded: 0));
        Assert.NotNull(await Run("POST", Results.Problem(statusCode: 400), recorded: 0));
        Assert.NotNull(await Run("PATCH", Results.NotFound(), recorded: 0));
    }

    [Fact]
    public async Task In_production_the_response_goes_out_and_the_omission_is_logged_instead()
    {
        var result = Results.Ok();

        Assert.Same(result, await Run("POST", result, recorded: 0, environment: "Production"));
    }
}
