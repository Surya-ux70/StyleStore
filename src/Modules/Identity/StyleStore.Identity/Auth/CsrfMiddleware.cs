using Microsoft.AspNetCore.Http;
using StyleStore.Web;

namespace StyleStore.Identity.Auth;

/// <summary>
/// Every state-changing request (POST, PUT, PATCH, DELETE) must carry a valid X-CSRF-Token that matches the CSRF cookie.
/// Safe methods are untouched. Endpoints that never come from a browser session opt out with <see cref="CsrfExempt"/>.
/// A refusal is a 403 FORBIDDEN problem; the client's answer is to fetch GET /auth/csrf again and retry once.
/// </summary>
public sealed class CsrfMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, CsrfService csrf)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint is null
            || HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)
            || HttpMethods.IsOptions(context.Request.Method) || HttpMethods.IsTrace(context.Request.Method)
            || endpoint.Metadata.GetMetadata<CsrfExempt>() is not null)
        {
            await next(context);
            return;
        }

        var header = context.Request.Headers[AuthConstants.CsrfHeader].FirstOrDefault();
        var cookie = context.Request.Cookies[AuthConstants.CsrfCookie];
        if (!csrf.Matches(header, cookie))
        {
            await ApiProblems.Forbidden("Missing or invalid CSRF token").ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
