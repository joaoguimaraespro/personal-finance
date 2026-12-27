using SharedKernel;

namespace Finance.Domain.Accounts;

/// <summary>A balance as the bank reported it, signed; <see cref="Type"/> is the bank's own balance type code.</summary>
public sealed record BankBalanceDraft(decimal Amount, string Currency, DateOnly On, string Type);

/// <summary>What the bank said an app account held on one day. An account keeps one reading per day, the latest.</summary>
public sealed class BankBalanceReading : Entity
{
    public const int MaxTypeLength = 16;

    private BankBalanceReading() { }

    public Guid AccountId { get; private set; }
    public DateOnly On { get; private set; }

    /// <summary>Signed as the bank reports it: a card owing money is negative.</summary>
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = SharedKernel.Currency.Base;
    public string Type { get; private set; } = string.Empty;
    public DateTimeOffset ReadAtUtc { get; private set; }

    public static Result<BankBalanceReading> Create(Account account, BankBalanceDraft draft, DateTimeOffset readAtUtc)
    {
        var reading = new BankBalanceReading { AccountId = account.Id, On = draft.On };
        var applied = reading.Replace(account, draft, readAtUtc);
        return applied.IsSuccess ? reading : Result.Failure<BankBalanceReading>(applied.Error);
    }

    /// <summary>A later read of the same day takes the place of this one.</summary>
    public Result Replace(Account account, BankBalanceDraft draft, DateTimeOffset readAtUtc)
    {
        if (draft.Currency != account.Currency)
        {
            return BankBalanceErrors.OtherCurrency;
        }

        Amount = draft.Amount;
        Currency = draft.Currency;
        Type = draft.Type.Length > MaxTypeLength ? draft.Type[..MaxTypeLength] : draft.Type;
        ReadAtUtc = readAtUtc;
        return Result.Success();
    }
}

public static class BankBalanceErrors
{
    public static readonly Error OtherCurrency =
        Error.Validation("BankBalance.Currency", "The bank balance is in another currency than the account.");
}
