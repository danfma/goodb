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

        stages.Current.Steps.Add(
            new ComputeJoin(alias, name, PredicateTranslator.Output(value))
            {
                After = [.. stages.Current.Where],
                PerRowOf = IsOneForAllRows(value) ? KeyOfTheRows() : [],
            }
        );

        return value.AsColumn(alias, name);
    }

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
            || joins.Concat(stage.Steps).Any(x => QueryStages.AliasOf(x) == alias);
    }

    // What a function of the database gives may be another value each time, and nothing in this one says of which row it is.
    private bool IsOneForAllRows(Operand value) =>
        root is not null
        && SqlInspect.CallsDatabase(value.Sql)
        && SqlRewriter.Reads(value.Sql).All(x => x != root && !stages.Has(x));
}
