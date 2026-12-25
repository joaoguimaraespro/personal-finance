using Integrations.Application;
using Integrations.Application.Banks;
using Integrations.Application.Contracts;
using Integrations.Infrastructure.Banks.Demo;
using Integrations.Infrastructure.EnableBanking;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Integrations.Infrastructure.Banks;

internal sealed class BankProviderFactory(
    IConfiguration config,
    TimeProvider clock,
    IIntegrationsDb db,
    ICredentialProtector protector,
    IServiceProvider services) : IBankProviderFactory
{
    public async Task<IBankProvider> CreateAsync(BankProviderKind kind, CancellationToken ct) => kind switch
    {
        BankProviderKind.Demo when config.GetValue<bool>("Integrations:EnableDemo") => new DemoBankProvider(clock),
        BankProviderKind.EnableBanking => await EnableBankingAsync(ct),
        _ => throw new ProviderConfigurationException($"The {kind} bank provider is not enabled on this server."),
    };

    private async Task<IBankProvider> EnableBankingAsync(CancellationToken ct)
    {
        var settings = await db.BankProviderSettings.AsNoTracking()
                           .FirstOrDefaultAsync(s => s.Provider == BankProviderKind.EnableBanking, ct)
                       ?? throw new ProviderConfigurationException(
                           "Enter your Enable Banking application id and private key first.");
        var client = services.GetRequiredService<EnableBankingClient>()
            .Configure(settings.ApplicationId, settings.PrivateKeyPem(protector));
        return new EnableBankingProvider(client);
    }
}
