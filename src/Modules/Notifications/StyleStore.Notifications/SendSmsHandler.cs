using System.Text.Json;
using StyleStore.Persistence;
using StyleStore.SharedKernel.Sms;

namespace StyleStore.Notifications;

/// <summary>The SendSms job payload. <see cref="Template"/> is an <see cref="SmsTemplate"/> name.</summary>
public sealed record SmsJob(string To, string Template, Dictionary<string, string> Variables);

/// <summary>Sends a queued SMS (LLD section 15). A provider error throws, so the job is retried with backoff.</summary>
public sealed class SendSmsHandler(ISmsSender sender) : IJobHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        var sms = JsonSerializer.Deserialize<SmsJob>(job.PayloadJson, Json) ?? throw new InvalidOperationException("Empty SMS job.");
        if (!Enum.TryParse<SmsTemplate>(sms.Template, out var template))
        {
            throw new InvalidOperationException($"Unknown SMS template {sms.Template}.");
        }

        await sender.SendAsync(new SmsMessage(sms.To, template, sms.Variables), cancellationToken);
    }
}
