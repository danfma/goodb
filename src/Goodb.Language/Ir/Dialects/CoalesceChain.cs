using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// The values of a chain of <c>??</c> (078), which is one <c>COALESCE</c> wherever it is written: the database takes one
/// inside another for another expression, and then no index made by somebody else meets it (#409).
/// </summary>
/// <remarks>
/// A link stays a <c>COALESCE</c> of its own where its values would be converted on another way than through it:
/// <list type="bullet">
/// <item>one of a <c>Float</c> that is a side of a <c>Double</c>, since a whole number is rounded to the first;</item>
/// <item>
/// one that is kept as another type of the database than what is around it (044), as a <c>Uuid</c> and a text, whose
/// letters may be of another case;
/// </item>
/// <item>
/// any, where one value is kept so and two columns stand otherwise in the key of their table, which then says what is
/// converted.
/// </item>
/// </list>
/// </remarks>
internal static class CoalesceChain
{
    /// <summary>The values in their order, two at least. A conversion of a link is one of each of its values.</summary>
    public static IReadOnlyList<SqlExpr> ValuesOf(CoalesceExpr chain)
    {
        var values = new List<SqlExpr>();
        Add(chain.Value, chain, values);
        Add(chain.Fallback, chain, values);

        return MeetAlike(values) ? values : [chain.Value, chain.Fallback];
    }

    private static void Add(SqlExpr side, CoalesceExpr around, List<SqlExpr> values)
    {
        switch (Ungrouped(side))
        {
            case CoalesceExpr link when IsKeptAs(link, around):
                Add(link.Value, link, values);
                Add(link.Fallback, link, values);

                break;
            case CastExpr cast
                when Ungrouped(cast.Operand) is CoalesceExpr link
                    && ConvertsEachAlike(cast, link, around):
                values.AddRange(ValuesOf(link).Select(x => new CastExpr(x, cast.From, cast.To)));

                break;
            default:
                values.Add(side);

                break;
        }
    }

    private static bool IsKeptAs(CoalesceExpr link, CoalesceExpr around) =>
        link.Type == around.Type && KeptType(link) == KeptType(around);

    private static bool ConvertsEachAlike(CastExpr cast, CoalesceExpr link, CoalesceExpr around) =>
        cast.From.Name != "Float" && KeptType(link) is null && KeptType(around) is null;

    // Null for the type that a value has by itself. A size changes no value that is read, so a text and a decimal of any
    // size are kept as themselves.
    private static string? KeptType(CoalesceExpr chain) =>
        StoredColumn.Of(chain) is not { ColumnType: { } type } column ? null
        : (column.ValueType.Name, type.Unlimited)
            is
                ("String", "varchar" or "text")
                or
                ("Decimal", "numeric")
            ? null
        : type.Unlimited;

    // In a comparison the place of a column in the key of its table says which of two takes the type of the other
    // (PostgreSqlColumnCasts), and a chain has one type for all.
    private static bool MeetAlike(List<SqlExpr> values)
    {
        var columns = values.Select(StoredColumn.Of).OfType<StoredColumn>().ToList();

        return columns.All(x => x.ColumnType is null)
            || columns.Select(x => x.Key).Distinct().Count() <= 1;
    }

    private static SqlExpr Ungrouped(SqlExpr expression) =>
        expression is GroupExpr group ? Ungrouped(group.Inner) : expression;
}
