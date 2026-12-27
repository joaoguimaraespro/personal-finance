using FluentValidation;
using Integrations.Application.Instruments;
using Integrations.Application.Sync;
using Microsoft.Extensions.DependencyInjection;

namespace Integrations.Application;

public static class IntegrationsModule
{
    public static IServiceCollection AddIntegrationsApplication(this IServiceCollection services)
    {
        services.AddValidatorsFromAssemblyContaining<CreateConnectionValidator>();
        services.AddSingleton<SyncQueue>();
        services.AddScoped<SyncPipeline>();
        services.AddScoped<Banks.BankAccountSync>();
        services.AddScoped<Banks.BankSyncPipeline>();
        services.AddSingleton<Banks.BankSyncQueue>();
        services.AddSingleton<Banks.BankStatementReader>();
        services.AddScoped<Banks.StatementImport>();
        services.AddScoped<Finance.Application.Abstractions.IBankFeeds, Banks.BankFeeds>();
        services.AddScoped<PortfolioInstrumentSource>();
        services.AddScoped<SharedKernel.Notifications.INotificationSource, Connections.ConnectionNotificationSource>();
        services.AddScoped<SharedKernel.Notifications.INotificationSource, Banks.BankConnectionNotificationSource>();
        return services;
    }
}
