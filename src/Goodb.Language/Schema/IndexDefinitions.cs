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
        NamingConvention convention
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
                convention
            );

    public static IReadOnlyList<IndexDef> Of(
        EntityModel entity,
        string table,
        IReadOnlyList<PropertyModel> members,
        Dictionary<string, IReadOnlyList<ReferenceColumn>> references,
        NamingConvention convention
    )
    {
        if (entity.Indexes.Count == 0)
        {
            return [];
        }

        var columns = EntityColumns.ColumnsByMember(entity, x => references[x.Name], convention);

        var definitions = entity
            .Indexes.Select(x => DefinitionOf(entity, table, x, members, columns, convention))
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

        var keyColumns = index.Members.Select(x => ColumnsNowOrHeld(x, columns)).ToList();

        return keyColumns.All(x => x.Count > 0)
            ? DerivedName(table, index, keyColumns.SelectMany(x => x).Distinct())
            : null;
    }

    /// <summary>
    /// What an index says, apart from its name and, of each dialect, with its condition as that database has it.
    /// </summary>
    public static string Described(IndexDef index) =>
        $"{index.IsPostgreSqlOnly}|{Said(index, x => x, ConditionInEachDatabase(index))}";

    /// <summary>
    /// What makes two indexes one, apart from their names and the databases that have them. Who compares names the
    /// columns and writes the condition as the two sides have them in common.
    /// </summary>
    /// <param name="index">The index.</param>
    /// <param name="column">The name under which a column is compared.</param>
    /// <param name="condition">The condition as it is compared, empty for an index of every row.</param>
    public static string Said(IndexDef index, Func<string, string> column, string condition)
    {
        // The columns of one member are one name to who names them by their members.
        var key = index
            .Columns.Select(x => column(x.Column) + (x.Descending ? " desc" : ""))
            .Distinct();

        var included = index.Include.Select(column).Distinct();

        return $"{index.IsUnique}|{index.Method?.Value}|{string.Join(",", key)}|{string.Join(",", included)}|{condition}";
    }

    public static bool IsSame(IndexDef first, IndexDef second) =>
        SqliteNameComparer.Instance.Equals(first.Name, second.Name)
        && Described(first) == Described(second);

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

    private static IndexDef DefinitionOf(
        EntityModel entity,
        string table,
        IndexModel index,
        IReadOnlyList<PropertyModel> members,
        Dictionary<string, IReadOnlyList<string>> columns,
        NamingConvention convention
    )
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // A column shared across members is taken once, at its first place (040, 063).
        var key = index
            .Members.SelectMany(x =>
                KeyColumnsOf(entity, x, columns).Select(c => new IndexColumn(c, x.Descending))
            )
            .Where(x => seen.Add(x.Column))
            .ToArray();

        var condition = ConditionOf(entity, index, members, convention);

        var name = index.SqlName ?? DerivedName(table, index, key.Select(x => x.Column));

        return new IndexDef(name, new EquatableArray<IndexColumn>(key), index.IsUnique, condition)
        {
            IsNameWritten = index.SqlName is not null,
            IsPostgreSqlOnly = index.IsPostgreSqlOnly,
            Method = index.Method is { } method ? IndexAccessMethod.From(method) : null,
            Include = new EquatableArray<string>([
                .. index
                    .Include.SelectMany(x => ColumnsOf(entity, x.Name, columns))
                    .Where(seen.Add),
            ]),
        };
    }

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
        ConstraintNames.Of($"{table}_{string.Join("_", columns)}", index.IsUnique ? "key" : "idx");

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
