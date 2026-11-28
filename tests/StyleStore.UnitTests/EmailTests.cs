using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StyleStore.Notifications;
using StyleStore.SharedKernel.Email;

namespace StyleStore.UnitTests;

public class EmailTests
{
    private sealed class FakeHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent("{\"id\":\"x\"}", Encoding.UTF8, "application/json") };
        }
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = "/";

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private static readonly EmailMessage Message = new("owner@example.com", "Reset your password", "Open https://x/reset?token=abc");

    private static ResendEmailSender Sender(FakeHandler handler) => new(
        new HttpClient(handler),
        Options.Create(new EmailOptions { Provider = "Resend", ResendApiKey = "re_secret", From = "StyleStore <no-reply@example.com>" }),
        NullLogger<ResendEmailSender>.Instance);

    [Fact]
    public async Task Resend_gets_from_to_subject_text_and_a_bearer_key()
    {
        var handler = new FakeHandler(HttpStatusCode.OK);

        await Sender(handler).SendAsync(Message);

        Assert.Equal("https://api.resend.com/emails", handler.Request!.RequestUri!.ToString());
        Assert.Equal("Bearer", handler.Request.Headers.Authorization!.Scheme);
        Assert.Equal("re_secret", handler.Request.Headers.Authorization.Parameter);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("StyleStore <no-reply@example.com>", body.RootElement.GetProperty("from").GetString());
        Assert.Equal("owner@example.com", body.RootElement.GetProperty("to")[0].GetString());
        Assert.Equal("Reset your password", body.RootElement.GetProperty("subject").GetString());
        Assert.Contains("token=abc", body.RootElement.GetProperty("text").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_refusal_throws_without_the_text_in_the_message(HttpStatusCode status)
    {
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => Sender(new FakeHandler(status)).SendAsync(Message));

        Assert.DoesNotContain("token=abc", ex.Message);
    }

    [Fact]
    public async Task The_handler_sends_the_queued_email_and_asks_for_the_payload_to_be_erased()
    {
        var recorder = new RecordingSender();
        var handler = new SendEmailHandler(recorder);

        await handler.HandleAsync(Guid.NewGuid(), JsonSerializer.Serialize(Message, new JsonSerializerOptions(JsonSerializerDefaults.Web)), default);

        Assert.Equal(Message, Assert.Single(recorder.Sent));
        Assert.True(handler.ErasePayloadWhenDone);
        Assert.Equal(EmailOutbox.EventType, handler.EventType);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"to\":\"\",\"subject\":\"s\",\"text\":\"t\"}")]
    [InlineData("{\"to\":\"a@b.com\",\"subject\":\"\",\"text\":\"t\"}")]
    public async Task A_payload_without_recipient_or_subject_fails_so_it_can_be_seen(string payload)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SendEmailHandler(new RecordingSender()).HandleAsync(Guid.NewGuid(), payload, default));
    }

    [Theory]
    [InlineData("Development", "", true)]
    [InlineData("Testing", "", true)]
    [InlineData("Production", "", false)]
    [InlineData("Production", "Console", false)]
    [InlineData("Staging", "Console", false)]
    [InlineData("Development", "Carrier pigeon", false)]
    public void Start_up_validation_allows_the_console_sender_only_locally(string environment, string provider, bool ok)
    {
        var result = new EmailOptionsValidator(new FakeEnvironment(environment)).Validate(null, new EmailOptions { Provider = provider });

        Assert.Equal(ok, result.Succeeded);
    }

    [Fact]
    public void Resend_needs_a_key_and_a_sender_and_names_what_is_missing()
    {
        var validator = new EmailOptionsValidator(new FakeEnvironment("Production"));

        var failure = validator.Validate(null, new EmailOptions { Provider = "Resend" }).FailureMessage;

        Assert.Contains("Email__ResendApiKey", failure);
        Assert.Contains("Email__From", failure);
        Assert.True(validator.Validate(null, new EmailOptions { Provider = "Resend", ResendApiKey = "k", From = "a@b.com" }).Succeeded);
    }

    private sealed class RecordingSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }
}
