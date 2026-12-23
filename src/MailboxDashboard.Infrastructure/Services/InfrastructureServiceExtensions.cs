using MailboxDashboard.Infrastructure.Collectors;
using MailboxDashboard.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailboxDashboard.Infrastructure.Services;

public static class InfrastructureServiceExtensions
{
    public static IHostApplicationBuilder AddMailboxDashboardInfrastructure(this IHostApplicationBuilder builder)
    {
        builder.AddMailboxDashboardStorage();

        builder.Services.AddHttpClient("MicrosoftGraph", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(120);
        });

        builder.Services.AddScoped<IMailboxCollector, DemoDataMailboxCollector>();
        builder.Services.AddScoped<IMailboxCollector, MicrosoftGraphMailboxCollector>();
        builder.Services.AddScoped<IMailboxCollector, ExchangeOnlinePowerShellCollector>();

        builder.Services.AddSingleton<RuntimeConfigService>();
        builder.Services.AddScoped<AlertNotificationService>();
        builder.Services.AddScoped<CollectionOrchestrator>();
        builder.Services.AddScoped<MailboxQueryService>();

        return builder;
    }
}
