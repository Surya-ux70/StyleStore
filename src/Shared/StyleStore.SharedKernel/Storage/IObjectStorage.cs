using System.Text.RegularExpressions;

namespace StyleStore.SharedKernel.Storage;

/// <summary>The buckets (LLD section 18): uploaded originals (private), processed public media, and private documents (invoices).</summary>
public enum StorageBucket
{
    Originals,
    Media,
    Private,
}

/// <summary>
/// Where the browser sends the file: PUT to <see cref="Url"/> with exactly these <see cref="Headers"/>. The URL may be relative
/// (the local development store), in which case it is on the API's own origin.
/// </summary>
public sealed record PresignedUpload(string Url, IReadOnlyDictionary<string, string> Headers, DateTimeOffset ExpiresAt);

public sealed record StoredObjectInfo(long SizeBytes, string? ContentType);

/// <summary>
/// Object storage (Cloudflare R2 in staging and production, a local folder in development and tests). Keys look like
/// "p/{productId}/{mediaId}.jpg": letters, digits, '/', '.', '_' and '-' only, never starting with '/' or containing "..".
/// </summary>
public interface IObjectStorage
{
    /// <summary>A URL the browser can PUT one file to, for this key and content type only, until it expires.</summary>
    Task<PresignedUpload> PresignUploadAsync(
        StorageBucket bucket, string key, string contentType, long sizeBytes, TimeSpan validFor, CancellationToken cancellationToken = default);

    /// <summary>Size and type of a stored object, or null when there is none.</summary>
    Task<StoredObjectInfo?> GetInfoAsync(StorageBucket bucket, string key, CancellationToken cancellationToken = default);

    Task<Stream> OpenReadAsync(StorageBucket bucket, string key, CancellationToken cancellationToken = default);

    Task PutAsync(
        StorageBucket bucket, string key, Stream content, string contentType, string? cacheControl = null, CancellationToken cancellationToken = default);

    /// <summary>Removes an object; removing one that is not there is not an error.</summary>
    Task DeleteAsync(StorageBucket bucket, string key, CancellationToken cancellationToken = default);
}

public static partial class StorageKeys
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9/._-]{0,500}$")]
    private static partial Regex Allowed();

    public static bool IsValid(string? key) =>
        key is not null && Allowed().IsMatch(key) && !key.Contains("..", StringComparison.Ordinal) && !key.Contains("//", StringComparison.Ordinal) && !key.EndsWith('/');

    public static string Check(string key) =>
        IsValid(key) ? key : throw new ArgumentException($"'{key}' is not a valid storage key.", nameof(key));
}
