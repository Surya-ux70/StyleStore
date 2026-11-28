using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Storage;
using StyleStore.Web;

namespace StyleStore.Storage;

public static class StorageModule
{
    /// <summary>The configured object store (validated at start-up). Used by the API (presign, checks) and the worker (images).</summary>
    public static IServiceCollection AddObjectStorage(this IServiceCollection services)
    {
        services.AddOptions<StorageOptions>().BindConfiguration(StorageOptions.Section).ValidateOnStart();
        services.AddOptions<R2Options>().BindConfiguration(R2Options.Section);
        services.AddSingleton<IValidateOptions<StorageOptions>, StorageOptionsValidator>();
        services.AddSingleton<LocalUploadTokens>();
        services.AddSingleton<LocalObjectStorage>();
        services.AddSingleton<R2ObjectStorage>();
        services.AddSingleton<IObjectStorage>(sp =>
            IsLocal(sp)
                ? sp.GetRequiredService<LocalObjectStorage>()
                : sp.GetRequiredService<R2ObjectStorage>());
        return services;
    }

    /// <summary>
    /// Development only, and only with the local store: the upload endpoint that stands in for R2's presigned URL, and
    /// /media/{key} to serve processed images the way the public media domain does.
    /// </summary>
    public static IEndpointRouteBuilder MapDevStorage(this IEndpointRouteBuilder app)
    {
        if (!IsLocal(app.ServiceProvider))
        {
            return app;
        }

        app.MapPut(LocalObjectStorage.UploadPath + "{token}", async (string token, HttpRequest request, LocalUploadTokens tokens, LocalObjectStorage storage, IClock clock) =>
            {
                var grant = tokens.Read(token, clock.UtcNow.ToUnixTimeSeconds());
                if (grant is null)
                {
                    return ApiProblems.Forbidden("This upload link is not valid or has expired.");
                }

                if (!string.Equals(request.ContentType, grant.ContentType, StringComparison.OrdinalIgnoreCase))
                {
                    return ApiProblems.Forbidden("The file type does not match the upload link.");
                }

                if (request.ContentLength != grant.SizeBytes)
                {
                    return ApiProblems.Validation(new Dictionary<string, string[]> { ["file"] = ["The file size does not match the upload link."] });
                }

                // Read at most the granted size; a body longer than its Content-Length is refused.
                using var buffer = new MemoryStream();
                var limited = new byte[81920];
                int read;
                while ((read = await request.Body.ReadAsync(limited)) > 0)
                {
                    if (buffer.Length + read > grant.SizeBytes)
                    {
                        return ApiProblems.Validation(new Dictionary<string, string[]> { ["file"] = ["The file is larger than the upload link allows."] });
                    }

                    buffer.Write(limited, 0, read);
                }

                buffer.Position = 0;
                await storage.PutAsync(grant.Bucket, grant.Key, buffer, grant.ContentType);
                return Results.Ok();
            })
            .WithMetadata(new CsrfExempt()) // the signed token is the authorisation, as with R2
            .DisableAntiforgery();

        // Sends the Cache-Control the file was stored with (photos: one year, immutable), as R2 does in production.
        app.MapGet("/media/{**key}", (string key, LocalObjectStorage storage, HttpResponse response) =>
        {
            if (storage.Find(StorageBucket.Media, key) is not { } file)
            {
                return ApiProblems.NotFound("No such media");
            }

            if (file.CacheControl is { } cacheControl)
            {
                response.Headers.CacheControl = cacheControl;
            }

            return Results.File(file.Path, file.ContentType);
        });
        return app;
    }

    private static bool IsLocal(IServiceProvider services) =>
        StorageOptionsValidator.EffectiveProvider(services.GetRequiredService<IOptions<StorageOptions>>().Value, services.GetRequiredService<IHostEnvironment>())
            .Equals("Local", StringComparison.OrdinalIgnoreCase);
}
