namespace StyleStore.SharedKernel.Email;

/// <summary>One plain-text email.</summary>
public sealed record EmailMessage(string To, string Subject, string Text);

/// <summary>Sends email. Implementations: Resend for real, a console printer for local development. Throws on failure.</summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default);
}

/// <summary>
/// Email goes through the outbox (LLD section 5): the API queues a <see cref="EventType"/> event in the same transaction as
/// the change that caused it, and the worker sends it. The payload is the <see cref="EmailMessage"/> itself.
/// </summary>
public static class EmailOutbox
{
    public const string EventType = "SendEmail";
}
