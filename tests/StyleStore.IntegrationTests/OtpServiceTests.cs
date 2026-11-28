using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StyleStore.Identity.Auth;
using StyleStore.Identity.Otp;
using StyleStore.Migrations;
using StyleStore.Persistence;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Sms;

namespace StyleStore.IntegrationTests;

/// <summary>The OTP rules against a real database, with a fake clock so minutes pass instantly.</summary>
[Collection(PostgresCollection.Name)]
public class OtpServiceTests(PostgresFixture db)
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;

        public void Advance(TimeSpan by) => UtcNow += by;
    }

    private sealed class RecordingSms : ISmsSender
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

    private sealed class Harness(string connectionString) : IAsyncDisposable
    {
        private readonly List<CommerceDbContext> _contexts = [];

        public FakeClock Clock { get; } = new();

        public RecordingSms Sms { get; } = new();

        public string Key { get; set; } = "unit-test-otp-key-0123456789-abcdefghijklmnopqrstuvwxyz";

        /// <summary>A service with its own DbContext, as every web request would get.</summary>
        public OtpService NewService()
        {
            var context = CommerceDbContextFactory.Create(connectionString);
            _contexts.Add(context);
            return new OtpService(context, Sms, Clock, Options.Create(new AuthOptions { OtpHmacKey = Key }), NullLogger<OtpService>.Instance);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var context in _contexts)
            {
                await context.DisposeAsync();
            }
        }
    }

    private static string NewPhone() => "+919" + Random.Shared.NextInt64(100_000_000, 999_999_999);

    private static IPAddress NewIp() => new([10, (byte)Random.Shared.Next(256), (byte)Random.Shared.Next(256), (byte)Random.Shared.Next(1, 255)]);

    private Task<long> Count(string sql, params (string, object?)[] p) => TestDb.ScalarAsync<long>(db.ConnectionString, sql, p);

    // ---------- requesting ----------

    [Fact]
    public async Task A_request_sends_one_six_digit_code_to_the_normalised_number()
    {
        await using var h = new Harness(db.ConnectionString);
        var phone = NewPhone();
        var national = phone[3..];

        var result = await h.NewService().RequestAsync($"{national[..5]} {national[5..]}", NewIp());

        Assert.Equal(OtpIssueStatus.Sent, result.Status);
        Assert.NotNull(result.RequestId);
        Assert.Equal(30, result.RetryAfterSeconds);
        var message = Assert.Single(h.Sms.Sent);
        Assert.Equal(phone, message.ToPhone);
        Assert.Equal(SmsTemplate.Otp, message.Template);
        Assert.Matches("^[0-9]{6}$", h.Sms.LastCode);
    }

    [Fact]
    public async Task Only_a_hash_is_stored_never_the_code()
    {
        await using var h = new Harness(db.ConnectionString);
        var phone = NewPhone();
        var ip = NewIp();

        var result = await h.NewService().RequestAsync(phone, ip);

        var row = (await TestDb.QueryAsync(db.ConnectionString,
            "SELECT code_hash, expires_at - created_at, host(ip), attempts FROM identity.otp_requests WHERE id = @id",
            r => (Hash: r.GetFieldValue<byte[]>(0), Lifetime: r.GetFieldValue<TimeSpan>(1), Ip: r.GetString(2), Attempts: r.GetInt32(3)),
            ("id", result.RequestId))).Single();
        Assert.Equal(32, row.Hash.Length); // HMAC-SHA256
        Assert.NotEqual(Encoding.UTF8.GetBytes(h.Sms.LastCode), row.Hash);
        Assert.Equal(TimeSpan.FromMinutes(5), row.Lifetime);
        Assert.Equal(ip.ToString(), row.Ip);
        Assert.Equal(0, row.Attempts);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("+449876543210")]
    public async Task A_bad_phone_number_sends_nothing_and_stores_nothing(string? phone)
    {
        await using var h = new Harness(db.ConnectionString);
        var before = await Count("SELECT count(*) FROM identity.otp_requests");

        var result = await h.NewService().RequestAsync(phone, NewIp());

        Assert.Equal(OtpIssueStatus.InvalidPhone, result.Status);
        Assert.Empty(h.Sms.Sent);
        Assert.Equal(before, await Count("SELECT count(*) FROM identity.otp_requests"));
    }

    [Fact]
    public async Task A_second_request_within_30_seconds_is_refused_and_works_after_that()
    {
        await using var h = new Harness(db.ConnectionString);
        var phone = NewPhone();
        await h.NewService().RequestAsync(phone, null);

        h.Clock.Advance(TimeSpan.FromSeconds(10));
        var early = await h.NewService().RequestAsync(phone, null);

        Assert.Equal(OtpIssueStatus.TooSoon, early.Status);
        Assert.Equal(20, early.RetryAfterSeconds);
        Assert.Single(h.Sms.Sent);

        h.Clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(OtpIssueStatus.Sent, (await h.NewService().RequestAsync(phone, null)).Status);
        Assert.Equal(2, h.Sms.Sent.Count);
    }

    [Fact]
    public async Task A_newer_code_replaces_the_older_one()
    {
        await using var h = new Harness(db.ConnectionString);
        var phone = NewPhone();
        var first = await h.NewService().RequestAsync(phone, null);
        var firstCode = h.Sms.LastCode;
        h.Clock.Advance(TimeSpan.FromSeconds(31));
        var second = await h.NewService().RequestAsync(phone, null);
        var secondCode = h.Sms.LastCode;

        var oldOne = await h.NewService().VerifyAsync(first.RequestId!.Value, firstCode);
        var newOne = await h.NewService().VerifyAsync(second.RequestId!.Value, secondCode);

        Assert.Equal(OtpVerifyStatus.Invalid, oldOne.Status);
        Assert.Equal(OtpVerifyStatus.Verified, newOne.Status);
    }

    [Fact]
    public async Task Five_requests_an_hour_per_phone_then_a_refusal_that_says_when_to_come_back()
    {
        await using var h = new Harness(db.ConnectionString);
        var phone = NewPhone();
        var started = h.Clock.UtcNow;
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(OtpIssueStatus.Sent, (await h.NewService().RequestAsync(phone, null)).Status);
            h.Clock.Advance(TimeSpan.FromSeconds(31));
        }

        var sixth = await h.NewService().RequestAsync(phone, null);

        Assert.Equal(OtpIssueStatus.PhoneLimit, sixth.Status);
        var expected = (started + TimeSpan.FromHours(1) - h.Clock.UtcNow).TotalSeconds;
        Assert.InRange(sixth.RetryAfterSeconds, expected - 1, expected + 1);

        h.Clock.Advance(TimeSpan.FromSeconds(sixth.RetryAfterSeconds + 1));
        Assert.Equal(OtpIssueStatus.Sent, (await h.NewService().RequestAsync(phone, null)).Status);
    }

    [Fact]
    public async Task Twenty_requests_an_hour_per_ip_across_different_phones()
    {
        await using var h = new Harness(db.ConnectionString);
        var ip = NewIp();
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(OtpIssueStatus.Sent, (await h.NewService().RequestAsync(NewPhone(), ip)).Status);
        }

        var blocked = await h.NewService().RequestAsync(NewPhone(), ip);
        var otherAddress = await h.NewService().RequestAsync(NewPhone(), NewIp());

        Assert.Equal(OtpIssueStatus.IpLimit, blocked.Status);
        Assert.InRange(blocked.RetryAfterSeconds, 1, 3600);
        Assert.Equal(OtpIssueStatus.Sent, otherAddress.Status);
    }

    [Fact]
    public async Task When_the_SMS_fails_nothing_is_kept_and_the_shopper_can_try_again_at_once()
    {
        await using var h = new Harness(db.ConnectionString);
        var phone = NewPhone();
        h.Sms.Fail = true;

        var failed = await h.NewService().RequestAsync(phone, null);

        Assert.Equal(OtpIssueStatus.SmsFailed, failed.Status);
        Assert.Equal(0, await Count("SELECT count(*) FROM identity.otp_requests WHERE phone = @p", ("p", phone)));

        h.Sms.Fail = false;
        Assert.Equal(OtpIssueStatus.Sent, (await h.NewService().RequestAsync(phone, null)).Status); // not "too soon"
    }

    [Fact]
    public async Task A_burst_of_parallel_requests_for_one_phone_sends_exactly_one_code()
    {
        await using var h = new Harness(db.ConnectionString);
        var phone = NewPhone();

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => h.NewService().RequestAsync(phone, null))));

        Assert.Equal(1, results.Count(r => r.Status == OtpIssueStatus.Sent));
        Assert.Equal(9, results.Count(r => r.Status == OtpIssueStatus.TooSoon));
        Assert.Single(h.Sms.Sent);
        Assert.Equal(1, await Count("SELECT count(*) FROM identity.otp_requests WHERE phone = @p", ("p", phone)));
    }

    // ---------- verifying ----------

    [Fact]
    public async Task The_right_code_signs_in_once_and_only_once()
    {
        await using var h = new Harness(db.ConnectionString);
        var phone = NewPhone();
        var request = await h.NewService().RequestAsync(phone, null);

        var first = await h.NewService().VerifyAsync(request.RequestId!.Value, h.Sms.LastCode);
        var again = await h.NewService().VerifyAsync(request.RequestId.Value, h.Sms.LastCode);

        Assert.Equal(OtpVerifyStatus.Verified, first.Status);
        Assert.Equal(phone, first.Phone);
        Assert.Equal(OtpVerifyStatus.Invalid, again.Status);
        Assert.Null(again.Phone);
        Assert.Equal(1, await Count("SELECT count(*) FROM identity.otp_requests WHERE id = @id AND consumed_at IS NOT NULL", ("id", request.RequestId)));
    }

    [Fact]
    public async Task Wrong_codes_count_down_and_the_fifth_locks_the_phone_for_15_minutes()
    {
        await using var h = new Harness(db.ConnectionString);
        var phone = NewPhone();
        var request = await h.NewService().RequestAsync(phone, null);
        var wrong = h.Sms.LastCode == "000000" ? "111111" : "000000";

        for (var left = 4; left >= 1; left--)
        {
            var miss = await h.NewService().VerifyAsync(request.RequestId!.Value, wrong);
            Assert.Equal(OtpVerifyStatus.Invalid, miss.Status);
            Assert.Equal(left, miss.AttemptsLeft);
        }

        var fifth = await h.NewService().VerifyAsync(request.RequestId!.Value, wrong);
        Assert.Equal(OtpVerifyStatus.Locked, fifth.Status);
        Assert.Equal(900, fifth.RetryAfterSeconds);

        // Even the right code is refused now, and so is asking for a fresh one.
        Assert.Equal(OtpVerifyStatus.Locked, (await h.NewService().VerifyAsync(request.RequestId.Value, h.Sms.LastCode)).Status);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        var newRequest = await h.NewService().RequestAsync(phone, null);
        Assert.Equal(OtpIssueStatus.Locked, newRequest.Status);
        Assert.InRange(newRequest.RetryAfterSeconds, 14 * 60 - 1, 14 * 60 + 1);

        // When the lock ends the phone works again.
        h.Clock.Advance(TimeSpan.FromMinutes(14) + TimeSpan.FromSeconds(1));
        Assert.Equal(OtpIssueStatus.Sent, (await h.NewService().RequestAsync(phone, null)).Status);
    }

    [Fact]
    public async Task The_lock_is_per_phone_other_phones_are_not_affected()
    {
        await using var h = new Harness(db.ConnectionString);
        var locked = await h.NewService().RequestAsync(NewPhone(), null);
        for (var i = 0; i < 5; i++)
        {
            await h.NewService().VerifyAsync(locked.RequestId!.Value, "000000" == h.Sms.LastCode ? "111111" : "000000");
        }

        var other = await h.NewService().RequestAsync(NewPhone(), null);

        Assert.Equal(OtpIssueStatus.Sent, other.Status);
        Assert.Equal(OtpVerifyStatus.Verified, (await h.NewService().VerifyAsync(other.RequestId!.Value, h.Sms.LastCode)).Status);
    }

    [Fact]
    public async Task The_fifth_guess_can_still_be_right()
    {
        await using var h = new Harness(db.ConnectionString);
        var request = await h.NewService().RequestAsync(NewPhone(), null);
        var wrong = h.Sms.LastCode == "000000" ? "111111" : "000000";
        for (var i = 0; i < 4; i++)
        {
            await h.NewService().VerifyAsync(request.RequestId!.Value, wrong);
        }

        var result = await h.NewService().VerifyAsync(request.RequestId!.Value, h.Sms.LastCode);

        Assert.Equal(OtpVerifyStatus.Verified, result.Status);
    }

    [Fact]
    public async Task A_code_works_until_five_minutes_have_passed_and_not_after()
    {
        await using var h = new Harness(db.ConnectionString);
        var request = await h.NewService().RequestAsync(NewPhone(), null);
        var code = h.Sms.LastCode;

        h.Clock.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(59));
        var wrong = code == "000000" ? "111111" : "000000";
        Assert.Equal(OtpVerifyStatus.Invalid, (await h.NewService().VerifyAsync(request.RequestId!.Value, wrong)).Status); // still open

        h.Clock.Advance(TimeSpan.FromSeconds(1));
        var late = await h.NewService().VerifyAsync(request.RequestId.Value, code);
        Assert.Equal(OtpVerifyStatus.Expired, late.Status);
    }

    [Fact]
    public async Task Something_that_is_not_six_digits_is_invalid_and_does_not_use_up_a_guess()
    {
        await using var h = new Harness(db.ConnectionString);
        var request = await h.NewService().RequestAsync(NewPhone(), null);

        foreach (var junk in new string?[] { null, "", "12345", "1234567", "12345a", "١٢٣٤٥٦", "' OR 1=1 --" })
        {
            Assert.Equal(OtpVerifyStatus.Invalid, (await h.NewService().VerifyAsync(request.RequestId!.Value, junk)).Status);
        }

        Assert.Equal(0, await TestDb.ScalarAsync<int>(db.ConnectionString, "SELECT attempts FROM identity.otp_requests WHERE id = @id", ("id", request.RequestId)));
        Assert.Equal(OtpVerifyStatus.Verified, (await h.NewService().VerifyAsync(request.RequestId!.Value, h.Sms.LastCode)).Status);
    }

    [Fact]
    public async Task An_unknown_request_is_just_invalid()
    {
        await using var h = new Harness(db.ConnectionString);

        var result = await h.NewService().VerifyAsync(Guid.NewGuid(), "123456");

        Assert.Equal(OtpVerifyStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task A_hash_copied_from_another_request_does_not_help()
    {
        await using var h = new Harness(db.ConnectionString);
        var a = await h.NewService().RequestAsync(NewPhone(), null);
        var codeA = h.Sms.LastCode;
        var b = await h.NewService().RequestAsync(NewPhone(), null);
        await TestDb.ExecAsync(db.ConnectionString,
            "UPDATE identity.otp_requests SET code_hash = (SELECT code_hash FROM identity.otp_requests WHERE id = @a) WHERE id = @b",
            ("a", a.RequestId), ("b", b.RequestId));

        var result = await h.NewService().VerifyAsync(b.RequestId!.Value, codeA);

        Assert.Equal(OtpVerifyStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task A_different_server_key_cannot_verify_the_codes()
    {
        await using var h = new Harness(db.ConnectionString);
        var request = await h.NewService().RequestAsync(NewPhone(), null);
        h.Key = "another-key-another-key-another-key-another-key";

        var result = await h.NewService().VerifyAsync(request.RequestId!.Value, h.Sms.LastCode);

        Assert.Equal(OtpVerifyStatus.Invalid, result.Status);
    }

    // ---------- races ----------

    [Fact]
    public async Task Twenty_parallel_wrong_guesses_use_exactly_five_attempts_and_lock_the_phone()
    {
        await using var h = new Harness(db.ConnectionString);
        var request = await h.NewService().RequestAsync(NewPhone(), null);
        var wrong = h.Sms.LastCode == "000000" ? "111111" : "000000";

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => h.NewService().VerifyAsync(request.RequestId!.Value, wrong))));

        Assert.Equal(5, await TestDb.ScalarAsync<int>(db.ConnectionString, "SELECT attempts FROM identity.otp_requests WHERE id = @id", ("id", request.RequestId)));
        Assert.DoesNotContain(results, r => r.Status == OtpVerifyStatus.Verified);
        Assert.Equal(1, await Count("SELECT count(*) FROM identity.otp_requests WHERE id = @id AND locked_until IS NOT NULL", ("id", request.RequestId)));
        Assert.Equal(OtpVerifyStatus.Locked, (await h.NewService().VerifyAsync(request.RequestId!.Value, h.Sms.LastCode)).Status);
    }

    [Fact]
    public async Task Parallel_correct_guesses_sign_in_exactly_once()
    {
        await using var h = new Harness(db.ConnectionString);
        var request = await h.NewService().RequestAsync(NewPhone(), null);
        var code = h.Sms.LastCode;

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => h.NewService().VerifyAsync(request.RequestId!.Value, code))));

        Assert.Equal(1, results.Count(r => r.Status == OtpVerifyStatus.Verified));
    }
}
