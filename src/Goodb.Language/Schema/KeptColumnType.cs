using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Whether a column that the database keeps (116) has the values of its expression as a unit would compute them.</summary>
internal static class KeptColumnType
{
    /// <summary>
    /// Why it has not, or null. A kept text is of the type <c>text</c>, and one that comes of a column of another type, as
    /// <c>citext</c> or <c>char(n)</c>, would be compared, or cut, in another way.
    /// </summary>
    public static string? ProblemOf(SqlExpr sql, GoodbType? type)
    {
        if (type != GoodbType.String)
        {
            return null;
        }

        var read = ColumnsOf(sql).FirstOrDefault(IsOfAnotherType);

        return read is null
            ? null
            : $"it reads the column '{read.Column}', which is {read.Stored!.Column!.Value.Sql}, and the kept column would be text and compare otherwise; leave '@stored' out";
    }

    private static bool IsOfAnotherType(ColumnExpr column) =>
        column.Stored is { Value: var value, Column: { } type }
        && value == GoodbType.String
        && type.Name is not ("text" or "varchar");

    private static List<ColumnExpr> ColumnsOf(SqlExpr sql)
    {
        var columns = new List<ColumnExpr>();

        SqlInspect.Any(
            sql,
            x =>
            {
                if (x is ColumnExpr column)
                {
                    columns.Add(column);
                }

                return false;
            }
        );

        return columns;
    }
}
