namespace Goodb.SourceGeneration.Schema;

/// <summary>What holds the value of an expression over a row, as a message names it: an index (106), or a column (116).</summary>
/// <param name="Name">What it is called.</param>
internal sealed record RowValueHolder(string Name)
{
    public static RowValueHolder Index { get; } = new("an index");

    public static RowValueHolder Column { get; } = new("a kept column");
}
