using Microsoft.Extensions.DependencyInjection;
using StyleStore.Catalog.Admin;
using StyleStore.Persistence;

namespace StyleStore.Imaging;

public static class ImagingModule
{
    /// <summary>
    /// Photo processing for the worker. At most two images are processed at once and libvips' cache is capped, so a bulk upload
    /// never starves everything else (LLD section 14).
    /// </summary>
    public static IServiceCollection AddImaging(this IServiceCollection services)
    {
        NetVips.Cache.Max = 50;
        NetVips.Cache.MaxMem = 64 * 1024 * 1024;
        NetVips.Cache.MaxFiles = 20;

        services.AddJobHandler<ProcessImageHandler>(MediaJobs.ProcessImage, TimeSpan.FromMinutes(2), maxConcurrency: 2);
        services.AddJobHandler<DeleteMediaObjectsHandler>(MediaJobs.DeleteObjects, TimeSpan.FromMinutes(1), maxConcurrency: 4);
        return services;
    }
}
