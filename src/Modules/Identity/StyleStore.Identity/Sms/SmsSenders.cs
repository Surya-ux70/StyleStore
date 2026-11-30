using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StyleStore.Identity.Auth;
using StyleStore.SharedKernel.Sms;

namespace StyleStore.Identity.Sms;

/// <summary>
/// For local development: prints what would have been sent to the log, so the OTP can be copied from the terminal.
/// The phone is masked like everywhere else in the logs. Never allowed in Production (see IdentityModule).
/// </summary>
public sealed class ConsoleSmsSender(ILogger<ConsoleSmsSender> logger) : ISmsSender
{
    public Task SendAsync(SmsMessage message, CancellationToken cancellationToken = default)
    {
        var variables = string.Join(", ", message.Variables.Select(v => $"{v.Key}={v.Value}"));
        logger.LogWarning("[DEV SMS] {Template} to {Phone}: {Variables}", message.Template, PhoneNumber.Mask(message.ToPhone), variables);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Sends through MSG91's Flow API with a DLT-approved template. Only the OTP template exists today.
/// MSG91 documents two request styles; this uses the newer one (template_id, a recipients array). Check it against
/// MSG91's current docs and your approved template when the DLT registration completes.
/// </summary>
public sealed class Msg91SmsSender(HttpClient http, IOptions<SmsOptions> options, ILogger<Msg91SmsSender> logger) : ISmsSender
{
    public async Task SendAsync(SmsMessage message, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var templateId = message.Template switch
        {
            SmsTemplate.Otp => settings.OtpTemplateId,
            SmsTemplate.OrderPlaced => settings.OrderPlacedTemplateId,
            SmsTemplate.OrderNeedsConfirmation => settings.OrderNeedsConfirmationTemplateId,
            SmsTemplate.OrderCancelled => settings.OrderCancelledTemplateId,
            SmsTemplate.PaymentRefunded => settings.PaymentRefundedTemplateId,
            _ => throw new NotSupportedException($"No MSG91 template is configured for {message.Template}."),
        };
        if (string.IsNullOrWhiteSpace(templateId) && message.Template != SmsTemplate.Otp)
        {
            // Order messages are optional until their DLT templates are approved; email still goes out.
            logger.LogWarning("No MSG91 template for {Template}; SMS to {Phone} not sent", message.Template, PhoneNumber.Mask(message.ToPhone));
            return;
        }

        // MSG91 wants the number with the country code and no plus sign.
        var recipient = new Dictionary<string, string> { ["mobiles"] = message.ToPhone.TrimStart('+') };
        foreach (var (name, value) in message.Variables)
        {
            recipient[name == "OTP" ? settings.OtpVariableName : name] = value;
        }

        var body = new Dictionary<string, object>
        {
            ["template_id"] = templateId,
            ["short_url"] = "0",
            ["recipients"] = new[] { recipient },
        };
        if (!string.IsNullOrEmpty(settings.SenderId))
        {
            body["sender"] = settings.SenderId;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(settings.Msg91BaseUrl), "/api/v5/flow/"))
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("authkey", settings.Msg91AuthKey);
        request.Headers.Add("accept", "application/json");

        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // The response may echo the request, so only the status goes into the log and the exception, never the body.
            logger.LogError("MSG91 rejected an SMS to {Phone} with status {Status}", PhoneNumber.Mask(message.ToPhone), (int)response.StatusCode);
            throw new HttpRequestException($"MSG91 returned {(int)response.StatusCode}.");
        }

        // MSG91 can answer 200 with {"type":"error", ...} (bad template, no balance, DND), which still means "not sent".
        if (await ReportsErrorAsync(response, cancellationToken))
        {
            logger.LogError("MSG91 accepted the request but reported an error for an SMS to {Phone}", PhoneNumber.Mask(message.ToPhone));
            throw new HttpRequestException("MSG91 reported an error.");
        }
    }

    private static async Task<bool> ReportsErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var doc = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && doc.RootElement.TryGetProperty("type", out var type)
                && type.ValueKind == System.Text.Json.JsonValueKind.String
                && string.Equals(type.GetString(), "error", StringComparison.OrdinalIgnoreCase);
        }
        catch (System.Text.Json.JsonException)
        {
            return false; // not JSON: nothing to read
        }
    }
}
