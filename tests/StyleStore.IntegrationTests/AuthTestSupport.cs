using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Net.Http.Headers;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Sms;

namespace StyleStore.IntegrationTests;

public sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;

    public void Advance(TimeSpan by) => UtcNow += by;
}

/// <summary>Records every SMS instead of sending it, so a test can read the OTP.</summary>
public sealed class RecordingSms : ISmsSender
{
    private readonly List<SmsMessage> _sent = [];

    public bool Fail { get; set; }

    public IReadOnlyList<SmsMessage> Sent
    {
        get
        {
            lock (_sent)
            {
                return [.. _sent];
            }
        }
    }

    public string LastCode => Sent[^1].Variables["OTP"];

    public Task SendAsync(SmsMessage message, CancellationToken cancellationToken = default)
    {
        if (Fail)
        {
            throw new HttpRequestException("provider down");
        }

        lock (_sent)
        {
            _sent.Add(message);
        }

        return Task.CompletedTask;
    }
}

/// <summary>The real API, in-process, with a fake clock and fake SMS, against a given database.</summary>
public sealed class AuthApi : IAsyncDisposable
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly ApiFactory _root;

    public AuthApi(string connectionString, Action<IServiceCollection>? services = null, Dictionary<string, string?>? settings = null)
    {
        _root = new ApiFactory(connectionString);
        Clock = new FakeClock();
        Sms = new RecordingSms();
        _factory = _root.WithWebHostBuilder(builder =>
        {
            if (settings is not null)
            {
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
            }

            builder.ConfigureServices(s =>
            {
                s.RemoveAll<IClock>();
                s.AddSingleton<IClock>(Clock);
                s.RemoveAll<ISmsSender>();
                s.AddSingleton<ISmsSender>(Sms);
                services?.Invoke(s);
            });
        });
    }

    public FakeClock Clock { get; }

    public RecordingSms Sms { get; }

    public IServiceProvider Services => _factory.Services;

    /// <summary>A plain HttpClient against the API, without cookies or CSRF help.</summary>
    public HttpClient NewBrowserClient() => _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });

    /// <summary>A new browser with an empty cookie jar.</summary>
    public Browser NewBrowser() => new(_factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false }), this);

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _root.DisposeAsync();
    }
}

/// <summary>
/// Acts like a browser: keeps cookies from Set-Cookie headers, fetches a CSRF token on demand and sends it on state-changing
/// requests. Everything can be overridden so tests can also behave badly (no token, wrong token, copied or forged cookies).
/// </summary>
public sealed class Browser(HttpClient http, AuthApi api)
{
    public Dictionary<string, string> Cookies { get; } = [];

    public string? CsrfToken { get; set; }

    public async Task<HttpResponseMessage> GetAsync(string path) => await SendAsync(HttpMethod.Get, path);

    public Task<HttpResponseMessage> PostAsync(string path, object? body = null, bool csrf = true) => SendAsync(HttpMethod.Post, path, body, csrf);

    public Task<HttpResponseMessage> PatchAsync(string path, object? body, bool csrf = true) => SendAsync(HttpMethod.Patch, path, body, csrf);

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, bool csrf = true, IDictionary<string, string>? headers = null)
    {
        var unsafeMethod = method != HttpMethod.Get && method != HttpMethod.Head;
        if (unsafeMethod && csrf && CsrfToken is null)
        {
            await FetchCsrfAsync();
        }

        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = body switch
            {
                HttpContent content => content,
                string raw => new StringContent(raw, System.Text.Encoding.UTF8, "application/json"),
                _ => JsonContent.Create(body),
            };
        }

        if (unsafeMethod && csrf && CsrfToken is not null)
        {
            request.Headers.Add("X-CSRF-Token", CsrfToken);
        }

        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.Add(name, value);
        }

        if (Cookies.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", Cookies.Select(c => $"{c.Key}={c.Value}")));
        }

        var response = await http.SendAsync(request);
        Absorb(response);
        return response;
    }

    public async Task FetchCsrfAsync()
    {
        var response = await GetAsync("/api/v1/auth/csrf");
        CsrfToken = (await ReadAsync(response)).GetProperty("token").GetString();
    }

    /// <summary>Asks for a code and verifies it with the one the fake SMS recorded. Returns the customer object.</summary>
    public async Task<JsonElement> SignInAsync(string phone)
    {
        var request = await PostAsync("/api/v1/auth/otp/request", new { phone });
        Assert.True(request.StatusCode == HttpStatusCode.Accepted, $"OTP request answered {(int)request.StatusCode}: {await request.Content.ReadAsStringAsync()}");
        var requestId = (await ReadAsync(request)).GetProperty("requestId").GetGuid();

        var verify = await PostAsync("/api/v1/auth/otp/verify", new { requestId, code = api.Sms.LastCode });
        Assert.True(verify.StatusCode == HttpStatusCode.OK, $"OTP verify answered {(int)verify.StatusCode}: {await verify.Content.ReadAsStringAsync()}");
        return (await ReadAsync(verify)).GetProperty("customer");
    }

    public static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    /// <summary>The Set-Cookie headers of a response, parsed.</summary>
    public static IList<SetCookieHeaderValue> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? SetCookieHeaderValue.ParseList(values.ToList()) : [];

    public static SetCookieHeaderValue? SetCookie(HttpResponseMessage response, string name) =>
        SetCookies(response).FirstOrDefault(c => c.Name.Value == name);

    private void Absorb(HttpResponseMessage response)
    {
        foreach (var cookie in SetCookies(response))
        {
            var removed = cookie.MaxAge == TimeSpan.Zero
                || (cookie.Expires is { } expires && expires < DateTimeOffset.UtcNow.AddDays(-1))
                || string.IsNullOrEmpty(cookie.Value.Value);
            if (removed)
            {
                Cookies.Remove(cookie.Name.Value!);
            }
            else
            {
                Cookies[cookie.Name.Value!] = cookie.Value.Value!;
            }
        }
    }
}
