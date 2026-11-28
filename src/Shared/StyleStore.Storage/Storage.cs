using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Storage;

namespace StyleStore.Storage;

/// <summary>Configuration: section "Storage" picks the provider, section "R2" holds the Cloudflare settings (.env.example).</summary>
public sealed class StorageOptions
{
    public const string Section = "Storage";

    /// <summary>"Local" (a folder; Development and Testing only) or "R2". Empty means Local in Development and Testing, an error elsewhere.</summary>
    public string Provider { get; set; } = "";

    /// <summary>Folder for the local store. Default: "stylestore-storage" in the temp folder, shared by the API and the worker.</summary>
    public string LocalRoot { get; set; } = "";

    public string ResolvedLocalRoot => string.IsNullOrWhiteSpace(LocalRoot)
        ? Path.Combine(Path.GetTempPath(), "stylestore-storage")
        : Path.GetFullPath(LocalRoot);
}

public sealed class R2Options
{
    public const string Section = "R2";

    public string AccountId { get; set; } = "";

    public string AccessKeyId { get; set; } = "";

    public string SecretAccessKey { get; set; } = "";

    public string OriginalsBucket { get; set; } = "";

    public string MediaBucket { get; set; } = "";

    public string PrivateBucket { get; set; } = "";

    /// <summary>Override for tests or S3-compatible stores; normally https://{AccountId}.r2.cloudflarestorage.com.</summary>
    public string ServiceUrl { get; set; } = "";
}

/// <summary>Checks storage settings at start-up: a production deploy without R2 settings fails at once.</summary>
public sealed class StorageOptionsValidator(IHostEnvironment environment, IOptions<R2Options> r2) : IValidateOptions<StorageOptions>
{
    public static bool IsLocal(IHostEnvironment environment) => environment.IsDevelopment() || environment.IsEnvironment("Testing");

    public static string EffectiveProvider(StorageOptions options, IHostEnvironment environment) =>
        !string.IsNullOrWhiteSpace(options.Provider) ? options.Provider.Trim() : IsLocal(environment) ? "Local" : "";

    public ValidateOptionsResult Validate(string? name, StorageOptions options)
    {
        var provider = EffectiveProvider(options, environment);
        if (provider.Equals("Local", StringComparison.OrdinalIgnoreCase))
        {
            return IsLocal(environment)
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail("Storage:Provider=Local keeps photos on this machine's disk and is only allowed in Development. Use R2.");
        }

        if (provider.Equals("R2", StringComparison.OrdinalIgnoreCase))
        {
            var settings = r2.Value;
            var missing = new List<string>();
            void Need(string value, string variable)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    missing.Add(variable);
                }
            }

            Need(settings.AccountId, "R2__AccountId");
            Need(settings.AccessKeyId, "R2__AccessKeyId");
            Need(settings.SecretAccessKey, "R2__SecretAccessKey");
            Need(settings.OriginalsBucket, "R2__OriginalsBucket");
            Need(settings.MediaBucket, "R2__MediaBucket");
            return missing.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail("Storage:Provider=R2 needs " + string.Join(", ", missing) + ".");
        }

        return ValidateOptionsResult.Fail(
            string.IsNullOrEmpty(provider) ? "Storage__Provider is not set. Set it to R2 (Local is only for Development)." : $"Storage__Provider '{provider}' is not known. Use R2 or Local.");
    }
}

/// <summary>
/// Cloudflare R2 through its S3-compatible API. Presigned PUT URLs sign the key and the content type. R2 has no POST
/// policies, so the size cannot be part of the URL; callers check the stored size afterwards (media complete does).
/// </summary>
public sealed class R2ObjectStorage : IObjectStorage, IDisposable
{
    private readonly AmazonS3Client _s3;
    private readonly R2Options _options;
    private readonly IClock _clock;

    public R2ObjectStorage(IOptions<R2Options> options, IClock clock)
    {
        _options = options.Value;
        _clock = clock;
        var serviceUrl = string.IsNullOrWhiteSpace(_options.ServiceUrl) ? $"https://{_options.AccountId}.r2.cloudflarestorage.com" : _options.ServiceUrl;
        _s3 = new AmazonS3Client(
            new BasicAWSCredentials(_options.AccessKeyId, _options.SecretAccessKey),
            new AmazonS3Config
            {
                ServiceURL = serviceUrl,
                ForcePathStyle = true,
                AuthenticationRegion = "auto",
                // R2 does not accept the SDK's newer default checksum headers on every request.
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            });
    }

    public async Task<PresignedUpload> PresignUploadAsync(
        StorageBucket bucket, string key, string contentType, long sizeBytes, TimeSpan validFor, CancellationToken cancellationToken = default)
    {
        var expires = _clock.UtcNow + validFor;
        var url = await _s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = Bucket(bucket),
            Key = StorageKeys.Check(key),
            Verb = HttpVerb.PUT,
            Expires = expires.UtcDateTime,
            ContentType = contentType,
            Protocol = Protocol.HTTPS,
        });
        return new PresignedUpload(url, new Dictionary<string, string> { ["Content-Type"] = contentType }, expires);
    }

    public async Task<StoredObjectInfo?> GetInfoAsync(StorageBucket bucket, string key, CancellationToken cancellationToken = default)
    {
        try
        {
            var metadata = await _s3.GetObjectMetadataAsync(Bucket(bucket), StorageKeys.Check(key), cancellationToken);
            return new StoredObjectInfo(metadata.ContentLength, metadata.Headers.ContentType);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<Stream> OpenReadAsync(StorageBucket bucket, string key, CancellationToken cancellationToken = default)
    {
        var response = await _s3.GetObjectAsync(Bucket(bucket), StorageKeys.Check(key), cancellationToken);
        return response.ResponseStream;
    }

    public async Task PutAsync(
        StorageBucket bucket, string key, Stream content, string contentType, string? cacheControl = null, CancellationToken cancellationToken = default)
    {
        var request = new PutObjectRequest
        {
            BucketName = Bucket(bucket),
            Key = StorageKeys.Check(key),
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false,
        };
        if (cacheControl is not null)
        {
            request.Headers.CacheControl = cacheControl;
        }

        await _s3.PutObjectAsync(request, cancellationToken);
    }

    public async Task DeleteAsync(StorageBucket bucket, string key, CancellationToken cancellationToken = default) =>
        await _s3.DeleteObjectAsync(Bucket(bucket), StorageKeys.Check(key), cancellationToken);

    public void Dispose() => _s3.Dispose();

    private string Bucket(StorageBucket bucket) => bucket switch
    {
        StorageBucket.Originals => _options.OriginalsBucket,
        StorageBucket.Media => _options.MediaBucket,
        _ => string.IsNullOrWhiteSpace(_options.PrivateBucket) ? throw new InvalidOperationException("R2__PrivateBucket is not set.") : _options.PrivateBucket,
    };
}

/// <summary>
/// Development and tests: objects are files under {root}/{bucket}/{key}, with the content type and cache header beside them.
/// Uploads go to the API's own dev-storage endpoint with a signed, expiring token that fixes the key, type and size.
/// </summary>
public sealed class LocalObjectStorage(IOptions<StorageOptions> options, IClock clock, LocalUploadTokens tokens) : IObjectStorage
{
    public const string UploadPath = "/api/v1/dev-storage/";

    private string Root => options.Value.ResolvedLocalRoot;

    public Task<PresignedUpload> PresignUploadAsync(
        StorageBucket bucket, string key, string contentType, long sizeBytes, TimeSpan validFor, CancellationToken cancellationToken = default)
    {
        var expires = clock.UtcNow + validFor;
        var token = tokens.Create(new LocalUploadTokens.Grant(bucket, StorageKeys.Check(key), contentType, sizeBytes, expires.ToUnixTimeSeconds()));
        return Task.FromResult(new PresignedUpload(UploadPath + token, new Dictionary<string, string> { ["Content-Type"] = contentType }, expires));
    }

    public Task<StoredObjectInfo?> GetInfoAsync(StorageBucket bucket, string key, CancellationToken cancellationToken = default)
    {
        var path = PathFor(bucket, key);
        if (!File.Exists(path))
        {
            return Task.FromResult<StoredObjectInfo?>(null);
        }

        var meta = ReadMeta(path);
        return Task.FromResult<StoredObjectInfo?>(new StoredObjectInfo(new FileInfo(path).Length, meta.ContentType));
    }

    public Task<Stream> OpenReadAsync(StorageBucket bucket, string key, CancellationToken cancellationToken = default)
    {
        var path = PathFor(bucket, key);
        return File.Exists(path)
            ? Task.FromResult<Stream>(File.OpenRead(path))
            : throw new FileNotFoundException($"No object '{key}' in {bucket}.");
    }

    public async Task PutAsync(
        StorageBucket bucket, string key, Stream content, string contentType, string? cacheControl = null, CancellationToken cancellationToken = default)
    {
        var path = PathFor(bucket, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await using (var file = File.Create(temp))
        {
            await content.CopyToAsync(file, cancellationToken);
        }

        await File.WriteAllTextAsync(path + ".meta", JsonSerializer.Serialize(new Meta(contentType, cacheControl)), cancellationToken);
        File.Move(temp, path, overwrite: true);
    }

    public Task DeleteAsync(StorageBucket bucket, string key, CancellationToken cancellationToken = default)
    {
        var path = PathFor(bucket, key);
        File.Delete(path);
        File.Delete(path + ".meta");
        return Task.CompletedTask;
    }

    /// <summary>The file and its metadata, for the dev media endpoint. Null when missing.</summary>
    public (string Path, string ContentType, string? CacheControl)? Find(StorageBucket bucket, string key)
    {
        if (!StorageKeys.IsValid(key))
        {
            return null;
        }

        var path = PathFor(bucket, key);
        if (!File.Exists(path))
        {
            return null;
        }

        var meta = ReadMeta(path);
        return (path, meta.ContentType ?? "application/octet-stream", meta.CacheControl);
    }

    private string PathFor(StorageBucket bucket, string key)
    {
        var root = Path.GetFullPath(Path.Combine(Root, bucket.ToString().ToLowerInvariant()));
        var path = Path.GetFullPath(Path.Combine(root, StorageKeys.Check(key)));
        // Belt and braces on top of the key check: never leave the bucket folder.
        return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? path
            : throw new ArgumentException($"'{key}' is not a valid storage key.", nameof(key));
    }

    private static Meta ReadMeta(string path) =>
        File.Exists(path + ".meta") ? JsonSerializer.Deserialize<Meta>(File.ReadAllText(path + ".meta")) ?? new Meta(null, null) : new Meta(null, null);

    private sealed record Meta(string? ContentType, string? CacheControl);
}

/// <summary>Signs and checks local upload grants with a random per-process key (tokens simply stop working after a restart).</summary>
public sealed class LocalUploadTokens
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    public sealed record Grant(StorageBucket Bucket, string Key, string ContentType, long SizeBytes, long ExpiresUnix);

    public string Create(Grant grant)
    {
        var payload = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(grant));
        return payload + "." + WebEncoders.Base64UrlEncode(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(payload)));
    }

    public Grant? Read(string token, long nowUnix)
    {
        var parts = token.Split('.');
        if (parts.Length != 2 || token.Length > 2000)
        {
            return null;
        }

        try
        {
            var expected = HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(parts[0]));
            if (!CryptographicOperations.FixedTimeEquals(expected, WebEncoders.Base64UrlDecode(parts[1])))
            {
                return null;
            }

            var grant = JsonSerializer.Deserialize<Grant>(WebEncoders.Base64UrlDecode(parts[0]));
            return grant is not null && grant.ExpiresUnix >= nowUnix ? grant : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }
}
