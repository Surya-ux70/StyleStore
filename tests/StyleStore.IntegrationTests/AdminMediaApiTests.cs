using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using StyleStore.Identity.Domain;

namespace StyleStore.IntegrationTests;

/// <summary>Photo upload through the API: presign, PUT to storage (the local stand-in for R2), complete, manage and roles.</summary>
[Collection(PostgresCollection.Name)]
public class AdminMediaApiTests(PostgresFixture db)
{
    private const string Media = "/api/v1/admin/media";

    private static readonly byte[] FakeJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6];

    private async Task<Browser> SignedIn(AuthApi api, AdminRole role = AdminRole.Merchandiser)
    {
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, role);
        var browser = api.NewBrowser();
        await browser.SignInAdminAsync(admin, api.Clock);
        return browser;
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        Assert.True(response.StatusCode == status, $"expected {(int)status}, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await Browser.ReadAsync(response);
    }

    private static async Task<JsonElement> Errors(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"expected 400, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await Browser.ReadAsync(response)).GetProperty("errors");
    }

    private static async Task<(string ProductId, Guid Colour)> ProductWithColourAsync(Browser browser)
    {
        var product = await Ok(await browser.PostAsync("/api/v1/admin/products",
            new { title = $"Photo Shirt {Guid.NewGuid():N}", productType = "shirt", attributes = new { fit = "Slim", material = "Linen" } }), HttpStatusCode.Created);
        var id = product.GetProperty("id").GetString()!;
        var withColour = await Ok(await browser.PostAsync($"/api/v1/admin/products/{id}/colours", new { name = "Navy", swatchHex = "#1F2A44" }), HttpStatusCode.Created);
        return (id, withColour.GetProperty("colours")[0].GetProperty("id").GetGuid());
    }

    private static async Task<List<JsonElement>> PresignAsync(Browser browser, string productId, Guid colour, int count, long size, string type = "image/jpeg")
    {
        var files = Enumerable.Range(1, count).Select(n => new { fileName = $"C:\\shoot\\navy-{n}.jpg", contentType = type, sizeBytes = size }).ToArray();
        var result = await Ok(await browser.PostAsync($"{Media}/presign", new { purpose = "product", productId, colourId = colour, files }));
        return [.. result.GetProperty("items").EnumerateArray()];
    }

    private static async Task<HttpStatusCode> UploadAsync(AuthApi api, JsonElement presigned, byte[] body)
    {
        using var client = api.NewBrowserClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, presigned.GetProperty("uploadUrl").GetString()) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(presigned.GetProperty("headers").GetProperty("Content-Type").GetString()!);
        return (await client.SendAsync(request)).StatusCode;
    }

    [Fact]
    public async Task Presign_upload_complete_queues_processing_one_job_per_photo()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (productId, colour) = await ProductWithColourAsync(browser);

        var presigned = await PresignAsync(browser, productId, colour, 3, FakeJpeg.Length);
        Assert.Equal(3, presigned.Count);
        Assert.All(presigned, p => Assert.True(p.GetProperty("expiresAt").GetDateTimeOffset() <= api.Clock.UtcNow.AddMinutes(10)));
        foreach (var item in presigned)
        {
            Assert.Equal(HttpStatusCode.OK, await UploadAsync(api, item, FakeJpeg));
        }

        var ids = presigned.Select(p => p.GetProperty("mediaId").GetGuid()).ToArray();
        var completed = await Ok(await browser.PostAsync($"{Media}/complete", new { mediaIds = ids }));

        Assert.All(completed.GetProperty("items").EnumerateArray(), m => Assert.Equal("processing", m.GetProperty("status").GetString()));
        Assert.Equal(3, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.jobs WHERE type = 'ProcessImage' AND dedupe_key = ANY(@k)",
            ("k", ids.Select(i => $"img:{i}").ToArray())));
        var keys = await TestDb.QueryAsync(db.ConnectionString, "SELECT original_key, file_name, sort_order FROM catalog.media WHERE id = ANY(@ids) ORDER BY sort_order",
            r => (r.GetString(0), r.GetString(1), r.GetInt32(2)), ("ids", ids));
        Assert.All(keys, k => Assert.StartsWith($"p/{Guid.Parse(productId):N}/", k.Item1));
        Assert.Equal(("navy-1.jpg", 0), (keys[0].Item2, keys[0].Item3)); // only the file name is kept, in upload order
    }

    [Fact]
    public async Task An_upload_that_never_arrived_or_came_in_a_different_size_is_marked_failed_with_a_reason()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (productId, colour) = await ProductWithColourAsync(browser);
        var presigned = await PresignAsync(browser, productId, colour, 2, FakeJpeg.Length);
        // The first is never uploaded. The second is uploaded as announced, then its announced size is changed in the database:
        // the same mismatch R2 would let through, since R2 presigned URLs cannot fix the size.
        Assert.Equal(HttpStatusCode.OK, await UploadAsync(api, presigned[1], FakeJpeg));
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE catalog.media SET size_bytes = 999 WHERE id = @id", ("id", presigned[1].GetProperty("mediaId").GetGuid()));

        var completed = (await Ok(await browser.PostAsync($"{Media}/complete", new { mediaIds = presigned.Select(p => p.GetProperty("mediaId").GetGuid()) })))
            .GetProperty("items").EnumerateArray().ToList();

        Assert.All(completed, m => Assert.Equal("failed", m.GetProperty("status").GetString()));
        Assert.Contains(completed, m => m.GetProperty("failureReason").GetString()!.Contains("did not arrive"));
        Assert.Contains(completed, m => m.GetProperty("failureReason").GetString()!.Contains("size"));
    }

    [Theory]
    [InlineData("application/pdf", 1000, "files[0].contentType")]
    [InlineData("image/gif", 1000, "files[0].contentType")]
    [InlineData("image/jpeg", 26214401, "files[0].sizeBytes")]
    [InlineData("image/jpeg", 0, "files[0].sizeBytes")]
    public async Task Only_JPEG_PNG_and_WebP_under_25_MB_can_be_presigned(string type, long size, string field)
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (productId, colour) = await ProductWithColourAsync(browser);

        var errors = await Errors(await browser.PostAsync($"{Media}/presign",
            new { purpose = "product", productId, colourId = colour, files = new[] { new { fileName = "x", contentType = type, sizeBytes = size } } }));

        Assert.True(errors.TryGetProperty(field, out _), errors.ToString());
    }

    [Fact]
    public async Task Product_photos_need_the_product_s_own_colour_and_library_images_need_no_product()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (productId, _) = await ProductWithColourAsync(browser);
        var (_, otherColour) = await ProductWithColourAsync(browser);
        var file = new[] { new { fileName = "hero.jpg", contentType = "image/jpeg", sizeBytes = 1000L } };

        Assert.True((await Errors(await browser.PostAsync($"{Media}/presign", new { purpose = "product", productId, colourId = otherColour, files = file }))).TryGetProperty("colourId", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Media}/presign", new { purpose = "product", files = file }))).TryGetProperty("productId", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Media}/presign", new { purpose = "product", productId, colourId = otherColour, files = Array.Empty<object>() }))).TryGetProperty("files", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Media}/presign", new { purpose = "poster", files = file }))).TryGetProperty("purpose", out _));

        var banner = await Ok(await browser.PostAsync($"{Media}/presign", new { purpose = "banner", crop = "mobile", files = file }));
        var bannerId = banner.GetProperty("items")[0].GetProperty("mediaId").GetGuid();
        var library = await Ok(await browser.GetAsync($"{Media}?purpose=banner"));
        var listed = library.GetProperty("items").EnumerateArray().Single(m => m.GetProperty("id").GetGuid() == bannerId);
        Assert.Equal("mobile", listed.GetProperty("crop").GetString());
        Assert.StartsWith("banner/", await TestDb.ScalarAsync<string>(db.ConnectionString, "SELECT original_key FROM catalog.media WHERE id = @id", ("id", bannerId)));
    }

    [Fact]
    public async Task Photos_can_be_described_reordered_deleted_and_polled_by_id()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (productId, colour) = await ProductWithColourAsync(browser);
        var ids = (await PresignAsync(browser, productId, colour, 3, 1000)).Select(p => p.GetProperty("mediaId").GetGuid()).ToArray();

        var described = await Ok(await browser.PatchAsync($"{Media}/{ids[0]}", new { alt = "Navy oxford shirt, front", kind = "model" }));
        Assert.Equal(("Navy oxford shirt, front", "model"), (described.GetProperty("alt").GetString(), described.GetProperty("kind").GetString()));

        var reordered = await Ok(await browser.PostAsync($"{Media}/reorder", new { productId, colourId = colour, mediaIds = new[] { ids[2], ids[0], ids[1] } }));
        Assert.Equal(new[] { ids[2], ids[0], ids[1] }, reordered.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("id").GetGuid()));
        Assert.True((await Errors(await browser.PostAsync($"{Media}/reorder", new { productId, colourId = colour, mediaIds = new[] { ids[0] } }))).TryGetProperty("mediaIds", out _));

        var deleted = await Ok(await browser.SendAsync(HttpMethod.Delete, $"{Media}/{ids[1]}"));
        Assert.Equal("deleted", deleted.GetProperty("status").GetString());
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.jobs WHERE type = 'DeleteMediaObjects' AND dedupe_key = @k", ("k", $"delmedia:{ids[1]}")));
        var product = await Ok(await browser.GetAsync($"/api/v1/admin/products/{productId}"));
        Assert.DoesNotContain(product.GetProperty("media").EnumerateArray(), m => m.GetProperty("id").GetGuid() == ids[1]);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.SendAsync(HttpMethod.Delete, $"{Media}/{ids[1]}")).StatusCode);

        var polled = await Ok(await browser.GetAsync($"{Media}?ids={string.Join(',', ids)}"));
        Assert.Equal(3, polled.GetProperty("items").GetArrayLength());
        Assert.True((await Errors(await browser.GetAsync($"{Media}?ids=not-a-guid"))).TryGetProperty("ids", out _));
        Assert.True(await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action IN ('media.updated','media.reordered','media.deleted') AND (entity_id = ANY(@ids) OR entity_id = @p)",
            ("ids", ids.Select(i => i.ToString()).ToArray()), ("p", productId)) >= 3);
    }

    [Fact]
    public async Task A_failed_photo_can_be_retried_while_its_upload_exists()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (productId, colour) = await ProductWithColourAsync(browser);
        var presigned = await PresignAsync(browser, productId, colour, 2, FakeJpeg.Length);
        await UploadAsync(api, presigned[0], FakeJpeg);
        var withUpload = presigned[0].GetProperty("mediaId").GetGuid();
        var withoutUpload = presigned[1].GetProperty("mediaId").GetGuid();
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE catalog.media SET status = 'failed', failure_reason = 'temporary error' WHERE id = ANY(@ids)", ("ids", new[] { withUpload, withoutUpload }));

        Assert.Equal("processing", (await Ok(await browser.PostAsync($"{Media}/{withUpload}/retry"))).GetProperty("status").GetString());
        Assert.True((await Errors(await browser.PostAsync($"{Media}/{withoutUpload}/retry"))).TryGetProperty("status", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Media}/{withUpload}/retry"))).TryGetProperty("status", out _)); // no longer failed
    }

    [Theory]
    [InlineData(AdminRole.Support)]
    [InlineData(AdminRole.Fulfilment)]
    public async Task Roles_without_media_write_cannot_upload_or_change_photos(AdminRole role)
    {
        await using var api = new AuthApi(db.ConnectionString);
        var merch = await SignedIn(api);
        var (productId, colour) = await ProductWithColourAsync(merch);
        var id = (await PresignAsync(merch, productId, colour, 1, 1000))[0].GetProperty("mediaId").GetGuid();
        var other = await SignedIn(api, role);

        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync($"{Media}/presign", new { purpose = "banner", files = new[] { new { fileName = "x", contentType = "image/jpeg", sizeBytes = 10L } } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PatchAsync($"{Media}/{id}", new { alt = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.SendAsync(HttpMethod.Delete, $"{Media}/{id}")).StatusCode);
    }
}
