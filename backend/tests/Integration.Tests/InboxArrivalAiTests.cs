using Finance.Application.Abstractions;
using Finance.Application.Inbox;
using Finance.Domain.Inbox;
using Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;
using static Integration.Tests.Infrastructure.InboxScenario;

namespace Integration.Tests;

/// <summary>Only a movement the app does not recognise is described to the AI.</summary>
[Collection(ApiCollection.Name)]
public sealed class InboxArrivalAiTests(ApiFactory factory)
{
    private sealed class RecordingSuggester : ICategorySuggester
    {
        public List<string> Asked { get; } = [];

        public Task<IReadOnlyDictionary<string, string>> SuggestAsync(IReadOnlyList<CategorySuggestionItem> items,
            IReadOnlyList<CategoryChoice> categories, CancellationToken ct)
        {
            Asked.AddRange(items.Select(i => i.Description));
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }
    }

    [Fact]
    public async Task Entries_and_payments_recognised_on_arrival_are_not_sent()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Arrival bank");
        await s.EntryAsync(bank, "Arrival gym", 33.07m, Today);
        await s.PersonAsync("Chegada Pessoa", 18.83m);
        await ApiClient.EnsureAsync(await s.Api.PutAsync("/api/inbox/settings", new { aiSuggestionsEnabled = true }));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var suggester = new RecordingSuggester();
        IncomingMovement Movement(string identity, decimal signed, string text) => new(new BankMovementDraft(identity,
            Today, null, Math.Abs(signed), "EUR", signed > 0 ? MovementDirection.In : MovementDirection.Out, text, null),
            IsBooked: true);

        try
        {
            var added = await new BankInbox(db, TimeProvider.System, suggester).AddAsync(new InboxBatch(bank,
                DataSource.Bank,
                [
                    Movement("arrival-1", -33.07m, "ARRIVAL GINASIO"),
                    Movement("arrival-2", 10m, "CHEGADA PESSOA"),
                    Movement("arrival-3", -4.44m, "ARRIVAL LOJA"),
                ], new Dictionary<string, Guid>()), CancellationToken.None);

            added.Value.Added.ShouldBe(3);
            suggester.Asked.ShouldBe(["ARRIVAL LOJA"]);
            (await db.BankMovements.CountAsync(m => m.AccountId == bank)).ShouldBe(3);
        }
        finally
        {
            await ApiClient.EnsureAsync(await s.Api.PutAsync("/api/inbox/settings", new { aiSuggestionsEnabled = false }));
        }
    }
}
