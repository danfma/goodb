using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Whether the column that PostgreSQL keeps (116), which is of the type that the member has without an annotation, takes what
/// its expression gives, and with the values that a unit would compute.
/// </summary>
internal static class KeptColumnType
{
    /// <summary>Why it does not, or null.</summary>
    public static string? ProblemOf(SqlExpr sql, GoodbType? type)
    {
        if (type is not { } kept)
        {
            return null;
        }

        return kept.IsText ? ProblemOfText(sql, kept) : ProblemOfResult(sql, kept);
    }

    // A column of another type, as 'citext' or 'char(n)', would be compared, or cut, in another way, wherever it is read.
    private static string? ProblemOfText(SqlExpr sql, GoodbType type)
    {
        var read = IndexedExpression
            .ColumnsOf(sql)
            .FirstOrDefault(x =>
                x.Stored is { Value: var value, Column: { } column }
                && value.IsText
                && !IsPlainText(column)
            );

        if (read is not null)
        {
            return $"it reads the column '{read.Column}', which is {read.Stored!.Column!.Value.Sql}, and {Kept(type)} and compare otherwise; leave '@stored' out";
        }

        return
            StoredColumn.Of(sql) is { ColumnType: { } given, ValueType: var result }
            && result.IsText
            && !IsPlainText(given)
            ? $"it gives a value of the type {given.Sql}, and {Kept(type)} and compare otherwise; leave '@stored' out"
            : null;
    }

    // What is computed from a column has the type of its operator; what is taken as it is has that of the column.
    private static string? ProblemOfResult(SqlExpr sql, GoodbType type) =>
        StoredColumn.Of(sql) is { ColumnType: { } given }
        && !ColumnTypeTable.IsConvertedToItsOwn(given, type.Name)
            ? $"it gives a value of the type {given.Sql}, and {Kept(type)}, which it does not make of it without a cast or a time zone; leave '@stored' out"
            : null;

    private static string Kept(GoodbType type) =>
        $"the column that PostgreSQL keeps would be {PostgreSqlRenderer.Instance.TypeName(type.Name)}";

    private static bool IsPlainText(DatabaseColumnType type) => type.Name is "text" or "varchar";
}
