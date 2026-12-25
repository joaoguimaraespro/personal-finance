using SharedKernel;

namespace Integrations.Application.Banks;

/// <summary>What a statement file holds: the bank it came from and its booked movements, in file order.</summary>
public sealed record BankStatement(string Bank, IReadOnlyList<BankTransaction> Transactions);

/// <summary>
/// Reads the statement export of one bank. Works on raw bytes because encoding and file type differ between banks.
/// </summary>
public interface IBankStatementParser
{
    string Bank { get; }

    /// <summary>Whether the file has this bank's layout. Never throws, whatever the file holds.</summary>
    bool Recognises(ReadOnlyMemory<byte> file);

    /// <summary>
    /// The booked movements of a recognised file, or <see cref="BankStatementErrors.Unreadable"/> for the whole file
    /// when any booked row cannot be read.
    /// </summary>
    Result<IReadOnlyList<BankTransaction>> Parse(ReadOnlyMemory<byte> file);
}

/// <summary>Reads a statement file with the parser that recognises it.</summary>
public sealed class BankStatementReader(IEnumerable<IBankStatementParser> parsers)
{
    public Result<BankStatement> Read(ReadOnlyMemory<byte> file)
    {
        var parser = parsers.FirstOrDefault(p => p.Recognises(file));
        if (parser is null)
        {
            return BankStatementErrors.UnsupportedFormat;
        }

        var transactions = parser.Parse(file);
        return transactions.IsSuccess
            ? new BankStatement(parser.Bank, transactions.Value)
            : transactions.Error;
    }
}

public static class BankStatementErrors
{
    public static readonly Error UnsupportedFormat = Error.Validation("BankStatement.UnsupportedFormat",
        "This statement format is not supported yet. Nothing was imported.");

    public static Error Unreadable(string reason) => Error.Validation("BankStatement.Unreadable",
        $"The statement could not be read. {reason} Nothing was imported.");
}
