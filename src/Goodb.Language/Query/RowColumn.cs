using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Which column of which row it is. Neither what a column is stored as nor its place in a key tells two of them apart.
/// </summary>
/// <param name="Alias">The alias of the row, or null in a statement that writes none.</param>
/// <param name="Name">The name of the column.</param>
internal readonly record struct RowColumn(string? Alias, string Name)
{
    public static RowColumn Of(ColumnExpr column) => new(column.Alias, column.Column);
}
