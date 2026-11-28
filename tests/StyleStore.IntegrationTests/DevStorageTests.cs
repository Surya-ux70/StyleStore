using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.SharedKernel.Storage;

namespace StyleStore.IntegrationTests;

/// <summary>The development stand-in for R2's presigned PUT, and the /media endpoint, through the real API.</summary>
[Collection(PostgresCollection.Name)]
public class DevStorageTests(PostgresFixture db)
{
    private static HttpRequestMessage Put(string url, byte[] body, string contentType)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return request;
    }

    [Fact]
    public async Task A_presigned_upload_stores_exactly_that_file_without_a_CSRF_token()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var storage = api.Services.GetRequiredService<IObjectStorage>();
        var key = $"p/{Guid.NewGuid():N}/original.jpg";
        var body = new byte[] { 0xFF, 0xD8, 0xFF, 1, 2, 3 };
        var presigned = await storage.PresignUploadAsync(StorageBucket.Originals, key, "image/jpeg", body.Length, TimeSpan.FromMinutes(10));
        using var client = api.NewBrowserClient();

        var response = await client.SendAsync(Put(presigned.Url, body, "image/jpeg"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new StoredObjectInfo(body.Length, "image/jpeg"), await storage.GetInfoAsync(StorageBucket.Originals, key));
    }

    [Fact]
    public async Task The_wrong_type_size_an_expired_or_altered_link_is_refused()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var storage = api.Services.GetRequiredService<IObjectStorage>();
        var key = $"p/{Guid.NewGuid():N}/original.jpg";
        var body = new byte[] { 1, 2, 3, 4 };
        var presigned = await storage.PresignUploadAsync(StorageBucket.Originals, key, "image/jpeg", body.Length, TimeSpan.FromMinutes(10));
        using var client = api.NewBrowserClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Put(presigned.Url, body, "application/pdf"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(Put(presigned.Url, [1, 2, 3, 4, 5], "image/jpeg"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Put(presigned.Url + "x", body, "image/jpeg"))).StatusCode);
        api.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Put(presigned.Url, body, "image/jpeg"))).StatusCode);
        Assert.Null(await storage.GetInfoAsync(StorageBucket.Originals, key));
    }

    [Fact]
    public async Task Processed_media_is_served_under_media_and_nothing_else_is()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var storage = api.Services.GetRequiredService<IObjectStorage>();
        var key = $"p/{Guid.NewGuid():N}/c/abc123-card.webp";
        await storage.PutAsync(StorageBucket.Media, key, new MemoryStream([9, 9, 9]), "image/webp", "public, max-age=31536000, immutable");
        await storage.PutAsync(StorageBucket.Originals, "p/secret/original.jpg", new MemoryStream([1]), "image/jpeg");
        using var client = api.NewBrowserClient();

        var served = await client.GetAsync($"/media/{key}");
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal("image/webp", served.Content.Headers.ContentType?.MediaType);
        Assert.Equal(new byte[] { 9, 9, 9 }, await served.Content.ReadAsByteArrayAsync());
        Assert.Equal("public, max-age=31536000, immutable", served.Headers.CacheControl?.ToString()); // as stored, like R2

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/media/p/secret/original.jpg")).StatusCode); // originals are never public
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/media/..%2F..%2Fwindows%2Fwin.ini")).StatusCode);
    }
}
