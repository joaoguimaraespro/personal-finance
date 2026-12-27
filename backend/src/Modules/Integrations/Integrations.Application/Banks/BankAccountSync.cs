using Finance.Application.Abstractions;
using Finance.Domain.Accounts;
using Finance.Domain.Inbox;
using Integrations.Application.Contracts;
using Microsoft.Extensions.Logging;
using SharedKernel;

namespace Integrations.Application.Banks;

/// <summary>Reads one mapped bank account and hands its booked movements and its balance to Finance.</summary>
public sealed class BankAccountSync(IBankInbox inbox, TimeProvider clock, ILogger<BankAccountSync> logger)
{
    private const int MaxPages = 500;

    public async Task<Result<InboxAddResult>> SyncAsync(IBankProvider provider, string sessionId,
        BankAccountLink link, IReadOnlyDictionary<string, Guid> ownAccountsBySuffix, DateOnly from,
        CancellationToken ct)
    {
        if (link.AppAccountId is not { } appAccountId)
        {
            return Result.Success(new InboxAddResult(0, 0, 0, 0));
        }

        var booked = await ReadBookedAsync(provider, sessionId, link.ProviderAccountId, from, ct);
        var movements = ToMovements(booked);
        var added = await inbox.AddAsync(new InboxBatch(appAccountId, DataSource.Bank, movements, ownAccountsBySuffix),
            ct);
        if (added.IsFailure)
        {
            return added;
        }

        if (movements.Count > 0)
        {
            link.ReadUntil(movements.Max(m => m.Draft.BookedOn));
        }

        await RecordBalanceAsync(provider, sessionId, link, appAccountId, ct);
        return added;
    }

    private async Task RecordBalanceAsync(IBankProvider provider, string sessionId, BankAccountLink link,
        Guid appAccountId, CancellationToken ct)
    {
        IReadOnlyList<BankBalance> balances;
        try
        {
            balances = await provider.GetBalancesAsync(sessionId, link.ProviderAccountId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Bank balance not read for account {AccountId}: {Failure}", appAccountId,
                ex.GetType().Name);
            return;
        }

        if (BankBalancePicker.Pick(balances, link.Currency) is not { } balance)
        {
            return;
        }

        var on = balance.On ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var recorded = await inbox.RecordBalanceAsync(appAccountId,
            new BankBalanceDraft(balance.Amount, link.Currency, on, balance.Type), ct);
        if (recorded.IsFailure)
        {
            logger.LogWarning("Bank balance not recorded for account {AccountId}: {Error}", appAccountId,
                recorded.Error.Code);
        }
    }

    public static IReadOnlyList<IncomingMovement> ToMovements(IEnumerable<BankTransaction> booked)
    {
        var sameDay = new Dictionary<string, int>(StringComparer.Ordinal);
        var movements = new List<IncomingMovement>();
        foreach (var t in booked.Where(t => t.IsBooked))
        {
            var signed = t.IsCredit ? t.Amount : -t.Amount;
            var description = t.Description ?? t.CounterpartyName;
            string identity;
            if (string.IsNullOrWhiteSpace(t.EntryReference))
            {
                var key = MovementIdentity.Fallback(t.BookingDate, signed, t.Currency, description, 0);
                var index = sameDay.GetValueOrDefault(key);
                sameDay[key] = index + 1;
                identity = MovementIdentity.Fallback(t.BookingDate, signed, t.Currency, description, index);
            }
            else
            {
                identity = MovementIdentity.FromReference(t.EntryReference);
            }

            movements.Add(new IncomingMovement(
                new BankMovementDraft(identity, t.BookingDate, t.ValueDate, t.Amount, t.Currency,
                    t.IsCredit ? MovementDirection.In : MovementDirection.Out, t.Description, t.CounterpartyName),
                IsBooked: true, t.CounterpartyIbanSuffix));
        }

        return movements;
    }

    private static async Task<List<BankTransaction>> ReadBookedAsync(IBankProvider provider, string sessionId,
        string accountId, DateOnly from, CancellationToken ct)
    {
        var booked = new List<BankTransaction>();
        string? continuation = null;
        for (var pages = 0; pages < MaxPages; pages++)
        {
            var page = await provider.GetTransactionsAsync(sessionId, accountId, from, continuation, ct);
            booked.AddRange(page.Transactions.Where(t => t.IsBooked && t.BookingDate >= from));
            continuation = page.ContinuationKey;
            if (continuation is null)
            {
                return booked;
            }
        }

        throw new ProviderUnavailableException("The bank kept returning more pages than expected.");
    }
}
