namespace Integrations.Application.Banks;

public enum BankProviderKind
{
    Demo = 0,
    EnableBanking = 1,
}

/// <summary>A bank the provider can link, with the longest consent it grants.</summary>
public sealed record BankInstitution(string Name, string Country, Uri? Logo, int MaxConsentDays);

/// <summary>
/// Ask the owner's bank for read access to their accounts until <see cref="ValidUntil"/>. The bank sends the owner back
/// to <see cref="RedirectUrl"/> with a code and <see cref="State"/>.
/// </summary>
public sealed record ConsentRequest(string Bank, string Country, string State, Uri RedirectUrl, DateOnly ValidUntil);

/// <summary>Where to send the owner to sign in at their bank.</summary>
public sealed record ConsentStart(Uri RedirectUrl);

/// <summary>
/// One account the owner shared. <see cref="ProviderAccountId"/> is the provider's opaque id; the IBAN is never kept,
/// only its last four characters.
/// </summary>
public sealed record BankAccountInfo(string ProviderAccountId, string? Name, string Currency, string? IbanSuffix);

/// <summary>A granted consent: the session to read with, when it ends, and the shared accounts.</summary>
public sealed record BankSession(string SessionId, DateOnly ValidUntil, IReadOnlyList<BankAccountInfo> Accounts);

public sealed record BankBalance(decimal Amount, string Currency, string Type, DateOnly? On);

/// <summary>
/// A movement as the bank reports it: the amount is always positive, <see cref="IsCredit"/> says money came in.
/// <see cref="EntryReference"/> is the bank's own id for the entry, when it gives one.
/// </summary>
public sealed record BankTransaction(
    string? EntryReference,
    DateOnly BookingDate,
    DateOnly? ValueDate,
    decimal Amount,
    string Currency,
    bool IsCredit,
    string? Description,
    string? CounterpartyName,
    string? CounterpartyIbanSuffix,
    bool IsBooked);

/// <summary>One page of movements; read the next with <see cref="ContinuationKey"/> until it is null.</summary>
public sealed record BankTransactionPage(IReadOnlyList<BankTransaction> Transactions, string? ContinuationKey);

/// <summary>
/// Read-only access to the owner's bank accounts through a PSD2 account-information provider. Besides reading, it can
/// only ask for, complete and revoke the owner's consent: there is deliberately nothing that moves money, and the
/// real provider's HTTP client is allow-listed to the read and consent requests.
/// </summary>
public interface IBankProvider
{
    BankProviderKind Kind { get; }

    Task<IReadOnlyList<BankInstitution>> GetInstitutionsAsync(string country, CancellationToken ct);

    Task<ConsentStart> StartConsentAsync(ConsentRequest request, CancellationToken ct);

    Task<BankSession> CompleteConsentAsync(string code, CancellationToken ct);

    Task<IReadOnlyList<BankAccountInfo>> GetAccountsAsync(string sessionId, CancellationToken ct);

    Task<IReadOnlyList<BankBalance>> GetBalancesAsync(string sessionId, string accountId, CancellationToken ct);

    Task<BankTransactionPage> GetTransactionsAsync(string sessionId, string accountId, DateOnly from,
        string? continuationKey, CancellationToken ct);

    Task RevokeConsentAsync(string sessionId, CancellationToken ct);
}
