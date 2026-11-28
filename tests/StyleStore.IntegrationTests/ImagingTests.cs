using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetVips;
using StyleStore.Catalog;
using StyleStore.Catalog.Admin;
using StyleStore.Imaging;
using StyleStore.Inventory;
using StyleStore.Migrations;
using StyleStore.Persistence;
using StyleStore.Platform;
using StyleStore.Platform.Jobs;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Storage;
using StyleStore.Storage;

namespace StyleStore.IntegrationTests;

/// <summary>The worker's photo processing with real images, real NetVips, the local store and a real database.</summary>
public class ImagingTests : IAsyncLifetime
{
    private sealed class Env : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";

        public string ApplicationName { get; set; } = "worker";

        public string ContentRootPath { get; set; } = "/";

        public IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "stylestore-imaging-" + Guid.NewGuid().ToString("N"));
    private TempDatabase _db = null!;
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        _db = await TempDatabase.CreateAsync();
        await using (var context = CommerceDbContextFactory.Create(_db.ConnectionString))
        {
            await context.Database.MigrateAsync();
        }

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _db.ConnectionString,
            ["Storage:Provider"] = "Local",
            ["Storage:LocalRoot"] = _root,
        }).Build());
        services.AddSingleton<IHostEnvironment>(new Env());
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.None));
        services.AddSingleton<IClock, SystemClock>();
        services.AddPersistence();
        services.AddCatalog();
        services.AddInventory();
        services.AddPlatform();
        services.AddObjectStorage();
        services.AddImaging();
        services.AddJobRunner();
        _services = services.BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await _db.DisposeAsync();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private IObjectStorage Storage => _services.GetRequiredService<IObjectStorage>();

    // ---------- images made for the tests ----------

    private static byte[] Jpeg(int width, int height, double shade = 90, int? orientation = null)
    {
        using var black = Image.Black(width, height, bands: 3);
        using var image = black.Linear([1, 1, 1], [shade, shade + 40, 200]).Cast(Enums.BandFormat.Uchar);
        if (orientation is null)
        {
            return image.JpegsaveBuffer(q: 80);
        }

        using var oriented = image.Mutate(m => m.Set(GValue.GIntType, "orientation", orientation.Value));
        return oriented.JpegsaveBuffer(q: 80);
    }

    private static byte[] TransparentPng(int width, int height)
    {
        using var black = Image.Black(width, height, bands: 4); // RGBA, all zero: fully transparent
        return black.Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Srgb).PngsaveBuffer();
    }

    private static byte[] Tiff(int width, int height)
    {
        using var black = Image.Black(width, height, bands: 3);
        return black.Cast(Enums.BandFormat.Uchar).TiffsaveBuffer();
    }

    // ---------- helpers ----------

    /// <summary>A product with one colour and one photo row in "processing", its original in storage, and a queued job.</summary>
    private async Task<Guid> ArriveAsync(byte[] original, string purpose = "product", string? crop = null)
    {
        var product = Guid.NewGuid();
        var colour = Guid.NewGuid();
        var media = Guid.NewGuid();
        var key = purpose == "product" ? $"p/{product:N}/{media:N}.jpg" : $"{purpose}/{media:N}.jpg";
        await TestDb.ExecAsync(_db.ConnectionString,
            """
            INSERT INTO catalog.products (id, slug, title, product_type, hsn_code) VALUES (@p, @slug, 'Photo test', 'shirt', '6205');
            INSERT INTO catalog.colours (id, product_id, name, swatch_hex) VALUES (@c, @p, 'Navy', '#1F2A44');
            """, ("p", product), ("c", colour), ("slug", $"photo-{product:N}"));
        await TestDb.ExecAsync(_db.ConnectionString,
            "INSERT INTO catalog.media (id, purpose, product_id, colour_id, kind, original_key, status, crop) VALUES (@m, @purpose, @p, @c, 'packshot', @key, 'processing', @crop)",
            ("m", media), ("purpose", purpose), ("p", purpose == "product" ? product : null), ("c", purpose == "product" ? colour : null), ("key", key), ("crop", crop));
        await Storage.PutAsync(StorageBucket.Originals, key, new MemoryStream(original), "image/jpeg");

        using var scope = _services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IJobQueue>().EnqueueAsync(MediaJobs.ProcessImage, new { mediaId = media }, new JobOptions($"img:{media}", MaxAttempts: 3));
        return media;
    }

    private Task RunJobsAsync() => _services.GetRequiredService<JobRunner>().DrainAsync();

    private async Task<(string Status, string? Reason, int? Width, int? Height, JsonElement Keys)> MediaAsync(Guid id) =>
        (await TestDb.QueryAsync(_db.ConnectionString, "SELECT status, failure_reason, width, height, variant_keys::text FROM catalog.media WHERE id = @id",
            r => (r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? (int?)null : r.GetInt32(2), r.IsDBNull(3) ? (int?)null : r.GetInt32(3),
                JsonDocument.Parse(r.GetString(4)).RootElement.Clone()), ("id", id))).Single();

    private async Task<Image> ReadOutputAsync(string key)
    {
        await using var stream = await Storage.OpenReadAsync(StorageBucket.Media, key);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return Image.NewFromBuffer(copy.ToArray());
    }

    // ---------- the tests ----------

    [Fact]
    public async Task A_portrait_photo_becomes_five_sizes_in_AVIF_and_WebP_with_immutable_cache_headers()
    {
        var id = await ArriveAsync(Jpeg(2000, 2500));

        await RunJobsAsync();

        var media = await MediaAsync(id);
        Assert.Equal(("ready", (string?)null, 2000, 2500), (media.Status, media.Reason, media.Width, media.Height));
        Assert.Equal(new[] { "card", "card2x", "detail", "thumb", "zoom" }, media.Keys.EnumerateObject().Select(p => p.Name).Order()); // jsonb keeps its own key order
        foreach (var (name, width) in new[] { ("thumb", 200), ("card", 480), ("card2x", 960), ("detail", 1200), ("zoom", 2000) })
        {
            using var webp = await ReadOutputAsync(media.Keys.GetProperty(name).GetProperty("webp").GetString()!);
            using var avif = await ReadOutputAsync(media.Keys.GetProperty(name).GetProperty("avif").GetString()!);
            Assert.Equal((width, width * 5 / 4), (webp.Width, webp.Height));
            Assert.Equal(width, avif.Width);
            Assert.Equal("webpload_buffer", webp.Get("vips-loader"));
            Assert.Equal("heifload_buffer", avif.Get("vips-loader"));
        }

        var stored = _services.GetRequiredService<LocalObjectStorage>().Find(StorageBucket.Media, media.Keys.GetProperty("card").GetProperty("webp").GetString()!);
        Assert.Equal("public, max-age=31536000, immutable", stored!.Value.CacheControl);
        Assert.Equal(1, await TestDb.ScalarAsync<long>(_db.ConnectionString, "SELECT count(*) FROM platform.outbox_messages WHERE type = 'ProductChanged'"));
    }

    [Fact]
    public async Task A_landscape_photo_is_centre_cropped_to_four_by_five()
    {
        var id = await ArriveAsync(Jpeg(3000, 2000));

        await RunJobsAsync();

        var media = await MediaAsync(id);
        Assert.Equal(("ready", 1600, 2000), (media.Status, media.Width, media.Height));
    }

    [Fact]
    public async Task A_photo_narrower_than_1200_px_fails_with_a_clear_reason()
    {
        var id = await ArriveAsync(Jpeg(1000, 1250));

        await RunJobsAsync();

        var media = await MediaAsync(id);
        Assert.Equal("failed", media.Status);
        Assert.Contains("1000 px wide", media.Reason);
        Assert.Contains("1,200", media.Reason);
    }

    [Fact]
    public async Task A_PDF_renamed_to_photo_jpg_is_rejected_and_shown_as_failed()
    {
        // M3 acceptance check: "Uploading a renamed PDF as photo.jpg is rejected by the worker and shown as failed."
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\ntrailer << /Root 1 0 R >>\n%%EOF");
        var id = await ArriveAsync(pdf);

        await RunJobsAsync();

        var media = await MediaAsync(id);
        Assert.Equal("failed", media.Status);
        Assert.Contains("not a photo", media.Reason);
        Assert.Equal(0, await TestDb.ScalarAsync<long>(_db.ConnectionString, "SELECT count(*) FROM platform.jobs WHERE status <> 'done'")); // no pointless retries
    }

    [Fact]
    public async Task An_image_in_another_format_is_refused()
    {
        var id = await ArriveAsync(Tiff(1500, 2000));

        await RunJobsAsync();

        var media = await MediaAsync(id);
        Assert.Equal("failed", media.Status);
        Assert.Contains("JPEG, PNG or WebP", media.Reason);
    }

    [Fact]
    public async Task A_sideways_phone_photo_is_turned_upright_and_no_metadata_survives()
    {
        var original = Jpeg(2500, 2000, orientation: 6); // stored landscape, "rotate 90°" in EXIF
        using (var check = Image.NewFromBuffer(original))
        {
            Assert.Equal(6, (int)check.Get("orientation"));
            Assert.True(check.Contains("exif-data"));
        }

        var id = await ArriveAsync(original);
        await RunJobsAsync();

        var media = await MediaAsync(id);
        Assert.Equal(("ready", 2000, 2500), (media.Status, media.Width, media.Height));
        using var zoom = await ReadOutputAsync(media.Keys.GetProperty("zoom").GetProperty("webp").GetString()!);
        Assert.False(zoom.Contains("exif-data"));
        Assert.False(zoom.Contains("orientation") && (int)zoom.Get("orientation") != 1);
    }

    [Fact]
    public async Task Transparency_is_put_on_white()
    {
        var id = await ArriveAsync(TransparentPng(1600, 2000));

        await RunJobsAsync();

        var media = await MediaAsync(id);
        Assert.Equal("ready", media.Status);
        using var card = await ReadOutputAsync(media.Keys.GetProperty("card").GetProperty("webp").GetString()!);
        Assert.Equal(3, card.Bands);
        Assert.All(card.Getpoint(10, 10), value => Assert.True(value > 245, $"expected white, got {value}"));
    }

    [Fact]
    public async Task A_desktop_banner_is_cropped_wide()
    {
        var id = await ArriveAsync(Jpeg(2400, 2000), purpose: "banner", crop: "desktop");

        await RunJobsAsync();

        var media = await MediaAsync(id);
        Assert.Equal(("ready", 2400, 1350), (media.Status, media.Width, media.Height));
        Assert.Equal(new[] { "large", "medium", "small", "thumb" }, media.Keys.EnumerateObject().Select(p => p.Name).Order());
        Assert.StartsWith("banner/", media.Keys.GetProperty("large").GetProperty("webp").GetString());
    }

    [Fact]
    public async Task The_same_original_gives_the_same_content_hashed_keys()
    {
        var bytes = Jpeg(1600, 2000, shade: 33);
        var a = await ArriveAsync(bytes);
        var b = await ArriveAsync(bytes);
        var other = await ArriveAsync(Jpeg(1600, 2000, shade: 120)); // close shades of a flat colour can encode to identical JPEG bytes

        await RunJobsAsync();

        string Hash(JsonElement keys) => Path.GetFileName(keys.GetProperty("card").GetProperty("webp").GetString()!).Split('-')[0];
        Assert.Equal(Hash((await MediaAsync(a)).Keys), Hash((await MediaAsync(b)).Keys));
        Assert.NotEqual(Hash((await MediaAsync(a)).Keys), Hash((await MediaAsync(other)).Keys));
    }

    [Fact]
    public async Task A_missing_original_is_retried_and_the_last_attempt_marks_the_photo_failed()
    {
        var id = await ArriveAsync(Jpeg(1600, 2000));
        await Storage.DeleteAsync(StorageBucket.Originals, await TestDb.ScalarAsync<string>(_db.ConnectionString, "SELECT original_key FROM catalog.media WHERE id = @id", ("id", id)));
        using var scope = _services.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<ProcessImageHandler>();
        var payload = JsonSerializer.Serialize(new { mediaId = id });

        await Assert.ThrowsAnyAsync<Exception>(() => handler.HandleAsync(new JobContext(Guid.NewGuid(), payload, 1), default));
        Assert.Equal("processing", (await MediaAsync(id)).Status);

        await handler.HandleAsync(new JobContext(Guid.NewGuid(), payload, ProcessImageHandler.MaxAttempts), default);
        var media = await MediaAsync(id);
        Assert.Equal("failed", media.Status);
        Assert.Contains("kept failing", media.Reason);
    }

    [Fact]
    public async Task A_photo_deleted_before_processing_is_left_alone()
    {
        var id = await ArriveAsync(Jpeg(1600, 2000));
        await TestDb.ExecAsync(_db.ConnectionString, "UPDATE catalog.media SET status = 'deleted' WHERE id = @id", ("id", id));

        await RunJobsAsync();

        Assert.Equal("deleted", (await MediaAsync(id)).Status);
        Assert.False(Directory.Exists(Path.Combine(_root, "media")) && Directory.EnumerateFiles(Path.Combine(_root, "media"), "*", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public async Task Deleting_a_processed_photo_removes_its_original_and_every_size()
    {
        var id = await ArriveAsync(Jpeg(1600, 2000));
        await RunJobsAsync();
        var media = await MediaAsync(id);
        var original = await TestDb.ScalarAsync<string>(_db.ConnectionString, "SELECT original_key FROM catalog.media WHERE id = @id", ("id", id));
        var keys = MediaAdmin.MediaKeys(media.Keys.GetRawText());
        Assert.Equal(10, keys.Length);

        using (var scope = _services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IJobQueue>().EnqueueAsync(MediaJobs.DeleteObjects, new { originalKey = original, mediaKeys = keys });
        }

        await RunJobsAsync();

        Assert.Null(await Storage.GetInfoAsync(StorageBucket.Originals, original));
        foreach (var key in keys)
        {
            Assert.Null(await Storage.GetInfoAsync(StorageBucket.Media, key));
        }
    }
}
