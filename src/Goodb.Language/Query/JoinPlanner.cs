using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Adds the rows of each <c>join</c> to the stage being read: of an entity, or along a path (120).</summary>
internal sealed class JoinPlanner(UnitScope scope, PlanningContext context, QueryStages stages)
{
    public void Read(JoinClause clause)
    {
        if (clause.Entity is { } named)
        {
            if (context.Entity(named.Text, named.Location) is { } entity)
            {
                Join(clause, entity, relation: null);
            }
        }
        else if (RelationOf(clause.Source) is { } relation)
        {
            Join(clause, relation.Target, relation);
        }
    }

    private void Join(JoinClause clause, CatalogEntity entity, JoinedRelation? relation)
    {
        var alias = context.Alias(clause.Alias, scope.Aliases);
        var row = new RowSymbol(clause.Alias, alias, entity) { Declaration = clause.Location };
        scope.Declare(row);

        // A query in the condition is computed for each pair of rows.
        stages.Current.JoinedKeys.AddRange(RowKey.Of(entity, alias, context));
        var isRead = PlanCondition(clause, alias, relation, out var on);

        // Later clauses and the result may find no row.
        var joined = row with
        {
            IsOptional = clause.IsLeft,
        };

        scope.Declare(joined);

        if (!isRead || on is null)
        {
            return;
        }

        var table = EntityTables.Of(entity.Model, entity.DefaultSchema, context.Convention);

        stages.Current.JoinedRows.Add(
            new ReadRow(alias, entity) { On = on, IsLeft = clause.IsLeft }
        );

        stages.Current.Steps.Add(
            new SqlJoin(
                new TableSource(table, alias),
                clause.IsLeft ? JoinKind.Left : JoinKind.Inner,
                on
            )
        );

        if (relation?.Reference is { } reference && IsReadByPath(clause, relation))
        {
            scope.Follow(relation.OwnerAlias, reference, joined);
            stages.Current.Followed.Add(alias);
        }
    }

    // A row that an inner join leaves out is not in the result, so what is left has the row that the path leads to. After a
    // left join the two are the same only where the path is followed by a left join too, on the relation alone.
    private static bool IsReadByPath(JoinClause clause, JoinedRelation relation) =>
        !clause.IsLeft || (clause.On is null && relation.MayBeAbsent);

    // Adds the joins that the 'on' needs and reports what is wrong with it; false where it cannot be read.
    private bool PlanCondition(
        JoinClause clause,
        string alias,
        JoinedRelation? relation,
        out SqlExpr? on
    )
    {
        on = relation?.On(alias);

        if (clause.On is not { } written)
        {
            return true;
        }

        var joins = new List<SqlJoin>();
        scope.Joins = joins;
        var errorsBefore = context.Errors;
        var condition = new PredicateTranslator(scope).Condition(written.Condition);

        if (condition is null || context.Errors > errorsBefore)
        {
            return false;
        }

        if (relation is null)
        {
            CheckCondition(clause.Alias, written);
        }

        // The reference of the joined row would have to be joined before the row is.
        if (joins.Any(x => SqlRewriter.Reads(x.On).Contains(alias)))
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedForm,
                written.Condition.Location,
                $"'on' does not follow a reference of '{clause.Alias}'; compare a member of it"
            );

            return false;
        }

        if (relation is null && !clause.IsOfAMigration)
        {
            RefuseRelation(clause, written, alias, condition);
        }

        stages.Current.Steps.AddRange(joins);

        on = on is null ? condition : new LogicalExpr(LogicalOperator.And, on, condition);

        return true;
    }

    private void RefuseRelation(
        JoinClause clause,
        JoinCondition written,
        string alias,
        SqlExpr condition
    )
    {
        var repeated = new RepeatedRelation(scope, context.Entities, context.Convention);

        if (repeated.Find(clause.Alias, alias, written, condition) is not { } found)
        {
            return;
        }

        var join = clause.IsLeft ? "left join" : "join";
        var rest = found.Rest.Count == 0 ? string.Empty : $" on {string.Join(" && ", found.Rest)}";

        context.Report(
            DiagnosticDescriptors.RepeatedRelation,
            written.Location,
            found.Path,
            $"{join} {clause.Alias} in {found.Path}{rest}"
        );
    }

    private void CheckCondition(string alias, JoinCondition on)
    {
        var readsJoined = on
            .Condition.DescendantsAndSelf()
            .OfType<NameExpression>()
            .Any(x => x.ReadsMemberOf(alias));

        if (!readsJoined)
        {
            scope.Report(
                DiagnosticDescriptors.ConditionWithoutMember,
                on.Condition.Location,
                context.Query.Name,
                alias,
                on.Text,
                $"{alias}.id == …"
            );
        }
    }

    // What the path leads to, after joining what is on the way; null after reporting why it cannot be followed.
    private JoinedRelation? RelationOf(EquatableArray<NameSegment> path)
    {
        var first = path[0];

        if (scope.Row(first.Text) is not { } row)
        {
            scope.ReportUndeclared(first);

            return null;
        }

        scope.Say(first, row);

        var owner = row.Entity;
        var hops = new List<NavigationHop>();

        for (var i = 1; i < path.Count; i++)
        {
            var segment = path[i];
            var isLast = i == path.Count - 1;

            if (ReferenceAt(segment, owner, isLast) is not var (reference, target))
            {
                return null;
            }

            if (reference.Kind != ReferenceKind.Ref)
            {
                return CollectionRelation(row, hops, segment, owner, reference, target);
            }

            if (!reference.HasExplicitKey && !EntityColumns.HasIdentity(target.Model))
            {
                context.Report(
                    DiagnosticDescriptors.JoinWithoutSingleKey,
                    segment.Location,
                    segment.Text,
                    target.Model.Name
                );

                return null;
            }

            var columns = context.Entities.ColumnsOf(owner, reference, context.Convention);

            if (isLast)
            {
                return ReferenceRelation(row, hops, segment, reference, target, columns);
            }

            hops.Add(new NavigationHop(reference, target.Model, target.DefaultSchema, columns));
            owner = target;
        }

        return null;
    }

    private JoinedRelation? CollectionRelation(
        RowSymbol row,
        List<NavigationHop> hops,
        NameSegment segment,
        CatalogEntity owner,
        ReferenceModel collection,
        CatalogEntity target
    ) =>
        JoinedOwner(row, hops, segment) is var (holder, _)
        && scope.Collections?.Elements(collection, segment, owner, holder, target) is { } elements
            ? new JoinedRelation(target, holder, elements.Correlation)
            : null;

    private JoinedRelation? ReferenceRelation(
        RowSymbol row,
        List<NavigationHop> hops,
        NameSegment segment,
        ReferenceModel reference,
        CatalogEntity target,
        IReadOnlyList<ReferenceColumn> columns
    ) =>
        JoinedOwner(row, hops, segment) is var (holder, mayBeAbsent)
            ? new JoinedRelation(
                target,
                holder,
                alias => ReferenceJoin.Condition(columns, holder, alias)
            )
            {
                Reference = reference.Name,
                MayBeAbsent = mayBeAbsent || !reference.IsRequired,
            }
            : null;

    private (string Alias, bool MayBeAbsent)? JoinedOwner(
        RowSymbol row,
        List<NavigationHop> hops,
        NameSegment segment
    )
    {
        var joins = new List<SqlJoin>();
        scope.Joins = joins;
        var built = JoinPath.Build(hops, row, scope, context.Convention);

        foreach (var join in built.Joins)
        {
            if (!scope.TryAddJoin(join, scope.JoinTargetDepth(join), segment.Location))
            {
                return null;
            }
        }

        stages.Current.Steps.AddRange(joins);

        return (built.Alias, built.MayBeAbsent);
    }

    private (ReferenceModel Reference, CatalogEntity Target)? ReferenceAt(
        NameSegment segment,
        CatalogEntity owner,
        bool isLast
    )
    {
        var reference = owner.Model.References.FirstOrDefault(x => x.Name == segment.Text);

        if (reference is null)
        {
            if (IsValue(segment.Text, owner))
            {
                Refuse(segment, $"'{segment.Text}' is a value, and 'join' takes rows");

                return null;
            }

            context.Report(
                DiagnosticDescriptors.UnknownQueryColumn,
                segment.Location,
                segment.Text,
                owner.Model.Name
            );

            return null;
        }

        var refusal =
            reference.Storage is not null || reference.CollectionTable is not null
                ? $"'{segment.Text}' is a collection of values or with a table of its own, and 'join' takes one of entities; read it with a query in parentheses"
            : !isLast && reference.Kind != ReferenceKind.Ref
                ? $"'{segment.Text}' is a collection, and only the last part of a path is one; join it first"
            : null;

        if (refusal is not null)
        {
            Refuse(segment, refusal);

            return null;
        }

        // A target that no file declares is reported with the schema.
        if (context.Entities.Target(owner, reference) is not { } target)
        {
            context.IsUnreadable = true;

            return null;
        }

        context.Names?.Add(
            segment.Location,
            segment.Text,
            reference.DeclaredAt is null ? NameKind.BuiltinMember : NameKind.Member,
            reference.DeclaredAt
        );

        return (reference, target);
    }

    private void Refuse(NameSegment segment, string why) =>
        scope.Report(DiagnosticDescriptors.UnsupportedForm, segment.Location, why);

    private bool IsValue(string name, CatalogEntity owner) =>
        owner.Model.Properties.Any(x => x.Name == name)
        || owner.Model.PlaceOf(name) is not null
        || context.Entities.Functions.Written.RowMembers.Find(owner, name) is not null;
}

/// <summary>What the path of a <c>join</c> leads to (120).</summary>
/// <param name="Target">What the rows that are joined are of.</param>
/// <param name="OwnerAlias">The alias of the row that the last part of the path is a member of.</param>
/// <param name="On">What ties the row under an alias to that one.</param>
internal sealed record JoinedRelation(
    CatalogEntity Target,
    string OwnerAlias,
    System.Func<string, SqlExpr> On
)
{
    /// <summary>The reference that is followed, or null for a collection, whose elements no path reads.</summary>
    public string? Reference { get; init; }

    /// <summary>Whether what reads the path expects that there may be no row.</summary>
    public bool MayBeAbsent { get; init; }
}
