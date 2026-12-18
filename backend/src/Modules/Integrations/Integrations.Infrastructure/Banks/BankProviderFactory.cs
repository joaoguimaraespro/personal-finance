using Integrations.Application.Banks;
using Integrations.Application.Contracts;
using Integrations.Infrastructure.Banks.Demo;
using Microsoft.Extensions.Configuration;

namespace Integrations.Infrastructure.Banks;

internal sealed class BankProviderFactory(IConfiguration config, TimeProvider clock) : IBankProviderFactory
{
    public IBankProvider Create(BankProviderKind kind) => kind switch
    {
        BankProviderKind.Demo when config.GetValue<bool>("Integrations:EnableDemo") => new DemoBankProvider(clock),
        _ => throw new ProviderConfigurationException($"The {kind} bank provider is not enabled on this server."),
    };
}
