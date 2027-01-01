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

        string? problem = null;

        SqlInspect.Any(
            sql,
            x =>
            {
                if (
                    x is ColumnExpr { Stored: { Value: var value, Column: { } column } } read
                    && value == GoodbType.String
                    && column.Name is not ("text" or "varchar")
                )
                {
                    problem ??=
                        $"it reads the column '{read.Column}', which is {column.Sql}, and the kept column would be text and compare otherwise; leave '@stored' out";
                }

                return problem is not null;
            }
        );

        return problem;
    }
}
