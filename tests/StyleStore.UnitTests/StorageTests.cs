using System.Text;
using System.Web;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Storage;
using StyleStore.Storage;

namespace StyleStore.UnitTests;

public class StorageTests : IDisposable
{
    private sealed class Clock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "api";

        public string ContentRootPath { get; set; } = "/";

        public IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "stylestore-storage-test-" + Guid.NewGuid().ToString("N"));
    private readonly Clock _clock = new();
    private readonly LocalUploadTokens _tokens = new();

    private LocalObjectStorage Local() => new(Options.Create(new StorageOptions { LocalRoot = _root }), _clock, _tokens);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData("p/123/abc.jpg", true)]
    [InlineData("p/123/colour-1/hash-card.avif", true)]
    [InlineData("banner/x_y.webp", true)]
    [InlineData("../etc/passwd", false)]
    [InlineData("p/../../x", false)]
    [InlineData("/absolute", false)]
    [InlineData("p//double", false)]
    [InlineData("p/trailing/", false)]
    [InlineData("p/space name.jpg", false)]
    [InlineData("p\\backslash.jpg", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_plain_relative_keys_are_allowed(string? key, bool valid)
    {
        Assert.Equal(valid, StorageKeys.IsValid(key));
    }

    [Fact]
    public async Task The_local_store_keeps_content_type_and_size_and_deletes_quietly()
    {
        var storage = Local();
        var bytes = Encoding.UTF8.GetBytes("hello image");

        await storage.PutAsync(StorageBucket.Media, "p/1/a.webp", new MemoryStream(bytes), "image/webp", "public, max-age=31536000, immutable");

        var info = await storage.GetInfoAsync(StorageBucket.Media, "p/1/a.webp");
        Assert.Equal(new StoredObjectInfo(bytes.Length, "image/webp"), info);
        await using (var read = await storage.OpenReadAsync(StorageBucket.Media, "p/1/a.webp"))
        {
            using var copy = new MemoryStream();
            await read.CopyToAsync(copy);
            Assert.Equal(bytes, copy.ToArray());
        }

        Assert.Null(await storage.GetInfoAsync(StorageBucket.Originals, "p/1/a.webp")); // buckets are separate
        await storage.DeleteAsync(StorageBucket.Media, "p/1/a.webp");
        await storage.DeleteAsync(StorageBucket.Media, "p/1/a.webp");
        Assert.Null(await storage.GetInfoAsync(StorageBucket.Media, "p/1/a.webp"));
    }

    [Fact]
    public async Task The_local_store_refuses_keys_that_would_leave_its_folder()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Local().PutAsync(StorageBucket.Media, "../outside.txt", new MemoryStream([1]), "text/plain"));
        Assert.Null(Local().Find(StorageBucket.Media, "../../secrets"));
    }

    [Fact]
    public async Task A_local_upload_grant_carries_the_key_type_size_and_expiry_and_cannot_be_altered()
    {
        var presigned = await Local().PresignUploadAsync(StorageBucket.Originals, "p/1/m.jpg", "image/jpeg", 1234, TimeSpan.FromMinutes(10));
        var token = presigned.Url[LocalObjectStorage.UploadPath.Length..];

        var grant = _tokens.Read(token, _clock.UtcNow.ToUnixTimeSeconds());
        Assert.Equal(new LocalUploadTokens.Grant(StorageBucket.Originals, "p/1/m.jpg", "image/jpeg", 1234, _clock.UtcNow.AddMinutes(10).ToUnixTimeSeconds()), grant);
        Assert.Equal("image/jpeg", presigned.Headers["Content-Type"]);

        Assert.Null(_tokens.Read(token, _clock.UtcNow.AddMinutes(11).ToUnixTimeSeconds())); // expired
        Assert.Null(_tokens.Read(token[..^2] + (token[^1] == 'A' ? "BB" : "AA"), _clock.UtcNow.ToUnixTimeSeconds())); // tampered
        Assert.Null(new LocalUploadTokens().Read(token, _clock.UtcNow.ToUnixTimeSeconds())); // another process's key
        Assert.Null(_tokens.Read("garbage", _clock.UtcNow.ToUnixTimeSeconds()));
    }

    [Fact]
    public async Task An_R2_presigned_url_is_for_one_bucket_key_and_content_type_for_ten_minutes()
    {
        using var r2 = new R2ObjectStorage(
            Options.Create(new R2Options { AccountId = "acct123", AccessKeyId = "AKID", SecretAccessKey = "secret", OriginalsBucket = "style-originals", MediaBucket = "style-media" }),
            new Clock { UtcNow = DateTimeOffset.UtcNow });

        var presigned = await r2.PresignUploadAsync(StorageBucket.Originals, "p/42/m1.jpg", "image/jpeg", 100, TimeSpan.FromMinutes(10));

        var uri = new Uri(presigned.Url);
        Assert.Equal("https", uri.Scheme);
        Assert.Equal("acct123.r2.cloudflarestorage.com", uri.Host);
        Assert.Equal("/style-originals/p/42/m1.jpg", uri.AbsolutePath);
        var query = HttpUtility.ParseQueryString(uri.Query);
        // The SDK works the seconds out from its own clock when it signs, so a second may tick by in between.
        Assert.InRange(int.Parse(query["X-Amz-Expires"]!, System.Globalization.CultureInfo.InvariantCulture), 599, 600);
        Assert.Contains("content-type", query["X-Amz-SignedHeaders"]);
        Assert.Contains("/auto/s3/aws4_request", query["X-Amz-Credential"]);
        Assert.False(string.IsNullOrEmpty(query["X-Amz-Signature"]));
        Assert.Equal("image/jpeg", presigned.Headers["Content-Type"]);
    }

    [Theory]
    [InlineData("Development", "", true)]
    [InlineData("Testing", "Local", true)]
    [InlineData("Production", "", false)]
    [InlineData("Production", "Local", false)]
    [InlineData("Staging", "Local", false)]
    [InlineData("Development", "Dropbox", false)]
    public void Start_up_validation_allows_the_local_store_only_on_a_developer_machine(string environment, string provider, bool ok)
    {
        var validator = new StorageOptionsValidator(new Env(environment), Options.Create(new R2Options()));

        Assert.Equal(ok, validator.Validate(null, new StorageOptions { Provider = provider }).Succeeded);
    }

    [Fact]
    public void R2_needs_its_account_keys_and_buckets_and_names_what_is_missing()
    {
        var missing = new StorageOptionsValidator(new Env("Production"), Options.Create(new R2Options { AccountId = "a" }))
            .Validate(null, new StorageOptions { Provider = "R2" }).FailureMessage;

        Assert.Contains("R2__AccessKeyId", missing);
        Assert.Contains("R2__OriginalsBucket", missing);
        Assert.DoesNotContain("R2__AccountId", missing);

        var complete = new StorageOptionsValidator(new Env("Production"), Options.Create(new R2Options
        {
            AccountId = "a",
            AccessKeyId = "k",
            SecretAccessKey = "s",
            OriginalsBucket = "o",
            MediaBucket = "m",
        }));
        Assert.True(complete.Validate(null, new StorageOptions { Provider = "R2" }).Succeeded);
    }
}
