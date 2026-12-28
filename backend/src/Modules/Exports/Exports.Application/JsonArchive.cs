using System.Text.Json;
using System.Text.Json.Serialization;
using Finance.Application.Abstractions;
using Finance.Application.Interest;
using Finance.Domain.Accounts;
using Finance.Domain.Allocation;
using Finance.Domain.Budgets;
using Finance.Domain.Categories;
using Finance.Domain.Goals;
using Finance.Domain.Inbox;
using Finance.Domain.Interest;
using Finance.Domain.Recurring;
using Finance.Domain.Transactions;
using Investments.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Exports.Application;

/// <summary>
/// Complete, versioned JSON export — every record with its provenance — so the data can always leave the app.
/// Finance data can be re-imported into another instance; broker data is included for reference and is
/// re-created by syncing the brokers again. Bank inbox decisions and rules are included; bank links, provider keys and
/// sessions are not, so a restored instance links its banks again.
/// </summary>
public sealed class JsonArchive(IFinanceDb finance, IInvestmentsDb investments, TimeProvider clock,
    InterestAccrualService interest)
{
    public const int SchemaVersion = 1;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public async Task<byte[]> ExportAsync(CancellationToken ct)
    {
        var archive = new
        {
            schemaVersion = SchemaVersion,
            application = "personal-finance",
            exportedAtUtc = clock.GetUtcNow(),
            baseCurrency = Currency.Base,
            finance = new
            {
                accounts = await finance.Accounts.AsNoTracking().Select(a => new
                {
                    a.Id,
                    a.Name,
                    a.Kind,
                    a.Currency,
                    a.OpeningBalance,
                    a.OpeningBalanceOn,
                    a.Institution,
                    a.Identifier,
                    archived = a.ArchivedAtUtc != null,
                    a.ArchivedAtUtc,
                    a.IsTemporary,
                    a.InterestPayout,
                    a.AllocationBucketId,
                }).ToListAsync(ct),
                interestRates = await finance.InterestRates.AsNoTracking().OrderBy(r => r.EffectiveFrom)
                    .Select(r => new { r.AccountId, r.EffectiveFrom, r.AnnualRatePercent, r.WithholdingPercent })
                    .ToListAsync(ct),
                categories = await finance.Categories.AsNoTracking().Select(c => new
                {
                    c.Id,
                    c.Key,
                    c.Name,
                    c.Type,
                    c.DefaultNature,
                    c.ParentId,
                    c.IsSystem,
                    c.Color,
                    c.Icon,
                    archived = c.ArchivedAtUtc != null,
                }).ToListAsync(ct),
                buckets = await finance.Buckets.AsNoTracking().Select(b => new { b.Id, b.Key, b.Name, b.Group, b.IsSystem }).ToListAsync(ct),
                // Estimated interest is derived from the rates above and recalculated after import.
                transactions = (await finance.Transactions.AsNoTracking()
                    .Where(t => t.Source != DataSource.InterestEstimate)
                    .OrderBy(t => t.OccurredOn).ToListAsync(ct)).Select(t => new
                    {
                        t.Id,
                        t.Type,
                        t.OccurredOn,
                        t.OccurredAtUtc,
                        t.TimeZone,
                        t.AccountId,
                        t.CounterAccountId,
                        t.CategoryId,
                        t.Nature,
                        t.BucketId,
                        t.GoalId,
                        t.OriginalAmount,
                        t.OriginalCurrency,
                        t.FxRate,
                        t.BaseAmount,
                        t.IsRefund,
                        t.BaseCurrency,
                        t.Description,
                        t.Notes,
                        t.Source,
                        t.ExternalId,
                        t.CreatedAtUtc,
                        t.UpdatedAtUtc,
                        t.FromOutside,
                        t.RaisesBalance,
                        t.AssetKind,
                        t.AssetSymbol,
                        t.AssetName,
                        t.AssetIsin,
                        t.AssetQuantity,
                        t.AssetUnitPrice,
                        t.AssetPriceSource,
                        // A person's share of a shared expense: the expense it belongs to (ADR-0011).
                        t.SharedFromId,
                        // Category lines of a split transaction (absent otherwise). EUR amounts are re-derived on import.
                        splits = t.IsSplit
                        ? t.Splits.OrderBy(s => s.Position).Select(s => new
                        {
                            s.CategoryId,
                            amount = s.OriginalAmount,
                            s.BaseAmount,
                            s.Nature,
                            s.Note,
                        }).ToList()
                        : null,
                    }).ToList(),
                recurring = (await finance.RecurringTransactions.AsNoTracking().ToListAsync(ct)).Select(r => new
                {
                    r.Id,
                    r.Name,
                    r.Type,
                    r.Amount,
                    r.Currency,
                    r.AccountId,
                    r.CounterAccountId,
                    r.CategoryId,
                    r.Nature,
                    r.BucketId,
                    r.Description,
                    r.Frequency,
                    r.Interval,
                    r.DayOfMonth,
                    r.StartOn,
                    r.EndOn,
                    r.NextDueOn,
                    r.IsActive,
                    r.CreatedAtUtc,
                    r.UpdatedAtUtc,
                    splits = r.Splits.Count == 0
                        ? null
                        : r.Splits.OrderBy(s => s.Position).Select(s => new { s.CategoryId, s.Amount, s.Note }).ToList(),
                    shares = r.Shares.Count == 0 ? null : r.Shares.Select(s => new { s.PersonId, s.Percent }).ToList(),
                }).ToList(),
                budgets = (await finance.Budgets.AsNoTracking().Include(b => b.Items).ToListAsync(ct)).Select(b => new
                {
                    effectiveFrom = YearMonth.From(b.EffectiveFrom).ToString(),
                    b.Note,
                    items = b.Items.Select(i => new { i.Target, i.Mode, i.Value, i.BucketId, i.CategoryId }),
                }),
                goals = await finance.Goals.AsNoTracking().ToListAsync(ct),
                allocationChecks = await finance.AllocationChecks.AsNoTracking()
                    .Select(c => new { c.Year, c.Month, c.BucketId, c.Status }).ToListAsync(ct),
                bankMovements = (await finance.BankMovements.AsNoTracking()
                    .OrderBy(m => m.BookedOn).ThenBy(m => m.Id).ToListAsync(ct)).Select(m => new
                    {
                        m.Id,
                        m.AccountId,
                        m.Source,
                        m.Identity,
                        m.BookedOn,
                        m.ValueOn,
                        m.Amount,
                        m.Currency,
                        m.Direction,
                        m.Description,
                        m.Counterparty,
                        m.SuggestedType,
                        m.SuggestedCategoryId,
                        m.SuggestedCounterAccountId,
                        m.SuggestionSource,
                        m.DuplicateCandidates,
                        m.State,
                        m.TransactionId,
                        m.LinkedAutomatically,
                        m.DecidedAtUtc,
                    }).ToList(),
                categoryRules = await finance.CategoryRules.AsNoTracking().OrderBy(r => r.MerchantKey).Select(r => new
                {
                    r.MerchantKey,
                    r.Type,
                    r.CategoryId,
                    r.Nature,
                    r.CounterAccountId,
                    r.Hits,
                    r.LastUsedUtc,
                }).ToListAsync(ct),
                inboxSettings = await finance.InboxSettings.AsNoTracking()
                    .Select(s => new { s.AiSuggestionsEnabled, s.AmountTolerancePercent, s.MatchWindowDays })
                    .FirstOrDefaultAsync(ct),
            },
            investments = new
            {
                securities = await investments.Securities.AsNoTracking().ToListAsync(ct),
                positions = await investments.Positions.AsNoTracking().ToListAsync(ct),
                trades = await investments.Trades.AsNoTracking().ToListAsync(ct),
                dividends = await investments.Dividends.AsNoTracking().ToListAsync(ct),
                cashMovements = await investments.CashMovements.AsNoTracking().ToListAsync(ct),
                snapshots = await investments.PortfolioSnapshots.AsNoTracking().ToListAsync(ct),
                targetAllocation = await investments.TargetAllocations.AsNoTracking().ToListAsync(ct),
                manualAssets = await investments.ManualAssets.AsNoTracking().Include(a => a.Valuations).ToListAsync(ct),
                manualHoldings = await investments.ManualHoldings.AsNoTracking().Include(h => h.Rewards).ToListAsync(ct),
                netWorth = await investments.NetWorthSnapshots.AsNoTracking().ToListAsync(ct),
            },
        };
        return JsonSerializer.SerializeToUtf8Bytes(archive, Json);
    }

    public sealed record ImportResult(int Accounts, int Categories, int Buckets, int Goals, int Budgets, int Recurring,
        int Transactions, int Skipped, int BankMovements = 0, int CategoryRules = 0);

    /// <summary>
    /// Re-imports the finance section of an archive. Existing records (same id / key / external id) are kept;
    /// imported transactions are tagged Source = Json with the original id as external id, so it is idempotent.
    /// </summary>
    public async Task<Result<ImportResult>> ImportAsync(Stream stream, CancellationToken ct)
    {
        JsonDocument doc;
        try
        {
            doc = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 16 }, ct);
        }
        catch (JsonException)
        {
            return Error.Validation("Json.Invalid", "Not a valid JSON export.");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != SchemaVersion ||
                !root.TryGetProperty("finance", out var f))
            {
                return Error.Validation("Json.Schema", $"Expected a personal-finance export with schemaVersion {SchemaVersion}.");
            }

            var map = new Dictionary<Guid, Guid>();
            int accounts = 0, categories = 0, buckets = 0, goals = 0, budgets = 0, recurring = 0, transactions = 0, skipped = 0;

            // Accounts: keep ids that already exist, otherwise create and remember the mapping.
            var existingAccounts = await finance.Accounts.Select(a => a.Id).ToListAsync(ct);
            var accountBuckets = new List<(Account Account, Guid BucketId)>();
            foreach (var a in Items(f, "accounts"))
            {
                var id = a.GetProperty("id").GetGuid();
                var kind = Enum.Parse<AccountKind>(a.GetProperty("kind").GetString()!);
                if (existingAccounts.Contains(id))
                {
                    map[id] = id;
                    continue;
                }

                var account = RestoreAccount(a, kind);
                if (Str(a, "interestPayout") is { } payout && Enum.TryParse<InterestPayout>(payout, out var p) &&
                    account.SupportsInterest)
                {
                    account.SetInterestPayout(p);
                }

                if (a.TryGetProperty("allocationBucketId", out var bucketId) && bucketId.ValueKind == JsonValueKind.String)
                {
                    accountBuckets.Add((account, bucketId.GetGuid()));
                }

                finance.Accounts.Add(account);
                map[id] = account.Id;
                accounts++;
            }

            var categoryByKey = await finance.Categories.ToDictionaryAsync(c => c.Key, c => c.Id, ct);
            foreach (var c in Items(f, "categories").OrderBy(c => c.TryGetProperty("parentId", out var p) && p.ValueKind != JsonValueKind.Null))
            {
                var id = c.GetProperty("id").GetGuid();
                var key = Str(c, "key")!;
                if (categoryByKey.TryGetValue(key, out var existing))
                {
                    map[id] = existing;
                    continue;
                }

                Guid? parent = c.TryGetProperty("parentId", out var pid) && pid.ValueKind == JsonValueKind.String
                    ? map.GetValueOrDefault(pid.GetGuid()) : null;
                var category = Category.CreateCustom(Str(c, "name") ?? key, Enum.Parse<CategoryType>(Str(c, "type")!),
                    Str(c, "defaultNature") is { } n ? Enum.Parse<ExpenseNature>(n) : null, parent, Str(c, "color"), Str(c, "icon"));
                finance.Categories.Add(category);
                map[id] = category.Id;
                categories++;
            }

            var bucketByKey = await finance.Buckets.ToDictionaryAsync(b => b.Key, b => b.Id, ct);
            foreach (var b in Items(f, "buckets"))
            {
                var id = b.GetProperty("id").GetGuid();
                if (bucketByKey.TryGetValue(Str(b, "key")!, out var existing))
                {
                    map[id] = existing;
                    continue;
                }

                var bucket = AllocationBucket.CreateCustom(Str(b, "name") ?? "Imported", Enum.Parse<BucketGroup>(Str(b, "group")!));
                finance.Buckets.Add(bucket);
                map[id] = bucket.Id;
                buckets++;
            }

            // Broker accounts keep counting their deposits towards the same (re-mapped) bucket.
            foreach (var (account, bucketId) in accountBuckets.Where(x => map.ContainsKey(x.BucketId)))
            {
                account.SetAllocationBucket(map[bucketId]);
            }

            var goalNames = await finance.Goals.ToDictionaryAsync(g => g.Name, g => g.Id, ct);
            foreach (var g in Items(f, "goals"))
            {
                var id = g.GetProperty("id").GetGuid();
                var name = Str(g, "name") ?? "Goal";
                if (goalNames.TryGetValue(name, out var existing))
                {
                    map[id] = existing;
                    continue;
                }

                var goal = FinancialGoal.Create(name, Dec(g, "targetAmount") ?? 0,
                    Str(g, "targetDate") is { } td ? DateOnly.Parse(td, System.Globalization.CultureInfo.InvariantCulture) : null,
                    Dec(g, "startingAmount") ?? 0, Dec(g, "manualCurrentAmount"), Str(g, "icon"));
                // Accounts are imported above, so the account a goal follows is already mapped.
                goal.LinkAccount(Mapped(g, "accountId", map));
                finance.Goals.Add(goal);
                map[id] = goal.Id;
                goals++;
            }

            await finance.SaveChangesAsync(ct);

            var existingPeriods = await finance.Budgets.Select(b => b.EffectiveFrom).ToListAsync(ct);
            foreach (var b in Items(f, "budgets"))
            {
                if (!YearMonth.TryParse(Str(b, "effectiveFrom"), out var period) || existingPeriods.Contains(period.FirstDay))
                {
                    continue;
                }

                var specs = Items(b, "items").Select(i => new BudgetItemSpec(Enum.Parse<BudgetTarget>(Str(i, "target")!),
                    Enum.Parse<BudgetMode>(Str(i, "mode")!), Dec(i, "value") ?? 0, Mapped(i, "bucketId", map), Mapped(i, "categoryId", map)));
                var budget = Budget.Create(period, specs, Str(b, "note"));
                if (budget.IsSuccess)
                {
                    finance.Budgets.Add(budget.Value);
                    budgets++;
                }
            }

            var importedIds = Items(f, "transactions").Select(t => $"json:{t.GetProperty("id").GetGuid()}").ToList();
            var alreadyImported = (await finance.Transactions.IgnoreQueryFilters()
                .Where(t => t.Source == DataSource.Json && importedIds.Contains(t.ExternalId!))
                .Select(t => t.ExternalId!).ToListAsync(ct)).ToHashSet();
            var existingTransactions = (await finance.Transactions.IgnoreQueryFilters().Select(t => t.Id).ToListAsync(ct)).ToHashSet();
            // Shares are linked to their expense once every expense of the archive has its new id.
            var createdById = new Dictionary<Guid, Transaction>();
            var shares = new List<(Guid ExpenseId, Transaction Share)>();
            foreach (var t in Items(f, "transactions"))
            {
                var originalId = t.GetProperty("id").GetGuid();
                // Estimated interest is recalculated from the restored rates; importing it would count it as real.
                if (existingTransactions.Contains(originalId) || alreadyImported.Contains($"json:{originalId}") ||
                    IsInterestEstimate(t) || Mapped(t, "accountId", map) is not { } accountId)
                {
                    skipped++;
                    continue;
                }

                if (Str(t, "type") == nameof(TransactionType.BalanceAdjustment))
                {
                    var adjusted = BalanceAdjustment(t, accountId, $"json:{originalId}");
                    if (adjusted.IsSuccess)
                    {
                        finance.Transactions.Add(adjusted.Value);
                        transactions++;
                    }
                    else
                    {
                        skipped++;
                    }

                    continue;
                }

                var splits = Splits(t, map);
                if (splits is { Count: 0 })
                {
                    skipped++; // a split line's category is missing from the archive
                    continue;
                }

                var draft = new TransactionDraft(Enum.Parse<TransactionType>(Str(t, "type")!),
                    DateOnly.Parse(Str(t, "occurredOn")!, System.Globalization.CultureInfo.InvariantCulture), Dec(t, "originalAmount") ?? 0,
                    Str(t, "originalCurrency") ?? Currency.Base, accountId, Mapped(t, "categoryId", map),
                    Str(t, "nature") is { } n ? Enum.Parse<ExpenseNature>(n) : null, Mapped(t, "counterAccountId", map),
                    Mapped(t, "bucketId", map), Mapped(t, "goalId", map), Dec(t, "fxRate"), Str(t, "description"), Str(t, "notes"),
                    Asset: Str(t, "assetKind") is { } kind && Str(t, "assetSymbol") is { } symbol
                        ? new InvestmentAsset(Enum.Parse<InvestmentAssetKind>(kind), symbol, Str(t, "assetName"),
                            Str(t, "assetIsin"), Dec(t, "assetQuantity"), Dec(t, "assetUnitPrice"), Str(t, "assetPriceSource"))
                        : null,
                    Splits: splits,
                    IsRefund: t.TryGetProperty("isRefund", out var refund) && refund.ValueKind == JsonValueKind.True,
                    // A person's balance settled outside the owner's accounts has no counter account.
                    Outside: !t.TryGetProperty("counterAccountId", out var counter) || counter.ValueKind == JsonValueKind.Null,
                    FromOutside: t.TryGetProperty("fromOutside", out var outside) && outside.ValueKind == JsonValueKind.True);
                var created = Transaction.Create(draft, DataSource.Json, externalId: $"json:{originalId}");
                if (created.IsSuccess)
                {
                    createdById[originalId] = created.Value;
                    if (t.TryGetProperty("sharedFromId", out var from) && from.ValueKind == JsonValueKind.String)
                    {
                        shares.Add((from.GetGuid(), created.Value));
                    }
                    else
                    {
                        finance.Transactions.Add(created.Value);
                    }

                    transactions++;
                }
                else
                {
                    skipped++;
                }
            }

            foreach (var (expenseId, share) in shares)
            {
                // A share whose expense is not in this import stays a refund in the person's account.
                var linked = createdById.TryGetValue(expenseId, out var expense)
                    ? Transaction.CreateShare(expense, share.AccountId, share.OriginalAmount, share.ExternalId)
                    : share;
                finance.Transactions.Add(linked.IsSuccess ? linked.Value : share);
            }

            var recurringNames = await finance.RecurringTransactions.Select(r => r.Name).ToListAsync(ct);
            foreach (var r in Items(f, "recurring"))
            {
                var recurringSplits = Splits(r, map);
                if (recurringNames.Contains(Str(r, "name") ?? "") || Mapped(r, "accountId", map) is not { } accountId ||
                    recurringSplits is { Count: 0 } ||
                    (recurringSplits is not null && SplitRules.Validate(Dec(r, "amount") ?? 0, recurringSplits) is not null))
                {
                    continue;
                }

                finance.RecurringTransactions.Add(RecurringTransaction.Create(new RecurringDefinition(Str(r, "name")!,
                    Enum.Parse<TransactionType>(Str(r, "type")!), Dec(r, "amount") ?? 0, Str(r, "currency") ?? Currency.Base, accountId,
                    Enum.Parse<RecurrenceFrequency>(Str(r, "frequency")!),
                    DateOnly.Parse(Str(r, "startOn")!, System.Globalization.CultureInfo.InvariantCulture),
                    r.TryGetProperty("interval", out var iv) ? iv.GetInt32() : 1,
                    r.TryGetProperty("dayOfMonth", out var dm) && dm.ValueKind == JsonValueKind.Number ? dm.GetInt32() : null,
                    Str(r, "endOn") is { } e ? DateOnly.Parse(e, System.Globalization.CultureInfo.InvariantCulture) : null,
                    Mapped(r, "categoryId", map), Str(r, "nature") is { } n ? Enum.Parse<ExpenseNature>(n) : null,
                    Mapped(r, "counterAccountId", map), Mapped(r, "bucketId", map), Str(r, "description"),
                    recurringSplits, RecurringShares(r, map))));
                recurring++;
            }

            // Rate history (append-only periods): only periods the target account does not have yet.
            // Accounts were saved above, so every mapped account can be read back.
            var accountsById = await finance.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id, ct);

            var knownPeriods = (await finance.InterestRates.Select(r => new { r.AccountId, r.EffectiveFrom })
                .ToListAsync(ct)).Select(r => (r.AccountId, r.EffectiveFrom)).ToHashSet();
            foreach (var r in Items(f, "interestRates"))
            {
                if (Mapped(r, "accountId", map) is not { } accountId || !accountsById.TryGetValue(accountId, out var owner) ||
                    Str(r, "effectiveFrom") is not { } from)
                {
                    continue;
                }

                var effectiveFrom = DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture);
                if (!knownPeriods.Add((accountId, effectiveFrom)))
                {
                    continue;
                }

                var rate = AccountInterestRate.Create(owner, effectiveFrom, Dec(r, "annualRatePercent") ?? 0,
                    Dec(r, "withholdingPercent"), clock.GetUtcNow());
                if (rate.IsSuccess)
                {
                    finance.InterestRates.Add(rate.Value);
                }
            }

            await finance.SaveChangesAsync(ct);

            var transactionIds = await finance.Transactions.AsNoTracking().IgnoreQueryFilters()
                .Where(t => t.Source == DataSource.Json && importedIds.Contains(t.ExternalId!))
                .ToDictionaryAsync(t => Guid.Parse(t.ExternalId.AsSpan("json:".Length)), t => t.Id, ct);
            var movements = await RestoreMovementsAsync(f, map, transactionIds, ct);
            var rules = await RestoreRulesAsync(f, map, ct);
            await RestoreInboxSettingsAsync(f, ct);
            await finance.SaveChangesAsync(ct);

            await interest.TryRecalculateAsync(map.Values.Distinct().Select(id => (Guid?)id), ct);
            return new ImportResult(accounts, categories, buckets, goals, budgets, recurring, transactions,
                skipped + movements.Skipped, movements.Restored, rules);
        }
    }

    private Account RestoreAccount(JsonElement a, AccountKind kind)
    {
        var name = Str(a, "name") ?? "Imported";
        var currency = Str(a, "currency") ?? Currency.Base;
        var openingBalance = Dec(a, "openingBalance") ?? 0;
        var openingBalanceOn = Date(Str(a, "openingBalanceOn") ?? "2000-01-01");
        var institution = Str(a, "institution");
        var identifier = Str(a, "identifier");

        Account account;
        if (kind == AccountKind.Person && Flag(a, "isTemporary"))
        {
            account = Account.CreateTemporaryPerson(name, currency, openingBalanceOn);
            account.Update(name, openingBalance, openingBalanceOn, institution, identifier);
        }
        else
        {
            account = Account.Create(name, kind, currency, openingBalance, openingBalanceOn, institution, identifier);
        }

        if (Flag(a, "archived"))
        {
            account.Archive(a.TryGetProperty("archivedAtUtc", out var at) && at.ValueKind == JsonValueKind.String
                ? at.GetDateTimeOffset() : clock.GetUtcNow());
        }

        return account;
    }

    /// <summary>
    /// Restores bank movements with their decision, so a bank entry already decided never returns to the inbox. A
    /// movement whose transaction is not in the archive keeps its state and the original transaction id.
    /// </summary>
    private async Task<(int Restored, int Skipped)> RestoreMovementsAsync(JsonElement f, Dictionary<Guid, Guid> map,
        Dictionary<Guid, Guid> transactionIds, CancellationToken ct)
    {
        var stored = await finance.BankMovements.Select(m => new { m.Id, m.AccountId, m.Identity }).ToListAsync(ct);
        var knownIds = stored.Select(m => m.Id).ToHashSet();
        var known = stored.Select(m => (m.AccountId, m.Identity)).ToHashSet();
        int restored = 0, skipped = 0;
        foreach (var m in Items(f, "bankMovements"))
        {
            if (Mapped(m, "accountId", map) is not { } accountId || Str(m, "bookedOn") is not { } bookedOn)
            {
                skipped++;
                continue;
            }

            var created = BankMovement.Restore(m.GetProperty("id").GetGuid(), accountId,
                Enum.Parse<DataSource>(Str(m, "source")!),
                new BankMovementDraft(Str(m, "identity") ?? "", Date(bookedOn),
                    Str(m, "valueOn") is { } valueOn ? Date(valueOn) : null, Dec(m, "amount") ?? 0,
                    Str(m, "currency") ?? Currency.Base, Enum.Parse<MovementDirection>(Str(m, "direction")!),
                    Str(m, "description"), Str(m, "counterparty")));
            if (created.IsFailure || knownIds.Contains(created.Value.Id) ||
                !known.Add((accountId, created.Value.Identity)))
            {
                skipped++;
                continue;
            }

            var movement = created.Value;
            movement.Suggest(new InboxSuggestion(Enum.Parse<TransactionType>(Str(m, "suggestedType")!),
                Mapped(m, "suggestedCategoryId", map), Mapped(m, "suggestedCounterAccountId", map),
                Enum.Parse<SuggestionSource>(Str(m, "suggestionSource")!)));
            movement.FlagDuplicates(Items(m, "duplicateCandidates").Select(c => Restored(c.GetGuid())).ToList());
            Decide(m, movement);
            finance.BankMovements.Add(movement);
            restored++;
        }

        return (restored, skipped);

        Guid Restored(Guid transactionId) => transactionIds.GetValueOrDefault(transactionId, transactionId);

        void Decide(JsonElement m, BankMovement movement)
        {
            var decidedAt = m.TryGetProperty("decidedAtUtc", out var at) && at.ValueKind == JsonValueKind.String
                ? at.GetDateTimeOffset() : clock.GetUtcNow();
            Guid? transactionId = m.TryGetProperty("transactionId", out var id) && id.ValueKind == JsonValueKind.String
                ? Restored(id.GetGuid()) : null;
            switch (Enum.Parse<BankMovementState>(Str(m, "state")!))
            {
                case BankMovementState.Confirmed when transactionId is { } confirmed:
                    movement.Confirm(confirmed, decidedAt);
                    break;
                case BankMovementState.Linked when transactionId is { } linked:
                    movement.Link(linked, Flag(m, "linkedAutomatically"), decidedAt);
                    break;
                case BankMovementState.Ignored:
                    movement.Ignore(decidedAt);
                    break;
            }
        }
    }

    private async Task<int> RestoreRulesAsync(JsonElement f, Dictionary<Guid, Guid> map, CancellationToken ct)
    {
        var known = (await finance.CategoryRules.Select(r => r.MerchantKey).ToListAsync(ct)).ToHashSet();
        var restored = 0;
        foreach (var r in Items(f, "categoryRules"))
        {
            var target = new RuleTarget(Enum.Parse<TransactionType>(Str(r, "type")!), Mapped(r, "categoryId", map),
                Str(r, "nature") is { } n ? Enum.Parse<ExpenseNature>(n) : null, Mapped(r, "counterAccountId", map));
            var rule = CategoryRule.Restore(Str(r, "merchantKey") ?? "", target,
                r.TryGetProperty("hits", out var hits) ? hits.GetInt32() : 0,
                r.TryGetProperty("lastUsedUtc", out var used) ? used.GetDateTimeOffset() : clock.GetUtcNow());
            if (rule.IsSuccess && known.Add(rule.Value.MerchantKey))
            {
                finance.CategoryRules.Add(rule.Value);
                restored++;
            }
        }

        return restored;
    }

    private async Task RestoreInboxSettingsAsync(JsonElement f, CancellationToken ct)
    {
        if (!f.TryGetProperty("inboxSettings", out var archived) || archived.ValueKind != JsonValueKind.Object ||
            await finance.InboxSettings.AnyAsync(ct))
        {
            return;
        }

        var settings = InboxSettings.CreateDefault();
        settings.SetAiSuggestions(Flag(archived, "aiSuggestionsEnabled"));
        settings.SetMatching(Dec(archived, "amountTolerancePercent") ?? settings.AmountTolerancePercent,
            (int)(Dec(archived, "matchWindowDays") ?? settings.MatchWindowDays));
        finance.InboxSettings.Add(settings);
    }

    /// <summary>A recurring item's people (ADR-0011), mapped to the imported people; null when not shared.</summary>
    private static List<RecurringShareLine>? RecurringShares(JsonElement r, Dictionary<Guid, Guid> map)
    {
        if (!r.TryGetProperty("shares", out var shares) || shares.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var lines = shares.EnumerateArray()
            .Select(s => (Person: Mapped(s, "personId", map), Percent: Dec(s, "percent") ?? 0))
            .Where(s => s.Person is not null && s.Percent > 0)
            .Select(s => new RecurringShareLine(s.Person!.Value, s.Percent))
            .ToList();
        return lines.Count > 0 ? lines : null;
    }

    /// <summary>
    /// The "splits" of an archived transaction or recurring item, with categories mapped to this instance: null when
    /// not split, empty when a line's category cannot be mapped (the record is then skipped).
    /// </summary>
    private static List<SplitLine>? Splits(JsonElement e, Dictionary<Guid, Guid> map)
    {
        var items = Items(e, "splits");
        if (items.Count == 0)
        {
            return null;
        }

        var lines = new List<SplitLine>();
        foreach (var s in items)
        {
            if (Mapped(s, "categoryId", map) is not { } categoryId || Dec(s, "amount") is not { } amount)
            {
                return [];
            }

            lines.Add(new SplitLine(categoryId, amount, Str(s, "note"),
                Str(s, "nature") is { } n && Enum.TryParse<ExpenseNature>(n, out var nature) ? nature : null));
        }

        return lines;
    }

    private static List<JsonElement> Items(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array ? [.. array.EnumerateArray()] : [];

    private static DateOnly Date(string value) => DateOnly.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static Result<Transaction> BalanceAdjustment(JsonElement t, Guid accountId, string externalId)
    {
        var amount = Dec(t, "originalAmount") ?? 0;
        var raises = t.TryGetProperty("raisesBalance", out var direction) && direction.ValueKind == JsonValueKind.True;
        return Transaction.CreateBalanceAdjustment(
            new BalanceAdjustmentDraft(accountId,
                DateOnly.Parse(Str(t, "occurredOn")!, System.Globalization.CultureInfo.InvariantCulture),
                raises ? amount : -amount, Str(t, "originalCurrency") ?? Currency.Base, Dec(t, "fxRate")),
            DataSource.Json, externalId);
    }

    private static bool IsInterestEstimate(JsonElement t) =>
        t.TryGetProperty("source", out var v) && v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() == nameof(DataSource.InterestEstimate),
            JsonValueKind.Number => v.GetInt32() == (int)DataSource.InterestEstimate,
            _ => false,
        };

    private static decimal? Dec(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;

    private static Guid? Mapped(JsonElement e, string name, Dictionary<Guid, Guid> map) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && map.TryGetValue(v.GetGuid(), out var id) ? id : null;
}
