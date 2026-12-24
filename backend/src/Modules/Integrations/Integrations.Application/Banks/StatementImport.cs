using Finance.Application.Abstractions;
using Finance.Application.Http;
using Finance.Domain.Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Integrations.Application.Banks;

/// <summary>One movement of an uploaded statement and whether importing the file would add it.</summary>
public sealed record StatementRowDto(DateOnly BookedOn, string? Description, decimal Amount, string Currency,
    MovementDirection Direction, InboxAdmission Status);

public sealed record StatementPreviewDto(string Bank, IReadOnlyList<StatementRowDto> Rows, int New, int AlreadyKnown);

/// <summary>
/// <see cref="Added"/> went to the inbox, <see cref="Linked"/> matched a transaction typed by hand, and
/// <see cref="Skipped"/> were already known or could not be used.
/// </summary>
public sealed record StatementImportDto(int Added, int Linked, int Skipped);

/// <summary>Feeds the inbox from a statement file the owner exported from their bank. The file is never stored.</summary>
public sealed class StatementImport(IFinanceDb finance, IBankInbox inbox, BankStatementReader reader)
{
    private sealed record Batch(string Bank, InboxBatch Movements);

    public async Task<Result<StatementPreviewDto>> PreviewAsync(ReadOnlyMemory<byte> file, Guid appAccountId,
        CancellationToken ct)
    {
        var batch = await ReadAsync(file, appAccountId, ct);
        if (batch.IsFailure)
        {
            return batch.Error;
        }

        var movements = batch.Value.Movements;
        var outcomes = await inbox.PreviewAsync(movements, ct);
        if (outcomes.IsFailure)
        {
            return outcomes.Error;
        }

        var rows = movements.Movements.Zip(outcomes.Value, (m, status) => new StatementRowDto(m.Draft.BookedOn,
            m.Draft.Description, m.Draft.Amount, m.Draft.Currency, m.Draft.Direction, status)).ToList();
        return new StatementPreviewDto(batch.Value.Bank, rows, rows.Count(r => r.Status == InboxAdmission.New),
            rows.Count(r => r.Status == InboxAdmission.Known));
    }

    public async Task<Result<StatementImportDto>> ImportAsync(ReadOnlyMemory<byte> file, Guid appAccountId,
        CancellationToken ct)
    {
        var batch = await ReadAsync(file, appAccountId, ct);
        if (batch.IsFailure)
        {
            return batch.Error;
        }

        var added = await inbox.AddAsync(batch.Value.Movements, ct);
        return added.IsFailure
            ? added.Error
            : new StatementImportDto(added.Value.Added, added.Value.Linked,
                added.Value.Known + added.Value.Pending + added.Value.Invalid);
    }

    private async Task<Result<Batch>> ReadAsync(ReadOnlyMemory<byte> file, Guid appAccountId, CancellationToken ct)
    {
        var kind = await finance.Accounts.AsNoTracking()
            .Where(a => a.Id == appAccountId && a.ArchivedAtUtc == null)
            .Select(a => (Finance.Domain.Accounts.AccountKind?)a.Kind)
            .FirstOrDefaultAsync(ct);
        if (kind is not { } known || !BankEndpoints.MappableKinds.Contains(known))
        {
            return BankEndpoints.UnknownAppAccount;
        }

        var statement = reader.Read(file);
        return statement.IsFailure
            ? statement.Error
            : new Batch(statement.Value.Bank, new InboxBatch(appAccountId, DataSource.BankFile,
                BankAccountSync.ToMovements(statement.Value.Transactions), new Dictionary<string, Guid>()));
    }
}

public static class StatementEndpoints
{
    private const int MaxFileBytes = 10 * 1024 * 1024;

    private static readonly Error InvalidFile = Error.Validation("BankStatement.File",
        "Upload a statement file up to 10 MB.");

    public static void MapStatements(this RouteGroupBuilder banks)
    {
        var group = banks.MapGroup("/statements");

        group.MapPost("/preview", async (IFormFile? file, [FromForm] Guid? appAccountId, StatementImport import,
            CancellationToken ct) => await WithContentAsync(file,
            content => import.PreviewAsync(content, appAccountId ?? Guid.Empty, ct), ct)).DisableAntiforgery();

        group.MapPost("/import", async (IFormFile? file, [FromForm] Guid? appAccountId, StatementImport import,
            CancellationToken ct) => await WithContentAsync(file,
            content => import.ImportAsync(content, appAccountId ?? Guid.Empty, ct), ct)).DisableAntiforgery();
    }

    private static async Task<IResult> WithContentAsync<T>(IFormFile? file,
        Func<ReadOnlyMemory<byte>, Task<Result<T>>> handle, CancellationToken ct)
    {
        if (file is null || file.Length is 0 or > MaxFileBytes)
        {
            return ResultHttp.Problem(InvalidFile);
        }

        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        var result = await handle(buffer.ToArray());
        return result.IsFailure ? ResultHttp.Problem(result.Error) : Results.Ok(result.Value);
    }
}
