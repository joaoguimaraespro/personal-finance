using System.Text;
using Integrations.Application.Banks;
using Integrations.Infrastructure.Banks.Statements;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace Integrations.Tests;

public sealed class StatementParserTests
{
    private const string Header =
        "Type,Product,Started Date,Completed Date,Description,Amount,Fee,Currency,State,Balance";

    private static readonly RevolutStatementParser Revolut = new();
    private static readonly BankStatementReader Reader = new([Revolut]);

    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "statements", name));

    private static byte[] Csv(params string[] lines) => Encoding.UTF8.GetBytes(string.Join('\n', lines));

    private static string Row(string completed = "2026-03-02 09:15:44", string amount = "-1.00", string fee = "0.00",
        string state = "COMPLETED") =>
        $"CARD_PAYMENT,Current,2026-03-01 18:22:10,{completed},Loja Exemplo,{amount},{fee},EUR,{state},10.00";

    [Fact]
    public void Reads_completed_rows_with_the_completed_date_and_the_amount_minus_the_fee()
    {
        var statement = Reader.Read(Fixture("demo-revolut.csv"));

        statement.IsSuccess.ShouldBeTrue();
        statement.Value.Bank.ShouldBe("Revolut");
        statement.Value.Transactions
            .Select(t => (t.BookingDate, t.Description, t.Amount, t.IsCredit, t.Currency))
            .ShouldBe(
            [
                (new DateOnly(2026, 3, 2), "Supermercado Exemplo", 23.45m, false, "EUR"),
                (new DateOnly(2026, 3, 3), "Top-up by *0000", 150.00m, true, "EUR"),
                (new DateOnly(2026, 3, 5), "Cash at \"Banco Exemplo\", Lisboa", 41.25m, false, "EUR"),
                (new DateOnly(2026, 3, 5), "Cafe Exemplo", 1.10m, false, "EUR"),
                (new DateOnly(2026, 3, 5), "Cafe Exemplo", 1.10m, false, "EUR"),
                (new DateOnly(2026, 3, 7), "Plan fee", 2.99m, false, "EUR"),
                (new DateOnly(2026, 3, 8), "Exchanged to USD", 1234567.8900m, true, "USD"),
            ]);
        statement.Value.Transactions.ShouldAllBe(t => t.IsBooked && t.EntryReference == null);
    }

    [Theory]
    [InlineData("PENDING")]
    [InlineData("REVERTED")]
    [InlineData("DECLINED")]
    public void Skips_rows_that_are_not_completed(string state)
    {
        var statement = Reader.Read(Csv(Header, Row(completed: "", state: state)));

        statement.Value.Transactions.ShouldBeEmpty();
    }

    [Fact]
    public void Recognises_its_format_with_a_byte_order_mark_and_windows_line_endings()
    {
        byte[] file = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes($"{Header}\r\n{Row()}\r\n")];

        Reader.Read(file).Value.Transactions.Count.ShouldBe(1);
    }

    [Fact]
    public void Rejects_a_statement_of_another_bank_as_not_supported_yet() =>
        ShouldBeUnsupported(Reader.Read(Fixture("demo-other-bank.csv")));

    [Theory]
    [InlineData("")]
    [InlineData("Action,Time,ISIN,Ticker\nMarket buy,2026-03-02 10:00:00,IE00TEST,TEST")]
    [InlineData("Type,Product,Started Date,Completed Date,Description,Amount,Currency,State,Balance")]
    [InlineData("PK\u0003\u0004 not a text file \0\0")]
    public void Rejects_any_other_file_as_not_supported_yet(string content) =>
        ShouldBeUnsupported(Reader.Read(Encoding.UTF8.GetBytes(content)));

    [Theory]
    [InlineData("02/03/2026", "-1.00", "0.00")]
    [InlineData("2026-03-02 09:15:44", "\"-1,00\"", "0.00")]
    [InlineData("2026-03-02 09:15:44", "-1.00", "free")]
    public void Refuses_the_whole_file_when_a_completed_row_cannot_be_read(string completed, string amount, string fee)
    {
        var statement = Reader.Read(Csv(Header, Row(), Row(completed, amount, fee)));

        statement.IsFailure.ShouldBeTrue();
        statement.Error.Type.ShouldBe(ErrorType.Validation);
        statement.Error.Code.ShouldBe("BankStatement.Unreadable");
        statement.Error.Description.ShouldContain("Row 3");
    }

    [Fact]
    public void Refuses_a_file_cut_in_the_middle_of_a_row() =>
        Reader.Read(Csv(Header, Row(), "CARD_PAYMENT,Current,2026-03-01 18:2")).Error.Code
            .ShouldBe("BankStatement.Unreadable");

    [Fact]
    public void Picks_the_parser_that_recognises_the_file()
    {
        var reader = new BankStatementReader([Revolut, new OtherBankParser()]);

        reader.Read(Fixture("demo-other-bank.csv")).Value.Bank.ShouldBe("Other Demo Bank");
        reader.Read(Fixture("demo-revolut.csv")).Value.Bank.ShouldBe("Revolut");
    }

    [Fact]
    public void Every_parser_class_is_registered_without_further_wiring()
    {
        var services = new ServiceCollection();

        services.AddBankStatementParsers(typeof(RevolutStatementParser).Assembly);
        services.AddBankStatementParsers(typeof(OtherBankParser).Assembly);

        services.Select(s => s.ImplementationType)
            .ShouldBe([typeof(RevolutStatementParser), typeof(OtherBankParser)], ignoreOrder: true);
    }

    private static void ShouldBeUnsupported(Result<BankStatement> statement)
    {
        statement.IsFailure.ShouldBeTrue();
        statement.Error.Type.ShouldBe(ErrorType.Validation);
        statement.Error.Code.ShouldBe("BankStatement.UnsupportedFormat");
        statement.Error.Description.ShouldContain("format is not supported yet");
    }

    private sealed class OtherBankParser : IBankStatementParser
    {
        public string Bank => "Other Demo Bank";

        public bool Recognises(ReadOnlyMemory<byte> file) =>
            Encoding.UTF8.GetString(file.Span).StartsWith("Data mov.;", StringComparison.Ordinal);

        public Result<IReadOnlyList<BankTransaction>> Parse(ReadOnlyMemory<byte> file) =>
            Result.Success<IReadOnlyList<BankTransaction>>([]);
    }
}
