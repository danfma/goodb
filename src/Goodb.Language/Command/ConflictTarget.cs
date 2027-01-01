using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// What the target of an <c>on conflict</c> names (023, 063): the primary key or a <c>unique</c> constraint over its
/// members, or else one unique index over them: a partial one, whose condition the database wants in the statement, or one
/// whose nulls are the same (101).
/// </summary>
internal abstract record ConflictTarget
{
    /// <summary>The columns of the key where a missing value meets a missing one (101).</summary>
    public virtual IReadOnlyList<IndexColumn> SameNulls => [];

    /// <summary>
    /// The partial unique indexes over the key that take two nulls as the target does, whether or not it is one of them.
    /// </summary>
    public IReadOnlyList<IndexModel> PartialIndexesOverKey { get; private init; } = [];

    /// <summary>
    /// Whether a missing value of the member <paramref name="member"/> of the key meets the row that has none.
    /// </summary>
    public bool MeetsWhenMissing(
        string member,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        SameNulls.Count > 0
        && EntityColumns
            .ColumnsByMember(root.Model, x => entities.ColumnsOf(root, x, convention), convention)
            .TryGetValue(member, out var columns)
        && columns.Any(x => SameNulls.Any(y => y.Column == x));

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
            .UniqueIndexesOverMembers.Where(_ => named is not null)
            .Where(x => IsNamed([.. x.Members.Select(y => y.Name)]))
            .ToList();

        var whole = indexes.FirstOrDefault(x => !IsPartial(x));

        // One whose nulls are apart is found first: it is what the members named before 'distinct_nulls: false' did (101).
        var partials = indexes.Where(IsPartial).OrderBy(x => x.AreNullsSame).ToList();

        var key = string.Join(", ", conflict.Key);

        if (conflict.Condition is null && isKey)
        {
            return Beside(new Constraint());
        }

        if (partials.Count == 0 && (whole is null || conflict.Condition is not null))
        {
            return conflict.Condition is not null && (isKey || whole is not null)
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
                    + "row, so no 'matched by' there names a unique index over it; leave it out of the index, "
                    + "as the key alone is unique"
            );
        }

        if (conflict.Condition is null && whole is not null && partials.All(x => x.AreNullsSame))
        {
            return Beside(new WholeIndex(SameNullsOf(whole)));
        }

        var candidates = conflict.Condition is null
            ? partials.Where(x => x.AreNullsSame == partials[0].AreNullsSame)
            : partials;

        var partial = new PartialIndexes(
            entity,
            EntityColumns.ConstraintMembers(entity, x => entities.ColumnsOf(root, x, convention)),
            convention,
            entities.Database,
            SameNullsOf
        );

        // An index whose condition is refused where it is declared names nothing, and nothing more is said of it.
        if (partial.WithDistinctConditions(candidates) is not { } distinct)
        {
            return new Refused([]);
        }

        return Beside(
            conflict.Condition is null
                ? TheOnlyOne(mutation, conflict, key, entity.Name, distinct)
                : partial.PickedByWhere(mutation, conflict, key, distinct)
        );

        ConflictTarget Beside(ConflictTarget target) =>
            target with
            {
                PartialIndexesOverKey =
                [
                    .. partials.Where(x => x.AreNullsSame == target.SameNulls.Count > 0),
                ],
            };

        IReadOnlyList<IndexColumn> SameNullsOf(IndexModel index) =>
            IndexDefinitions.SameNullColumns(
                entity,
                index,
                x => entities.ColumnsOf(root, x, convention),
                convention
            );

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
        IReadOnlyList<PartialIndex> indexes
    )
    {
        if (indexes.Count == 1)
        {
            return indexes[0];
        }

        var inGoodbQl = indexes.Count(x => x.Condition is ExpressionCondition);

        return Refusal(
            conflict,
            DiagnosticDescriptors.AmbiguousConflictIndex,
            mutation,
            key,
            entity,
            HowToPick(inGoodbQl, isAnyInSql: inGoodbQl < indexes.Count)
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

    private static bool IsPartial(IndexModel index) =>
        index.Where is not null || index.Sql is not null;

    // The keys of the entity, and then the members of its unique indexes.
    private static string Existing(EntityModel entity)
    {
        var existing = UniqueKeys
            .Of(entity)
            .Select(x => "(" + string.Join(", ", x) + ")")
            .Concat(
                entity.UniqueIndexesOverMembers.Select(x =>
                    "("
                    + string.Join(", ", x.Members.Select(y => y.Name))
                    + (IsPartial(x) ? ") where …" : ")")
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
    /// <param name="SameNulls">Its columns whose nulls are one value.</param>
    public sealed record PartialIndex(
        CheckCondition Condition,
        IReadOnlyList<IndexColumn> SameNulls
    ) : ConflictTarget
    {
        public override IReadOnlyList<IndexColumn> SameNulls { get; } = SameNulls;
    }

    /// <summary>A unique index of every row, which is one only for its nulls (101).</summary>
    /// <param name="SameNulls">Its columns whose nulls are one value.</param>
    public sealed record WholeIndex(IReadOnlyList<IndexColumn> SameNulls) : ConflictTarget
    {
        public override IReadOnlyList<IndexColumn> SameNulls { get; } = SameNulls;
    }

    /// <summary>A target that names nothing.</summary>
    /// <param name="Problems">What says why; none when that is said where the index is declared.</param>
    public sealed record Refused(IReadOnlyList<DiagnosticInfo> Problems) : ConflictTarget;

    /// <summary>The partial unique indexes of an entity, as a target finds the condition of one.</summary>
    private sealed class PartialIndexes(
        EntityModel entity,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention,
        TargetDatabase database,
        Func<IndexModel, IReadOnlyList<IndexColumn>> sameNullsOf
    )
    {
        // Declarations that say the same are one index, so what counts is each condition once. Null when one of them is
        // of no valid condition.
        public IReadOnlyList<PartialIndex>? WithDistinctConditions(IEnumerable<IndexModel> indexes)
        {
            var found = indexes.Select(x => (Index: x, Condition: ConditionOf(x, []))).ToList();

            return found.Any(x => x.Condition is null)
                ? null
                :
                [
                    .. found
                        .Select(x => new PartialIndex(x.Condition!, sameNullsOf(x.Index)))
                        .GroupBy(x => IndexConditions.Written(x.Condition))
                        .Select(x => x.First()),
                ];
        }

        // 'where' is GoodbQL, which names no condition that is written in SQL.
        public ConflictTarget PickedByWhere(
            string mutation,
            ConflictClause conflict,
            string key,
            IReadOnlyList<PartialIndex> indexes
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

            var wanted = IndexConditions.Written(wantedCondition);
            var said = indexes.Where(x => x.Condition is ExpressionCondition).ToList();

            return
                said.FirstOrDefault(x => IndexConditions.Written(x.Condition) == wanted)
                    is { } match
                ? match
                : Refusal(
                    conflict,
                    DiagnosticDescriptors.ConflictConditionOfNoIndex,
                    mutation,
                    entity.Name,
                    key,
                    said.Count < indexes.Count
                        ? "; a condition in SQL is not picked by 'where'"
                        : ""
                );
        }

        private CheckCondition? ConditionOf(
            IndexModel index,
            List<DiagnosticInfo> diagnostics,
            string? alias = null
        ) => IndexConditions.Of(index, entity, members, convention, database, diagnostics, alias);
    }
}
