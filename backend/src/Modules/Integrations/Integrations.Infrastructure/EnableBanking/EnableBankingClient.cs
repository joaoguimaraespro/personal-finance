using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Integrations.Application.Contracts;
using SharedKernel.Http;

namespace Integrations.Infrastructure.EnableBanking;

/// <summary>
/// Minimal Enable Banking client for account information only: list banks, start and complete the owner's consent,
/// read account details, balances and transactions, and revoke the session. The HttpClient is wrapped in an
/// allow-list of exactly these requests, so no payment request can leave the process. Each request is signed with a
/// short-lived RS256 JWT built from the owner's application key.
/// </summary>
internal sealed class EnableBankingClient(HttpClient http, TimeProvider clock)
{
    public const string Host = "api.enablebanking.com";
    private const string BaseUrl = "https://" + Host;
    private const string PeriodRefusedCode = "WRONG_TRANSACTIONS_PERIOD";
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>Everything the integration may call; any other request is blocked before it leaves the process.</summary>
    public static IEnumerable<AllowedRequest> AllowList() =>
    [
        AllowedRequest.Get(Host, "/aspsps"),
        AllowedRequest.Post(Host, "/auth"),
        AllowedRequest.Post(Host, "/sessions"),
        AllowedRequest.Get(Host, "/sessions/[^/]+"),
        AllowedRequest.Delete(Host, "/sessions/[^/]+"),
        AllowedRequest.Get(Host, "/accounts/[^/]+/details"),
        AllowedRequest.Get(Host, "/accounts/[^/]+/balances"),
        AllowedRequest.Get(Host, "/accounts/[^/]+/transactions"),
    ];

    private string? _applicationId;
    private RSA? _key;

    public EnableBankingClient Configure(string applicationId, string privateKeyPem)
    {
        var key = RSA.Create();
        try
        {
            key.ImportFromPem(privateKeyPem);
            if (key.ExportParameters(includePrivateParameters: true).D is null)
            {
                throw new CryptographicException();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            key.Dispose();
            throw new ProviderConfigurationException("The Enable Banking private key is not a valid RSA private key (PEM).");
        }

        _applicationId = applicationId.Trim();
        _key = key;
        return this;
    }

    /// <summary>The bearer token for the next request: RS256, valid for one hour.</summary>
    public string CreateJwt()
    {
        if (_applicationId is null || _key is null)
        {
            throw new ProviderConfigurationException("Enable Banking is not configured.");
        }

        var now = clock.GetUtcNow();
        var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { typ = "JWT", alg = "RS256", kid = _applicationId }));
        var claims = Encode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = "enablebanking.com",
            aud = Host,
            iat = now.ToUnixTimeSeconds(),
            exp = now.Add(TokenLifetime).ToUnixTimeSeconds(),
        }));
        var signature = _key.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        return $"{header}.{claims}.{Encode(signature)}";
    }

    public Task<T> GetAsync<T>(string pathAndQuery, CancellationToken ct) =>
        SendAsync<T>(new HttpRequestMessage(HttpMethod.Get, BaseUrl + pathAndQuery), ct);

    public Task<T> PostAsync<T>(string path, object body, CancellationToken ct) =>
        SendAsync<T>(new HttpRequestMessage(HttpMethod.Post, BaseUrl + path)
        {
            Content = JsonContent.Create(body, options: Json),
        }, ct);

    public async Task DeleteAsync(string path, CancellationToken ct)
    {
        using var response = await SendRawAsync(new HttpRequestMessage(HttpMethod.Delete, BaseUrl + path), ct);
    }

    public static string Query(params (string Name, string? Value)[] parameters) =>
        "?" + string.Join('&', parameters.Where(p => p.Value is not null)
            .Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value!)}"));

    public static string Segment(string value) => Uri.EscapeDataString(value);

    public static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<T> SendAsync<T>(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await SendRawAsync(request, ct);
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, ct)
                ?? throw new ProviderUnavailableException("Enable Banking returned an empty response.");
        }
        catch (JsonException ex)
        {
            throw new ProviderUnavailableException("Enable Banking returned a response that could not be read.", ex);
        }
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateJwt());
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new ProviderUnavailableException("Enable Banking could not be reached.", ex);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = response.StatusCode;
        var isPeriodRefused = (await response.Content.ReadAsStringAsync(ct))
            .Contains(PeriodRefusedCode, StringComparison.Ordinal);
        response.Dispose();
        if (isPeriodRefused)
        {
            throw new TransactionsPeriodRefusedException();
        }

        throw status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                new ProviderConfigurationException(
                    "The bank consent has expired or was revoked, or the Enable Banking application was refused."),
            HttpStatusCode.NotFound => new ProviderConfigurationException("The bank session or account no longer exists."),
            _ => new ProviderUnavailableException($"Enable Banking answered {(int)status}; the next sync tries again."),
        };
    }

    private static string Encode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>The bank keeps no movements as far back as the request asked for.</summary>
internal sealed class TransactionsPeriodRefusedException()
    : Exception("The bank does not share movements from that far back.");
