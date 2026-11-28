using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StyleStore.Persistence;

namespace StyleStore.Web;

/// <summary>
/// "Every admin write goes to the audit log" (CLAUDE.md), enforced: wraps every admin endpoint, and when a state-changing
/// request succeeds without having recorded an audit row it fails with a 500 in Development and Testing (so the omission
/// is caught by the first test) and logs an error elsewhere (the change already happened; the shopper-facing store is
/// not affected).
/// </summary>
public static class AuditGuard
{
    public static async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        var http = context.HttpContext;
        if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method) || HttpMethods.IsOptions(http.Request.Method))
        {
            return result;
        }

        var status = result is IStatusCodeHttpResult { StatusCode: { } code } ? code : StatusCodes.Status200OK;
        if (status is < 200 or > 299 || http.RequestServices.GetService<IAuditLog>() is not { RecordedCount: 0 })
        {
            return result;
        }

        var endpoint = http.GetEndpoint()?.DisplayName ?? http.Request.Path.ToString();
        var environment = http.RequestServices.GetRequiredService<IHostEnvironment>();
        if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            throw new InvalidOperationException($"Admin write {endpoint} succeeded without recording an audit row (IAuditLog.Record).");
        }

        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuditGuard))
            .LogError("Admin write {Endpoint} succeeded without recording an audit row", endpoint);
        return result;
    }
}
