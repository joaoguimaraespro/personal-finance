using Finance.Domain.Categories;
using SharedKernel;

namespace Finance.Domain.Transactions;

public enum TransactionType
{
    Expense = 0,
    Income = 1,
    Transfer = 2,
    Savings = 3,
    InvestmentContribution = 4,

    /// <summary>Money coming back from an investment (asset sold). Counts as negative investment, never as income.</summary>
    InvestmentSale = 5,

    /// <summary>Brings an account's records to what the bank reports. Counts in that account's balance only.</summary>
    BalanceAdjustment = 6,
}

/// <summary>
/// The two worlds the ledger keeps apart: day-to-day money (income and expenses) and investing (buying and selling
/// assets). Transfers and savings only move money between the owner's own accounts and buckets.
/// </summary>
public enum TransactionFlow
{
    Everyday = 0,
    Investment = 1,
    Movement = 2,
}

public static class TransactionTypes
{
    public static readonly IReadOnlyList<TransactionType> Everyday = [TransactionType.Expense, TransactionType.Income];

    public static readonly IReadOnlyList<TransactionType> Investment =
        [TransactionType.InvestmentContribution, TransactionType.InvestmentSale];

    public static readonly IReadOnlyList<TransactionType> Movement =
        [TransactionType.Transfer, TransactionType.Savings, TransactionType.BalanceAdjustment];

    public static TransactionFlow FlowOf(TransactionType type) => type switch
    {
        TransactionType.Expense or TransactionType.Income => TransactionFlow.Everyday,
        TransactionType.InvestmentContribution or TransactionType.InvestmentSale => TransactionFlow.Investment,
        _ => TransactionFlow.Movement,
    };

    public static IReadOnlyList<TransactionType> Of(TransactionFlow flow) => flow switch
    {
        TransactionFlow.Everyday => Everyday,
        TransactionFlow.Investment => Investment,
        _ => Movement,
    };

    public static bool IsInvestment(TransactionType type) => FlowOf(type) == TransactionFlow.Investment;
}

public enum InvestmentAssetKind
{
    Stock = 0,
    Etf = 1,
    Crypto = 2,
    Fund = 3,
    Bond = 4,
    Other = 5,
}

/// <summary>Where the instrument details of an investment entry came from. Crypto is always entered by hand.</summary>
public static class AssetPriceSources
{
    public const string Manual = "Manual";
    public const string Trading212 = "Trading212";
    public const string InteractiveBrokers = "InteractiveBrokers";
    public const string Portfolio = "Portfolio";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
        { Manual, Trading212, InteractiveBrokers, Portfolio };
}

/// <summary>What was bought or sold. Quantity and unit price are in the transaction's original currency.</summary>
public sealed record InvestmentAsset(
    InvestmentAssetKind Kind,
    string Symbol,
    string? Name = null,
    string? Isin = null,
    decimal? Quantity = null,
    decimal? UnitPrice = null,
    string? PriceSource = null);

/// <summary>
/// The single ledger that replaces the spreadsheet's twelve month sheets. Amounts are always positive;
/// direction comes from <see cref="Type"/>. Monthly and annual figures are computed from these rows.
/// </summary>
public sealed class Transaction : Entity, IAuditable, ISoftDeletable
{
    public const string DefaultTimeZone = "Europe/Lisbon";

    private readonly List<TransactionSplit> _splits = [];

    private Transaction() { }

    public TransactionType Type { get; private set; }
    public DateOnly OccurredOn { get; private set; }
    public DateTimeOffset? OccurredAtUtc { get; private set; }
    public string TimeZone { get; private set; } = DefaultTimeZone;

    public Guid AccountId { get; private set; }

    /// <summary>Destination for transfers, savings and investment contributions (optional for the latter two).</summary>
    public Guid? CounterAccountId { get; private set; }
    public Guid? CategoryId { get; private set; }
    public ExpenseNature? Nature { get; private set; }

    /// <summary>
    /// An expense given back (a return, a refund, an insurance payout for a cost): money comes in and the category's
    /// spending goes down, instead of counting as income.
    /// </summary>
    public bool IsRefund { get; private set; }
    public Guid? BucketId { get; private set; }
    public Guid? GoalId { get; private set; }

    /// <summary>
    /// A person's part of a shared expense (ADR-0011): a refund of the expense's category in that person's account,
    /// linked to the expense it came from. It follows that expense and is not edited on its own.
    /// </summary>
    public Guid? SharedFromId { get; private set; }

    public bool IsShare => SharedFromId is not null;

    /// <summary>
    /// A transfer with no counter account settles a person's balance with money the app does not track (cash, an
    /// account not in the app): it leaves <see cref="AccountId"/> or, when true, comes into it from outside.
    /// </summary>
    public bool FromOutside { get; private set; }

    /// <summary>A balance adjustment that raises its account's balance; when false it lowers it.</summary>
    public bool RaisesBalance { get; private set; }

    /// <summary>Instrument details, only on investment entries and optional (older entries have none).</summary>
    public InvestmentAssetKind? AssetKind { get; private set; }
    public string? AssetSymbol { get; private set; }
    public string? AssetName { get; private set; }
    public string? AssetIsin { get; private set; }
    public decimal? AssetQuantity { get; private set; }
    public decimal? AssetUnitPrice { get; private set; }
    public string? AssetPriceSource { get; private set; }

    public decimal OriginalAmount { get; private set; }
    public string OriginalCurrency { get; private set; } = Currency.Base;
    public decimal FxRate { get; private set; } = 1m;
    public decimal BaseAmount { get; private set; }
    public string BaseCurrency { get; private set; } = Currency.Base;

    public string? Description { get; private set; }
    public string? Notes { get; private set; }

    public DataSource Source { get; private set; }
    public Guid? ImportId { get; private set; }
    public string? ExternalId { get; private set; }
    public Guid? ExpectedTransactionId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; private set; }

    /// <summary>
    /// Category lines of a split expense or income, in order; empty when the transaction has a single category. A split
    /// transaction has no <see cref="CategoryId"/>: its categories (and natures) are on the lines.
    /// </summary>
    public IReadOnlyList<TransactionSplit> Splits => _splits;

    public bool IsSplit => _splits.Count > 0;

    public static Result<Transaction> Create(TransactionDraft draft, DataSource source, Guid? importId = null,
        string? externalId = null, Guid? expectedTransactionId = null)
    {
        if (draft.Splits is { Count: > 0 } && source is DataSource.Trading212 or DataSource.InteractiveBrokers
                or DataSource.InterestEstimate)
        {
            return SplitRules.NotAllowedForSource;
        }

        var transaction = new Transaction
        {
            Source = source,
            ImportId = importId,
            ExternalId = externalId,
            ExpectedTransactionId = expectedTransactionId,
        };
        var applied = transaction.Apply(draft);
        return applied.IsSuccess ? transaction : Result.Failure<Transaction>(applied.Error);
    }

    public Result Update(TransactionDraft draft) =>
        Type == TransactionType.BalanceAdjustment ? TransactionErrors.AdjustmentByHand : Apply(draft);

    public static Result<Transaction> CreateBalanceAdjustment(BalanceAdjustmentDraft d, DataSource source,
        string? externalId = null)
    {
        var amount = Math.Abs(d.Difference);
        if (TransactionRules.ValidateMoney(amount, d.Currency, d.FxRate) is { } error)
        {
            return error;
        }

        var adjustment = new Transaction
        {
            Type = TransactionType.BalanceAdjustment,
            OccurredOn = d.On,
            AccountId = d.AccountId,
            RaisesBalance = d.Difference > 0,
            Source = source,
            ExternalId = externalId,
        };
        adjustment.SetMoney(amount, d.Currency, d.FxRate);
        return adjustment;
    }

    /// <summary>
    /// Paid from another of the owner's accounts, everything else as it is (shares included): e.g. an expense first
    /// booked on the bank that was really a card payment out of a broker account.
    /// </summary>
    public void MoveTo(Guid accountId) => AccountId = accountId;

    /// <summary>A person's part of <paramref name="expense"/>, booked in their account (see <see cref="SharedFromId"/>).</summary>
    public static Result<Transaction> CreateShare(Transaction expense, Guid personAccountId, decimal amount,
        string? externalId = null)
    {
        var share = new Transaction { Source = expense.Source, SharedFromId = expense.Id, ExternalId = externalId };
        var applied = share.ApplyShare(expense, personAccountId, amount);
        return applied.IsSuccess ? share : Result.Failure<Transaction>(applied.Error);
    }

    /// <summary>Follows <paramref name="expense"/> after it changed: same day, category, currency and description.</summary>
    public Result UpdateShare(Transaction expense, decimal amount) => ApplyShare(expense, AccountId, amount);

    private Result ApplyShare(Transaction expense, Guid personAccountId, decimal amount) => Apply(new TransactionDraft(
        TransactionType.Expense, expense.OccurredOn, amount, expense.OriginalCurrency, personAccountId,
        expense.CategoryId, expense.Nature, FxRate: expense.FxRate, Description: expense.Description,
        OccurredAtUtc: expense.OccurredAtUtc, TimeZone: expense.TimeZone, IsRefund: true));

    public void SoftDelete(DateTimeOffset now) => DeletedAtUtc = now;

    /// <summary>A category is being deleted: what was in it (whole or one split line) moves to <paramref name="to"/>.</summary>
    public void MoveCategory(Guid from, Guid to)
    {
        if (CategoryId == from)
        {
            CategoryId = to;
        }

        foreach (var line in _splits.Where(l => l.CategoryId == from))
        {
            line.MoveTo(to);
        }
    }

    /// <summary>An allocation bucket is being deleted: the entry counts towards <paramref name="to"/> instead.</summary>
    public void MoveBucket(Guid from, Guid to)
    {
        if (BucketId == from)
        {
            BucketId = to;
        }
    }

    public void Restore() => DeletedAtUtc = null;

    private Result Apply(TransactionDraft d)
    {
        var error = TransactionRules.Validate(d);
        if (error is not null)
        {
            return error;
        }

        Type = d.Type;
        OccurredOn = d.OccurredOn;
        OccurredAtUtc = d.OccurredAtUtc;
        TimeZone = string.IsNullOrWhiteSpace(d.TimeZone) ? DefaultTimeZone : d.TimeZone;
        AccountId = d.AccountId;
        CounterAccountId = d.CounterAccountId;
        var split = d.Splits is { Count: > 0 };
        CategoryId = d.Type is TransactionType.Expense or TransactionType.Income && !split ? d.CategoryId : null;
        // A split expense keeps only an explicit nature; otherwise each line carries its category's nature.
        Nature = d.Type == TransactionType.Expense ? split ? d.Nature : d.Nature ?? ExpenseNature.Variable : null;
        IsRefund = d.Type == TransactionType.Expense && d.IsRefund;
        FromOutside = d.Type == TransactionType.Transfer && d.CounterAccountId is null && d.FromOutside;
        BucketId = d.Type == TransactionType.Savings || TransactionTypes.IsInvestment(d.Type) ? d.BucketId : null;
        GoalId = d.Type == TransactionType.Savings ? d.GoalId : null;
        ApplyAsset(TransactionTypes.IsInvestment(d.Type) ? d.Asset : null);
        SetMoney(d.Amount, d.Currency, d.FxRate);
        Description = string.IsNullOrWhiteSpace(d.Description) ? null : d.Description.Trim();
        Notes = string.IsNullOrWhiteSpace(d.Notes) ? null : d.Notes.Trim();
        ApplySplits(split ? d.Splits! : []);
        return Result.Success();
    }

    private void SetMoney(decimal amount, string currency, decimal? fxRate)
    {
        OriginalAmount = amount;
        OriginalCurrency = currency;
        FxRate = currency == Currency.Base ? 1m : fxRate!.Value;
        BaseAmount = currency == Currency.Base ? amount : decimal.Round(amount * FxRate, 4);
        BaseCurrency = Currency.Base;
    }

    private void ApplySplits(IReadOnlyList<SplitLine> lines)
    {
        // Lines are replaced as a whole: they have no identity of their own outside the transaction.
        _splits.Clear();
        var bases = SplitRules.BaseAmounts(lines.Select(l => l.Amount).ToList(), FxRate, BaseAmount,
            OriginalCurrency == Currency.Base);
        for (var i = 0; i < lines.Count; i++)
        {
            var nature = Type == TransactionType.Expense ? Nature ?? lines[i].Nature ?? ExpenseNature.Variable : (ExpenseNature?)null;
            _splits.Add(TransactionSplit.Create(i, lines[i], bases[i], nature));
        }
    }

    private void ApplyAsset(InvestmentAsset? a)
    {
        static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        AssetKind = a?.Kind;
        AssetSymbol = Clean(a?.Symbol)?.ToUpperInvariant();
        AssetName = Clean(a?.Name);
        AssetIsin = Clean(a?.Isin)?.ToUpperInvariant();
        AssetQuantity = a?.Quantity;
        AssetUnitPrice = a?.UnitPrice;
        // Crypto has no automatic price provider: whatever the client claims, it was typed in by hand.
        AssetPriceSource = a switch
        {
            null => null,
            { Kind: InvestmentAssetKind.Crypto } or { PriceSource: null } => AssetPriceSources.Manual,
            _ => a.PriceSource,
        };
    }
}

/// <summary>User-editable fields of a transaction. <see cref="FxRate"/> converts 1 unit of <see cref="Currency"/> to EUR.</summary>
public sealed record TransactionDraft(
    TransactionType Type,
    DateOnly OccurredOn,
    decimal Amount,
    string Currency,
    Guid AccountId,
    Guid? CategoryId = null,
    ExpenseNature? Nature = null,
    Guid? CounterAccountId = null,
    Guid? BucketId = null,
    Guid? GoalId = null,
    decimal? FxRate = null,
    string? Description = null,
    string? Notes = null,
    DateTimeOffset? OccurredAtUtc = null,
    string? TimeZone = null,
    InvestmentAsset? Asset = null,
    IReadOnlyList<SplitLine>? Splits = null,
    bool IsRefund = false,
    // A transfer settled outside the owner's accounts: no counter account (see Transaction.FromOutside).
    bool Outside = false,
    bool FromOutside = false);

/// <summary>How far an account's records are from the bank's balance on a day: positive when the bank has more.</summary>
public sealed record BalanceAdjustmentDraft(Guid AccountId, DateOnly On, decimal Difference, string Currency,
    decimal? FxRate = null);

public static class TransactionErrors
{
    public static readonly Error NotFound = Error.NotFound("Transaction.NotFound", "Transaction not found.");

    public static readonly Error AmountMustBePositive =
        Error.Validation("Transaction.Amount", "Amount must be greater than zero.");

    public static readonly Error CategoryRequired =
        Error.Validation("Transaction.Category", "Expenses and income require a category.");

    public static readonly Error RefundNotAllowed =
        Error.Validation("Transaction.Refund", "Only a single-category expense can be a refund.");

    public static readonly Error CounterAccountRequired =
        Error.Validation("Transaction.CounterAccount", "Transfers require a destination account.");

    public static readonly Error SameAccount =
        Error.Validation("Transaction.CounterAccount", "Source and destination accounts must differ.");

    public static readonly Error BucketRequired =
        Error.Validation("Transaction.Bucket", "Savings and investment entries require an allocation bucket.");

    public static readonly Error InvalidAsset = Error.Validation("Transaction.Asset",
        "An investment asset needs a symbol; quantity must be positive and the unit price cannot be negative.");

    public static readonly Error FxRateRequired =
        Error.Validation("Transaction.FxRate", "An exchange rate to EUR is required for non-EUR amounts.");

    public static readonly Error InvalidCurrency =
        Error.Validation("Transaction.Currency", "Currency must be an ISO 4217 code.");

    public static readonly Error AdjustmentByHand = Error.Validation("Transaction.BalanceAdjustment",
        "Balance adjustments are booked from the account's difference with the bank; delete one to undo it.");

    public static readonly Error ReadOnlySource = Error.Forbidden("Transaction.ReadOnly",
        "Records imported from a broker are read-only.");

    public static readonly Error EstimatedInterest = Error.Forbidden("Transaction.EstimatedInterest",
        "Estimated interest is recalculated automatically; confirm or correct it from the interest reconciliation.");
}

internal static class TransactionRules
{
    public static Error? Validate(TransactionDraft d)
    {
        if (d.Type == TransactionType.BalanceAdjustment)
        {
            return TransactionErrors.AdjustmentByHand;
        }

        if (ValidateMoney(d.Amount, d.Currency, d.FxRate) is { } moneyError)
        {
            return moneyError;
        }

        if (d.IsRefund && (d.Type != TransactionType.Expense || d.Splits is { Count: > 0 }))
        {
            return TransactionErrors.RefundNotAllowed;
        }

        if (d.Splits is { Count: > 0 } splits)
        {
            if (d.Type is not (TransactionType.Expense or TransactionType.Income))
            {
                return SplitRules.NotAllowedForType;
            }

            if (d.CategoryId is not null)
            {
                return SplitRules.CategoryAndSplits;
            }

            if (SplitRules.Validate(d.Amount, splits) is { } splitError)
            {
                return splitError;
            }

            if (d.Currency != Currency.Base &&
                SplitRules.BaseAmounts(splits.Select(l => l.Amount).ToList(), d.FxRate!.Value,
                    decimal.Round(d.Amount * d.FxRate!.Value, 4), false).Any(b => b <= 0))
            {
                return SplitRules.LineAmount;
            }
        }

        return d.Type switch
        {
            TransactionType.Expense or TransactionType.Income when d.CategoryId is null && d.Splits is not { Count: > 0 } =>
                TransactionErrors.CategoryRequired,
            TransactionType.Transfer when d.CounterAccountId is null && !d.Outside => TransactionErrors.CounterAccountRequired,
            TransactionType.Savings or TransactionType.InvestmentContribution or TransactionType.InvestmentSale
                when d.BucketId is null => TransactionErrors.BucketRequired,
            _ when d.CounterAccountId == d.AccountId => TransactionErrors.SameAccount,
            _ when TransactionTypes.IsInvestment(d.Type) && d.Asset is { } a && !IsValid(a) =>
                TransactionErrors.InvalidAsset,
            _ => null,
        };
    }

    public static Error? ValidateMoney(decimal amount, string currency, decimal? fxRate)
    {
        if (amount <= 0)
        {
            return TransactionErrors.AmountMustBePositive;
        }

        if (!Currency.IsValid(currency))
        {
            return TransactionErrors.InvalidCurrency;
        }

        return currency != Currency.Base && fxRate is not > 0 ? TransactionErrors.FxRateRequired : null;
    }

    private static bool IsValid(InvestmentAsset a) =>
        Enum.IsDefined(a.Kind) &&
        !string.IsNullOrWhiteSpace(a.Symbol) &&
        a.Quantity is null or > 0 &&
        a.UnitPrice is null or >= 0 &&
        (a.PriceSource is null || AssetPriceSources.All.Contains(a.PriceSource));
}
