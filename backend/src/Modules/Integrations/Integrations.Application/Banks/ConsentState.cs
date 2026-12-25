using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Integrations.Application.Banks;

/// <summary>
/// The value the bank hands back with the owner after consent. Only its SHA-256 hash is stored, it can be used once,
/// and it expires after <see cref="Lifetime"/>.
/// </summary>
public sealed record ConsentState(string Value, string Hash)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private const int RandomBytes = 32;

    public static ConsentState New()
    {
        var value = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(RandomBytes));
        return new ConsentState(value, HashOf(value));
    }

    public static string HashOf(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(value)));
}
