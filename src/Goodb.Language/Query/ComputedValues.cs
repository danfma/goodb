using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// The values that a query computes once for each row, before the clause that reads them (026, 103).
/// </summary>
/// <param name="scope">The names of the query.</param>
/// <param name="context">The query.</param>
/// <param name="stages">Its stages, the current one of which computes them.</param>
/// <param name="root">The alias of its row, or null where it reads none.</param>
internal sealed class ComputedValues(
    UnitScope scope,
    PlanningContext context,
    QueryStages stages,
    string? root
)
{
    /// <summary>The alias of what no statement has, which no row and no value computed once is given.</summary>
    public const string NoAlias = "$none";

    /// <summary>
    /// The column that holds the value, or null where the stage has no place for it: its rows are groups or a page
    /// already, or the value reads a row that is not there before the clause.
    /// </summary>
    /// <param name="name">What names the value.</param>
    /// <param name="value">The value.</param>
    /// <param name="joins">What it reads the value from, beside what the stage has.</param>
    public Operand? Hold(string name, Operand value, IReadOnlyList<SqlJoin> joins)
    {
        var stage = stages.Current;

        if (!HasPlaceFor(value))
        {
            return null;
        }

        var read = SqlRewriter.Reads(value.Sql);

        if (!read.Concat(joins.SelectMany(x => SqlRewriter.Reads(x.On))).All(IsThere))
        {
            return null;
        }

        var perRowOf = read.Count == 0 ? AnyColumnOfTheRow() : null;

        if (read.Count == 0 && root is not null && perRowOf is null)
        {
            return null;
        }

        stage.Steps.AddRange(joins);

        return Add(name, value, perRowOf);

        bool IsThere(string alias) =>
            alias == root
            || joins.Any(x => x.Target.Alias == alias)
            || stage.Steps.Any(x =>
                x is SqlJoin join ? join.Target.Alias == alias : ((ComputeJoin)x).Alias == alias
            );
    }

    /// <summary>
    /// What <see cref="Hold"/> gives for a value that is only checked, with nothing computed for it: a column that no
    /// statement has. Null where the stage has no place for the value.
    /// </summary>
    public Operand? HoldApart(string name, Operand value) =>
        HasPlaceFor(value) ? value.AsColumn(NoAlias, name) : null;

    /// <summary>Computes a value in the current stage, and reads it as a column from there on.</summary>
    public Operand Add(string name, Operand value, ColumnExpr? perRowOf = null)
    {
        var alias = context.ComputedAlias(name);
        scope.DeclareAlias(alias);

        stages.Current.Steps.Add(
            new ComputeJoin(alias, name, PredicateTranslator.Output(value))
            {
                After = [.. stages.Current.Where],
                PerRowOf = perRowOf,
            }
        );

        return value.AsColumn(alias, name);
    }

    private bool HasPlaceFor(Operand value) =>
        !stages.Current.IsGrouped && !stages.Current.IsPaged && value.Key is null;

    private ColumnExpr? AnyColumnOfTheRow()
    {
        if (root is null)
        {
            return null;
        }

        var member = context.Root.Model.Properties.FirstOrDefault(x =>
            context.Root.Model.PlaceOf(x.Name) is null or CollectionStorage.Column
            && !EntityColumns.IsSeveralColumns(x)
        );

        return member is null
            ? null
            : new ColumnExpr(
                root,
                EntityColumns.ValueColumn(member, context.Convention),
                member.Stored
            );
    }
}
