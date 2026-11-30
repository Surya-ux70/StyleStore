using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StyleStore.Persistence;
using StyleStore.SharedKernel.Email;

namespace StyleStore.Notifications;

public static class NotificationsModule
{
    /// <summary>Email sending for the worker: the SendEmail outbox handler and the configured sender (validated at start-up).</summary>
    public static IServiceCollection AddNotifications(this IServiceCollection services)
    {
        services.AddOptions<EmailOptions>().BindConfiguration(EmailOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<EmailOptions>, EmailOptionsValidator>();

        services.AddHttpClient<ResendEmailSender>(client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddTransient<ConsoleEmailSender>();
        services.AddTransient<IEmailSender>(sp =>
            EmailOptionsValidator.EffectiveProvider(sp.GetRequiredService<IOptions<EmailOptions>>().Value, sp.GetRequiredService<IHostEnvironment>())
                .Equals("Resend", StringComparison.OrdinalIgnoreCase)
                ? sp.GetRequiredService<ResendEmailSender>()
                : sp.GetRequiredService<ConsoleEmailSender>());

        services.AddScoped<IOutboxHandler, SendEmailHandler>();
        services.AddJobHandler<SendSmsHandler>(SharedJobs.SendSms, TimeSpan.FromSeconds(30));
        return services;
    }
}
