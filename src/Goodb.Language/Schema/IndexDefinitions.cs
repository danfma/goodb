using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The indexes of a table, out of those its entity declares.</summary>
internal static class IndexDefinitions
{
    /// <summary>Those of an entity whose references reach <paramref name="targets"/>.</summary>
    public static IReadOnlyList<IndexDef> Of(
        EntityModel entity,
        string table,
        ReferenceTargets targets,
        NamingConvention convention,
        DeclaredFunctions functions
    ) =>
        entity.Indexes.Count == 0
            ? []
            : Of(
                entity,
                table,
                EntityColumns.ConstraintMembers(entity, targets, convention),
                EntityColumns
                    .ToOne(entity)
                    .ToDictionary(x => x.Name, x => targets.ColumnsOf(entity, x, convention)),
                convention,
                functions
            );

    public static IReadOnlyList<IndexDef> Of(
        EntityModel entity,
        string table,
        IReadOnlyList<PropertyModel> members,
        Dictionary<string, IReadOnlyList<ReferenceColumn>> references,
        NamingConvention convention,
        DeclaredFunctions functions
    )
    {
        if (entity.Indexes.Count == 0)
        {
            return [];
        }

        var columns = EntityColumns.ColumnsByMember(entity, x => references[x.Name], convention);

        var definitions = entity
            .Indexes.Select(x =>
                DefinitionOf(entity, table, x, members, columns, references, convention, functions)
            )
            // One whose call or period is refused is none: the build says why, and goes on.
            .OfType<IndexDef>()
            .ToList();

        return WithoutRepeats(definitions, x => x.IsNameWritten, IsSame);
    }

    /// <summary>
    /// The indexes of some declarations: one without a written name that says what another one says is that index. Those
    /// whose names are written are all kept: two that would have one name are told of by RelationNames.
    /// </summary>
    public static IReadOnlyList<T> WithoutRepeats<T>(
        IReadOnlyList<T> declared,
        Func<T, bool> isNameWritten,
        Func<T, T, bool> isSame
    ) =>
        [
            .. declared.Where(
                (x, i) =>
                    isNameWritten(x)
                    || !declared.Where((y, j) => isNameWritten(y) || j < i).Any(y => isSame(y, x))
            ),
        ];

    /// <summary>
    /// The name of one declaration in the database, or null when it has none because a member of it has no column. A part
    /// that left the key of its target has those that a replay held (096). It asks nothing of the rest of the
    /// declaration, which may be one that no database takes.
    /// </summary>
    public static string? NameOf(
        EntityModel entity,
        IndexModel index,
        string table,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        if (index.SqlName is { } written)
        {
            return written;
        }

        var columns = EntityColumns.ColumnsByMember(
            entity,
            x => targets.ColumnsOf(entity, x, convention),
            convention
        );

        var keyColumns = index
            .Members.Select(x => NamesOf(x, y => ColumnsNowOrHeld(y, columns)))
            .ToList();

        return keyColumns.All(x => x.Count > 0)
            ? DerivedName(table, index, keyColumns.SelectMany(x => x).Distinct())
            : null;
    }

    /// <summary>
    /// What an index says, apart from its name and, of each dialect, with its condition as that database has it.
    /// </summary>
    public static string Described(IndexDef index) =>
        $"{index.IsPostgreSqlOnly}|{Said(index, x => x, x => InEachDatabase(index, x), ConditionInEachDatabase(index))}";

    /// <summary>
    /// What makes two indexes one, apart from their names and the databases that have them. Who compares names the
    /// columns and writes the condition as the two sides have them in common.
    /// </summary>
    /// <param name="index">The index.</param>
    /// <param name="column">The name under which a column is compared.</param>
    /// <param name="call">How a call of the key is compared (101).</param>
    /// <param name="condition">The condition as it is compared, empty for an index of every row.</param>
    public static string Said(
        IndexDef index,
        Func<string, string> column,
        Func<IndexColumn, string> call,
        string condition
    )
    {
        // The columns of one member are one name to who names them by their members.
        var key = index
            .Columns.Select(x =>
                (x.Column is { } plain ? column(plain) : call(x)) + (x.Descending ? " desc" : "")
            )
            .Distinct();

        var included = index.Include.Select(column).Distinct();

        return $"{index.IsUnique}|{index.AreNullsSame}|{index.Method?.Value}{PeriodSaid(index.Period)}|{string.Join(",", key)}|{string.Join(",", included)}|{condition}";
    }

    public static bool IsSame(IndexDef first, IndexDef second) =>
        SqliteNameComparer.Instance.Equals(first.Name, second.Name)
        && Described(first) == Described(second);

    private static string PeriodSaid(PeriodDef? period) =>
        period is null ? string.Empty
        : period.IncludesEnd ? $"{period.Range.Name}[]"
        : period.Range.Name;

    private static string InEachDatabase(IndexDef index, IndexColumn key)
    {
        var ofPostgreSql = PostgreSqlRenderer.Instance.IndexKey(key);

        return index.IsPostgreSqlOnly
            ? ofPostgreSql
            : $"{ofPostgreSql}\n{SqliteRenderer.Instance.IndexKey(key)}";
    }

    private static string ConditionInEachDatabase(IndexDef index)
    {
        if (index.Condition is not { } condition)
        {
            return string.Empty;
        }

        var ofPostgreSql = PostgreSqlRenderer.Instance.IndexCondition(condition);

        return index.IsPostgreSqlOnly
            ? ofPostgreSql
            : $"{ofPostgreSql}\n{SqliteRenderer.Instance.IndexCondition(condition)}";
    }

    private static IndexDef? DefinitionOf(
        EntityModel entity,
        string table,
        IndexModel index,
        IReadOnlyList<PropertyModel> members,
        Dictionary<string, IReadOnlyList<string>> columns,
        Dictionary<string, IReadOnlyList<ReferenceColumn>> references,
        NamingConvention convention,
        DeclaredFunctions functions
    )
    {
        var period = index.IsNoOverlap ? PeriodTypes.PeriodOf(index, members, columns) : null;

        // A replay may pass by a type that is none of a period while the rule is still there.
        if (index.IsNoOverlap && period is null)
        {
            return null;
        }

        // What is computed has no column to keep, which is said where it is written (106).
        if (index.Include.Any(x => x.Computed is not null))
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var key = new List<IndexColumn>();
        var nullable = NullableIn(entity, index, references, convention);
        var decimals = DecimalsIn(entity, references, convention);

        foreach (var member in index.Members)
        {
            if (member.Call is { } call)
            {
                if (
                    IndexCall.Of(entity, call, functions, convention).Expression
                    is not { } expression
                )
                {
                    return null;
                }

                // What a function gives may be null whatever it reads.
                key.Add(
                    IndexColumn.Over(expression, member.Descending) with
                    {
                        HasSameNulls = index.AreNullsSame,
                    }
                );

                continue;
            }

            if (member.Computed is { } computed)
            {
                if (
                    computed.Expression is not { } computation
                    || IndexedExpression.Of(entity, computation, members, functions, convention)
                        is not { Expression: { } over, Type: { } type }
                )
                {
                    return null;
                }

                // A body that is one member is the column of it, as both databases take it.
                if (over.Sql is ColumnExpr { Column: var column })
                {
                    if (seen.Add(column))
                    {
                        key.Add(KeyColumn(column, member.Descending, nullable, decimals));
                    }

                    continue;
                }

                key.Add(
                    IndexColumn.Over(over, member.Descending) with
                    {
                        HasSameNulls = index.AreNullsSame,
                        IsDecimal = type == GoodbType.Decimal,
                    }
                );

                continue;
            }

            // A column shared across members is taken once, at its first place (040, 063).
            key.AddRange(
                KeyColumnsOf(entity, member, columns)
                    .Where(seen.Add)
                    .Select(x => KeyColumn(x, member.Descending, nullable, decimals))
            );
        }

        var condition = ConditionOf(entity, index, members, convention);

        var name =
            index.SqlName
            ?? DerivedName(
                table,
                index,
                index
                    .Members.SelectMany(x => NamesOf(x, y => KeyColumnsOf(entity, y, columns)))
                    .Distinct()
            );

        return new IndexDef(
            name,
            new EquatableArray<IndexColumn>([.. key]),
            index.IsUnique,
            condition
        )
        {
            IsNameWritten = index is { SqlName: not null, IsNameDerived: false },
            IsNameWhole = index.SqlName is not null,
            AreNullsSame = index.AreNullsSame,
            IsPostgreSqlOnly = index.IsPostgreSqlOnly,
            Period = period,
            Method = index.Method is { } method ? IndexAccessMethod.From(method) : null,
            Include = new EquatableArray<string>([
                .. index
                    .Include.SelectMany(x => ColumnsOf(entity, x.Name, columns))
                    .Where(seen.Add),
            ]),
        };
    }

    /// <summary>The columns of an index over members whose nulls it takes for one value (101).</summary>
    public static IReadOnlyList<IndexColumn> SameNullColumns(
        EntityModel entity,
        IndexModel index,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>> columnsOf,
        NamingConvention convention
    )
    {
        if (!index.AreNullsSame)
        {
            return [];
        }

        var references = EntityColumns.ToOne(entity).ToDictionary(x => x.Name, columnsOf);
        var columns = EntityColumns.ColumnsByMember(entity, columnsOf, convention);
        var nullable = NullableIn(entity, index, references, convention);
        var decimals = DecimalsIn(entity, references, convention);

        return
        [
            .. index
                .Members.SelectMany(x => KeyColumnsOf(entity, x, columns))
                .Distinct()
                .Where(nullable.Contains)
                .Select(x => KeyColumn(x, isDescending: false, nullable, decimals)),
        ];
    }

    private static IndexColumn KeyColumn(
        string column,
        bool isDescending,
        HashSet<string> nullable,
        HashSet<string> decimals
    ) =>
        new(column, isDescending)
        {
            HasSameNulls = nullable.Contains(column),
            IsDecimal = decimals.Contains(column),
        };

    // The columns whose nulls the index takes for one value: none, unless it says so (101).
    private static HashSet<string> NullableIn(
        EntityModel entity,
        IndexModel index,
        Dictionary<string, IReadOnlyList<ReferenceColumn>> references,
        NamingConvention convention
    ) =>
        index.AreNullsSame
            ? EntityColumns.NullableColumns(entity, x => references[x.Name], convention)
            : [];

    private static HashSet<string> DecimalsIn(
        EntityModel entity,
        Dictionary<string, IReadOnlyList<ReferenceColumn>> references,
        NamingConvention convention
    ) =>
        new(
            entity
                .Properties.Select(x =>
                    (Column: EntityColumns.ValueColumn(x, convention), x.DslType)
                )
                .Concat(references.Values.SelectMany(x => x).Select(x => (x.Column, x.DslType)))
                .Where(x => GoodbType.From(x.DslType) == GoodbType.Decimal)
                .Select(x => x.Column),
            StringComparer.Ordinal
        );

    private static CheckCondition? ConditionOf(
        EntityModel entity,
        IndexModel index,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention
    )
    {
        if (index.Sql is { } sql)
        {
            return new SqlCondition(sql);
        }

        if (index.Where is null)
        {
            return null;
        }

        return new ExpressionCondition(
            // As that of a check: validation has judged it for the databases of the project (077).
            CheckDefinition.ConditionOfIndex(
                index,
                entity.Name,
                members,
                convention,
                TargetDatabase.PostgreSql,
                []
            )
                ?? throw new InvalidOperationException(
                    $"An index of entity '{entity.Name}' reached the emitters without a valid condition."
                )
        );
    }

    /// <summary>The name that a declaration over these columns has when none is written.</summary>
    public static string DerivedName(string table, IndexModel index, IEnumerable<string> columns) =>
        index.IsPrimary
            ? ConstraintNames.OfEntity(ConstraintKind.Primary, table, [.. columns])
            : ConstraintNames.Of(
                $"{table}_{string.Join("_", columns)}",
                index.IsUnique ? "key"
                    : index.IsNoOverlap ? "excl"
                    : "idx"
            );

    // What a member gives the derived name: its columns, and for a call the function and the columns that it reads. Empty
    // when one of them has no column.
    private static IReadOnlyList<string> NamesOf(
        IndexMember member,
        Func<IndexMember, IReadOnlyList<string>> columnsOf
    )
    {
        if (member.Computed is not null)
        {
            return [member.Name];
        }

        if (member.Call is not { } call)
        {
            return columnsOf(member);
        }

        var read = member
            .ReadNames.Distinct()
            .Select(x => columnsOf(new IndexMember(x, Descending: false, member.Location)))
            .ToList();

        return read.All(x => x.Count > 0)
            ? [string.Join("_", read.SelectMany(x => x).Prepend(call.Name))]
            : [];
    }

    // Those that it has now, and those that were held only once the name is of nothing: a kept table still has them.
    private static IReadOnlyList<string> KeyColumnsOf(
        EntityModel entity,
        IndexMember member,
        Dictionary<string, IReadOnlyList<string>> columns
    ) =>
        ColumnsNowOrHeld(member, columns) is { Count: > 0 } known
            ? known
            : ColumnsOf(entity, member.Name, columns);

    private static IReadOnlyList<string> ColumnsNowOrHeld(
        IndexMember member,
        Dictionary<string, IReadOnlyList<string>> columns
    ) => columns.TryGetValue(member.Name, out var now) ? now : member.HeldColumns;

    private static IReadOnlyList<string> ColumnsOf(
        EntityModel entity,
        string member,
        Dictionary<string, IReadOnlyList<string>> columns
    ) =>
        columns.TryGetValue(member, out var found)
            ? found
            : throw new InvalidOperationException(
                $"An index of '{entity.Name}' names '{member}', which is no member with a column."
            );
}
