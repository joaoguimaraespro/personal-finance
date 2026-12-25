using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Integrations.Application;
using Integrations.Application.Banks;

namespace Integrations.Tests;

public sealed class BankConsentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private sealed class ReversibleProtector : ICredentialProtector
    {
        public string Protect(IReadOnlyDictionary<string, string> credentials) =>
            "enc:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(credentials)));

        public IReadOnlyDictionary<string, string> Unprotect(string protectedCredentials) =>
            JsonSerializer.Deserialize<Dictionary<string, string>>(
                Encoding.UTF8.GetString(Convert.FromBase64String(protectedCredentials["enc:".Length..]))) ?? [];
    }

    private static BankConnection Pending() =>
        BankConnection.Create(BankProviderKind.Demo, "Banco Demo", "pt", "Demo");

    [Fact]
    public void A_new_state_is_32_random_bytes_and_only_its_sha256_hash_is_kept()
    {
        var first = ConsentState.New();
        var second = ConsentState.New();

        Base64Url.DecodeFromChars(first.Value).Length.ShouldBe(32);
        first.Value.ShouldNotBe(second.Value);
        first.Hash.ShouldBe(Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(first.Value))));
        first.Hash.ShouldNotContain(first.Value);
        ConsentState.HashOf(first.Value).ShouldBe(first.Hash);
    }

    [Fact]
    public void A_state_can_be_used_once_within_15_minutes()
    {
        var connection = Pending();
        var state = ConsentState.New();
        connection.AwaitConsent(state.Hash, Now);

        connection.ConsentStateHash.ShouldBe(state.Hash);
        connection.ConsentStateExpiresAtUtc.ShouldBe(Now.Add(ConsentState.Lifetime));
        ConsentState.Lifetime.ShouldBe(TimeSpan.FromMinutes(15));

        connection.UseConsentState(Now.AddMinutes(14)).IsSuccess.ShouldBeTrue();
        connection.ConsentStateHash.ShouldBeNull();
        connection.UseConsentState(Now.AddMinutes(14)).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void An_expired_state_is_refused_and_cleared()
    {
        var connection = Pending();
        connection.AwaitConsent(ConsentState.New().Hash, Now);

        var used = connection.UseConsentState(Now.AddMinutes(15).AddSeconds(1));

        used.IsFailure.ShouldBeTrue();
        used.Error.Code.ShouldBe("BankConsent.State");
        connection.ConsentStateHash.ShouldBeNull();
    }

    [Fact]
    public void Pausing_and_resuming_moves_between_active_and_paused_only()
    {
        var connection = Pending();
        connection.Pause().IsFailure.ShouldBeTrue();

        connection.Activate(new ReversibleProtector(), "sess-1", new DateOnly(2027, 6, 1));
        connection.Pause().IsSuccess.ShouldBeTrue();
        connection.Status.ShouldBe(BankConnectionStatus.Paused);
        connection.Resume().IsSuccess.ShouldBeTrue();
        connection.Status.ShouldBe(BankConnectionStatus.Active);
        connection.Resume().IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void Provider_settings_keep_the_private_key_encrypted()
    {
        var protector = new ReversibleProtector();
        using var rsa = RSA.Create(2048);
        var pem = rsa.ExportPkcs8PrivateKeyPem();

        var settings = BankProviderSettings.Create(BankProviderKind.EnableBanking, " app-0001 ", pem, protector);

        settings.ApplicationId.ShouldBe("app-0001");
        settings.ProtectedPrivateKey.ShouldNotContain("PRIVATE KEY");
        settings.PrivateKeyPem(protector).ShouldBe(pem);
    }

    [Fact]
    public void Only_an_rsa_private_key_in_pem_is_accepted()
    {
        using var rsa = RSA.Create(2048);

        BankProviderSettings.ValidateKey(rsa.ExportPkcs8PrivateKeyPem()).IsSuccess.ShouldBeTrue();
        BankProviderSettings.ValidateKey(rsa.ExportSubjectPublicKeyInfoPem()).IsFailure.ShouldBeTrue();
        BankProviderSettings.ValidateKey("not a key").IsFailure.ShouldBeTrue();
    }
}
