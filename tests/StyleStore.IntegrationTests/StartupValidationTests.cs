using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace StyleStore.IntegrationTests;

/// <summary>The API must refuse to start with a missing key or an unsafe SMS setup, and say what to fix.</summary>
[Collection(PostgresCollection.Name)]
public class StartupValidationTests(PostgresFixture db)
{
    /// <summary>Every message, including all inner exceptions of an AggregateException.</summary>
    private static string AllMessages(Exception? ex) => ex?.ToString() ?? "";

    /// <summary>
    /// Starts the API with the settings and returns why it refused, or null if it started. When Program.cs fails to start,
    /// WebApplicationFactory sometimes surfaces an ObjectDisposedException from the half-built host instead of the real
    /// error (a timing race seen on CI); such a start is simply tried again.
    /// </summary>
    private Exception? StartWith(string environment, params (string Key, string? Value)[] settings)
    {
        Exception? failure = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            failure = StartOnce(environment, settings);
            if (failure is null || !IsOnlyDisposalRace(failure))
            {
                return failure;
            }
        }

        return failure;
    }

    private static bool IsOnlyDisposalRace(Exception failure) =>
        failure is ObjectDisposedException && !AllMessages(failure).Contains("OptionsValidationException", StringComparison.Ordinal);

    private Exception? StartOnce(string environment, (string Key, string? Value)[] settings)
    {
        using var factory = new ApiFactory(db.ConnectionString).WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            // Production also demands real object storage; give it valid R2 values so that only the
            // setting under test can stop the start (the test's own settings come last and win).
            var baseline = new Dictionary<string, string?>
            {
                ["Storage:Provider"] = "R2",
                ["R2:AccountId"] = "acct",
                ["R2:AccessKeyId"] = "key",
                ["R2:SecretAccessKey"] = "secret",
                ["R2:OriginalsBucket"] = "originals",
                ["R2:MediaBucket"] = "media",
                ["Razorpay:KeyId"] = "rzp_live_x",
                ["Razorpay:KeySecret"] = "s",
                ["Razorpay:WebhookSecret"] = "w",
            };
            b.ConfigureAppConfiguration((_, config) => config
                .AddInMemoryCollection(baseline)
                .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))));
        });
        return Record.Exception(() => factory.CreateClient().Dispose());
    }

    [Theory]
    [InlineData("")]
    [InlineData("too-short")]
    public void A_missing_or_short_OTP_key_stops_the_API_from_starting(string key)
    {
        var failure = StartWith("Testing", ("Auth:OtpHmacKey", key));

        Assert.NotNull(failure);
        Assert.Contains("Auth__OtpHmacKey", AllMessages(failure));
    }

    [Fact]
    public void Production_without_an_SMS_provider_does_not_start()
    {
        var failure = StartWith("Production");

        Assert.NotNull(failure);
        Assert.Contains("Sms__Provider", AllMessages(failure));
    }

    [Fact]
    public void Production_with_the_console_sender_does_not_start()
    {
        var failure = StartWith("Production", ("Sms:Provider", "Console"));

        Assert.NotNull(failure);
        Assert.Contains("only allowed in Development", AllMessages(failure));
    }

    [Fact]
    public void Production_with_Msg91_but_no_key_or_template_does_not_start_and_names_them()
    {
        var failure = StartWith("Production", ("Sms:Provider", "Msg91"));

        Assert.NotNull(failure);
        var text = AllMessages(failure);
        Assert.Contains("Sms__Msg91AuthKey", text);
        Assert.Contains("Sms__OtpTemplateId", text);
    }

    [Fact]
    public void Production_with_a_fully_configured_Msg91_starts()
    {
        var failure = StartWith("Production",
            ("Sms:Provider", "Msg91"), ("Sms:Msg91AuthKey", "k"), ("Sms:OtpTemplateId", "t"));

        Assert.Null(failure);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64 at all")]
    [InlineData("c2hvcnQ=")] // valid base64, but 5 bytes
    public void A_missing_or_wrong_size_TOTP_encryption_key_stops_the_API_from_starting(string key)
    {
        var failure = StartWith("Testing", ("Auth:TotpEncryptionKey", key));

        Assert.NotNull(failure);
        Assert.Contains("Auth__TotpEncryptionKey", AllMessages(failure));
    }

    [Fact]
    public void Production_without_Razorpay_keys_does_not_start_because_the_fake_gateway_is_local_only()
    {
        var failure = StartWith("Production", ("Sms:Provider", "Msg91"), ("Sms:Msg91AuthKey", "k"), ("Sms:OtpTemplateId", "t"), ("Razorpay:KeyId", ""));

        Assert.NotNull(failure);
        Assert.Contains("Razorpay__KeyId", AllMessages(failure));
    }

    [Fact]
    public void Production_with_the_local_photo_store_does_not_start()
    {
        var failure = StartWith("Production", ("Sms:Provider", "Msg91"), ("Sms:Msg91AuthKey", "k"), ("Sms:OtpTemplateId", "t"), ("Storage:Provider", "Local"));

        Assert.NotNull(failure);
        Assert.Contains("Storage:Provider=Local", AllMessages(failure));
    }
}
