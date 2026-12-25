using Integrations.Application.Banks;
using Integrations.Infrastructure.Banks.Demo;

namespace Integrations.Tests;

public sealed class DemoBankProviderTests
{
    private static readonly DateTimeOffset Today = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    private static DemoBankProvider Provider(DateTimeOffset? now = null) => new(new FixedClock(now ?? Today));

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static async Task<List<BankTransaction>> AllAsync(DemoBankProvider provider, string account, DateOnly from)
    {
        var all = new List<BankTransaction>();
        string? key = null;
        do
        {
            var page = await provider.GetTransactionsAsync("demo-session", account, from, key, CancellationToken.None);
            all.AddRange(page.Transactions);
            key = page.ContinuationKey;
        }
        while (key is not null);

        return all;
    }

    private static async Task<(BankAccountInfo Current, BankAccountInfo Savings)> AccountsAsync(DemoBankProvider p)
    {
        var accounts = await p.GetAccountsAsync("demo-session", CancellationToken.None);
        return (accounts.Single(a => a.Name == "Conta Demo"), accounts.Single(a => a.Name == "Poupança Demo"));
    }

    [Fact]
    public void The_contract_writes_nothing_but_consent()
    {
        var operations = typeof(IBankProvider).GetMethods().Where(m => !m.IsSpecialName).Select(m => m.Name).ToList();

        operations.Where(n => !n.StartsWith("Get", StringComparison.Ordinal))
            .ShouldBe(["StartConsentAsync", "CompleteConsentAsync", "RevokeConsentAsync"], ignoreOrder: true);
    }

    [Fact]
    public async Task Lists_a_fictitious_bank()
    {
        var bank = (await Provider().GetInstitutionsAsync("PT", CancellationToken.None)).ShouldHaveSingleItem();

        bank.Name.ShouldBe(DemoBankProvider.BankName);
        bank.Country.ShouldBe("PT");
        bank.MaxConsentDays.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Consent_goes_straight_back_to_the_app_with_the_state()
    {
        var p = Provider();

        var start = await p.StartConsentAsync(new ConsentRequest(DemoBankProvider.BankName, "PT", "state-123",
            new Uri("https://finance.example.test/api/banks/callback"), new DateOnly(2027, 3, 1)), CancellationToken.None);
        var query = System.Web.HttpUtility.ParseQueryString(start.RedirectUrl.Query);
        var session = await p.CompleteConsentAsync(query["code"]!, CancellationToken.None);

        start.RedirectUrl.GetLeftPart(UriPartial.Path).ShouldBe("https://finance.example.test/api/banks/callback");
        query["state"].ShouldBe("state-123");
        session.SessionId.ShouldNotBeNullOrWhiteSpace();
        session.ValidUntil.ShouldBe(new DateOnly(2027, 3, 1));
        session.Accounts.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Accounts_show_only_the_last_four_iban_characters()
    {
        var (current, savings) = await AccountsAsync(Provider());

        current.IbanSuffix!.Length.ShouldBe(4);
        savings.IbanSuffix!.Length.ShouldBe(4);
        current.Currency.ShouldBe("EUR");
    }

    [Fact]
    public async Task Demo_data_has_a_repeated_merchant_a_salary_a_transfer_and_a_pending_entry()
    {
        var p = Provider();
        var (current, savings) = await AccountsAsync(p);
        var from = DateOnly.FromDateTime(Today.UtcDateTime).AddDays(-90);

        var movements = await AllAsync(p, current.ProviderAccountId, from);
        var savingsMovements = await AllAsync(p, savings.ProviderAccountId, from);

        movements.Count(t => t.Description == DemoBankProvider.GroceriesDescription && t.IsBooked)
            .ShouldBeGreaterThan(2);
        movements.ShouldContain(t => t.IsCredit && t.CounterpartyName == DemoBankProvider.Employer);
        movements.ShouldContain(t => !t.IsCredit && t.CounterpartyIbanSuffix == savings.IbanSuffix);
        savingsMovements.ShouldContain(t => t.IsCredit && t.CounterpartyIbanSuffix == current.IbanSuffix);
        movements.Count(t => !t.IsBooked).ShouldBe(1);
        movements.ShouldAllBe(t => t.Amount > 0 && t.BookingDate >= from);
    }

    [Fact]
    public async Task Booked_entries_have_unique_references()
    {
        var p = Provider();
        var (current, _) = await AccountsAsync(p);

        var booked = (await AllAsync(p, current.ProviderAccountId, DateOnly.FromDateTime(Today.UtcDateTime).AddDays(-90)))
            .Where(t => t.IsBooked).ToList();

        booked.Select(t => t.EntryReference).Distinct().Count().ShouldBe(booked.Count);
    }

    [Fact]
    public async Task The_same_date_gives_the_same_data()
    {
        var (current, _) = await AccountsAsync(Provider());
        var from = new DateOnly(2026, 10, 1);

        var first = await AllAsync(Provider(), current.ProviderAccountId, from);
        var second = await AllAsync(Provider(Today.AddHours(5)), current.ProviderAccountId, from);

        second.ShouldBe(first);
    }

    [Fact]
    public async Task A_later_day_keeps_the_earlier_entries()
    {
        var (current, _) = await AccountsAsync(Provider());
        var from = new DateOnly(2026, 10, 1);

        var today = (await AllAsync(Provider(), current.ProviderAccountId, from)).Where(t => t.IsBooked).ToList();
        var nextWeek = await AllAsync(Provider(Today.AddDays(7)), current.ProviderAccountId, from);

        today.ShouldAllBe(t => nextWeek.Contains(t));
    }

    [Fact]
    public async Task Pages_are_bounded_and_continue_with_a_key()
    {
        var p = Provider();
        var (current, _) = await AccountsAsync(p);

        var page = await p.GetTransactionsAsync("demo-session", current.ProviderAccountId, new DateOnly(2026, 1, 1),
            null, CancellationToken.None);

        page.Transactions.Count.ShouldBe(DemoBankProvider.PageSize);
        page.ContinuationKey.ShouldNotBeNull();
    }

    [Fact]
    public async Task Balances_are_reported_per_account()
    {
        var p = Provider();
        var (current, _) = await AccountsAsync(p);

        var balance = (await p.GetBalancesAsync("demo-session", current.ProviderAccountId, CancellationToken.None))
            .ShouldHaveSingleItem();

        balance.Currency.ShouldBe("EUR");
    }
}
