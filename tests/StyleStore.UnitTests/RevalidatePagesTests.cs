using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StyleStore.Persistence;
using StyleStore.Platform.Jobs;
using StyleStore.SharedKernel;

namespace StyleStore.UnitTests;

public class RevalidatePagesTests
{
    private sealed class Clock : IClock
    {
        public DateTimeOffset UtcNow { get; } = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    }

    private sealed class FakeHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status);
        }
    }

    private static RevalidatePagesHandler Handler(FakeHandler http, string url = "https://store.test/api/revalidate", string secret = "shared-secret") =>
        new(new HttpClient(http), Options.Create(new RevalidateOptions { Url = url, Secret = secret }), new Clock(), NullLogger<RevalidatePagesHandler>.Instance);

    private static JobContext Job(params string[] tags) => new(Guid.NewGuid(), JsonSerializer.Serialize(new { tags }), 1);

    [Fact]
    public async Task It_posts_the_tags_with_a_timestamp_and_an_HMAC_signature_over_both()
    {
        var http = new FakeHandler(HttpStatusCode.OK);

        await Handler(http).HandleAsync(Job("product:1", "catalog", "catalog"), default);

        Assert.Equal("https://store.test/api/revalidate", http.Request!.RequestUri!.ToString());
        Assert.Equal("{\"tags\":[\"product:1\",\"catalog\"]}", http.Body);
        var timestamp = http.Request.Headers.GetValues("X-Revalidate-Timestamp").Single();
        Assert.Equal("1800000000", timestamp);
        Assert.Equal(RevalidatePagesHandler.Sign("shared-secret", timestamp, http.Body!), http.Request.Headers.GetValues("X-Revalidate-Signature").Single());
        Assert.NotEqual(RevalidatePagesHandler.Sign("other-secret", timestamp, http.Body!), http.Request.Headers.GetValues("X-Revalidate-Signature").Single());
    }

    [Fact]
    public async Task Without_a_storefront_url_there_is_nothing_to_do()
    {
        var http = new FakeHandler(HttpStatusCode.OK);

        await Handler(http, url: "").HandleAsync(Job("catalog"), default);

        Assert.Null(http.Request);
    }

    [Fact]
    public async Task A_refusal_or_a_missing_secret_fails_the_job_so_it_is_retried()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => Handler(new FakeHandler(HttpStatusCode.Unauthorized)).HandleAsync(Job("catalog"), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Handler(new FakeHandler(HttpStatusCode.OK), secret: "").HandleAsync(Job("catalog"), default));
    }

    [Fact]
    public async Task No_tags_means_no_call()
    {
        var http = new FakeHandler(HttpStatusCode.OK);

        await Handler(http).HandleAsync(Job(), default);

        Assert.Null(http.Request);
    }
}
