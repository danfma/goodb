using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What is wrong with a <c>postgres::no_overlap</c> of an entity (108).</summary>
internal static class NoOverlapRules
{
    /// <summary>The extension that lets the index of a period compare a value too.</summary>
    public const string Extension = "btree_gist";

    // Column types of PostgreSQL that a String may be kept in, and that the extension has no equality of.
    private static readonly HashSet<string> WithoutEquality = new(StringComparer.Ordinal)
    {
        "citext",
        "json",
        "jsonb",
        "jsonpath",
        "xml",
        "hstore",
        "tsvector",
        "tsquery",
        "point",
        "line",
        "lseg",
        "box",
        "path",
        "polygon",
        "circle",
    };

    /// <summary>
    /// What is wrong with one rule of the entity; its condition is judged as that of any index. An abstract entity is not
    /// asked for the check, which each entity that has a table may bring.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        IndexModel index,
        IReadOnlyList<PropertyModel> members,
        Dictionary<string, IReadOnlyList<string>> columns,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>> columnsOf,
        TargetDatabase database
    )
    {
        if (!database.IsPostgreSqlAlone())
        {
            return
            [
                Refused(
                    index,
                    $"'postgres::no_overlap' of '{entity.Name}' needs a project that runs on PostgreSQL alone: SQLite cannot "
                        + "refuse periods that overlap, and what runs there would take both; write "
                        + "<GoodbDatabases>PostgreSql</GoodbDatabases>, or leave the rule out"
                ),
            ];
        }

        var problems = PeriodProblems(entity, index, members)
            .Concat(PerProblems(entity, index, members, columns, columnsOf, database))
            .ToList();

        // What is said of a period would be said of members that are of none.
        if (problems.Count > 0)
        {
            return problems;
        }

        if (members.First(x => x.Name == index.Start.Name).IsNullable && !AsksForTheStart(index))
        {
            return
            [
                Refused(
                    index,
                    $"'{index.Start.Name}' of '{entity.Name}' may be missing, and a period without a start holds since ever; "
                        + $"make it required, or write 'where: {index.Start.Name} is not null'"
                ),
            ];
        }

        return entity.IsTemplate || HasItsCheck(entity, index)
            ? []
            : [WithoutItsCheck(entity, index)];
    }

    /// <summary>
    /// The rules with a <c>per:</c> where no file declares the extension that they need. Those of one place are told once,
    /// whatever inherits them.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> WithoutExtension(
        IReadOnlyList<SchemaModel> schemas,
        TargetDatabase database
    )
    {
        var isDeclared = ProjectExtensions.Of(schemas).Any(x => x.Name.Value == Extension);

        // Another one is refused for its databases already.
        if (isDeclared || !database.IsPostgreSqlAlone())
        {
            return [];
        }

        return schemas
            .SelectMany(x => x.Entities)
            .Where(x => !x.IsExternal)
            .OrderByDescending(x => x.IsTemplate)
            .SelectMany(
                x => ThatNeedTheExtension(x),
                (entity, index) => (Entity: entity, Index: index)
            )
            .GroupBy(x => x.Index.Location)
            .Select(x => x.First())
            .Select(x =>
                Refused(
                    x.Index,
                    $"{NeedOf(x.Entity)}, which no file declares; write 'postgres::extension {Extension}'"
                )
            );
    }

    /// <summary>The same of one entity of the migrations, which make no extension either.</summary>
    public static IEnumerable<DiagnosticInfo> WithoutExtension(EntityModel entity) =>
        ThatNeedTheExtension(entity)
            .Take(1)
            .Select(x =>
                Refused(
                    x,
                    $"{NeedOf(entity)}, which no migration makes; write 'create postgres::extension {Extension}' before"
                )
            );

    private static IEnumerable<IndexModel> ThatNeedTheExtension(EntityModel entity) =>
        entity.Indexes.Where(x => x.IsNoOverlap && x.Per.Any());

    private static string NeedOf(EntityModel entity) =>
        $"'per:' of 'postgres::no_overlap' of '{entity.Name}' needs the extension {Extension}";

    private static IEnumerable<DiagnosticInfo> PeriodProblems(
        EntityModel entity,
        IndexModel index,
        IReadOnlyList<PropertyModel> members
    )
    {
        var unknown = new[] { index.Start, index.End }
            .Where(x => !IsKnown(entity, x.Name))
            .Select(x => Unknown(entity, x))
            .ToList();

        if (unknown.Count > 0)
        {
            return unknown;
        }

        if (index.Start.Name == index.End.Name)
        {
            return
            [
                Refused(
                    index,
                    $"the start and the end of 'postgres::no_overlap' of '{entity.Name}' are one member, "
                        + $"'{index.Start.Name}'; name two"
                ),
            ];
        }

        var start = ValueNamed(index.Start.Name);
        var end = ValueNamed(index.End.Name);

        var isPeriod =
            start is not null
            && end is not null
            && start.DslType == end.DslType
            && PeriodTypes.RangeOf(start.DslType) is not null;

        if (!isPeriod)
        {
            return
            [
                Refused(
                    index,
                    $"the start and the end of 'postgres::no_overlap' of '{entity.Name}' are two members of one type, "
                        + $"{PeriodTypes.Listed}: {Said(index.Start.Name, start)} and {Said(index.End.Name, end)}"
                ),
            ];
        }

        if (index.IncludesEnd && !PeriodTypes.MayIncludeEnd(start!.DslType))
        {
            return
            [
                Refused(
                    index,
                    $"'includes_end: true' of 'postgres::no_overlap' of '{entity.Name}' is for two members of Date, and "
                        + $"{Said(index.Start.Name, start)}: two bookings where one ends when the other begins would collide; "
                        + "leave it out"
                ),
            ];
        }

        return new[] { start!, end! }
            .Where(x => !PeriodTypes.HasItsOwnColumn(x))
            .Select(x =>
                Refused(
                    index,
                    $"'{x.Name}' of '{entity.Name}' is kept in {x.ColumnType!.Value.Sql}, which PostgreSQL makes no range of a "
                        + $"{x.DslType} of; leave its column type out"
                )
            );

        PropertyModel? ValueNamed(string name) =>
            members.FirstOrDefault(x => x.Name == name && !x.StandsForReference);
    }

    private static string Said(string name, PropertyModel? value) =>
        value is null
            ? $"'{name}' is a reference or a collection"
            : $"'{name}' is a {value.DslType}";

    private static IEnumerable<DiagnosticInfo> PerProblems(
        EntityModel entity,
        IndexModel index,
        IReadOnlyList<PropertyModel> members,
        Dictionary<string, IReadOnlyList<string>> columns,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>> columnsOf,
        TargetDatabase database
    )
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var member in index.Per)
        {
            var why =
                member.IsPart
                    ? $"'per:' takes whole members; write '{PartName.MemberOf(member.Name)}'"
                : !seen.Add(member.Name) ? "it is named twice"
                : null;

            if (why is not null)
            {
                yield return IndexRules.Unusable(entity, member, why);
            }
            else if (
                IndexRules.ProblemOfMember(entity, member, members, columns, database) is
                { } problem
            )
            {
                yield return problem;
            }
            else if (RoleInThePeriod(index, member, columns) is { } role)
            {
                yield return IndexRules.Unusable(
                    entity,
                    member,
                    $"it is {role} of the period, and 'per:' says what two periods have alike"
                );
            }
            else if (WithoutEqualityIn(member.Name) is { } type)
            {
                yield return IndexRules.Unusable(
                    entity,
                    member,
                    $"{type} has no equality in the index of a period"
                );
            }
        }

        // A reference has the types of the key that it refers to.
        string? WithoutEqualityIn(string name) =>
            entity.References.FirstOrDefault(x => x.Name == name) is { } reference
                ? columnsOf(reference)
                    .Select(x => WithoutEqualityOf(x.ColumnType))
                    .FirstOrDefault(x => x is not null)
                : WithoutEqualityOf(members.First(x => x.Name == name));
    }

    // By its columns too: a reference may share that of the start.
    private static string? RoleInThePeriod(
        IndexModel index,
        IndexMember member,
        Dictionary<string, IReadOnlyList<string>> columns
    )
    {
        return Holds(index.Start) ? "the start"
            : Holds(index.End) ? "the end"
            : null;

        bool Holds(IndexMember bound) =>
            columns.TryGetValue(bound.Name, out var held)
            && columns[member.Name].Intersect(held).Any();
    }

    private static string? WithoutEqualityOf(PropertyModel member)
    {
        if (member.IsValueCollection)
        {
            return "a collection";
        }

        if (GoodbType.From(member.DslType).IsJson)
        {
            return $"a {member.DslType}";
        }

        return WithoutEqualityOf(member.ColumnType);
    }

    // The type may be written with the schema of its extension.
    private static string? WithoutEqualityOf(DatabaseColumnType? type) =>
        type is { } column && WithoutEquality.Contains(column.Name.Split('.').Last())
            ? $"a column of {column.Sql}"
            : null;

    // Alone or as a side of '&&': under '||' a row without a start may be in the index.
    private static bool AsksForTheStart(IndexModel index) =>
        index.Where is { } condition
        && Joined(condition)
            .Any(x =>
                x is NullTestExpression { Negated: true } test
                && IsMember(test.Operand, index.Start.Name)
            );

    // SQL is not read, and a check of SQLite alone is none of the table.
    private static bool HasItsCheck(EntityModel entity, IndexModel index) =>
        entity
            .Properties.SelectMany(x => x.Constraints)
            .Concat(entity.Constraints)
            .Where(x => x.Check is not null && x.Database != DatabaseName.Sqlite)
            .SelectMany(x => Joined(x.Check!))
            .Any(x => IsStartBeforeEnd(x, index));

    // A period that has its last day may be of one day, where the two are the same (115).
    private static bool IsStartBeforeEnd(Expression condition, IndexModel index) =>
        condition is ComparisonExpression comparison
        && comparison.Operator switch
        {
            ComparisonOperator.Less => IsPeriod(index, comparison.Left, comparison.Right),
            ComparisonOperator.Greater => IsPeriod(index, comparison.Right, comparison.Left),
            ComparisonOperator.LessOrEqual => index.IncludesEnd
                && IsPeriod(index, comparison.Left, comparison.Right),
            ComparisonOperator.GreaterOrEqual => index.IncludesEnd
                && IsPeriod(index, comparison.Right, comparison.Left),
            _ => false,
        };

    private static bool IsPeriod(IndexModel index, Expression start, Expression end) =>
        IsMember(start, index.Start.Name) && IsMember(end, index.End.Name);

    private static bool IsMember(Expression expression, string member) =>
        expression.Unwrapped is NameExpression name && name.Path == member;

    // Each condition that a row has to meet for the whole to hold, whatever its parentheses.
    private static IEnumerable<Expression> Joined(Expression condition) =>
        condition.Unwrapped is LogicalExpression { Operator: LogicalOperator.And } and
            ? Joined(and.Left).Concat(Joined(and.Right))
            : [condition.Unwrapped];

    private static bool IsKnown(EntityModel entity, string name) =>
        entity.Properties.Any(x => x.Name == name)
        || entity.References.Any(x => x.Name == PartName.MemberOf(name))
        || entity.Collections.Any(x => x.Name == name);

    private static DiagnosticInfo WithoutItsCheck(EntityModel entity, IndexModel index)
    {
        var (start, end) = (index.Start.Name, index.End.Name);

        var (need, comparison) = index.IncludesEnd
            ? (
                "a period does not end before it begins: PostgreSQL refuses such a row without a word of which rule it breaks",
                "<="
            )
            : (
                "a period has a length: two of no length never overlap, so both would be taken",
                "<"
            );

        return Refused(
            index,
            $"'postgres::no_overlap({start}, {end}, …)' of '{entity.Name}' needs a check that {need}; write "
                + $"'check({start} {comparison} {end})' in 'rules'"
        );
    }

    private static DiagnosticInfo Unknown(EntityModel entity, IndexMember member) =>
        new(
            DiagnosticDescriptors.ConstraintUnknownMember,
            member.Location,
            new EquatableArray<string>([member.Name, entity.Name])
        );

    private static DiagnosticInfo Refused(IndexModel index, string why) =>
        new(
            DiagnosticDescriptors.InvalidAnnotationOrTarget,
            index.Location,
            new EquatableArray<string>([why])
        );
}
