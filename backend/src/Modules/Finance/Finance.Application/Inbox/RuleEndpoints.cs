using Finance.Application.Abstractions;
using Finance.Application.Http;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Finance.Application.Inbox;

public sealed record CategoryRuleDto(
    Guid Id,
    string MerchantKey,
    TransactionType Type,
    Guid? CategoryId,
    ExpenseNature? Nature,
    Guid? CounterAccountId,
    int Hits,
    DateTimeOffset LastUsed);

public sealed record RuleRequest(TransactionType Type, Guid? CategoryId, ExpenseNature? Nature, Guid? CounterAccountId);

/// <summary>The learned merchant rules: the owner can see, change and delete them. A change also
/// reaches the items already waiting.</summary>
public static class RuleEndpoints
{
    public static readonly Error CategoryDoesNotFit = Error.Validation("CategoryRule.Category",
        "The category must exist, be active and be of the rule's type.");

    public static void MapRules(this IEndpointRouteBuilder inbox)
    {
        var group = inbox.MapGroup("/rules").WithTags("Inbox rules");

        group.MapGet("/", async (IFinanceDb db, CancellationToken ct) => Results.Ok(
            await db.CategoryRules.AsNoTracking().OrderBy(r => r.MerchantKey)
                .Select(r => new CategoryRuleDto(r.Id, r.MerchantKey, r.Type, r.CategoryId, r.Nature,
                    r.CounterAccountId, r.Hits, r.LastUsedUtc))
                .ToListAsync(ct)));

        group.MapPut("/{id:guid}", async (Guid id, RuleRequest req, IFinanceDb db, CancellationToken ct) =>
            (await EditAsync(db, id, req, ct)).ToHttp());

        group.MapDelete("/{id:guid}", async (Guid id, IFinanceDb db, CancellationToken ct) =>
        {
            var rule = await db.CategoryRules.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rule is null)
            {
                return ResultHttp.Problem(CategoryRuleErrors.NotFound);
            }

            db.CategoryRules.Remove(rule);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static async Task<Result> EditAsync(IFinanceDb db, Guid id, RuleRequest req, CancellationToken ct)
    {
        var rule = await db.CategoryRules.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null)
        {
            return CategoryRuleErrors.NotFound;
        }

        if (req.Type is TransactionType.Expense or TransactionType.Income && req.CategoryId is { } categoryId)
        {
            var expected = req.Type == TransactionType.Expense ? CategoryType.Expense : CategoryType.Income;
            if (!await db.Categories.AnyAsync(c => c.Id == categoryId && c.ArchivedAtUtc == null && c.Type == expected,
                    ct))
            {
                return CategoryDoesNotFit;
            }
        }

        var edited = rule.Edit(new RuleTarget(req.Type, req.CategoryId, req.Nature, req.CounterAccountId));
        if (edited.IsSuccess)
        {
            await db.SaveChangesAsync(ct);
            await Suggestions.RefreshWaitingAsync(db, [rule], ct);
        }

        return edited;
    }
}
