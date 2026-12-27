using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// The columns of the row being changed that a statement holds to a value it binds: whatever row it changes has that
/// value there (040).
/// </summary>
internal sealed class FixedColumns
{
    private readonly ILookup<string, int> _parameters;

    private FixedColumns(IEnumerable<(string Column, int Parameter)> pairs) =>
        _parameters = pairs.ToLookup(x => x.Column, x => x.Parameter);

    /// <summary>Whether the database may find two texts of such a column equal that are not the same text.</summary>
    public static bool IsTextOfAnotherType(StoredType stored) =>
        stored.Value == GoodbType.String && stored.Column is not null;

    /// <summary>The numbers of the parameters that the column is held to; none where only the database knows.</summary>
    public IEnumerable<int> ParametersOf(string column) => _parameters[column];

    /// <summary>
    /// The columns that the conditions compare with <c>==</c> to a parameter, alone or joined by <c>&amp;&amp;</c>, and
    /// those that a reference read by the key of its target makes equal to one.
    /// </summary>
    /// <param name="conditions">The conditions of the <c>where</c>, all of which apply.</param>
    /// <param name="alias">The name of the row, whose columns may also be written bare.</param>
    public static FixedColumns ByFilter(IEnumerable<SqlExpr> conditions, string alias)
    {
        var equalities = conditions.SelectMany(x => Equalities(x, alias)).ToList();
        var parameters = equalities.Where(x => x.Value is ParamExpr).ToList();
        var links = equalities
            .Where(x => x.Value is ColumnExpr)
            .Select(x => (From: x.Column, To: ColumnOf(x.Value, alias)!))
            .ToLookup(x => x.From, x => x.To);

        return new(
            parameters.SelectMany(x =>
                EqualTo(x.Column, links)
                    .Where(held => held.Alias == alias)
                    .Select(held => (held.Name, ((ParamExpr)x.Value).Index))
            )
        );
    }

    /// <summary>The columns of a conflict key: the row that conflicts holds there what the insert writes.</summary>
    /// <param name="key">The columns of the key.</param>
    /// <param name="inserted">What the insert writes.</param>
    public static FixedColumns ByConflictKey(
        IReadOnlyList<string> key,
        IEnumerable<SqlAssignment> inserted
    ) =>
        new(
            from assignment in inserted
            where key.Contains(assignment.Column)
            let value = assignment.Value as ParamValue
            where value is not null
            select (assignment.Column, value.Index)
        );

    // Nothing but '&&' is walked into: under '||', '!' or a 'when', a row need not meet the comparison. A subquery that
    // has to find a row meets its conditions and its inner joins with it.
    private static IEnumerable<(Column Column, SqlExpr Value)> Equalities(
        SqlExpr condition,
        string alias
    ) =>
        condition switch
        {
            GroupExpr x => Equalities(x.Inner, alias),
            LogicalExpr { Operator: LogicalOperator.And } x => Equalities(x.Left, alias)
                .Concat(Equalities(x.Right, alias)),
            ComparisonExpr { Operator: ComparisonOperator.Equal } x => Equality(
                    x.Left,
                    x.Right,
                    alias
                )
                .Concat(Equality(x.Right, x.Left, alias)),
            ExistsExpr x => x
                .Joins.OfType<SqlJoin>()
                .Where(join => join.Kind == JoinKind.Inner)
                .Select(join => join.On)
                .Concat(x.Conditions)
                .SelectMany(inner => Equalities(inner, alias)),
            _ => [],
        };

    // What the column equals: a parameter, or another column, which is written as one.
    private static IEnumerable<(Column Column, SqlExpr Value)> Equality(
        SqlExpr column,
        SqlExpr value,
        string alias
    ) =>
        ColumnOf(column, alias) is { } held
            ? value is ParamExpr
                ? [(held, value)]
                : ColumnOf(value, alias) is not null
                    ? [(held, Read(value))]
                    : []
            : [];

    // The column and every column that the links make equal to it.
    private static HashSet<Column> EqualTo(Column column, ILookup<Column, Column> links)
    {
        var found = new HashSet<Column> { column };
        var pending = new Stack<Column>([column]);

        while (pending.Count > 0)
        {
            foreach (var linked in links[pending.Pop()])
            {
                if (found.Add(linked))
                {
                    pending.Push(linked);
                }
            }
        }

        return found;
    }

    // A part read through an optional reference is its column, or NULL without the reference.
    private static SqlExpr Read(SqlExpr expression) =>
        expression is GuardedExpr guarded ? guarded.Value : expression;

    // A text in a column of another type (044) may be equal there to what C# tells apart, as in 'citext' and 'char(n)',
    // so no equality is taken through one.
    private static Column? ColumnOf(SqlExpr expression, string alias) =>
        Read(expression) is ColumnExpr x && !IsTextOfAnotherType(x.Stored)
            ? new Column(x.Alias ?? alias, x.Column)
            : null;

    private sealed record Column(string Alias, string Name);
}
