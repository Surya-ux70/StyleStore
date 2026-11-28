using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Platform.Jobs;

/// <summary>Configuration section "Revalidate" (worker): where the Next.js app listens and the shared secret.</summary>
public sealed class RevalidateOptions
{
    public const string Section = "Revalidate";

    /// <summary>For example https://yourstore.com/api/revalidate. Empty means "no storefront to tell" (local development).</summary>
    public string Url { get; set; } = "";

    /// <summary>Must equal REVALIDATE_SECRET in the web app's environment.</summary>
    public string Secret { get; set; } = "";
}

/// <summary>
/// Tells Next.js which cache tags changed (LLD section 16): POST {"tags":[...]} signed with HMAC-SHA256 over
/// "{timestamp}.{body}" (headers X-Revalidate-Timestamp and X-Revalidate-Signature). The web route rejects old timestamps,
/// so a captured request cannot be replayed later.
/// </summary>
public sealed class RevalidatePagesHandler(HttpClient http, IOptions<RevalidateOptions> options, IClock clock, ILogger<RevalidatePagesHandler> logger)
    : IJobHandler
{
    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.Url))
        {
            logger.LogDebug("Revalidate:Url is not set; skipping revalidation for job {JobId}", job.JobId);
            return;
        }

        if (string.IsNullOrWhiteSpace(settings.Secret))
        {
            throw new InvalidOperationException("Revalidate:Secret is not set, so the storefront cannot be told what changed.");
        }

        using var payload = JsonDocument.Parse(job.PayloadJson);
        var tags = payload.RootElement.TryGetProperty("tags", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(t => t.GetString()).OfType<string>().Where(t => t.Length is > 0 and <= 256).Distinct().ToArray()
            : [];
        if (tags.Length == 0)
        {
            return;
        }

        var body = JsonSerializer.Serialize(new { tags });
        var timestamp = clock.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        using var request = new HttpRequestMessage(HttpMethod.Post, settings.Url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Revalidate-Timestamp", timestamp);
        request.Headers.Add("X-Revalidate-Signature", Sign(settings.Secret, timestamp, body));

        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The storefront answered {(int)response.StatusCode} to the revalidation call.");
        }
    }

    public static string Sign(string secret, string timestamp, string body) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{body}")));
}
