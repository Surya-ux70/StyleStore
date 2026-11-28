using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StyleStore.Identity.Auth;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Sms;

namespace StyleStore.Identity.Otp;

/// <summary>The sign-in code rules (LLD section 7 and the M2 plan). Everything is a constant so tests and the API agree.</summary>
public static class OtpRules
{
    public const int CodeLength = 6;
    public static readonly TimeSpan Expiry = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ResendAfter = TimeSpan.FromSeconds(30);
    public const int MaxAttempts = 5;
    public static readonly TimeSpan LockFor = TimeSpan.FromMinutes(15);
    public const int MaxRequestsPerPhonePerHour = 5;
    public const int MaxRequestsPerIpPerHour = 20;
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);
}

public enum OtpIssueStatus
{
    Sent,
    InvalidPhone,

    /// <summary>The previous code was sent less than 30 seconds ago.</summary>
    TooSoon,
    PhoneLimit,
    IpLimit,

    /// <summary>Too many wrong guesses earlier: no new code until the lock ends.</summary>
    Locked,

    /// <summary>The SMS provider failed; nothing was recorded, so the shopper can simply try again.</summary>
    SmsFailed,
}

public sealed record OtpIssueResult(OtpIssueStatus Status, Guid? RequestId = null, int RetryAfterSeconds = 0);

public enum OtpVerifyStatus
{
    Verified,

    /// <summary>Wrong code, unknown request, or a code that was already used or replaced by a newer one.</summary>
    Invalid,
    Expired,
    Locked,
}

public sealed record OtpVerifyResult(OtpVerifyStatus Status, string? Phone = null, int AttemptsLeft = 0, int RetryAfterSeconds = 0);

/// <summary>
/// Issues and checks one-time codes. Codes are 6 digits, stored only as an HMAC-SHA256 hash (keyed with
/// Auth:OtpHmacKey, bound to the request and the phone), valid for 5 minutes and usable once. A newer code replaces
/// older ones. Five wrong guesses lock the phone for 15 minutes. Limits: one code per 30 s, 5 per phone and 20 per IP
/// per hour. The guess counter is an atomic UPDATE, so parallel guesses cannot exceed five.
/// </summary>
public sealed class OtpService(
    CommerceDbContext db, ISmsSender sms, IClock clock, IOptions<AuthOptions> auth, ILogger<OtpService> logger)
{
    public async Task<OtpIssueResult> RequestAsync(string? phoneInput, IPAddress? ip, CancellationToken cancellationToken = default)
    {
        if (!PhoneNumber.TryNormalise(phoneInput, out var phone))
        {
            return new OtpIssueResult(OtpIssueStatus.InvalidPhone);
        }

        var requestId = Guid.CreateVersion7();
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

        // One transaction per phone at a time (advisory lock), so a burst of parallel requests cannot slip past the limits.
        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({phone}, 0))", cancellationToken);
            var now = clock.UtcNow;

            var refusal = await CheckLimitsAsync(phone, ip, now, cancellationToken);
            if (refusal is not null)
            {
                return refusal;
            }

            // The newest code wins: older ones that are still open stop working.
            await db.Set<OtpRequest>()
                .Where(r => r.Phone == phone && r.ConsumedAt == null && r.ExpiresAt > now)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.ConsumedAt, now), cancellationToken);

            db.Add(new OtpRequest
            {
                Id = requestId,
                Phone = phone,
                CodeHash = Hash(requestId, phone, code),
                CreatedAt = now,
                ExpiresAt = now + OtpRules.Expiry,
                Ip = ip,
            });
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }

        try
        {
            await sms.SendAsync(
                new SmsMessage(phone, SmsTemplate.Otp, new Dictionary<string, string> { ["OTP"] = code }), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Not delivered: forget the request so the failure does not use up the shopper's limits.
            logger.LogError(ex, "Could not send an OTP to {Phone}", PhoneNumber.Mask(phone));
            await db.Set<OtpRequest>().Where(r => r.Id == requestId).ExecuteDeleteAsync(CancellationToken.None);
            return new OtpIssueResult(OtpIssueStatus.SmsFailed);
        }

        return new OtpIssueResult(OtpIssueStatus.Sent, requestId, (int)OtpRules.ResendAfter.TotalSeconds);
    }

    public async Task<OtpVerifyResult> VerifyAsync(Guid requestId, string? code, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var request = await db.Set<OtpRequest>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);
        if (request is null)
        {
            return new OtpVerifyResult(OtpVerifyStatus.Invalid);
        }

        var locked = await LockedUntilAsync(request.Phone, now, cancellationToken);
        if (locked is { } until)
        {
            return new OtpVerifyResult(OtpVerifyStatus.Locked, RetryAfterSeconds: Seconds(until - now));
        }

        if (request.ConsumedAt is not null)
        {
            return new OtpVerifyResult(OtpVerifyStatus.Invalid);
        }

        if (request.ExpiresAt <= now)
        {
            return new OtpVerifyResult(OtpVerifyStatus.Expired);
        }

        // Anything that is not six digits cannot be right, and does not use up a guess.
        if (code is null || code.Length != OtpRules.CodeLength || !code.All(char.IsAsciiDigit))
        {
            return new OtpVerifyResult(OtpVerifyStatus.Invalid, AttemptsLeft: Math.Max(0, OtpRules.MaxAttempts - request.Attempts));
        }

        // Take a guess atomically. Zero rows means another request used the last guess, consumed the code, or it expired.
        var took = await db.Set<OtpRequest>()
            .Where(r => r.Id == requestId && r.ConsumedAt == null && r.Attempts < OtpRules.MaxAttempts && r.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Attempts, r => r.Attempts + 1), cancellationToken);
        if (took == 0)
        {
            return await ClassifyAsync(requestId, now, cancellationToken);
        }

        if (CryptographicOperations.FixedTimeEquals(Hash(request.Id, request.Phone, code), request.CodeHash))
        {
            var consumed = await db.Set<OtpRequest>()
                .Where(r => r.Id == requestId && r.ConsumedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.ConsumedAt, now), cancellationToken);
            return consumed == 1
                ? new OtpVerifyResult(OtpVerifyStatus.Verified, request.Phone)
                : new OtpVerifyResult(OtpVerifyStatus.Invalid); // lost a race with a parallel correct guess
        }

        var attempts = await db.Set<OtpRequest>().Where(r => r.Id == requestId).Select(r => r.Attempts).SingleAsync(cancellationToken);
        if (attempts < OtpRules.MaxAttempts)
        {
            return new OtpVerifyResult(OtpVerifyStatus.Invalid, AttemptsLeft: OtpRules.MaxAttempts - attempts);
        }

        var lockUntil = now + OtpRules.LockFor;
        await db.Set<OtpRequest>()
            .Where(r => r.Id == requestId && r.LockedUntil == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LockedUntil, lockUntil), cancellationToken);
        logger.LogWarning("Phone {Phone} locked for {Minutes} minutes after {Attempts} wrong codes",
            PhoneNumber.Mask(request.Phone), OtpRules.LockFor.TotalMinutes, attempts);
        return new OtpVerifyResult(OtpVerifyStatus.Locked, RetryAfterSeconds: Seconds(OtpRules.LockFor));
    }

    private async Task<OtpIssueResult?> CheckLimitsAsync(string phone, IPAddress? ip, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await LockedUntilAsync(phone, now, cancellationToken) is { } until)
        {
            return new OtpIssueResult(OtpIssueStatus.Locked, RetryAfterSeconds: Seconds(until - now));
        }

        var windowStart = now - OtpRules.Window;
        var recent = await db.Set<OtpRequest>().AsNoTracking()
            .Where(r => r.Phone == phone && r.CreatedAt > windowStart)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => r.CreatedAt)
            .ToListAsync(cancellationToken);

        if (recent.Count > 0 && now - recent[0] < OtpRules.ResendAfter)
        {
            return new OtpIssueResult(OtpIssueStatus.TooSoon, RetryAfterSeconds: Seconds(recent[0] + OtpRules.ResendAfter - now));
        }

        if (recent.Count >= OtpRules.MaxRequestsPerPhonePerHour)
        {
            // The oldest request that still counts leaves the window first.
            var oldest = recent[OtpRules.MaxRequestsPerPhonePerHour - 1];
            return new OtpIssueResult(OtpIssueStatus.PhoneLimit, RetryAfterSeconds: Seconds(oldest + OtpRules.Window - now));
        }

        if (ip is not null)
        {
            var fromIp = await db.Set<OtpRequest>().AsNoTracking()
                .Where(r => r.Ip == ip && r.CreatedAt > windowStart)
                .OrderByDescending(r => r.CreatedAt)
                .Select(r => r.CreatedAt)
                .Take(OtpRules.MaxRequestsPerIpPerHour)
                .ToListAsync(cancellationToken);
            if (fromIp.Count >= OtpRules.MaxRequestsPerIpPerHour)
            {
                return new OtpIssueResult(OtpIssueStatus.IpLimit, RetryAfterSeconds: Seconds(fromIp[^1] + OtpRules.Window - now));
            }
        }

        return null;
    }

    private async Task<DateTimeOffset?> LockedUntilAsync(string phone, DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.Set<OtpRequest>().AsNoTracking()
            .Where(r => r.Phone == phone && r.LockedUntil > now)
            .MaxAsync(r => r.LockedUntil, cancellationToken);

    private async Task<OtpVerifyResult> ClassifyAsync(Guid requestId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var fresh = await db.Set<OtpRequest>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);
        if (fresh is null || fresh.ConsumedAt is not null)
        {
            return new OtpVerifyResult(OtpVerifyStatus.Invalid);
        }

        if (fresh.Attempts >= OtpRules.MaxAttempts)
        {
            var until = fresh.LockedUntil ?? now + OtpRules.LockFor;
            return new OtpVerifyResult(OtpVerifyStatus.Locked, RetryAfterSeconds: Seconds(until - now));
        }

        return fresh.ExpiresAt <= now ? new OtpVerifyResult(OtpVerifyStatus.Expired) : new OtpVerifyResult(OtpVerifyStatus.Invalid);
    }

    /// <summary>HMAC over request id, phone and code, so a hash from one request is useless for another.</summary>
    private byte[] Hash(Guid requestId, string phone, string code) =>
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(auth.Value.OtpHmacKey), Encoding.UTF8.GetBytes($"{requestId:N}:{phone}:{code}"));

    private static int Seconds(TimeSpan span) => Math.Max(1, (int)Math.Ceiling(span.TotalSeconds));
}
