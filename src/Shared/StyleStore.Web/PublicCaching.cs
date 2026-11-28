using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Npgsql;
using StyleStore.Persistence;

namespace StyleStore.Web;

/// <summary>Marks an endpoint as public catalog data (cached) or as live data that must never be cached.</summary>
public sealed record PublicCacheMetadata(bool Cacheable);

/// <summary>
/// Caching for public catalog reads (LLD section 16): the API keeps a response for <c>Caching:PublicSeconds</c>
/// (default 60; 0 turns caching off), tells browsers and the CDN the same with
/// <c>Cache-Control: public, max-age=60, stale-while-revalidate=300</c>, adds an ETag and answers
/// <c>If-None-Match</c> with 304. Everything cached carries the tag <see cref="Tag"/>, which is evicted when the
/// worker reports a catalog change (see <see cref="CatalogChangeListener"/>).
/// </summary>
public static class PublicCaching
{
    public const string PolicyName = "public-catalog";
    public const string Tag = "catalog";
    public const int DefaultSeconds = 60;
    public const int StaleWhileRevalidateSeconds = 300;

    public static IServiceCollection AddPublicCaching(this IServiceCollection services)
    {
        services.AddOutputCache();
        services.AddOptions<OutputCacheOptions>().Configure<IConfiguration>((options, config) =>
        {
            var seconds = Seconds(config);
            options.AddPolicy(PolicyName, builder =>
            {
                if (seconds > 0)
                {
                    builder.Expire(TimeSpan.FromSeconds(seconds)).SetVaryByQuery("*").Tag(Tag);
                }
                else
                {
                    builder.NoCache();
                }
            });
        });
        services.AddHostedService<CatalogChangeListener>();
        return services;
    }

    /// <summary>Goes before UseOutputCache so the ETag is computed from whatever the cache or the endpoint returned.</summary>
    public static IApplicationBuilder UsePublicCaching(this IApplicationBuilder app)
    {
        app.UseMiddleware<PublicCacheMiddleware>();
        return app.UseOutputCache();
    }

    /// <summary>Public catalog data: cached, with ETag and Cache-Control.</summary>
    public static TBuilder CachePublicly<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.CacheOutput(PolicyName).WithMetadata(new PublicCacheMetadata(true));

    /// <summary>Live data (stock): never cached by us, browsers or the CDN.</summary>
    public static TBuilder NeverCache<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new PublicCacheMetadata(false));

    internal static int Seconds(IConfiguration config) => Math.Max(0, config.GetValue("Caching:PublicSeconds", DefaultSeconds));
}

internal sealed class PublicCacheMiddleware(RequestDelegate next, IConfiguration config)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var marker = context.GetEndpoint()?.Metadata.GetMetadata<PublicCacheMetadata>();
        if (marker is null || !HttpMethods.IsGet(context.Request.Method))
        {
            await next(context);
            return;
        }

        if (!marker.Cacheable)
        {
            context.Response.Headers.CacheControl = "no-store";
            await next(context);
            return;
        }

        // Let the endpoint (or the output cache) write into memory, so the ETag can be computed and a 304 sent.
        var original = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next(context);
        }
        finally
        {
            context.Response.Body = original;
        }

        var seconds = PublicCaching.Seconds(config);
        if (context.Response.StatusCode != StatusCodes.Status200OK || seconds == 0)
        {
            context.Response.Headers.CacheControl = "no-store";
            await CopyAsync(buffer, original, context);
            return;
        }

        var body = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
        var etag = "\"" + Convert.ToHexStringLower(SHA256.HashData(body.Span))[..32] + "\"";
        context.Response.Headers.ETag = etag;
        context.Response.Headers.CacheControl =
            $"public, max-age={seconds}, stale-while-revalidate={PublicCaching.StaleWhileRevalidateSeconds}";

        if (Matches(context.Request.Headers.IfNoneMatch, etag))
        {
            context.Response.StatusCode = StatusCodes.Status304NotModified;
            context.Response.Headers.Remove(HeaderNames.ContentLength);
            context.Response.Headers.Remove(HeaderNames.ContentType);
            return;
        }

        await CopyAsync(buffer, original, context);
    }

    private static async Task CopyAsync(MemoryStream buffer, Stream destination, HttpContext context)
    {
        context.Response.ContentLength = buffer.Length;
        buffer.Position = 0;
        await buffer.CopyToAsync(destination, context.RequestAborted);
    }

    private static bool Matches(StringValues header, string etag) =>
        header.Any(h => h is not null && h.Split(',').Select(v => v.Trim()).Any(v => v == "*" || v == etag || v == "W/" + etag));
}

/// <summary>
/// Listens for the catalog-change notification the worker sends (PostgreSQL LISTEN/NOTIFY) and evicts every
/// cached catalog response. If the connection drops it reconnects and evicts once, since notifications sent
/// meanwhile were missed. The 60-second expiry bounds staleness in any case.
/// </summary>
public sealed class CatalogChangeListener(
    NpgsqlDataSource dataSource, IOutputCacheStore cache, ILogger<CatalogChangeListener> logger)
    : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = dataSource.CreateConnection();
                await connection.OpenAsync(stoppingToken);
                connection.Notification += (_, _) => _ = EvictAsync(stoppingToken);

                await using (var listen = new NpgsqlCommand($"LISTEN {CatalogChanges.Channel}", connection))
                {
                    await listen.ExecuteNonQueryAsync(stoppingToken);
                }

                await EvictAsync(stoppingToken); // anything that changed while we were not listening
                while (!stoppingToken.IsCancellationRequested)
                {
                    await connection.WaitAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Catalog change listener lost its connection; retrying");
                try
                {
                    await Task.Delay(RetryDelay, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task EvictAsync(CancellationToken cancellationToken)
    {
        try
        {
            await cache.EvictByTagAsync(PublicCaching.Tag, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }
}
