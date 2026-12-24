using System.Runtime.CompilerServices;
using FluentValidation;
using Finance.Application.Abstractions;
using Finance.Application.Http;
using Finance.Domain.Accounts;
using Integrations.Application.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SharedKernel;

namespace Integrations.Application.Banks;

/// <summary>Whether the owner's provider application is set up. Never contains the key.</summary>
public sealed record BankProviderDto(bool Configured, string? ApplicationId);

public sealed record SaveBankProviderRequest(string ApplicationId, string PrivateKeyPem);

public sealed record BankInstitutionDto(string Name, string Country, Uri? Logo, int MaxConsentDays);

public sealed record StartBankConnectionRequest(string Bank, string Country, string DisplayName);

public sealed record BankConsentCallbackRequest(string Code, string State);

public sealed record NewAppAccountRequest(string Name, AccountKind Type);

public sealed record MapBankAccountRequest(Guid? AppAccountId, NewAppAccountRequest? CreateAccount, DateOnly? SyncFrom);

public sealed record UpdateBankConnectionRequest(string? DisplayName, bool? Paused);

/// <summary>A shared bank account: only the last four characters of its IBAN.</summary>
public sealed record BankAccountDto(Guid Id, string? Name, string? MaskedIban, string Currency, Guid? AppAccountId,
    DateOnly SyncFrom, DateOnly? LastBookedOn);

/// <summary>Never contains the provider session or keys.</summary>
public sealed record BankConnectionDto(Guid Id, string DisplayName, string Bank, string Country,
    BankProviderKind Provider, BankConnectionStatus Status, DateOnly? ConsentExpiresOn, DateTimeOffset? LastSync,
    string? LastError, IReadOnlyList<BankAccountDto> Accounts);

public sealed class SaveBankProviderValidator : AbstractValidator<SaveBankProviderRequest>
{
    public SaveBankProviderValidator()
    {
        RuleFor(x => x.ApplicationId).NotEmpty().MaximumLength(BankProviderSettings.MaxApplicationIdLength);
        RuleFor(x => x.PrivateKeyPem).NotEmpty().MaximumLength(BankProviderSettings.MaxKeyLength);
    }
}

public sealed class StartBankConnectionValidator : AbstractValidator<StartBankConnectionRequest>
{
    public StartBankConnectionValidator()
    {
        RuleFor(x => x.Bank).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Country).NotEmpty().Length(2);
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(BankEndpoints.MaxNameLength);
    }
}

public sealed class BankConsentCallbackValidator : AbstractValidator<BankConsentCallbackRequest>
{
    public BankConsentCallbackValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(2000);
        RuleFor(x => x.State).NotEmpty().MaximumLength(100);
    }
}

public sealed class MapBankAccountValidator : AbstractValidator<MapBankAccountRequest>
{
    public MapBankAccountValidator()
    {
        RuleFor(x => x).Must(x => (x.AppAccountId is null) != (x.CreateAccount is null))
            .WithName("account")
            .WithMessage("Choose an existing app account or create a new one.");
        When(x => x.CreateAccount is not null, () =>
        {
            RuleFor(x => x.CreateAccount!.Name).NotEmpty().MaximumLength(BankEndpoints.MaxNameLength);
            RuleFor(x => x.CreateAccount!.Type).Must(BankEndpoints.MappableKinds.Contains)
                .WithMessage("A bank account maps to a bank, savings, credit card, cash or other account.");
        });
    }
}

public sealed class UpdateBankConnectionValidator : AbstractValidator<UpdateBankConnectionRequest>
{
    public UpdateBankConnectionValidator()
    {
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(BankEndpoints.MaxNameLength)
            .When(x => x.DisplayName is not null);
    }
}

/// <summary>
/// Linking and looking after bank connections. The bank sends the owner back to the web app's
/// <see cref="CallbackPath"/>, which posts the code and state here inside the owner's session.
/// </summary>
public static class BankEndpoints
{
    public const string CallbackPath = "/connections/bank-callback";
    public const int MaxNameLength = 80;
    public const int DefaultConsentDays = 90;

    public static readonly IReadOnlySet<AccountKind> MappableKinds = new HashSet<AccountKind>
    {
        AccountKind.Bank, AccountKind.Savings, AccountKind.CreditCard, AccountKind.Cash, AccountKind.Other,
    };

    private static readonly Error NotFound = Error.NotFound("BankConnection.NotFound", "Bank connection not found.");
    private static readonly Error AccountNotFound = Error.NotFound("BankAccount.NotFound", "Bank account not found.");
    private static readonly Error UnknownBank = Error.Validation("BankConnection.Bank", "This bank is not available.");
    internal static readonly Error UnknownAppAccount = Error.Validation("BankAccount.AppAccount",
        "Choose an active bank, savings, credit card, cash or other account.");
    private static readonly Error FutureSyncFrom = Error.Validation("BankAccount.SyncFrom",
        "The start date cannot be in the future.");
    private static readonly Error NotSyncable = Error.Conflict("BankConnection.NotActive",
        "This connection is paused or needs attention: resume or renew it first.");
    private static readonly Error QueueFull = Error.Conflict("Sync.Busy", "Too many syncs queued; try again shortly.");
    private const string UnreachableMessage = "The bank provider could not be reached; try again shortly.";

    public static IEndpointRouteBuilder MapBanks(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/banks").WithTags("Banks");

        group.MapGet("/provider", async (IIntegrationsDb db, CancellationToken ct) =>
        {
            var settings = await EnableBankingSettingsAsync(db, ct);
            return new BankProviderDto(settings is not null, settings?.ApplicationId);
        });

        group.MapPut("/provider", SaveProviderAsync).Validate<SaveBankProviderRequest>();

        group.MapGet("/institutions", async (string? country, IIntegrationsDb db, IBankProviderFactory providers,
            CancellationToken ct) => await ProviderCallAsync(async () =>
        {
            var found = await InstitutionsAsync(db, providers, (country ?? "PT").Trim().ToUpperInvariant(), ct);
            return Results.Ok(found.Select(f => new BankInstitutionDto(f.Institution.Name, f.Institution.Country,
                f.Institution.Logo, f.Institution.MaxConsentDays)));
        }));

        group.MapPost("/connections", StartAsync).Validate<StartBankConnectionRequest>();
        group.MapPost("/callback", CompleteAsync).Validate<BankConsentCallbackRequest>();
        group.MapGet("/connections", ListAsync);
        group.MapPut("/accounts/{id:guid}", MapAccountAsync).Validate<MapBankAccountRequest>();

        group.MapPost("/connections/{id:guid}/sync", async (Guid id, IIntegrationsDb db, BankSyncQueue queue,
            TimeProvider clock, CancellationToken ct) =>
        {
            var connection = await db.BankConnections.FindAsync([id], ct);
            if (connection is null)
            {
                return ResultHttp.Problem(NotFound);
            }

            if (connection.ExpireIfLapsed(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)))
            {
                await db.SaveChangesAsync(ct);
            }

            if (connection.Status != BankConnectionStatus.Active)
            {
                return ResultHttp.Problem(NotSyncable);
            }

            return queue.Enqueue(id) ? Results.Accepted() : ResultHttp.Problem(QueueFull);
        });

        group.MapPost("/connections/{id:guid}/renew", RenewAsync);
        group.MapPatch("/connections/{id:guid}", UpdateAsync).Validate<UpdateBankConnectionRequest>();
        group.MapDelete("/connections/{id:guid}", DeleteAsync);
        group.MapStatements();
        return app;
    }

    private static async Task<IResult> SaveProviderAsync(SaveBankProviderRequest req, IIntegrationsDb db,
        ICredentialProtector protector, CancellationToken ct)
    {
        var key = req.PrivateKeyPem.Trim();
        var valid = BankProviderSettings.ValidateKey(key);
        if (valid.IsFailure)
        {
            return ResultHttp.Problem(valid.Error);
        }

        var settings = await db.BankProviderSettings
            .FirstOrDefaultAsync(s => s.Provider == BankProviderKind.EnableBanking, ct);
        if (settings is null)
        {
            db.BankProviderSettings.Add(BankProviderSettings.Create(BankProviderKind.EnableBanking,
                req.ApplicationId, key, protector));
        }
        else
        {
            settings.Replace(req.ApplicationId, key, protector);
        }

        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> StartAsync(StartBankConnectionRequest req, HttpRequest http,
        IIntegrationsDb db, IBankProviderFactory providers, TimeProvider clock, CancellationToken ct) =>
        await ProviderCallAsync(async () =>
        {
            var country = req.Country.Trim().ToUpperInvariant();
            var match = await FindInstitutionAsync(db, providers, req.Bank.Trim(), country, ct);
            if (match is not { } found)
            {
                return ResultHttp.Problem(UnknownBank);
            }

            var connection = BankConnection.Create(found.Provider.Kind, found.Institution.Name,
                found.Institution.Country, req.DisplayName);
            var redirect = await AskConsentAsync(connection, found.Provider, found.Institution.MaxConsentDays, http,
                clock, ct);
            db.BankConnections.Add(connection);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/banks/connections/{connection.Id}",
                new { connection.Id, RedirectUrl = redirect });
        });

    private static async Task<IResult> CompleteAsync(BankConsentCallbackRequest req, IIntegrationsDb db,
        IBankProviderFactory providers, ICredentialProtector protector, TimeProvider clock, CancellationToken ct)
    {
        var hash = ConsentState.HashOf(req.State.Trim());
        var connection = await db.BankConnections.FirstOrDefaultAsync(c => c.ConsentStateHash == hash, ct);
        if (connection is null)
        {
            return ResultHttp.Problem(BankConnection.InvalidState);
        }

        var used = connection.UseConsentState(clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        if (used.IsFailure)
        {
            return ResultHttp.Problem(used.Error);
        }

        return await ProviderCallAsync(async () =>
        {
            var provider = await providers.CreateAsync(connection.Provider, ct);
            var session = await provider.CompleteConsentAsync(req.Code.Trim(), ct);
            connection.Activate(protector, session.SessionId, session.ValidUntil);
            var known = await db.BankAccounts.Where(a => a.ConnectionId == connection.Id)
                .Select(a => a.ProviderAccountId).ToListAsync(ct);
            var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            foreach (var account in session.Accounts.Where(a => !known.Contains(a.ProviderAccountId)))
            {
                db.BankAccounts.Add(BankAccountLink.Create(connection.Id, account, today));
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { connection.Id });
        });
    }

    private static async Task<IResult> ListAsync(IIntegrationsDb db, CancellationToken ct)
    {
        var connections = await db.BankConnections.AsNoTracking()
            .Where(c => c.Status != BankConnectionStatus.Pending)
            .OrderBy(c => c.DisplayName)
            .ToListAsync(ct);
        var ids = connections.Select(c => c.Id).ToList();
        var accounts = await db.BankAccounts.AsNoTracking().Where(a => ids.Contains(a.ConnectionId))
            .OrderBy(a => a.Name).ToListAsync(ct);
        return Results.Ok(connections.Select(c => new BankConnectionDto(c.Id, c.DisplayName, c.BankName,
            c.BankCountry, c.Provider, c.Status, c.ConsentExpiresOn, c.LastSuccessfulSyncUtc, c.LastError,
            accounts.Where(a => a.ConnectionId == c.Id).Select(a => new BankAccountDto(a.Id, a.Name, a.MaskedIban,
                a.Currency, a.AppAccountId, a.SyncFrom, a.LastBookedOn)).ToList())));
    }

    private static async Task<IResult> MapAccountAsync(Guid id, MapBankAccountRequest req, IIntegrationsDb db,
        IFinanceDb finance, IBankInbox inbox, BankSyncQueue queue, TimeProvider clock, CancellationToken ct)
    {
        var link = await db.BankAccounts.FindAsync([id], ct);
        if (link is null)
        {
            return ResultHttp.Problem(AccountNotFound);
        }

        var connection = await db.BankConnections.FirstAsync(c => c.Id == link.ConnectionId, ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var syncFrom = req.SyncFrom ?? today.AddDays(-BankAccountLink.DefaultHistoryDays);
        if (syncFrom > today)
        {
            return ResultHttp.Problem(FutureSyncFrom);
        }

        Guid appAccountId;
        if (req.CreateAccount is { } create)
        {
            var account = Account.Create(create.Name, create.Type, link.Currency, 0m, syncFrom, connection.BankName);
            finance.Accounts.Add(account);
            await finance.SaveChangesAsync(ct);
            appAccountId = account.Id;
        }
        else
        {
            var existing = await finance.Accounts.AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == req.AppAccountId && a.ArchivedAtUtc == null, ct);
            if (existing is null || !MappableKinds.Contains(existing.Kind))
            {
                return ResultHttp.Problem(UnknownAppAccount);
            }

            appAccountId = existing.Id;
        }

        if (link.AppAccountId is { } previous && previous != appAccountId &&
            !await db.BankAccounts.AnyAsync(a => a.Id != link.Id && a.AppAccountId == previous, ct))
        {
            await inbox.MoveAsync(previous, appAccountId, ct);
        }

        link.MapTo(appAccountId, syncFrom);
        connection.ExpireIfLapsed(today);
        await db.SaveChangesAsync(ct);
        if (connection.Status == BankConnectionStatus.Active)
        {
            queue.Enqueue(connection.Id);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> RenewAsync(Guid id, HttpRequest http, IIntegrationsDb db,
        IBankProviderFactory providers, TimeProvider clock, CancellationToken ct)
    {
        var connection = await db.BankConnections.FindAsync([id], ct);
        if (connection is null)
        {
            return ResultHttp.Problem(NotFound);
        }

        return await ProviderCallAsync(async () =>
        {
            var provider = await providers.CreateAsync(connection.Provider, ct);
            var institution = (await provider.GetInstitutionsAsync(connection.BankCountry, ct)).FirstOrDefault(i =>
                string.Equals(i.Name, connection.BankName, StringComparison.OrdinalIgnoreCase));
            var redirect = await AskConsentAsync(connection, provider, institution?.MaxConsentDays ?? 0, http, clock,
                ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { RedirectUrl = redirect });
        });
    }

    private static async Task<IResult> UpdateAsync(Guid id, UpdateBankConnectionRequest req, IIntegrationsDb db,
        CancellationToken ct)
    {
        var connection = await db.BankConnections.FindAsync([id], ct);
        if (connection is null)
        {
            return ResultHttp.Problem(NotFound);
        }

        if (req.DisplayName is { } name)
        {
            connection.Rename(name);
        }

        var paused = connection.Status == BankConnectionStatus.Paused;
        if (req.Paused is { } pause && pause != paused)
        {
            var changed = pause ? connection.Pause() : connection.Resume();
            if (changed.IsFailure)
            {
                return ResultHttp.Problem(changed.Error);
            }
        }

        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteAsync(Guid id, IIntegrationsDb db, IBankProviderFactory providers,
        ICredentialProtector protector, ILoggerFactory loggers, CancellationToken ct)
    {
        var connection = await db.BankConnections.FindAsync([id], ct);
        if (connection is null)
        {
            return ResultHttp.Problem(NotFound);
        }

        if (connection.ProtectedSession is not null)
        {
            try
            {
                var provider = await providers.CreateAsync(connection.Provider, ct);
                await provider.RevokeConsentAsync(connection.SessionId(protector), ct);
            }
            catch (Exception ex) when (ex is ProviderConfigurationException or ProviderUnavailableException
                                           or HttpRequestException)
            {
                loggers.CreateLogger(typeof(BankEndpoints)).LogWarning(
                    "Could not revoke the bank session of connection {ConnectionId}; it is deleted here anyway",
                    connection.Id);
            }
        }

        var links = await db.BankAccounts.Where(a => a.ConnectionId == id).ToListAsync(ct);
        db.BankAccounts.RemoveRange(links);
        db.BankConnections.Remove(connection);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<Uri> AskConsentAsync(BankConnection connection, IBankProvider provider,
        int maxConsentDays, HttpRequest http, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var state = ConsentState.New();
        var days = maxConsentDays > 0 ? maxConsentDays : DefaultConsentDays;
        var started = await provider.StartConsentAsync(new ConsentRequest(connection.BankName,
            connection.BankCountry, state.Value, CallbackUrl(http),
            DateOnly.FromDateTime(now.UtcDateTime).AddDays(days)), ct);
        connection.AwaitConsent(state.Hash, now);
        return started.RedirectUrl;
    }

    private static Uri CallbackUrl(HttpRequest http) =>
        new($"{http.Scheme}://{http.Host}{http.PathBase}{CallbackPath}", UriKind.Absolute);

    private static async Task<BankProviderSettings?> EnableBankingSettingsAsync(IIntegrationsDb db,
        CancellationToken ct) =>
        await db.BankProviderSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Provider == BankProviderKind.EnableBanking, ct);

    private static async Task<IReadOnlyList<(IBankProvider Provider, BankInstitution Institution)>> InstitutionsAsync(
        IIntegrationsDb db, IBankProviderFactory providers, string country, CancellationToken ct)
    {
        var found = new List<(IBankProvider, BankInstitution)>();
        await foreach (var provider in AvailableAsync(db, providers, ct))
        {
            found.AddRange((await provider.GetInstitutionsAsync(country, ct)).Select(i => (provider, i)));
        }

        return found;
    }

    private static async Task<(IBankProvider Provider, BankInstitution Institution)?> FindInstitutionAsync(
        IIntegrationsDb db, IBankProviderFactory providers, string bank, string country, CancellationToken ct)
    {
        await foreach (var provider in AvailableAsync(db, providers, ct))
        {
            var institution = (await provider.GetInstitutionsAsync(country, ct))
                .FirstOrDefault(i => string.Equals(i.Name, bank, StringComparison.OrdinalIgnoreCase));
            if (institution is not null)
            {
                return (provider, institution);
            }
        }

        return null;
    }

    private static async IAsyncEnumerable<IBankProvider> AvailableAsync(IIntegrationsDb db,
        IBankProviderFactory providers, [EnumeratorCancellation] CancellationToken ct)
    {
        if (await DemoIfEnabledAsync(providers, ct) is { } demo)
        {
            yield return demo;
        }

        if (await EnableBankingSettingsAsync(db, ct) is not null)
        {
            yield return await providers.CreateAsync(BankProviderKind.EnableBanking, ct);
        }
    }

    private static async Task<IBankProvider?> DemoIfEnabledAsync(IBankProviderFactory providers,
        CancellationToken ct)
    {
        try
        {
            return await providers.CreateAsync(BankProviderKind.Demo, ct);
        }
        catch (ProviderConfigurationException)
        {
            return null;
        }
    }

    private static async Task<IResult> ProviderCallAsync(Func<Task<IResult>> call)
    {
        try
        {
            return await call();
        }
        catch (ProviderConfigurationException ex)
        {
            return ResultHttp.Problem(Error.Validation("BankProvider.Configuration", ex.Message));
        }
        catch (Exception ex) when (ex is ProviderUnavailableException or HttpRequestException)
        {
            return Results.Problem(title: "BankProvider.Unavailable", detail: UnreachableMessage,
                statusCode: StatusCodes.Status503ServiceUnavailable,
                extensions: new Dictionary<string, object?> { ["code"] = "BankProvider.Unavailable" });
        }
    }
}
