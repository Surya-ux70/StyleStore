using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StyleStore.Identity.Auth;
using StyleStore.Identity.Sms;
using StyleStore.SharedKernel.Sms;

namespace StyleStore.UnitTests;

public class SmsSenderTests
{
    private sealed class FakeHandler(HttpStatusCode status, string body = "{\"type\":\"success\"}") : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    private static readonly SmsMessage Otp = new("+919876543210", SmsTemplate.Otp, new Dictionary<string, string> { ["OTP"] = "123456" });

    private static SmsOptions Settings(Action<SmsOptions>? tweak = null)
    {
        var options = new SmsOptions { Provider = "Msg91", Msg91AuthKey = "secret-auth-key", OtpTemplateId = "tmpl-1", SenderId = "STYLST" };
        tweak?.Invoke(options);
        return options;
    }

    private static Msg91SmsSender Sender(FakeHandler handler, SmsOptions options, ListLogger<Msg91SmsSender>? log = null) =>
        new(new HttpClient(handler), Options.Create(options), log ?? new ListLogger<Msg91SmsSender>());

    // ---------- MSG91 ----------

    [Fact]
    public async Task Msg91_gets_the_template_the_number_without_plus_the_code_and_the_auth_key()
    {
        var handler = new FakeHandler(HttpStatusCode.OK);

        await Sender(handler, Settings()).SendAsync(Otp);

        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("https://control.msg91.com/api/v5/flow/", handler.Request.RequestUri!.ToString());
        Assert.Equal("secret-auth-key", handler.Request.Headers.GetValues("authkey").Single());
        using var body = JsonDocument.Parse(handler.RequestBody!);
        Assert.Equal("tmpl-1", body.RootElement.GetProperty("template_id").GetString());
        Assert.Equal("STYLST", body.RootElement.GetProperty("sender").GetString());
        var recipient = body.RootElement.GetProperty("recipients")[0];
        Assert.Equal("919876543210", recipient.GetProperty("mobiles").GetString());
        Assert.Equal("123456", recipient.GetProperty("OTP").GetString());
    }

    [Fact]
    public async Task Msg91_uses_the_configured_variable_name_and_leaves_out_an_empty_sender()
    {
        var handler = new FakeHandler(HttpStatusCode.OK);

        await Sender(handler, Settings(o => { o.OtpVariableName = "VAR1"; o.SenderId = ""; })).SendAsync(Otp);

        using var body = JsonDocument.Parse(handler.RequestBody!);
        Assert.Equal("123456", body.RootElement.GetProperty("recipients")[0].GetProperty("VAR1").GetString());
        Assert.False(body.RootElement.TryGetProperty("sender", out _));
    }

    [Fact]
    public async Task Msg91_uses_the_configured_base_url()
    {
        var handler = new FakeHandler(HttpStatusCode.OK);

        await Sender(handler, Settings(o => o.Msg91BaseUrl = "https://sandbox.example.test")).SendAsync(Otp);

        Assert.Equal("https://sandbox.example.test/api/v5/flow/", handler.Request!.RequestUri!.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_failing_status_throws_and_the_log_has_neither_code_nor_full_number_nor_key(HttpStatusCode status)
    {
        var log = new ListLogger<Msg91SmsSender>();
        var handler = new FakeHandler(status, "{\"message\":\"echo 919876543210 123456 secret-auth-key\"}");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => Sender(handler, Settings(), log).SendAsync(Otp));

        var everything = ex.Message + string.Join('\n', log.Lines);
        Assert.DoesNotContain("123456", everything);
        Assert.DoesNotContain("9876543210", everything);
        Assert.DoesNotContain("secret-auth-key", everything);
        Assert.Contains("3210", string.Join('\n', log.Lines)); // the masked number is there
    }

    [Fact]
    public async Task A_200_that_says_type_error_is_still_a_failure()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "{\"type\":\"error\",\"message\":\"Template not found\"}");

        await Assert.ThrowsAsync<HttpRequestException>(() => Sender(handler, Settings()).SendAsync(Otp));
    }

    [Theory]
    [InlineData("{\"type\":\"success\",\"message\":\"abc\"}")]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("")]
    public async Task Other_200_answers_count_as_sent(string body)
    {
        await Sender(new FakeHandler(HttpStatusCode.OK, body), Settings()).SendAsync(Otp);
    }

    // ---------- console ----------

    [Fact]
    public async Task The_console_sender_logs_the_code_and_only_a_masked_number()
    {
        var log = new ListLogger<ConsoleSmsSender>();

        await new ConsoleSmsSender(log).SendAsync(Otp);

        var line = Assert.Single(log.Lines);
        Assert.Contains("123456", line);
        Assert.Contains("3210", line);
        Assert.DoesNotContain("9876543210", line);
    }

    // ---------- startup validation ----------

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = "/";

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private static string? Validate(SmsOptions options, string environment) =>
        new SmsOptionsValidator(new FakeEnvironment(environment)).Validate(null, options).FailureMessage;

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void Unset_provider_means_console_on_a_developer_machine_and_in_tests(string environment)
    {
        Assert.Null(Validate(new SmsOptions(), environment));
        Assert.Equal("Console", SmsOptionsValidator.EffectiveProvider(new SmsOptions(), new FakeEnvironment(environment)));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Unset_provider_is_an_error_everywhere_else(string environment)
    {
        Assert.Contains("Sms__Provider is not set", Validate(new SmsOptions(), environment));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void The_console_sender_is_refused_outside_development(string environment)
    {
        Assert.Contains("only allowed in Development", Validate(new SmsOptions { Provider = "Console" }, environment));
    }

    [Fact]
    public void Msg91_needs_its_key_and_template_and_names_what_is_missing()
    {
        var failure = Validate(new SmsOptions { Provider = "Msg91" }, "Production");

        Assert.Contains("Sms__Msg91AuthKey", failure);
        Assert.Contains("Sms__OtpTemplateId", failure);
        Assert.Null(Validate(Settings(), "Production"));
    }

    [Fact]
    public void An_unknown_provider_is_an_error()
    {
        Assert.Contains("not known", Validate(new SmsOptions { Provider = "Twilio" }, "Development"));
    }
}
