using System.Globalization;
using Integrations.Application.Banks;
using Integrations.Application.Contracts;

namespace Integrations.Infrastructure.EnableBanking;

/// <summary>
/// The owner's bank accounts through Enable Banking (PSD2 account information). Only booked movements are returned,
/// amounts as positive decimals with their direction, and only the last four characters of any IBAN.
/// </summary>
internal sealed class EnableBankingProvider(EnableBankingClient client) : IBankProvider
{
    private const string PersonalAccounts = "personal";
    private const string Booked = "BOOK";
    private const string Credit = "CRDT";
    private const string Longest = "longest";
    private const string LongestKeyPrefix = Longest + ":";
    private const int IbanSuffixLength = 4;
    private const int SecondsPerDay = 86_400;

    public BankProviderKind Kind => BankProviderKind.EnableBanking;

    public async Task<IReadOnlyList<BankInstitution>> GetInstitutionsAsync(string country, CancellationToken ct)
    {
        var list = await client.GetAsync<AspspList>("/aspsps" + EnableBankingClient.Query(("country", country)), ct);
        return list.Aspsps
            .Where(a => a.PsuTypes is null || a.PsuTypes.Contains(PersonalAccounts))
            .Select(a => new BankInstitution(a.Name, a.Country, Uri.TryCreate(a.Logo, UriKind.Absolute, out var logo)
                ? logo
                : null, (int)(a.MaximumConsentValidity / SecondsPerDay)))
            .ToList();
    }

    public async Task<ConsentStart> StartConsentAsync(ConsentRequest request, CancellationToken ct)
    {
        var validUntil = request.ValidUntil.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var started = await client.PostAsync<AuthResponse>("/auth", new AuthRequest(
            new Access(validUntil.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)),
            new Aspsp(request.Bank, request.Country),
            request.State,
            request.RedirectUrl.ToString(),
            PersonalAccounts), ct);
        return Uri.TryCreate(started.Url, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps
            ? new ConsentStart(url)
            : throw new ProviderUnavailableException("Enable Banking did not return a valid bank sign-in address.");
    }

    public async Task<BankSession> CompleteConsentAsync(string code, CancellationToken ct)
    {
        var session = await client.PostAsync<SessionResponse>("/sessions", new SessionRequest(code), ct);
        return new BankSession(session.SessionId, ToDay(session.Access?.ValidUntil),
            (session.Accounts ?? []).Select(ToAccount).ToList());
    }

    public async Task<IReadOnlyList<BankAccountInfo>> GetAccountsAsync(string sessionId, CancellationToken ct)
    {
        var session = await client.GetAsync<SessionStatus>($"/sessions/{EnableBankingClient.Segment(sessionId)}", ct);
        var accounts = new List<BankAccountInfo>();
        foreach (var uid in session.Accounts ?? [])
        {
            var details = await client.GetAsync<AccountResource>(
                $"/accounts/{EnableBankingClient.Segment(uid)}/details", ct);
            accounts.Add(ToAccount(details with { Uid = details.Uid ?? uid }));
        }

        return accounts;
    }

    public async Task<IReadOnlyList<BankBalance>> GetBalancesAsync(string sessionId, string accountId,
        CancellationToken ct)
    {
        var list = await client.GetAsync<BalanceList>($"/accounts/{EnableBankingClient.Segment(accountId)}/balances", ct);
        return (list.Balances ?? [])
            .Select(b => new BankBalance(Amount(b.BalanceAmount), b.BalanceAmount.Currency, b.BalanceType ?? "",
                ParseDay(b.ReferenceDate)))
            .ToList();
    }

    /// <summary>
    /// Asks from <paramref name="from"/> on; when the bank shares less history than that, reads from the oldest day it
    /// allows. The continuation key remembers which of the two is being paged.
    /// </summary>
    public async Task<BankTransactionPage> GetTransactionsAsync(string sessionId, string accountId, DateOnly from,
        string? continuationKey, CancellationToken ct)
    {
        if (continuationKey?.StartsWith(LongestKeyPrefix, StringComparison.Ordinal) == true)
        {
            return await ReadLongestAsync(accountId, from, continuationKey[LongestKeyPrefix.Length..], ct);
        }

        try
        {
            return await ReadPageAsync(accountId, from, strategy: null, continuationKey, ct);
        }
        catch (TransactionsPeriodRefusedException)
        {
            return await ReadLongestAsync(accountId, from, continuationKey: null, ct);
        }
    }

    private async Task<BankTransactionPage> ReadLongestAsync(string accountId, DateOnly from, string? continuationKey,
        CancellationToken ct)
    {
        var page = await ReadPageAsync(accountId, from, Longest, continuationKey, ct);
        return page.ContinuationKey is { } next ? page with { ContinuationKey = LongestKeyPrefix + next } : page;
    }

    private async Task<BankTransactionPage> ReadPageAsync(string accountId, DateOnly from, string? strategy,
        string? continuationKey, CancellationToken ct)
    {
        var page = await client.GetAsync<TransactionList>(
            $"/accounts/{EnableBankingClient.Segment(accountId)}/transactions" + EnableBankingClient.Query(
                ("date_from", EnableBankingClient.Day(from)), ("strategy", strategy),
                ("continuation_key", continuationKey)), ct);
        var booked = (page.Transactions ?? [])
            .Where(t => t.Status == Booked && ParseDay(t.BookingDate ?? t.ValueDate) is not null)
            .Select(ToTransaction)
            .ToList();
        return new BankTransactionPage(booked, string.IsNullOrEmpty(page.ContinuationKey) ? null : page.ContinuationKey);
    }

    public Task RevokeConsentAsync(string sessionId, CancellationToken ct) =>
        client.DeleteAsync($"/sessions/{EnableBankingClient.Segment(sessionId)}", ct);

    private static BankTransaction ToTransaction(TransactionResource t)
    {
        var isCredit = t.CreditDebitIndicator == Credit;
        var counterparty = isCredit ? t.Debtor : t.Creditor;
        var counterpartyAccount = isCredit ? t.DebtorAccount : t.CreditorAccount;
        var remittance = t.RemittanceInformation is { Count: > 0 } lines
            ? string.Join(' ', lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()))
            : null;
        return new BankTransaction(
            string.IsNullOrWhiteSpace(t.EntryReference) ? null : t.EntryReference,
            ParseDay(t.BookingDate ?? t.ValueDate)!.Value,
            ParseDay(t.ValueDate),
            Math.Abs(Amount(t.TransactionAmount)),
            t.TransactionAmount.Currency,
            isCredit,
            string.IsNullOrWhiteSpace(remittance) ? null : remittance,
            counterparty?.Name,
            Suffix(counterpartyAccount?.Iban),
            IsBooked: true);
    }

    private static BankAccountInfo ToAccount(AccountResource a) =>
        new(a.Uid ?? throw new ProviderUnavailableException("Enable Banking returned an account without an id."),
            a.Name, a.Currency ?? "EUR", Suffix(a.AccountId?.Iban));

    private static string? Suffix(string? iban)
    {
        var compact = iban?.Replace(" ", "", StringComparison.Ordinal);
        return compact is { Length: >= IbanSuffixLength } ? compact[^IbanSuffixLength..] : null;
    }

    private static decimal Amount(AmountResource amount) =>
        decimal.TryParse(amount.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new ProviderUnavailableException("Enable Banking returned an amount that could not be read.");

    private static DateOnly? ParseDay(string? value) =>
        value is { Length: >= 10 } &&
        DateOnly.TryParseExact(value[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : null;

    private static DateOnly ToDay(string? value) =>
        ParseDay(value) ?? throw new ProviderUnavailableException("Enable Banking returned a session without an end date.");

    private sealed record AspspList(IReadOnlyList<AspspResource> Aspsps);

    private sealed record AspspResource(string Name, string Country, string? Logo, long MaximumConsentValidity,
        IReadOnlyList<string>? PsuTypes);

    private sealed record Access(string ValidUntil);

    private sealed record Aspsp(string Name, string Country);

    private sealed record AuthRequest(Access Access, Aspsp Aspsp, string State, string RedirectUrl, string PsuType);

    private sealed record AuthResponse(string Url);

    private sealed record SessionRequest(string Code);

    private sealed record SessionAccess(string? ValidUntil);

    private sealed record SessionResponse(string SessionId, SessionAccess? Access, IReadOnlyList<AccountResource>? Accounts);

    private sealed record SessionStatus(string? Status, IReadOnlyList<string>? Accounts);

    private sealed record AccountIdentification(string? Iban);

    private sealed record AccountResource(string? Uid, AccountIdentification? AccountId, string? Name, string? Currency);

    private sealed record AmountResource(string Currency, string Amount);

    private sealed record BalanceResource(AmountResource BalanceAmount, string? BalanceType, string? ReferenceDate);

    private sealed record BalanceList(IReadOnlyList<BalanceResource>? Balances);

    private sealed record Party(string? Name);

    private sealed record TransactionResource(
        string? EntryReference,
        AmountResource TransactionAmount,
        string? CreditDebitIndicator,
        string? Status,
        string? BookingDate,
        string? ValueDate,
        IReadOnlyList<string>? RemittanceInformation,
        Party? Creditor,
        AccountIdentification? CreditorAccount,
        Party? Debtor,
        AccountIdentification? DebtorAccount);

    private sealed record TransactionList(IReadOnlyList<TransactionResource>? Transactions, string? ContinuationKey);
}
