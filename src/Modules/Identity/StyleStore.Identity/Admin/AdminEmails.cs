using System.Globalization;
using StyleStore.SharedKernel.Email;

namespace StyleStore.Identity.Admin;

/// <summary>The plain-text emails admins receive. Sent by the worker through the outbox.</summary>
public static class AdminEmails
{
    public static EmailMessage NewDevice(string to, DateTimeOffset when, string? userAgent, string? ip) => new(
        to,
        "New sign-in to StyleStore admin",
        $"""
        Someone signed in to your StyleStore admin account from a browser we have not seen before.

          When:    {when.UtcDateTime.ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture)} UTC
          Browser: {(string.IsNullOrWhiteSpace(userAgent) ? "unknown" : userAgent)}
          Address: {ip ?? "unknown"}

        If this was you, there is nothing to do.
        If it was not, reset your password now from the admin sign-in page and tell the store owner.
        """);

    public static EmailMessage PasswordReset(string to, string link, TimeSpan validFor) => new(
        to,
        "Reset your StyleStore admin password",
        $"""
        Someone asked to reset the password for your StyleStore admin account.

        Choose a new password here (the link works once, for {validFor.TotalMinutes:0} minutes):
        {link}

        If you did not ask for this, ignore this email; your password has not changed.
        """);

    public static EmailMessage Invitation(string to, string role, string link, TimeSpan validFor) => new(
        to,
        "You have been invited to StyleStore admin",
        $"""
        You have been invited to the StyleStore admin as {role}.

        Choose your password here (the link works once, for {validFor.TotalHours:0} hours):
        {link}

        After that you will set up two-factor sign-in with an authenticator app.
        """);
}
