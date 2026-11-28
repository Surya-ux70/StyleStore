using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetVips;
using StyleStore.Catalog.Admin;
using StyleStore.Catalog.Domain;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Persistence;
using StyleStore.SharedKernel.Storage;

namespace StyleStore.Imaging;

/// <summary>Raised for an upload that can never be processed; the photo is marked failed with this message, without retries.</summary>
public sealed class UnusablePhotoException(string message) : Exception(message);

/// <summary>
/// ProcessImage (LLD sections 14 and 15). Reads the original, accepts only real JPEG, PNG or WebP at least 1,200 px wide,
/// turns it upright from its EXIF orientation, puts transparency on white, converts to sRGB, centre-crops to the recipe's shape
/// and writes every width as AVIF and WebP to the public media bucket under keys made from a hash of the original, with a
/// one-year immutable cache header. No metadata is kept (EXIF, GPS, camera data). Then the photo is ready and the product
/// changed. A photo that cannot be used fails at once with a reason; a technical problem is retried, and the last attempt
/// marks the photo failed instead of leaving it "processing" for ever.
/// </summary>
public sealed class ProcessImageHandler(CommerceDbContext db, IObjectStorage storage, IOutbox outbox, ILogger<ProcessImageHandler> logger) : IJobHandler
{
    public const int MaxAttempts = 3;
    public const string CacheControl = "public, max-age=31536000, immutable";

    private static readonly string[] AcceptedLoaders = ["jpegload_buffer", "pngload_buffer", "webpload_buffer"];

    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        using var payload = JsonDocument.Parse(job.PayloadJson);
        var mediaId = payload.RootElement.GetProperty("mediaId").GetGuid();
        var media = await db.Set<Media>().FirstOrDefaultAsync(m => m.Id == mediaId, cancellationToken);
        if (media is null || media.Status != MediaStatus.Processing)
        {
            return; // deleted or already done meanwhile
        }

        try
        {
            byte[] original;
            await using (var stream = await storage.OpenReadAsync(StorageBucket.Originals, media.OriginalKey, cancellationToken))
            using (var buffer = new MemoryStream())
            {
                await stream.CopyToAsync(buffer, cancellationToken);
                original = buffer.ToArray();
            }

            var result = Process(original, ImageRecipe.For(media.Purpose, media.Crop));
            var prefix = media.Purpose == MediaPurpose.Product
                ? $"p/{media.ProductId:N}/{media.ColourId?.ToString("N") ?? "x"}/{result.Hash}"
                : $"{media.Purpose.ToString().ToLowerInvariant()}/{result.Hash}";

            var keys = new Dictionary<string, Dictionary<string, string>>();
            foreach (var output in result.Outputs)
            {
                var avifKey = $"{prefix}-{output.Name}.avif";
                var webpKey = $"{prefix}-{output.Name}.webp";
                await storage.PutAsync(StorageBucket.Media, avifKey, new MemoryStream(output.Avif), "image/avif", CacheControl, cancellationToken);
                await storage.PutAsync(StorageBucket.Media, webpKey, new MemoryStream(output.Webp), "image/webp", CacheControl, cancellationToken);
                keys[output.Name] = new() { ["avif"] = avifKey, ["webp"] = webpKey };
            }

            media.VariantKeysJson = JsonSerializer.Serialize(keys);
            media.Width = result.Width;
            media.Height = result.Height;
            media.Status = MediaStatus.Ready;
            media.FailureReason = null;
        }
        catch (UnusablePhotoException unusable)
        {
            Fail(media, unusable.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && job.Attempt >= MaxAttempts)
        {
            logger.LogError(ex, "Photo {MediaId} could not be processed after {Attempts} attempts", mediaId, job.Attempt);
            Fail(media, "Processing kept failing. Try again, or upload the photo again.");
        }

        if (media.ProductId is { } productId)
        {
            outbox.Enqueue(ProductChangedHandler.Type, new { productId });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public sealed record Output(string Name, int Width, byte[] Avif, byte[] Webp);

    public sealed record Result(string Hash, int Width, int Height, IReadOnlyList<Output> Outputs);

    /// <summary>The image work itself, without storage or database (so it can be tested on its own).</summary>
    public static Result Process(byte[] original, ImageRecipe recipe)
    {
        Image decoded;
        try
        {
            decoded = Image.NewFromBuffer(original);
        }
        catch (VipsException)
        {
            throw new UnusablePhotoException("This file is not a photo we can read. Upload a JPEG, PNG or WebP image.");
        }

        using (decoded)
        {
            var loader = decoded.Contains("vips-loader") ? decoded.Get("vips-loader") as string : null;
            if (loader is null || !AcceptedLoaders.Contains(loader))
            {
                throw new UnusablePhotoException("Only JPEG, PNG or WebP photos are accepted.");
            }

            using var upright = decoded.Autorot();
            if (upright.Width < recipe.MinWidth)
            {
                throw new UnusablePhotoException($"The photo is {upright.Width} px wide; it must be at least {recipe.MinWidth:N0} px wide.");
            }

            using var opaque = upright.HasAlpha() ? upright.Flatten(background: [255, 255, 255]) : upright.Copy();
            using var srgb = opaque.Interpretation == Enums.Interpretation.Srgb ? opaque.Copy() : opaque.Colourspace(Enums.Interpretation.Srgb);
            using var cropped = Crop(srgb, recipe.AspectRatio);

            var hash = Convert.ToHexStringLower(SHA256.HashData(original))[..12];
            var outputs = new List<Output>();
            foreach (var size in recipe.Sizes)
            {
                // Never enlarge: a size wider than the photo is written at the photo's own width.
                var width = Math.Min(size.Width, cropped.Width);
                using var resized = width == cropped.Width ? cropped.Copy() : cropped.Resize((double)width / cropped.Width, kernel: Enums.Kernel.Lanczos3);
                outputs.Add(new Output(
                    size.Name,
                    resized.Width,
                    resized.HeifsaveBuffer(q: 50, compression: Enums.ForeignHeifCompression.Av1, keep: Enums.ForeignKeep.None),
                    resized.WebpsaveBuffer(q: 75, keep: Enums.ForeignKeep.None)));
            }

            return new Result(hash, cropped.Width, cropped.Height, outputs);
        }
    }

    /// <summary>Centre crop to width/height = <paramref name="ratio"/>.</summary>
    private static Image Crop(Image image, double ratio)
    {
        var current = (double)image.Width / image.Height;
        if (Math.Abs(current - ratio) < 0.001)
        {
            return image.Copy();
        }

        if (current > ratio)
        {
            var width = (int)Math.Round(image.Height * ratio);
            return image.ExtractArea((image.Width - width) / 2, 0, width, image.Height);
        }

        var height = (int)Math.Round(image.Width / ratio);
        return image.ExtractArea(0, (image.Height - height) / 2, image.Width, height);
    }

    private static void Fail(Media media, string reason)
    {
        media.Status = MediaStatus.Failed;
        media.FailureReason = reason.Length > 500 ? reason[..500] : reason;
    }
}

/// <summary>Removes the files of a deleted photo (original and every size). Missing files are fine.</summary>
public sealed class DeleteMediaObjectsHandler(IObjectStorage storage) : IJobHandler
{
    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        using var payload = JsonDocument.Parse(job.PayloadJson);
        if (payload.RootElement.TryGetProperty("originalKey", out var original) && original.GetString() is { } originalKey && StorageKeys.IsValid(originalKey))
        {
            await storage.DeleteAsync(StorageBucket.Originals, originalKey, cancellationToken);
        }

        if (payload.RootElement.TryGetProperty("mediaKeys", out var keys) && keys.ValueKind == JsonValueKind.Array)
        {
            foreach (var key in keys.EnumerateArray().Select(k => k.GetString()).OfType<string>().Where(StorageKeys.IsValid))
            {
                await storage.DeleteAsync(StorageBucket.Media, key, cancellationToken);
            }
        }
    }
}
