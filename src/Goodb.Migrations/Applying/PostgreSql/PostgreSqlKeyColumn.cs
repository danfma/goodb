namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>Makes a column of a key of what the catalog of PostgreSQL says of it.</summary>
internal static class PostgreSqlKeyColumn
{
    // The bits of 'indoption'.
    private const int Descending = 1;

    private const int NullsFirst = 2;

    /// <param name="column">The column, or an empty text for an expression.</param>
    /// <param name="expression">The expression, or an empty text for a column.</param>
    /// <param name="option">Its <c>indoption</c>.</param>
    /// <param name="collation">A collation that is not that of the column, or an empty text.</param>
    public static KeyColumn From(string column, string expression, int option, string collation)
    {
        var isDescending = (option & Descending) != 0;
        var isNullsFirst = (option & NullsFirst) != 0;

        // PostgreSQL puts NULL last going up and first going down, which is said of neither side.
        var said = isNullsFirst == isDescending ? default(bool?) : isNullsFirst;

        var key =
            column.Length == 0
                ? KeyColumn.OfExpression(isDescending, said) with
                {
                    Expression = expression,
                }
                : KeyColumn.From(column, isDescending, said);

        return key with
        {
            Collation = collation.Length == 0 ? null : collation,
        };
    }
}
