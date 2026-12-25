using System.Reflection;
using Integrations.Application.Banks;
using Microsoft.Extensions.DependencyInjection;

namespace Integrations.Infrastructure.Banks.Statements;

internal static class BankStatementParserRegistration
{
    /// <summary>Registers every <see cref="IBankStatementParser"/> in <paramref name="assembly"/>.</summary>
    public static IServiceCollection AddBankStatementParsers(this IServiceCollection services, Assembly assembly)
    {
        var parsers = assembly.GetTypes().Where(t =>
            t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IBankStatementParser)));
        foreach (var parser in parsers)
        {
            services.AddSingleton(typeof(IBankStatementParser), parser);
        }

        return services;
    }
}
