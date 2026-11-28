using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StyleStore.Persistence;
using StyleStore.SharedKernel.Email;

namespace StyleStore.Notifications;

/// <summary>Configuration section "Email" (worker): who sends and how.</summary>
public sealed class EmailOptions
{
    public const string Section = "Email";

    /// <summary>"Console" (prints the email to the log; Development only) or "Resend". Empty means Console in Development and Testing, an error elsewhere.</summary>
    public string Provider { get; set; } = "";

    public string ResendApiKey { get; set; } = "";

    /// <summary>Sender, e.g. "StyleStore &lt;orders@yourstore.com&gt;", on a domain verified with Resend.</summary>
    public string From { get; set; } = "";

    public string ResendBaseUrl { get; set; } = "https://api.resend.com";
}

/// <summary>Checks the email settings at start-up, so a bad deploy fails at once instead of when the first email is due.</summary>
public sealed class EmailOptionsValidator(IHostEnvironment environment) : IValidateOptions<EmailOptions>
{
    public static bool IsLocal(IHostEnvironment environment) => environment.IsDevelopment() || environment.IsEnvironment("Testing");

    public static string EffectiveProvider(EmailOptions options, IHostEnvironment environment) =>
        !string.IsNullOrWhiteSpace(options.Provider) ? options.Provider.Trim() : IsLocal(environment) ? "Console" : "";

    public ValidateOptionsResult Validate(string? name, EmailOptions options)
    {
        var provider = EffectiveProvider(options, environment);
        if (provider.Equals("Console", StringComparison.OrdinalIgnoreCase))
        {
            return IsLocal(environment)
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail("Email:Provider=Console prints emails (including password-reset links) to the log and is only allowed in Development. Use Resend.");
        }

        if (provider.Equals("Resend", StringComparison.OrdinalIgnoreCase))
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(options.ResendApiKey))
            {
                missing.Add("Email__ResendApiKey");
            }

            if (string.IsNullOrWhiteSpace(options.From))
            {
                missing.Add("Email__From");
            }

            return missing.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail("Email:Provider=Resend needs " + string.Join(", ", missing) + ".");
        }

        return ValidateOptionsResult.Fail(
            string.IsNullOrEmpty(provider)
                ? "Email__Provider is not set. Set it to Resend (Console is only for Development)."
                : $"Email__Provider '{provider}' is not known. Use Resend or Console.");
    }
}

/// <summary>For local development: prints the email, so a reset link can be copied from the worker log.</summary>
public sealed class ConsoleEmailSender(ILogger<ConsoleEmailSender> logger) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        logger.LogWarning("[DEV EMAIL] To {To} | {Subject}\n{Text}", message.To, message.Subject, message.Text);
        return Task.CompletedTask;
    }
}

/// <summary>Sends through Resend's HTTP API (POST /emails). The response body is never logged.</summary>
public sealed class ResendEmailSender(HttpClient http, IOptions<EmailOptions> options, ILogger<ResendEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(settings.ResendBaseUrl), "/emails"))
        {
            Content = JsonContent.Create(new { from = settings.From, to = new[] { message.To }, subject = message.Subject, text = message.Text }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ResendApiKey);

        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogError("Resend refused an email ({Subject}) with status {Status}", message.Subject, (int)response.StatusCode);
            throw new HttpRequestException($"Resend returned {(int)response.StatusCode}.");
        }
    }
}

/// <summary>
/// Sends a queued email. The payload is erased once sent, because some emails carry one-time links. A failure is retried
/// by the dispatcher (up to five attempts).
/// </summary>
public sealed class SendEmailHandler(IEmailSender sender) : IOutboxHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string EventType => EmailOutbox.EventType;

    public bool ErasePayloadWhenDone => true;

    public async Task HandleAsync(Guid messageId, string payloadJson, CancellationToken cancellationToken)
    {
        var message = JsonSerializer.Deserialize<EmailMessage>(payloadJson, Json);
        if (message is null || string.IsNullOrWhiteSpace(message.To) || string.IsNullOrWhiteSpace(message.Subject))
        {
            throw new InvalidOperationException($"SendEmail event {messageId} has no recipient or subject.");
        }

        await sender.SendAsync(message, cancellationToken);
    }
}
