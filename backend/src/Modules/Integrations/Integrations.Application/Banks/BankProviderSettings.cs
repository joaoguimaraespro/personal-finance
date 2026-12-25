using System.Security.Cryptography;
using Integrations.Application.Contracts;
using SharedKernel;

namespace Integrations.Application.Banks;

/// <summary>
/// The owner's own application at the bank provider: its id and its RSA private key. The key is encrypted with Data
/// Protection and is never returned by the API, logged, exported or exposed to AI clients.
/// </summary>
public sealed class BankProviderSettings : Entity
{
    public const int MaxApplicationIdLength = 100;
    public const int MaxKeyLength = 10_000;
    private const string KeyName = "privateKey";

    public static readonly Error InvalidKey = Error.Validation("BankProvider.Key",
        "Paste the application's RSA private key in PEM format, as Enable Banking gave it.");

    private BankProviderSettings() { }

    public BankProviderKind Provider { get; private set; }
    public string ApplicationId { get; private set; } = null!;
    public string ProtectedPrivateKey { get; private set; } = null!;

    public static BankProviderSettings Create(BankProviderKind provider, string applicationId, string privateKeyPem,
        ICredentialProtector protector)
    {
        var settings = new BankProviderSettings { Provider = provider };
        settings.Replace(applicationId, privateKeyPem, protector);
        return settings;
    }

    public void Replace(string applicationId, string privateKeyPem, ICredentialProtector protector)
    {
        ApplicationId = applicationId.Trim();
        ProtectedPrivateKey = protector.Protect(new Dictionary<string, string> { [KeyName] = privateKeyPem });
    }

    public string PrivateKeyPem(ICredentialProtector protector) =>
        protector.Unprotect(ProtectedPrivateKey).TryGetValue(KeyName, out var pem)
            ? pem
            : throw new ProviderConfigurationException("The bank provider key could not be read; enter it again.");

    public static Result ValidateKey(string privateKeyPem)
    {
        using var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(privateKeyPem);
            return rsa.ExportParameters(includePrivateParameters: true).D is { Length: > 0 }
                ? Result.Success()
                : Result.Failure(InvalidKey);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            return Result.Failure(InvalidKey);
        }
    }
}
