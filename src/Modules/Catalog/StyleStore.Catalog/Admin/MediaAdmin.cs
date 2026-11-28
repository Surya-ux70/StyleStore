using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StyleStore.Catalog.Domain;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Persistence;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Storage;

namespace StyleStore.Catalog.Admin;

public sealed record PresignFile(string? FileName, string? ContentType, long? SizeBytes);

public sealed record PresignInput(string? Purpose, Guid? ProductId, Guid? ColourId, string? Crop, string? Kind, PresignFile[]? Files);

public sealed record PresignedMedia(Guid MediaId, string UploadUrl, IReadOnlyDictionary<string, string> Headers, DateTimeOffset ExpiresAt);

public sealed record MediaState(
    Guid Id, string Purpose, Guid? ProductId, Guid? ColourId, string Kind, string Status, string Alt, int SortOrder, JsonElement VariantKeys,
    int? Width, int? Height, string? FailureReason, string? FileName, string? Crop, DateTimeOffset CreatedAt);

public sealed record MediaPatch(string? Alt, int? SortOrder, string? Kind);

public sealed record ReorderInput(Guid? ProductId, Guid? ColourId, Guid[]? MediaIds);

/// <summary>Job types for photos; the worker's imaging module handles them.</summary>
public static class MediaJobs
{
    /// <summary>Payload {"mediaId": "..."}. Dedupe img:{mediaId}, 3 attempts, 2 minutes (LLD section 15).</summary>
    public const string ProcessImage = "ProcessImage";

    /// <summary>Payload {"originalKey": "...", "mediaKeys": ["..."]}: removes a deleted photo's files.</summary>
    public const string DeleteObjects = "DeleteMediaObjects";
}

/// <summary>
/// Photo upload and management (build plan 7.3, LLD section 14). The browser uploads straight to storage with a presigned URL;
/// "complete" checks the object arrived as declared and hands it to the worker. Product photo changes emit ProductChanged,
/// and every write is audited.
/// </summary>
public sealed class MediaAdmin(CommerceDbContext db, IObjectStorage storage, IJobQueue jobs, IOutbox outbox, IAuditLog audit, IClock clock)
{
    public const long MaxBytes = 25L * 1024 * 1024;
    public const int MaxFiles = 20;
    public static readonly TimeSpan UploadWindow = TimeSpan.FromMinutes(10);

    private static readonly Dictionary<string, string> Extensions = new()
    {
        ["image/jpeg"] = "jpg",
        ["image/png"] = "png",
        ["image/webp"] = "webp",
    };

    public async Task<AdminResult<IReadOnlyList<PresignedMedia>>> PresignAsync(Guid actorId, PresignInput? input, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        if (!TryEnum<MediaPurpose>(input?.Purpose ?? "product", out var purpose))
        {
            errors["purpose"] = ["purpose must be product, banner, look or article."];
        }

        BannerCrop? crop = null;
        if (!string.IsNullOrWhiteSpace(input?.Crop))
        {
            if (purpose != MediaPurpose.Banner || !TryEnum<BannerCrop>(input.Crop, out var parsedCrop))
            {
                errors["crop"] = ["crop is desktop or mobile, for banners only."];
            }
            else
            {
                crop = parsedCrop;
            }
        }

        var kind = MediaKind.Packshot;
        if (!string.IsNullOrWhiteSpace(input?.Kind) && !TryEnum(input.Kind, out kind))
        {
            errors["kind"] = ["kind is packshot, model, detail or lookbook."];
        }

        if (purpose == MediaPurpose.Product)
        {
            if (input?.ProductId is not { } productId || !await db.Set<Product>().AnyAsync(p => p.Id == productId, cancellationToken))
            {
                errors["productId"] = ["Product photos need an existing productId."];
            }
            else if (input.ColourId is not { } colourId || !await db.Set<Colour>().AnyAsync(c => c.Id == colourId && c.ProductId == productId, cancellationToken))
            {
                errors["colourId"] = ["Choose one of the product's colours."];
            }
        }

        var files = input?.Files ?? [];
        if (files.Length is 0 or > MaxFiles)
        {
            errors["files"] = [$"Send 1 to {MaxFiles} files."];
        }

        for (var i = 0; i < files.Length && i < MaxFiles; i++)
        {
            if (files[i].ContentType is not { } type || !Extensions.ContainsKey(type.ToLowerInvariant()))
            {
                errors[$"files[{i}].contentType"] = ["Photos must be JPEG, PNG or WebP."];
            }

            if (files[i].SizeBytes is not { } size || size <= 0 || size > MaxBytes)
            {
                errors[$"files[{i}].sizeBytes"] = ["Each photo must be under 25 MB."];
            }

            if ((files[i].FileName?.Length ?? 0) > 255)
            {
                errors[$"files[{i}].fileName"] = ["The file name is too long."];
            }
        }

        if (errors.Count > 0)
        {
            return AdminResult<IReadOnlyList<PresignedMedia>>.Invalid(errors);
        }

        var now = clock.UtcNow;
        var nextOrder = purpose == MediaPurpose.Product
            ? (await db.Set<Media>().Where(m => m.ProductId == input!.ProductId && m.ColourId == input.ColourId && m.Status != MediaStatus.Deleted)
                .MaxAsync(m => (int?)m.SortOrder, cancellationToken) ?? -1) + 1
            : 0;
        var results = new List<PresignedMedia>();
        foreach (var file in files)
        {
            var id = Guid.CreateVersion7();
            var contentType = file.ContentType!.ToLowerInvariant();
            var key = purpose == MediaPurpose.Product
                ? $"p/{input!.ProductId:N}/{id:N}.{Extensions[contentType]}"
                : $"{purpose.ToString().ToLowerInvariant()}/{id:N}.{Extensions[contentType]}";
            db.Add(new Media
            {
                Id = id,
                Purpose = purpose,
                ProductId = purpose == MediaPurpose.Product ? input!.ProductId : null,
                ColourId = purpose == MediaPurpose.Product ? input!.ColourId : null,
                Kind = kind,
                OriginalKey = key,
                SortOrder = nextOrder++,
                Status = MediaStatus.Uploading,
                Crop = crop,
                FileName = SafeName(file.FileName),
                ContentType = contentType,
                SizeBytes = file.SizeBytes,
                CreatedAt = now,
            });
            var upload = await storage.PresignUploadAsync(StorageBucket.Originals, key, contentType, file.SizeBytes!.Value, UploadWindow, cancellationToken);
            results.Add(new PresignedMedia(id, upload.Url, upload.Headers, upload.ExpiresAt));
        }

        audit.Record(ProductAdmin.Actor(actorId), "media.upload_started", purpose == MediaPurpose.Product ? "product" : "media",
            input!.ProductId?.ToString(), after: new { purpose = purpose.ToString().ToLowerInvariant(), files = results.Select(r => r.MediaId).ToArray() });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<IReadOnlyList<PresignedMedia>>.Ok(results);
    }

    /// <summary>Checks each upload arrived as declared and queues it for processing; anything else is marked failed with the reason.</summary>
    public async Task<AdminResult<IReadOnlyList<MediaState>>> CompleteAsync(Guid actorId, Guid[]? mediaIds, CancellationToken cancellationToken = default)
    {
        if (mediaIds is not { Length: > 0 and <= 100 } ids)
        {
            return AdminResult<IReadOnlyList<MediaState>>.Invalid("mediaIds", "Send 1 to 100 media ids.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var media = await db.Set<Media>().Where(m => ids.Contains(m.Id) && m.Status == MediaStatus.Uploading).ToListAsync(cancellationToken);
        foreach (var item in media)
        {
            var stored = await storage.GetInfoAsync(StorageBucket.Originals, item.OriginalKey, cancellationToken);
            if (stored is null)
            {
                Fail(item, "The upload did not arrive. Try uploading this photo again.");
            }
            else if (stored.SizeBytes != item.SizeBytes)
            {
                Fail(item, "The uploaded file is not the size that was announced. Upload it again.");
            }
            else if (!string.Equals(stored.ContentType, item.ContentType, StringComparison.OrdinalIgnoreCase))
            {
                Fail(item, "The uploaded file is not the type that was announced. Upload it again.");
            }
            else
            {
                item.Status = MediaStatus.Processing;
                item.FailureReason = null;
                await jobs.EnqueueAsync(MediaJobs.ProcessImage, new { mediaId = item.Id }, new JobOptions($"img:{item.Id}", MaxAttempts: 3), cancellationToken);
            }
        }

        audit.Record(ProductAdmin.Actor(actorId), "media.upload_completed", "media", null,
            after: media.Select(m => new { m.Id, status = m.Status.ToString().ToLowerInvariant(), m.FailureReason }).ToArray());
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return AdminResult<IReadOnlyList<MediaState>>.Ok(await StatesAsync(ids, cancellationToken));
    }

    public async Task<IReadOnlyList<MediaState>> StatesAsync(Guid[] ids, CancellationToken cancellationToken = default) =>
        (await db.Set<Media>().AsNoTracking().Where(m => ids.Contains(m.Id)).OrderBy(m => m.SortOrder).ThenBy(m => m.CreatedAt).ToListAsync(cancellationToken))
            .Select(State).ToList();

    /// <summary>The media library: images of one purpose, newest first (deleted ones left out).</summary>
    public async Task<IReadOnlyList<MediaState>> LibraryAsync(MediaPurpose purpose, int limit, CancellationToken cancellationToken = default) =>
        (await db.Set<Media>().AsNoTracking().Where(m => m.Purpose == purpose && m.Status != MediaStatus.Deleted)
            .OrderByDescending(m => m.CreatedAt).Take(limit).ToListAsync(cancellationToken)).Select(State).ToList();

    public async Task<AdminResult<MediaState>> PatchAsync(Guid actorId, Guid id, MediaPatch? patch, CancellationToken cancellationToken = default)
    {
        var media = await db.Set<Media>().FirstOrDefaultAsync(m => m.Id == id && m.Status != MediaStatus.Deleted, cancellationToken);
        if (media is null)
        {
            return AdminResult<MediaState>.NotFound();
        }

        var errors = new Dictionary<string, string[]>();
        if (patch?.Alt is { Length: > 300 })
        {
            errors["alt"] = ["Alt text is at most 300 characters."];
        }

        if (patch?.SortOrder is < 0 or > 1000)
        {
            errors["sortOrder"] = ["Sort order is 0 to 1000."];
        }

        MediaKind? kind = null;
        if (patch?.Kind is not null)
        {
            if (!TryEnum<MediaKind>(patch.Kind, out var parsed))
            {
                errors["kind"] = ["kind is packshot, model, detail or lookbook."];
            }
            else
            {
                kind = parsed;
            }
        }

        if (errors.Count > 0)
        {
            return AdminResult<MediaState>.Invalid(errors);
        }

        var before = new { media.Alt, media.SortOrder, kind = media.Kind.ToString().ToLowerInvariant() };
        media.Alt = patch?.Alt?.Trim() ?? media.Alt;
        media.SortOrder = patch?.SortOrder ?? media.SortOrder;
        media.Kind = kind ?? media.Kind;
        audit.Record(ProductAdmin.Actor(actorId), "media.updated", "media", id.ToString(), before, new { media.Alt, media.SortOrder, kind = media.Kind.ToString().ToLowerInvariant() });
        Changed(media);
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<MediaState>.Ok(State(media));
    }

    /// <summary>Drag to reorder: the photos of one colour in their new order (the first is the card image, the second the hover image).</summary>
    public async Task<AdminResult<IReadOnlyList<MediaState>>> ReorderAsync(Guid actorId, ReorderInput? input, CancellationToken cancellationToken = default)
    {
        if (input?.ProductId is not { } productId || input.MediaIds is not { Length: > 0 } ids)
        {
            return AdminResult<IReadOnlyList<MediaState>>.Invalid("mediaIds", "Send the productId and the photos in their new order.");
        }

        var media = await db.Set<Media>()
            .Where(m => m.ProductId == productId && m.ColourId == input.ColourId && m.Status != MediaStatus.Deleted)
            .ToListAsync(cancellationToken);
        if (media.Count == 0 && !await db.Set<Product>().AnyAsync(p => p.Id == productId, cancellationToken))
        {
            return AdminResult<IReadOnlyList<MediaState>>.NotFound();
        }

        if (ids.Distinct().Count() != ids.Length || !ids.ToHashSet().SetEquals(media.Select(m => m.Id)))
        {
            return AdminResult<IReadOnlyList<MediaState>>.Invalid("mediaIds", "List every photo of this colour exactly once.");
        }

        var before = media.OrderBy(m => m.SortOrder).Select(m => m.Id).ToArray();
        for (var i = 0; i < ids.Length; i++)
        {
            media.Single(m => m.Id == ids[i]).SortOrder = i;
        }

        audit.Record(ProductAdmin.Actor(actorId), "media.reordered", "product", productId.ToString(), new { order = before }, new { order = ids });
        outbox.Enqueue(ProductChangedHandler.Type, new { productId });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<IReadOnlyList<MediaState>>.Ok(await StatesAsync(ids, cancellationToken));
    }

    /// <summary>Marks the photo deleted at once and queues a job that removes its files.</summary>
    public async Task<AdminResult<MediaState>> DeleteAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
    {
        var media = await db.Set<Media>().FirstOrDefaultAsync(m => m.Id == id && m.Status != MediaStatus.Deleted, cancellationToken);
        if (media is null)
        {
            return AdminResult<MediaState>.NotFound();
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        media.Status = MediaStatus.Deleted;
        await jobs.EnqueueAsync(MediaJobs.DeleteObjects, new { originalKey = media.OriginalKey, mediaKeys = MediaKeys(media.VariantKeysJson) }, new JobOptions($"delmedia:{id}", MaxAttempts: 5), cancellationToken);
        audit.Record(ProductAdmin.Actor(actorId), "media.deleted", "media", id.ToString(), new { media.FileName, media.ProductId, media.ColourId });
        Changed(media);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return AdminResult<MediaState>.Ok(State(media));
    }

    /// <summary>Tries processing a failed photo again (for example after a temporary error), if its upload is still there.</summary>
    public async Task<AdminResult<MediaState>> RetryAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
    {
        var media = await db.Set<Media>().FirstOrDefaultAsync(m => m.Id == id && m.Status != MediaStatus.Deleted, cancellationToken);
        if (media is null)
        {
            return AdminResult<MediaState>.NotFound();
        }

        if (media.Status != MediaStatus.Failed)
        {
            return AdminResult<MediaState>.Invalid("status", "Only a failed photo can be retried.");
        }

        if (await storage.GetInfoAsync(StorageBucket.Originals, media.OriginalKey, cancellationToken) is null)
        {
            return AdminResult<MediaState>.Invalid("status", "The original upload is gone. Upload this photo again.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        media.Status = MediaStatus.Processing;
        media.FailureReason = null;
        await jobs.EnqueueAsync(MediaJobs.ProcessImage, new { mediaId = id }, new JobOptions($"img:{id}", MaxAttempts: 3), cancellationToken);
        audit.Record(ProductAdmin.Actor(actorId), "media.retried", "media", id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return AdminResult<MediaState>.Ok(State(media));
    }

    public static string[] MediaKeys(string variantKeysJson)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(variantKeysJson) ? "{}" : variantKeysJson);
        return doc.RootElement.ValueKind != JsonValueKind.Object
            ? []
            : [.. doc.RootElement.EnumerateObject().SelectMany(v => v.Value.ValueKind == JsonValueKind.Object
                ? v.Value.EnumerateObject().Select(f => f.Value.GetString()).OfType<string>()
                : [])];
    }

    private void Changed(Media media)
    {
        if (media.ProductId is { } productId)
        {
            outbox.Enqueue(ProductChangedHandler.Type, new { productId });
        }
    }

    private static void Fail(Media media, string reason)
    {
        media.Status = MediaStatus.Failed;
        media.FailureReason = reason;
    }

    private static string? SafeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var file = Path.GetFileName(name.Replace('\\', '/'));
        return new string([.. file.Where(c => !char.IsControl(c))]).Trim();
    }

    private static bool TryEnum<T>(string text, out T value) where T : struct, Enum =>
        Enum.TryParse(text, ignoreCase: true, out value) && Enum.IsDefined(value) && !int.TryParse(text, out _);

    public static MediaState State(Media m)
    {
        using var keys = JsonDocument.Parse(string.IsNullOrWhiteSpace(m.VariantKeysJson) ? "{}" : m.VariantKeysJson);
        return new MediaState(
            m.Id, m.Purpose.ToString().ToLowerInvariant(), m.ProductId, m.ColourId, m.Kind.ToString().ToLowerInvariant(), m.Status.ToString().ToLowerInvariant(),
            m.Alt, m.SortOrder, keys.RootElement.Clone(), m.Width, m.Height, m.FailureReason, m.FileName, m.Crop?.ToString().ToLowerInvariant(), m.CreatedAt);
    }
}
