using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// The values that a query computes once for each row, before the clause that reads them (026, 103).
/// </summary>
/// <param name="scope">The names of the query.</param>
/// <param name="context">The query.</param>
/// <param name="stages">Its stages, the current one of which computes them.</param>
/// <param name="root">The alias of its row, or null where it reads none.</param>
/// <param name="source">What its row is of, or null where it reads none.</param>
internal sealed class ComputedValues(
    UnitScope scope,
    PlanningContext context,
    QueryStages stages,
    string? root,
    CatalogEntity? source
)
{
    /// <summary>
    /// The column that holds the value, or null where the stage has no place for it: its rows are of groups or a page
    /// already, or the value reads a row that is not there before the clause.
    /// </summary>
    /// <param name="name">What names the value.</param>
    /// <param name="value">The value.</param>
    /// <param name="joins">What it reads the value from, beside what the stage has.</param>
    public Operand? Hold(string name, Operand value, IReadOnlyList<SqlJoin> joins)
    {
        if (!HasPlaceFor(value, joins, unjoined: []))
        {
            return null;
        }

        stages.Current.Steps.AddRange(joins);

        return Add(name, value);
    }

    /// <summary>
    /// What <see cref="Hold"/> gives for a value that is only checked, with nothing computed for it: a column that no
    /// statement has. Null where <see cref="Hold"/> has no place for the value.
    /// </summary>
    public Operand? HoldApart(string name, Operand value, IReadOnlyList<SqlJoin> joins) =>
        HasPlaceFor(value, joins, stages.Current.Unjoined) ? StandIn(name, value) : null;

    /// <summary>The value as a column of the current stage that no statement has.</summary>
    public Operand StandIn(string name, Operand value) =>
        value.AsColumn(stages.Current.StandIn, name);

    /// <summary>Computes a value in the current stage, and reads it as a column from there on.</summary>
    public Operand Add(string name, Operand value)
    {
        var alias = context.ComputedAlias(name);
        scope.DeclareAlias(alias);

        // What a function of the database without '@pure' gives may be another value each time, and a value that reads no row
        // says nothing of the one it is for: it is tied to the rows of the query, and to those of the queries around.
        var isOfNoRow = SqlInspect.CallsImpure(value.Sql) && RowsReadBy(value).Count == 0;

        stages.Current.Steps.Add(
            new ComputeJoin(alias, name, PredicateTranslator.Output(value))
            {
                After = [.. stages.Current.Where],
                PerRowOf = isOfNoRow && root is not null ? KeyOfTheRows() : [],
                PerRowAround = isOfNoRow
                    ? [.. scope.LoopsAround.SelectMany(x => x.Key).Distinct()]
                    : [],
            }
        );

        return value.AsColumn(alias, name);
    }

    /// <summary>
    /// The rows of a query in a column of the current stage, which they are computed for once for each of its rows and of
    /// those around (107); or null where the stage has no place for them.
    /// </summary>
    /// <param name="name">What names the rows.</param>
    /// <param name="rows">The query, which selects <paramref name="columns"/>.</param>
    /// <param name="columns">The columns of a row.</param>
    /// <param name="joins">What it reads of the rows around through their references.</param>
    public ColumnExpr? Pack(
        string name,
        SelectBlock rows,
        EquatableArray<CombinedColumn> columns,
        IReadOnlyList<SqlJoin> joins
    )
    {
        var key = root is null ? new EquatableArray<ColumnExpr>([]) : KeyOfTheRows();

        var around = new EquatableArray<ColumnExpr>([
            .. scope.LoopsAround.SelectMany(x => x.Key).Distinct(),
        ]);

        // A plan keeps what a query gave for as long as nothing that it reads changes, wherever in it a function is called.
        var tied = TiedTo(
            rows,
            [.. key.Concat(around).Distinct().Select(x => new ReadsRowExpr(x))]
        );

        var packed = new ExpressionItem(
            new PackedRowsExpr([
                .. columns.Select(x => new ColumnExpr(tied.From.Alias, x.Name, x.Stored)),
            ])
        );

        var value = new Operand(new ScalarExpr(tied with { Items = [packed] }), GoodbType.String);

        if (!HasPlaceFor(value, joins, unjoined: []))
        {
            return null;
        }

        stages.Current.Steps.AddRange(joins);
        var alias = context.ComputedAlias(name);
        scope.DeclareAlias(alias);

        stages.Current.Steps.Add(
            new ComputeJoin(alias, name, value.Sql)
            {
                After = [.. stages.Current.Where],
                PerRowOf = key,
                PerRowAround = around,
            }
        );

        return (ColumnExpr)value.AsColumn(alias, name).Sql;
    }

    // The condition goes to the rows that all the others are made of.
    private static SelectBlock TiedTo(SelectBlock block, IReadOnlyList<SqlExpr> ties) =>
        block.From switch
        {
            BlockSource source => block with
            {
                From = source with { Block = TiedTo(source.Block, ties) },
            },
            CombinedSource combined => block with
            {
                From = combined with { Blocks = [.. combined.Blocks.Select(x => TiedTo(x, ties))] },
            },
            _ => block with { Where = [.. block.Where, .. ties] },
        };

    // Whose rows a value reads: a computed value and a row that a reference leads to are of the rows they are made from,
    // which may be those of a query around alone, or none.
    private HashSet<string> RowsReadBy(Operand value)
    {
        var rows = new HashSet<string>();
        var seen = new HashSet<string>();
        var left = new Stack<string>(SqlRewriter.Reads(value.Sql));

        while (left.Count > 0)
        {
            var alias = left.Pop();

            if (!seen.Add(alias))
            {
                continue;
            }

            if (Behind(alias) is not { } behind)
            {
                rows.Add(alias);

                continue;
            }

            foreach (var read in behind)
            {
                left.Push(read);
            }
        }

        return rows;
    }

    private IEnumerable<string>? Behind(string alias) =>
        stages.Behind(alias)
        ?? scope.LoopsAround.Select(x => x.Behind(alias)).FirstOrDefault(x => x is not null);

    private EquatableArray<ColumnExpr> KeyOfTheRows() =>
        stages.KeyOfTheRows(source is null ? [] : RowKey.Of(source, root!, context));

    private bool HasPlaceFor(
        Operand value,
        IReadOnlyList<SqlJoin> joins,
        IReadOnlyCollection<string> unjoined
    )
    {
        var stage = stages.Current;

        return !stages.HasGroup
            && !stage.IsPaged
            && value.Key is null
            && SqlRewriter
                .Reads(value.Sql)
                .Concat(joins.SelectMany(x => SqlRewriter.Reads(x.On)))
                .All(IsThere);

        bool IsThere(string alias) =>
            alias == root
            || alias == stage.StandIn
            || unjoined.Contains(alias)
            || scope.LoopsAround.Any(x => x.Has(alias))
            || joins.Concat(stage.Steps).Any(x => QueryStages.AliasOf(x) == alias);
    }
}
