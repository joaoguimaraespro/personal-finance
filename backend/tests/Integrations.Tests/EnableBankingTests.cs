using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Integrations.Application.Banks;
using Integrations.Application.Contracts;
using Integrations.Infrastructure.EnableBanking;
using SharedKernel.Http;

namespace Integrations.Tests;

public sealed class EnableBankingTests
{
    private const string ApplicationId = "00000000-0000-4000-8000-00000000a001";
    private const string Base = "https://api.enablebanking.com";
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly RSA Key = RSA.Create(2048);

    private static (EnableBankingProvider Provider, ScriptedHandler Http) Provider(ScriptedHandler? http = null)
    {
        http ??= new ScriptedHandler();
        var client = new HttpClient(new AllowListHttpHandler(EnableBankingClient.AllowList()) { InnerHandler = http });
        var api = new EnableBankingClient(client, new FixedClock()).Configure(ApplicationId, Key.ExportPkcs8PrivateKeyPem());
        return (new EnableBankingProvider(api), http);
    }

    private static HttpClient AllowListed(ScriptedHandler inner) =>
        new(new AllowListHttpHandler(EnableBankingClient.AllowList()) { InnerHandler = inner });

    private static string Transaction(string reference, string amount, string indicator, string status,
        string booked = "2026-12-10", string? remittance = "COMPRA SUPERMERCADO EXEMPLO") => $$$"""
        {"entry_reference":"{{{reference}}}","transaction_amount":{"currency":"EUR","amount":"{{{amount}}}"},
         "credit_debit_indicator":"{{{indicator}}}","status":"{{{status}}}","booking_date":"{{{booked}}}",
         "value_date":"{{{booked}}}","remittance_information":["{{{remittance}}}"],
         "creditor":{"name":"Supermercado Exemplo"},"creditor_account":{"iban":"PT50000000000000000004321"},
         "debtor":{"name":"Empresa Exemplo"},"debtor_account":{"iban":"PT50000000000000000008765"}}
        """;

    [Theory]
    [InlineData("POST", "/payments")]
    [InlineData("GET", "/payments/pay-0001")]
    [InlineData("POST", "/payments/pay-0001/transactions")]
    [InlineData("PUT", "/sessions/sess-0001")]
    [InlineData("DELETE", "/accounts/acc-0001")]
    [InlineData("POST", "/accounts/acc-0001/transactions")]
    [InlineData("GET", "/aspsps/x/../payments")]
    public async Task A_request_outside_the_allow_list_throws_before_sending(string method, string path)
    {
        var inner = new ScriptedHandler().On("/", "{}");
        using var http = AllowListed(inner);

        await Should.ThrowAsync<BlockedRequestException>(() =>
            http.SendAsync(new HttpRequestMessage(new HttpMethod(method), Base + path)));

        inner.Requests.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("GET", "/aspsps")]
    [InlineData("POST", "/auth")]
    [InlineData("POST", "/sessions")]
    [InlineData("GET", "/sessions/sess-0001")]
    [InlineData("DELETE", "/sessions/sess-0001")]
    [InlineData("GET", "/accounts/acc-0001/details")]
    [InlineData("GET", "/accounts/acc-0001/balances")]
    [InlineData("GET", "/accounts/acc-0001/transactions")]
    public async Task The_eight_read_and_consent_requests_pass(string method, string path)
    {
        var inner = new ScriptedHandler().On("/", "{}");
        using var http = AllowListed(inner);

        await http.SendAsync(new HttpRequestMessage(new HttpMethod(method), Base + path));

        inner.Requests.ShouldHaveSingleItem();
        EnableBankingClient.AllowList().Count().ShouldBe(8);
    }

    [Fact]
    public async Task Another_host_or_plain_http_is_refused()
    {
        var inner = new ScriptedHandler().On("/", "{}");
        using var http = AllowListed(inner);

        await Should.ThrowAsync<BlockedRequestException>(() => http.GetAsync("https://example.test/aspsps"));
        await Should.ThrowAsync<BlockedRequestException>(() => http.GetAsync("http://api.enablebanking.com/aspsps"));
        inner.Requests.ShouldBeEmpty();
    }

    [Fact]
    public void The_jwt_verifies_with_the_public_key_and_carries_the_required_claims()
    {
        var client = new EnableBankingClient(new HttpClient(), new FixedClock())
            .Configure(ApplicationId, Key.ExportPkcs8PrivateKeyPem());

        var jwt = client.CreateJwt();

        var parts = jwt.Split('.');
        parts.Length.ShouldBe(3);
        Key.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64Url(parts[2]),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).ShouldBeTrue();
        var header = JsonDocument.Parse(Base64Url(parts[0])).RootElement;
        header.GetProperty("typ").GetString().ShouldBe("JWT");
        header.GetProperty("alg").GetString().ShouldBe("RS256");
        header.GetProperty("kid").GetString().ShouldBe(ApplicationId);
        var claims = JsonDocument.Parse(Base64Url(parts[1])).RootElement;
        claims.GetProperty("iss").GetString().ShouldBe("enablebanking.com");
        claims.GetProperty("aud").GetString().ShouldBe("api.enablebanking.com");
        claims.GetProperty("iat").GetInt64().ShouldBe(Now.ToUnixTimeSeconds());
        claims.GetProperty("exp").GetInt64().ShouldBe(Now.AddHours(1).ToUnixTimeSeconds());
    }

    [Fact]
    public void A_jwt_signed_with_another_key_does_not_verify()
    {
        using var other = RSA.Create(2048);
        var jwt = new EnableBankingClient(new HttpClient(), new FixedClock())
            .Configure(ApplicationId, other.ExportPkcs8PrivateKeyPem()).CreateJwt();
        var parts = jwt.Split('.');

        Key.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64Url(parts[2]),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).ShouldBeFalse();
    }

    [Fact]
    public void A_key_that_is_not_an_rsa_private_key_is_refused()
    {
        Should.Throw<ProviderConfigurationException>(() =>
            new EnableBankingClient(new HttpClient(), new FixedClock()).Configure(ApplicationId, "not a key"));
    }

    [Fact]
    public async Task Every_request_carries_a_bearer_jwt()
    {
        var (provider, http) = Provider(new ScriptedHandler().On("/aspsps", """{"aspsps":[]}"""));

        await provider.GetInstitutionsAsync("PT", CancellationToken.None);

        var auth = http.Requests.ShouldHaveSingleItem().Headers.Authorization.ShouldNotBeNull();
        auth.Scheme.ShouldBe("Bearer");
        auth.Parameter.ShouldNotBeNull().Split('.').Length.ShouldBe(3);
    }

    [Fact]
    public async Task Institutions_list_the_bank_with_its_longest_consent_in_days()
    {
        var (provider, http) = Provider(new ScriptedHandler().On("/aspsps", """
            {"aspsps":[{"name":"Banco Exemplo","country":"PT","logo":"https://logos.example.test/banco.png",
              "maximum_consent_validity":15552000,"psu_types":["personal","business"]},
             {"name":"Banco Empresas","country":"PT","logo":null,"maximum_consent_validity":7776000,
              "psu_types":["business"]}]}
            """));

        var banks = await provider.GetInstitutionsAsync("PT", CancellationToken.None);

        http.Requests[0].RequestUri!.Query.ShouldContain("country=PT");
        var bank = banks.ShouldHaveSingleItem();
        bank.Name.ShouldBe("Banco Exemplo");
        bank.MaxConsentDays.ShouldBe(180);
        bank.Logo.ShouldBe(new Uri("https://logos.example.test/banco.png"));
    }

    [Fact]
    public async Task Starting_consent_asks_for_personal_read_access_until_the_chosen_day()
    {
        var (provider, http) = Provider(new ScriptedHandler()
            .On("/auth", """{"url":"https://bank.example.test/consent?x=1","authorization_id":"auth-0001"}"""));

        var start = await provider.StartConsentAsync(new ConsentRequest("Banco Exemplo", "PT", "state-0001",
            new Uri("https://finance.example.test/api/banks/callback"), new DateOnly(2027, 6, 15)), CancellationToken.None);

        start.RedirectUrl.ShouldBe(new Uri("https://bank.example.test/consent?x=1"));
        var body = JsonDocument.Parse(await http.Requests[0].Content!.ReadAsStringAsync()).RootElement;
        body.GetProperty("aspsp").GetProperty("name").GetString().ShouldBe("Banco Exemplo");
        body.GetProperty("aspsp").GetProperty("country").GetString().ShouldBe("PT");
        body.GetProperty("state").GetString().ShouldBe("state-0001");
        body.GetProperty("redirect_url").GetString().ShouldBe("https://finance.example.test/api/banks/callback");
        body.GetProperty("psu_type").GetString().ShouldBe("personal");
        body.GetProperty("access").GetProperty("valid_until").GetString().ShouldStartWith("2027-06-15");
    }

    [Fact]
    public async Task Completing_consent_returns_the_session_and_only_the_iban_suffix()
    {
        var (provider, _) = Provider(new ScriptedHandler().On("/sessions", """
            {"session_id":"sess-0001","access":{"valid_until":"2027-06-15T00:00:00.000000+00:00"},
             "accounts":[{"uid":"acc-0001","account_id":{"iban":"PT50000000000000000001234"},"name":"Conta Exemplo",
                          "currency":"EUR"}]}
            """));

        var session = await provider.CompleteConsentAsync("code-0001", CancellationToken.None);

        session.SessionId.ShouldBe("sess-0001");
        session.ValidUntil.ShouldBe(new DateOnly(2027, 6, 15));
        var account = session.Accounts.ShouldHaveSingleItem();
        account.ProviderAccountId.ShouldBe("acc-0001");
        account.IbanSuffix.ShouldBe("1234");
        account.Name.ShouldBe("Conta Exemplo");
    }

    [Fact]
    public async Task Accounts_of_a_session_are_read_from_their_details()
    {
        var (provider, http) = Provider(new ScriptedHandler()
            .On("/sessions/sess-0001", """{"status":"AUTHORIZED","accounts":["acc-0001","acc-0002"]}""")
            .On("/accounts/acc-0001/details", """{"uid":"acc-0001","account_id":{"iban":"PT50000000000000000001111"},"name":"Conta","currency":"EUR"}""")
            .On("/accounts/acc-0002/details", """{"uid":"acc-0002","account_id":{"iban":"PT50000000000000000002222"},"name":"Poupança","currency":"EUR"}"""));

        var accounts = await provider.GetAccountsAsync("sess-0001", CancellationToken.None);

        accounts.Select(a => (a.ProviderAccountId, a.IbanSuffix)).ShouldBe([("acc-0001", "1111"), ("acc-0002", "2222")]);
        http.Requests.Select(r => r.Method).ShouldAllBe(m => m == HttpMethod.Get);
    }

    [Fact]
    public async Task Only_booked_movements_are_returned_with_a_positive_amount_and_direction()
    {
        var (provider, _) = Provider(new ScriptedHandler().On("/accounts/acc-0001/transactions", $$"""
            {"transactions":[{{Transaction("ref-1", "47.45", "DBIT", "BOOK")}},
                             {{Transaction("ref-2", "1850.00", "CRDT", "BOOK", remittance: "TRF SALARIO")}},
                             {{Transaction("ref-3", "7.80", "DBIT", "PDNG")}}],
             "continuation_key":null}
            """));

        var page = await provider.GetTransactionsAsync("sess-0001", "acc-0001", new DateOnly(2026, 9, 18), null,
            CancellationToken.None);

        page.ContinuationKey.ShouldBeNull();
        page.Transactions.Count.ShouldBe(2);
        page.Transactions.ShouldAllBe(t => t.IsBooked);
        var spent = page.Transactions[0];
        spent.EntryReference.ShouldBe("ref-1");
        spent.Amount.ShouldBe(47.45m);
        spent.IsCredit.ShouldBeFalse();
        spent.Description.ShouldBe("COMPRA SUPERMERCADO EXEMPLO");
        spent.CounterpartyName.ShouldBe("Supermercado Exemplo");
        spent.CounterpartyIbanSuffix.ShouldBe("4321");
        spent.BookingDate.ShouldBe(new DateOnly(2026, 12, 10));
        var salary = page.Transactions[1];
        salary.IsCredit.ShouldBeTrue();
        salary.Amount.ShouldBe(1850m);
        salary.CounterpartyName.ShouldBe("Empresa Exemplo");
        salary.CounterpartyIbanSuffix.ShouldBe("8765");
    }

    [Fact]
    public async Task An_empty_page_with_a_key_keeps_paging()
    {
        var (provider, http) = Provider(new ScriptedHandler()
            .On("/accounts/acc-0001/transactions?date_from=2026-09-18&continuation_key=k2",
                $$"""{"transactions":[{{Transaction("ref-9", "2.40", "DBIT", "BOOK")}}],"continuation_key":null}""")
            .On("/accounts/acc-0001/transactions?date_from=2026-09-18&continuation_key=k1",
                """{"transactions":[],"continuation_key":"k2"}""")
            .On("/accounts/acc-0001/transactions?date_from=2026-09-18",
                $$"""{"transactions":[{{Transaction("ref-8", "5.00", "DBIT", "BOOK")}}],"continuation_key":"k1"}"""));
        var from = new DateOnly(2026, 9, 18);
        var read = new List<BankTransaction>();
        string? key = null;
        var pages = 0;

        do
        {
            var page = await provider.GetTransactionsAsync("sess-0001", "acc-0001", from, key, CancellationToken.None);
            read.AddRange(page.Transactions);
            key = page.ContinuationKey;
            pages++;
        }
        while (key is not null);

        pages.ShouldBe(3);
        read.Select(t => t.EntryReference).ShouldBe(["ref-8", "ref-9"]);
        HttpUtility.ParseQueryString(http.Requests[1].RequestUri!.Query)["continuation_key"].ShouldBe("k1");
    }

    [Fact]
    public async Task A_start_before_the_banks_history_reads_from_the_oldest_day_it_allows()
    {
        const string path = "/accounts/acc-0001/transactions?date_from=2020-01-01";
        var (provider, http) = Provider(new ScriptedHandler()
            .On(path, """{"code":422,"error":"WRONG_TRANSACTIONS_PERIOD","message":"Wrong transactions period requested"}""",
                HttpStatusCode.UnprocessableEntity)
            .On(path + "&strategy=longest",
                $$"""{"transactions":[{{Transaction("ref-1", "5.00", "DBIT", "BOOK")}}],"continuation_key":"k1"}""")
            .On(path + "&strategy=longest&continuation_key=k1",
                $$"""{"transactions":[{{Transaction("ref-2", "2.40", "DBIT", "BOOK")}}],"continuation_key":null}"""));
        var from = new DateOnly(2020, 1, 1);

        var first = await provider.GetTransactionsAsync("sess-0001", "acc-0001", from, null, CancellationToken.None);
        var second = await provider.GetTransactionsAsync("sess-0001", "acc-0001", from, first.ContinuationKey,
            CancellationToken.None);

        first.Transactions.Concat(second.Transactions).Select(t => t.EntryReference).ShouldBe(["ref-1", "ref-2"]);
        second.ContinuationKey.ShouldBeNull();
        http.Requests.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Another_refused_transactions_request_is_not_asked_again()
    {
        var (provider, http) = Provider(new ScriptedHandler().On("/accounts/acc-0001/transactions",
            """{"code":422,"error":"WRONG_REQUEST_PARAMETERS"}""", HttpStatusCode.UnprocessableEntity));

        await Should.ThrowAsync<ProviderUnavailableException>(() => provider.GetTransactionsAsync("sess-0001",
            "acc-0001", new DateOnly(2026, 9, 18), null, CancellationToken.None));

        http.Requests.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Balances_are_read_as_exact_decimals()
    {
        var (provider, _) = Provider(new ScriptedHandler().On("/accounts/acc-0001/balances", """
            {"balances":[{"name":"Booked","balance_amount":{"currency":"EUR","amount":"1234.56"},
                          "balance_type":"CLBD","reference_date":"2026-12-16"}]}
            """));

        var balance = (await provider.GetBalancesAsync("sess-0001", "acc-0001", CancellationToken.None))
            .ShouldHaveSingleItem();

        balance.Amount.ShouldBe(1234.56m);
        balance.Type.ShouldBe("CLBD");
        balance.On.ShouldBe(new DateOnly(2026, 12, 16));
    }

    [Fact]
    public async Task Revoking_deletes_the_session()
    {
        var (provider, http) = Provider(new ScriptedHandler().On("/sessions/sess-0001", "{}"));

        await provider.RevokeConsentAsync("sess-0001", CancellationToken.None);

        var request = http.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Delete);
        request.RequestUri!.AbsolutePath.ShouldBe("/sessions/sess-0001");
    }

    [Fact]
    public async Task A_rejected_session_needs_the_owners_attention_without_echoing_the_response()
    {
        var (provider, _) = Provider(new ScriptedHandler().On("/accounts/acc-0001/transactions",
            """{"error":"EXPIRED_SESSION","message":"Session sess-secret-1 expired for PT50000000000000000001234"}""",
            HttpStatusCode.Unauthorized));

        var error = await Should.ThrowAsync<ProviderConfigurationException>(() =>
            provider.GetTransactionsAsync("sess-0001", "acc-0001", new DateOnly(2026, 9, 18), null,
                CancellationToken.None));

        error.Message.ShouldNotContain("sess-secret-1");
        error.Message.ShouldNotContain("PT50");
    }

    [Fact]
    public async Task Rate_limits_and_server_errors_are_temporary()
    {
        var (provider, _) = Provider(new ScriptedHandler()
            .On("/accounts/acc-0001/transactions", """{"message":"slow down"}""", HttpStatusCode.TooManyRequests));

        await Should.ThrowAsync<ProviderUnavailableException>(() =>
            provider.GetTransactionsAsync("sess-0001", "acc-0001", new DateOnly(2026, 9, 18), null,
                CancellationToken.None));
    }

    private static byte[] Base64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        return Convert.FromBase64String(padded);
    }
}
