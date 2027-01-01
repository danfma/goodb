using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The row that a page begins after (122): a value for each key of its order.</summary>
/// <param name="Keys">The keys, as they are written.</param>
/// <param name="Sides">Each key beside its value, with the operator that finds what comes later.</param>
/// <param name="Guards">The parameters whose absence leaves the position out.</param>
internal sealed record PagePosition(
    IReadOnlyList<OrderKey> Keys,
    IReadOnlyList<ComparisonExpr> Sides,
    IReadOnlyList<string> Guards
)
{
    /// <summary>What a row after the position meets, all of it.</summary>
    public IEnumerable<SqlExpr> Conditions =>
        Guards.Count == 0
            ? Later
            : Later.Select(SqlExpr (x) => new ConditionalExpr(x, [.. Guards]));

    private IEnumerable<SqlExpr> Later
    {
        get
        {
            if (Sides.Count == 1)
            {
                return [Sides[0]];
            }

            // An index finds the place of a whole row where its columns go one way.
            if (Sides.All(x => x.Operator == Sides[0].Operator))
            {
                return
                [
                    new RowComparisonExpr(
                        [.. Sides.Select(x => new ComparedPair(x.Left, x.Right, x.Type))],
                        Sides[0].Operator
                    ),
                ];
            }

            var (bound, rest) = LaterFrom(firstKey: 0);

            return [bound, rest];
        }
    }

    /// <summary>
    /// The values of a position that the statement has in more than one place, which <see cref="Conditions"/> and the
    /// renderer of SQLite make so: where directions differ, each but the last bounds its key and is then compared with it.
    /// </summary>
    /// <param name="clause">The clause, which has a position.</param>
    /// <param name="mayBoundFirstKey">
    /// Whether a database of the project may bound the first key beside a comparison of rows, as SQLite does for some types.
    /// What the key is of is not known yet, so each is taken for one of them.
    /// </param>
    public static IEnumerable<Expression> WrittenAgain(OrderClause clause, bool mayBoundFirstKey)
    {
        var values = clause.Terms.Select(x => x.After?.Unwrapped).OfType<Expression>().ToList();
        var goesOneWay = clause.Terms.All(x => x.Descending == clause.Terms[0].Descending);

        return values.Where((value, i) => IsBounded(i) || values.Count(value.IsSameAs) > 1);

        bool IsBounded(int key) =>
            key < values.Count - 1 && (!goesOneWay || (key == 0 && mayBoundFirstKey));
    }

    // No key before this one tells the row apart: it is not before the value here, and is after it here or in a later key.
    private (SqlExpr Bound, SqlExpr Later) LaterFrom(int firstKey)
    {
        var side = Sides[firstKey];

        var isLast = firstKey == Sides.Count - 2;
        var (bound, rest) = isLast ? (Sides[firstKey + 1], null) : LaterFrom(firstKey + 1);

        var later = rest is null
            ? bound
            : new GroupExpr(new LogicalExpr(LogicalOperator.And, bound, rest));

        return (
            side with
            {
                Operator = side.Operator.OrEqual(),
            },
            new GroupExpr(new LogicalExpr(LogicalOperator.Or, side, later))
        );
    }
}

/// <summary>
/// Reads the <c>after</c> of an <c>order by</c> (122) and holds it to what makes the pages the whole list, with each row once.
/// </summary>
internal sealed class PagePositions(
    UnitScope scope,
    PlanningContext context,
    QueryStages stages,
    VisibleNames around,
    string rootAlias,
    CatalogEntity? source
)
{
    public const string WithSkip =
        "'skip' passes over rows that 'after' already left out; take one of the two away";

    public const string WithPick =
        "'pick' would choose among the rows after the position, and not the first ones of each key; write the 'order by' with 'after' after the 'pick'";

    /// <summary>Reports a clause that the position of the current stage cannot stand beside.</summary>
    public void RefuseBeside(LocationInfo clause, string problem)
    {
        if (stages.Current.Position is not null)
        {
            Refuse(clause, problem);
        }
    }

    /// <summary>Reads the position of a clause, if it has one.</summary>
    /// <param name="clause">The clause.</param>
    /// <param name="keys">Its keys, none of which was refused.</param>
    public void Read(OrderClause clause, IReadOnlyList<OrderKey> keys)
    {
        if (!clause.HasPosition && stages.Current.Position is null)
        {
            return;
        }

        if (!clause.HasPosition || stages.Current.OrderBy.Count > 0)
        {
            Refuse(
                clause.Terms[0].Key.Location,
                "the rows of a page have one position, so every key stands in one 'order by'; join the two"
            );

            return;
        }

        var errorsBefore = context.Errors;
        CheckStage(clause);
        CheckKeys(keys);

        if (context.Errors > errorsBefore)
        {
            return;
        }

        var declared = context.Query.DeclaredParameters.ToList();
        var guards = WhereClauses.CheckGuards(clause.When, scope, declared);
        var used = keys.Select(x => x.Term.After!.Unwrapped).OfType<ParameterExpression>().ToList();

        var sides = WhereClauses.Read(
            new OmissibleClause(clause.Text, guards, used, used),
            clause.When,
            scope,
            declared,
            () => keys.Select(Side).OfType<ComparisonExpr>().ToList()
        );

        if (context.Errors == errorsBefore)
        {
            stages.Current.Position = new PagePosition(keys, sides, guards);
        }
    }

    /// <summary>
    /// Judges each position by all the conditions of its stage, and adds its own to them.
    /// </summary>
    public void Judge()
    {
        var before = new List<Stage>();

        foreach (var stage in stages.InOrder)
        {
            before.Add(stage);

            // What was refused says nothing of which members are there, or of how many rows there are.
            if (stage.Position is not { } position || stage.IsPositionJudged || scope.Errors > 0)
            {
                continue;
            }

            stage.IsPositionJudged = true;

            if (CheckPresence(before, position) && CheckPlaces(before, position))
            {
                stage.Where.AddRange(position.Conditions);
                stage.AppendFilterJoins(stage.OrderJoins);
            }
        }
    }

    private void CheckStage(OrderClause clause)
    {
        if (stages.HasGroup)
        {
            Refuse(
                clause.Terms.First(x => x.After is not null).After!.Location,
                "groups have no key that tells them apart for 'after'; page the rows first, in a query that is the source, as in 'from a in (from … order by … after … take … select { … }) group …', or write 'skip' and 'take'"
            );
        }
    }

    private void CheckKeys(IReadOnlyList<OrderKey> keys)
    {
        foreach (var (term, value) in keys)
        {
            var written = Written(term.Key);

            if (term.After is null)
            {
                Refuse(
                    term.Key.Location,
                    $"rows that are equal in the other keys would be lost without a word, so each key has its 'after' or none has; write '{written} after …' with its value in the last row of the page before"
                );
            }
            else if (value.Key is { } key)
            {
                Refuse(
                    term.Key.Location,
                    $"{written} is a reference or a row, and a position has one value for each key; order by '{written}.{key.SuggestedPart ?? key.KeyType.UniqueMembers[0]}', each part with its own 'after'"
                );
            }
            else if (SqlInspect.CallsImpure(value.Sql))
            {
                Refuse(
                    term.Key.Location,
                    $"'{written}' calls a function of the database that may give another value each time, and then no row has a place; declare the function '@pure' if it gives the same for the same arguments"
                );
            }
        }
    }

    // The key beside its value, or null after reporting why the value is none of a position.
    private ComparisonExpr? Side(OrderKey key)
    {
        var (term, held) = key;
        var after = term.After!;

        if (!CheckFixed(after.Unwrapped))
        {
            return null;
        }

        var translator = new PredicateTranslator(scope);

        if (translator.ReadWhole(after) is not { } value)
        {
            return null;
        }

        if (NameOf(after.Unwrapped) is { } let && scope.Let(let) is not null && value.CanBeNull)
        {
            Refuse(
                after.Location,
                $"'{let}' may be missing, and the page would be empty without a word; give it a value with '??' where it is declared, as in 'let {let} = … ?? now()'"
            );

            return null;
        }

        if (
            value.Key is null
            && held.Type.IsCompatibleWith(value.Type)
            && held.Type.ComparedWith(value.Type) != held.Type
        )
        {
            Refuse(
                after.Location,
                $"'{Written(term.Key)}' is a {held.Type.Name} and '{Written(after)}' a {value.Type.Name}, and as a {value.Type.Name} two keys may be equal that the order tells apart; give it as a {held.Type.Name}"
            );

            return null;
        }

        return translator.Places(
            held,
            term.Descending ? ComparisonOperator.Less : ComparisonOperator.Greater,
            value,
            after.Location
        );
    }

    // A parameter, or a name from before the loop. A name that nothing has is reported where it is read.
    private bool CheckFixed(Expression value)
    {
        var isFixed =
            NameOf(value) is { } name
            && (
                scope.Let(name) is { } let
                    ? let is { IsBeforeLoop: true, Collection: null }
                    : scope.Row(name) is null
            );

        if (!isFixed)
        {
            Refuse(
                value.Location,
                "'after' takes a value that is one for the whole query: a parameter, or the name of a 'let' of one value before the 'from'"
            );
        }

        return isFixed;
    }

    // What a page or a 'pick' leaves still meets the conditions before it, and there is no 'group' between.
    private bool CheckPresence(IReadOnlyList<Stage> before, PagePosition position)
    {
        var conditions = before.SelectMany(x => x.Where).ToList();

        var missing = position.Keys.FirstOrDefault(x =>
            PresentKeys
                .Judged(RowSelectionClauses.Ordered([x]), conditions)
                .Any(key => key.CanBeNull)
        );

        if (missing is null)
        {
            return true;
        }

        var key = missing.Term.Key.Unwrapped;

        // What the 'where' would not take, or would compute apart from the key, is one value by its name, which it may have.
        var correction =
            NameOf(key) is not null
            || new PredicateTranslator(scope).TakesNullTest(key)
                && !SqlInspect.MayChange(missing.Value.Sql)
                ? $"write 'where {Written(key)} is not null'"
                : "name it with 'let key = …' after the 'from', and write 'where key is not null'";

        Refuse(
            missing.Term.Key.Location,
            $"'{Written(key)}' may be missing, and a row without it would be on no page; {correction}, or order by a member that is always there"
        );

        return false;
    }

    private bool CheckPlaces(IReadOnlyList<Stage> before, PagePosition position)
    {
        var proof = new OneRowProof(
            context.Entities,
            context.Convention,
            scope.Binds,
            around.Rows.Values.Select(x => x.SqlAlias)
        );

        var repeated = proof.ToldApartByNone(
            before,
            new ReadRow(rootAlias, source),
            position.Keys.Select(x => x.Value.Sql)
        );

        if (repeated is null)
        {
            return true;
        }

        var key =
            repeated.Entity is { Model: { IsView: false } model }
            && UniqueKeys.Of(model) is [var first, ..]
                ? first
                : null;

        Refuse(
            position.Keys[position.Keys.Count - 1].Term.Key.Location,
            "two rows may be equal in every key, and the second would be lost where a page ends between them; "
                + (
                    key is null
                        ? $"'{repeated.Alias}' is no row of an entity with a key, so write 'skip' and 'take'"
                        : $"end the 'order by' with a key of '{repeated.Entity!.Model.Name}', as {string.Join(", ", key.Select(x => $"'{repeated.Alias}.{x} after …'"))}"
                )
        );

        return false;
    }

    private void Refuse(LocationInfo location, string problem) =>
        scope.Report(DiagnosticDescriptors.InvalidPosition, location, problem);

    private static string? NameOf(Expression value) =>
        value switch
        {
            ParameterExpression x => x.Name,
            NameExpression { Segments.Count: 1 } x => x.Segments[0].Text,
            _ => null,
        };

    private static string Written(Expression expression) => ExpressionText.Shown(expression);
}
