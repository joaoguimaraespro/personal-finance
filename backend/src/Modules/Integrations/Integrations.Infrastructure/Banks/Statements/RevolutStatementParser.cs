using System.Globalization;
using System.Text;
using Integrations.Application.Banks;
using SharedKernel;

namespace Integrations.Infrastructure.Banks.Statements;

/// <summary>Revolut's CSV account statement. The fee is taken off the signed amount, as in the balance.</summary>
internal sealed class RevolutStatementParser : IBankStatementParser
{
    private const string CompletedDate = "Completed Date";
    private const string Description = "Description";
    private const string Amount = "Amount";
    private const string Fee = "Fee";
    private const string CurrencyCode = "Currency";
    private const string State = "State";
    private const string Completed = "COMPLETED";
    private const string DateFormat = "yyyy-MM-dd HH:mm:ss";
    private const NumberStyles MoneyStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    private static readonly string[] Columns =
    [
        "Type", "Product", "Started Date", CompletedDate, Description, Amount, Fee, CurrencyCode, State, "Balance",
    ];

    public string Bank => "Revolut";

    public bool Recognises(ReadOnlyMemory<byte> file)
    {
        using var reader = Open(file);
        var header = Csv.Read(reader).FirstOrDefault();
        return header is not null && Columns.All(ColumnIndexes(header).ContainsKey);
    }

    public Result<IReadOnlyList<BankTransaction>> Parse(ReadOnlyMemory<byte> file)
    {
        using var reader = Open(file);
        try
        {
            return ParseRows(Csv.Read(reader));
        }
        catch (InvalidDataException)
        {
            return BankStatementErrors.Unreadable("It has too many rows.");
        }
    }

    private static Result<IReadOnlyList<BankTransaction>> ParseRows(IEnumerable<string[]> rows)
    {
        Dictionary<string, int>? columns = null;
        var width = 0;
        var number = 0;
        var transactions = new List<BankTransaction>();
        foreach (var row in rows)
        {
            number++;
            if (columns is null)
            {
                columns = ColumnIndexes(row);
                width = row.Length;
                continue;
            }

            if (row.Length != width)
            {
                return BankStatementErrors.Unreadable($"Row {number} is incomplete.");
            }

            if (!string.Equals(row[columns[State]].Trim(), Completed, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryReadMoney(row[columns[Amount]], out var amount) || !TryReadMoney(row[columns[Fee]], out var fee) ||
                !DateTime.TryParseExact(row[columns[CompletedDate]].Trim(), DateFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var completed))
            {
                return BankStatementErrors.Unreadable($"Row {number} has an unexpected date or amount.");
            }

            var net = amount - fee;
            if (net == 0)
            {
                continue;
            }

            transactions.Add(new BankTransaction(EntryReference: null, DateOnly.FromDateTime(completed),
                ValueDate: null, Math.Abs(net), row[columns[CurrencyCode]].Trim().ToUpperInvariant(), IsCredit: net > 0,
                row[columns[Description]].Trim(), CounterpartyName: null, CounterpartyIbanSuffix: null, IsBooked: true));
        }

        return transactions;
    }

    private static bool TryReadMoney(string text, out decimal value) =>
        decimal.TryParse(text.Trim(), MoneyStyle, CultureInfo.InvariantCulture, out value);

    private static Dictionary<string, int> ColumnIndexes(string[] header) =>
        header.Select((name, index) => (Name: name.Trim(), Index: index))
            .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Index, StringComparer.OrdinalIgnoreCase);

    private static StreamReader Open(ReadOnlyMemory<byte> file) =>
        new(new MemoryStream(file.ToArray(), writable: false), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
}
