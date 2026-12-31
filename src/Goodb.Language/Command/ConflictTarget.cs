using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// What the target of an <c>on conflict</c> names (023, 063): the primary key or a <c>unique</c> constraint over its
/// members, or else one partial unique index over them, whose condition the database wants in the statement.
/// </summary>
internal abstract record ConflictTarget
{
    /// <summary>What a target of <paramref name="conflict"/> names in the mutation <paramref name="mutation"/>.</summary>
    public static ConflictTarget Of(
        string mutation,
        ConflictClause conflict,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        var entity = root.Model;

        var columnsByMember = EntityColumns.ColumnsByMember(
            entity,
            x => entities.ColumnsOf(root, x, convention),
            convention
        );

        // A target that names a member twice, or one without a column, names nothing.
        var named =
            conflict.Key.Distinct().Count() == conflict.Key.Count ? ColumnsOf(conflict.Key) : null;

        var isKey = named is not null && UniqueKeys.Of(entity).Any(IsNamed);

        var indexes = entity
            .Indexes.Where(x => x.IsUnique && named is not null)
            .Where(x => IsNamed([.. x.Members.Select(y => y.Name)]))
            .ToList();

        var key = string.Join(", ", conflict.Key);

        if (conflict.Condition is null && isKey)
        {
            return new Constraint();
        }

        if (indexes.Count == 0)
        {
            return conflict.Condition is not null && isKey
                ? Refusal(
                    conflict,
                    DiagnosticDescriptors.ConditionOnAKey,
                    mutation,
                    key,
                    entity.Name
                )
                : Refusal(
                    conflict,
                    DiagnosticDescriptors.ConflictTargetIsNotAKey,
                    mutation,
                    key,
                    entity.Name,
                    Existing(entity)
                );
        }

        if (
            !entities.Database.IsPostgreSqlAlone()
            && RowIdKey.Of(entity) is { } rowId
            && EntityColumns.ValueColumn(rowId, convention) is var rowIdColumn
            && named!.Contains(rowIdColumn)
        )
        {
            return Refusal(
                conflict,
                DiagnosticDescriptors.UnsupportedUpsert,
                $"Mutation '{mutation}': SQLite reads '{rowIdColumn}', the key of '{entity.Name}', as the number of the "
                    + "row, so no 'matched by' there names a partial unique index over it; leave it out of the index, "
                    + "as the key alone is unique"
            );
        }

        var partial = new PartialIndexes(
            entity,
            EntityColumns.ConstraintMembers(entity, x => entities.ColumnsOf(root, x, convention)),
            convention,
            entities.Database
        );

        // An index whose condition is refused where it is declared names nothing, and nothing more is said of it.
        if (partial.DistinctConditions(indexes) is not { } conditions)
        {
            return new Refused([]);
        }

        return conflict.Condition is null
            ? TheOnlyOne(mutation, conflict, key, entity.Name, conditions)
            : partial.PickedByWhere(mutation, conflict, key, conditions);

        // By columns: a column that references share is one, however many of the names bring it (040).
        bool IsNamed(IReadOnlyList<string> members) =>
            ColumnsOf(members) is { } columns && named!.SetEquals(columns);

        HashSet<string>? ColumnsOf(IEnumerable<string> members) =>
            UniqueKeys.Columns(
                members,
                x => columnsByMember.TryGetValue(x, out var columns) ? columns : null
            );
    }

    private static ConflictTarget TheOnlyOne(
        string mutation,
        ConflictClause conflict,
        string key,
        string entity,
        IReadOnlyList<CheckCondition> conditions
    )
    {
        if (conditions.Count == 1)
        {
            return new PartialIndex(conditions[0]);
        }

        var inGoodbQl = conditions.OfType<ExpressionCondition>().Count();

        return Refusal(
            conflict,
            DiagnosticDescriptors.AmbiguousConflictIndex,
            mutation,
            key,
            entity,
            HowToPick(inGoodbQl, isAnyInSql: inGoodbQl < conditions.Count)
        );
    }

    private static Refused Refusal(
        ConflictClause conflict,
        DiagnosticDescriptor descriptor,
        params string[] args
    ) => new([new(descriptor, conflict.Location, new EquatableArray<string>(args))]);

    private static string HowToPick(int inGoodbQl, bool isAnyInSql) =>
        (inGoodbQl, isAnyInSql) switch
        {
            (0, _) =>
                "'where' picks no condition that is written in SQL, so write one of them in GoodbQL",
            (_, true) =>
                "write the 'where' of one that is in GoodbQL after it, as none picks a condition in SQL",
            _ => "write the 'where' of one of them after it",
        };

    // The keys of the entity, and then the members of its partial unique indexes.
    private static string Existing(EntityModel entity)
    {
        var existing = UniqueKeys
            .Of(entity)
            .Select(x => "(" + string.Join(", ", x) + ")")
            .Concat(
                entity
                    .Indexes.Where(x => x.IsUnique)
                    .Select(x =>
                        "(" + string.Join(", ", x.Members.Select(y => y.Name)) + ") where …"
                    )
            )
            .Distinct()
            .ToList();

        return existing.Count == 0 ? "no key" : string.Join(", ", existing);
    }

    /// <summary>The primary key or a <c>unique</c> constraint.</summary>
    public sealed record Constraint : ConflictTarget;

    /// <summary>A partial unique index.</summary>
    /// <param name="Condition">The condition of the index, which the statement repeats.</param>
    public sealed record PartialIndex(CheckCondition Condition) : ConflictTarget;

    /// <summary>A target that names nothing.</summary>
    /// <param name="Problems">What says why; none when that is said where the index is declared.</param>
    public sealed record Refused(IReadOnlyList<DiagnosticInfo> Problems) : ConflictTarget;

    /// <summary>The partial unique indexes of an entity, as a target finds the condition of one.</summary>
    private sealed class PartialIndexes(
        EntityModel entity,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        // Declarations that say the same are one index, so what counts is each condition once. Null when one of them is
        // of no valid condition.
        public IReadOnlyList<CheckCondition>? DistinctConditions(IEnumerable<IndexModel> indexes)
        {
            var conditions = indexes.Select(x => ConditionOf(x, [])).ToList();
            var valid = conditions.OfType<CheckCondition>().ToList();

            return valid.Count < conditions.Count
                ? null
                : [.. valid.GroupBy(Written).Select(x => x.First())];
        }

        // 'where' is GoodbQL, which names no condition that is written in SQL.
        public ConflictTarget PickedByWhere(
            string mutation,
            ConflictClause conflict,
            string key,
            IReadOnlyList<CheckCondition> conditions
        )
        {
            var problems = new List<DiagnosticInfo>();

            var wantedCondition = ConditionOf(
                new IndexModel(new([]), true, conflict.Condition, null, conflict.Location),
                problems,
                conflict.Alias
            );

            if (wantedCondition is null)
            {
                // What is wrong with the condition is among the problems.
                return new Refused(problems);
            }

            var wanted = Written(wantedCondition);
            var said = conditions.OfType<ExpressionCondition>().ToList();

            return said.FirstOrDefault(x => Written(x) == wanted) is { } match
                ? new PartialIndex(match)
                : Refusal(
                    conflict,
                    DiagnosticDescriptors.ConflictConditionOfNoIndex,
                    mutation,
                    entity.Name,
                    key,
                    said.Count < conditions.Count
                        ? "; a condition in SQL is not picked by 'where'"
                        : ""
                );
        }

        private CheckCondition? ConditionOf(
            IndexModel index,
            List<DiagnosticInfo> diagnostics,
            string? alias = null
        )
        {
            if (index.Sql is { } sql)
            {
                return new SqlCondition(sql);
            }

            var condition = CheckDefinition.ConditionOfIndex(
                index,
                entity.Name,
                members,
                convention,
                database,
                diagnostics,
                alias,
                entity
            );

            return condition is null ? null : new ExpressionCondition(condition);
        }

        private static string Written(CheckCondition condition) =>
            PostgreSqlRenderer.Instance.IndexCondition(condition);
    }
}
