using System.Globalization;
using Integrations.Application.Banks;
using Integrations.Application.Contracts;

namespace Integrations.Infrastructure.Banks.Demo;

/// <summary>
/// A fictitious bank for demos, screenshots and tests: a current and a savings account with weekly groceries from
/// the same merchant, coffee, a monthly salary, a monthly transfer to savings and one pending card payment today.
/// Every entry is derived from its date, so a given day always returns the same data and earlier entries never
/// change. Consent needs no sign-in: the owner goes straight back to the app.
/// </summary>
internal sealed class DemoBankProvider(TimeProvider clock) : IBankProvider
{
    public const string BankName = "Banco Demo";
    public const string GroceriesDescription = "COMPRA 4521 SUPERMERCADO EXEMPLO";
    public const string Employer = "Empresa Exemplo Lda";
    public const int PageSize = 25;

    private const string CurrentId = "demo-current";
    private const string SavingsId = "demo-savings";
    private const string CurrentSuffix = "0101";
    private const string SavingsSuffix = "0202";
    private const string CodePrefix = "demo:";
    private const int MaxConsentDays = 180;
    private const decimal Salary = 1850m;
    private const decimal MonthlySaving = 200m;
    private const decimal CoffeePrice = 2.40m;
    private static readonly DateOnly FirstDay = new(2025, 1, 1);

    private static readonly IReadOnlyList<BankAccountInfo> Accounts =
    [
        new(CurrentId, "Conta Demo", "EUR", CurrentSuffix),
        new(SavingsId, "Poupança Demo", "EUR", SavingsSuffix),
    ];

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public BankProviderKind Kind => BankProviderKind.Demo;

    public Task<IReadOnlyList<BankInstitution>> GetInstitutionsAsync(string country, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<BankInstitution>>([new BankInstitution(BankName, "PT", null, MaxConsentDays)]);

    public Task<ConsentStart> StartConsentAsync(ConsentRequest request, CancellationToken ct)
    {
        var code = CodePrefix + request.ValidUntil.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var back = new UriBuilder(request.RedirectUrl)
        {
            Query = $"code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(request.State)}",
        };
        return Task.FromResult(new ConsentStart(back.Uri));
    }

    public Task<BankSession> CompleteConsentAsync(string code, CancellationToken ct)
    {
        if (!code.StartsWith(CodePrefix, StringComparison.Ordinal) ||
            !DateOnly.TryParseExact(code[CodePrefix.Length..], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var validUntil))
        {
            throw new ProviderConfigurationException("The demo bank did not recognise the consent.");
        }

        return Task.FromResult(new BankSession($"demo-session-{validUntil:yyyyMMdd}", validUntil, Accounts));
    }

    public Task<IReadOnlyList<BankAccountInfo>> GetAccountsAsync(string sessionId, CancellationToken ct) =>
        Task.FromResult(Accounts);

    public Task<IReadOnlyList<BankBalance>> GetBalancesAsync(string sessionId, string accountId, CancellationToken ct)
    {
        var balance = Movements(accountId, FirstDay).Where(t => t.IsBooked)
            .Sum(t => t.IsCredit ? t.Amount : -t.Amount);
        return Task.FromResult<IReadOnlyList<BankBalance>>([new BankBalance(balance, "EUR", "CLBD", Today)]);
    }

    public Task<BankTransactionPage> GetTransactionsAsync(string sessionId, string accountId, DateOnly from,
        string? continuationKey, CancellationToken ct)
    {
        var offset = continuationKey is null ? 0 : int.Parse(continuationKey, CultureInfo.InvariantCulture);
        var all = Movements(accountId, from);
        var page = all.Skip(offset).Take(PageSize).ToList();
        var next = offset + page.Count < all.Count
            ? (offset + page.Count).ToString(CultureInfo.InvariantCulture)
            : null;
        return Task.FromResult(new BankTransactionPage(page, next));
    }

    public Task RevokeConsentAsync(string sessionId, CancellationToken ct) => Task.CompletedTask;

    private List<BankTransaction> Movements(string accountId, DateOnly from)
    {
        var start = from < FirstDay ? FirstDay : from;
        var movements = new List<BankTransaction>();
        for (var day = start; day <= Today; day = day.AddDays(1))
        {
            movements.AddRange(accountId == SavingsId ? SavingsOn(day) : CurrentOn(day));
        }

        if (accountId == CurrentId && Today >= start)
        {
            movements.Add(new BankTransaction(null, Today, Today, 7.80m, "EUR", false,
                "COMPRA 4521 PADARIA EXEMPLO", null, null, IsBooked: false));
        }

        return movements;
    }

    private static IEnumerable<BankTransaction> CurrentOn(DateOnly day)
    {
        if (day.DayOfWeek == DayOfWeek.Saturday)
        {
            var amount = 20m + day.DayNumber % 37 + 0.45m;
            yield return Booked(CurrentId, day, "groceries", amount, false, GroceriesDescription, null, null);
        }

        if (day.DayOfWeek is DayOfWeek.Monday or DayOfWeek.Wednesday)
        {
            yield return Booked(CurrentId, day, "coffee", CoffeePrice, false, "COMPRA 4521 CAFE EXEMPLO", null, null);
        }

        if (day.Day == 25)
        {
            yield return Booked(CurrentId, day, "salary", Salary, true, "TRF SALARIO EMPRESA EXEMPLO", Employer, null);
        }

        if (day.Day == 26)
        {
            yield return Booked(CurrentId, day, "saving", MonthlySaving, false, "TRF POUPANCA", "Poupança Demo",
                SavingsSuffix);
        }
    }

    private static IEnumerable<BankTransaction> SavingsOn(DateOnly day)
    {
        if (day.Day == 26)
        {
            yield return Booked(SavingsId, day, "saving", MonthlySaving, true, "TRF DE CONTA DEMO", "Conta Demo",
                CurrentSuffix);
        }
    }

    private static BankTransaction Booked(string account, DateOnly day, string kind, decimal amount, bool credit,
        string description, string? counterparty, string? counterpartySuffix) =>
        new($"{account}-{day:yyyyMMdd}-{kind}", day, day, amount, "EUR", credit, description, counterparty,
            counterpartySuffix, IsBooked: true);
}
