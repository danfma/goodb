using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Records;

namespace Goodb.Migrations.Authoring.Writing;

/// <summary>
/// Writes members and the annotations of entities as a migration does: what a scalar or an abstract entity of the schema
/// says is written out.
/// </summary>
internal static class DeclarationText
{
    /// <summary>The <c>@table</c> of an entity that has one, or none.</summary>
    public static string? Table(EntityModel entity)
    {
        var arguments = new List<string>();

        if (entity.NameOverride is { } name)
        {
            arguments.Add(GoodbqlText.Quoted(name));
        }

        if (entity.SchemaOverride is { } schema)
        {
            arguments.Add("schema: " + GoodbqlText.Quoted(schema));
        }

        return arguments.Count == 0 ? null : $"@table({string.Join(", ", arguments)})";
    }

    /// <summary>The statement that gives the entity, by <paramref name="name"/>, the table that it is declared with.</summary>
    public static string Retabling(EntityModel entity, string name) =>
        Table(entity) is { } table
            ? $"alter {table} entity {name};"
            : $"alter entity {name} {{ remove @table; }}";

    public static string? Schema(string? schema) =>
        schema is null ? null : $"@schema({GoodbqlText.Quoted(schema)})";

    /// <summary>A policy of an entity (041), as it stands in <c>rules</c> or after <c>add</c>/<c>remove</c>.</summary>
    public static string OfPolicy(PolicyModel policy)
    {
        var prefix = policy.Database is { } database ? $"{database.Value}::" : string.Empty;

        var roles = policy.Roles.Count switch
        {
            0 => string.Empty,
            1 => $", to: {GoodbqlText.Quoted(policy.Roles[0].Value)}",
            _ =>
                $", to: ({string.Join(", ", policy.Roles.Select(x => GoodbqlText.Quoted(x.Value)))})",
        };

        var command = policy.Command is { } one
            ? $", for: {GoodbqlText.Quoted(PolicyCommandWords.WordOf(one))}"
            : string.Empty;

        var force = policy.IsForced ? ", force: true" : string.Empty;

        var name = policy.SqlName is null
            ? string.Empty
            : $", name: {GoodbqlText.Quoted(policy.SqlName)}";

        return $"{prefix}{AnnotationCatalog.Policy}({GoodbqlText.Of(policy.Condition)}{roles}{command}{force}{name})";
    }

    /// <summary>An index (063), as it stands in <c>rules</c> or after <c>add</c>/<c>adopt</c>.</summary>
    public static string OfIndex(IndexModel index)
    {
        var arguments = index
            .Members.Select(x => x.Descending ? $"{x.Name} desc" : x.Name)
            .ToList();

        if (index.Method is { } method)
        {
            arguments.Add("using: " + GoodbqlText.Quoted(method));
        }

        if (index.Include.Count > 0)
        {
            arguments.Add($"include: ({string.Join(", ", index.Include.Select(x => x.Name))})");
        }

        if (index.Where is { } condition)
        {
            arguments.Add("where: " + GoodbqlText.Of(condition));
        }

        if (index.Sql is { } sql)
        {
            arguments.Add("where: " + GoodbqlText.Quoted(sql));
            arguments.Add("language: \"sql\"");
        }

        if (index.SqlName is { } name)
        {
            arguments.Add("name: " + GoodbqlText.Quoted(name));
        }

        var annotation =
            index.IsPostgreSqlOnly ? $"postgres::{AnnotationCatalog.Index}"
            : index.IsUnique ? AnnotationCatalog.Unique
            : AnnotationCatalog.Index;

        return $"{annotation}({string.Join(", ", arguments)})";
    }

    /// <summary>A single-member index formatted as a member annotation (063, 085).</summary>
    public static string OfMemberIndex(IndexModel index)
    {
        var arguments = new List<string>();

        if (index.Method is { } method)
        {
            arguments.Add("using: " + GoodbqlText.Quoted(method));
        }

        if (index.SqlName is { } name)
        {
            arguments.Add("name: " + GoodbqlText.Quoted(name));
        }

        var prefix = index.IsPostgreSqlOnly ? "postgres::" : string.Empty;

        return arguments.Count == 0
            ? $"@{prefix}{AnnotationCatalog.Index}"
            : $"@{prefix}{AnnotationCatalog.Index}({string.Join(", ", arguments)})";
    }

    /// <summary>A constraint of an entity, written as an unprefixed rule in <c>rules</c> or <c>alter entity</c>.</summary>
    public static string OfEntity(ConstraintModel constraint) =>
        Rule(constraint, ConditionOf(constraint) ?? [.. constraint.Targets]);

    /// <summary>
    /// A constraint written as an unprefixed rule in <c>alter entity</c>, falling back to <paramref name="members"/>
    /// when the declaration came from a member annotation with no explicit targets.
    /// </summary>
    public static string OfEntity(ConstraintModel constraint, IReadOnlyList<string> members) =>
        Rule(
            constraint,
            ConditionOf(constraint)
                ?? [.. (constraint.Targets.Count > 0 ? constraint.Targets : members)]
        );

    /// <summary>A collection with a table of its own, with the names that the schema gives it (048).</summary>
    public static MemberText Collection(TableCollectionModel collection)
    {
        var key = collection.KeyType is { } type ? type + ", " : string.Empty;
        var table = collection.Table;

        (string Option, string? Name)[] options =
        [
            ("table", table.Name),
            ("schema", table.Schema),
            ("owner", table.Owner),
            ("key", table.Key),
            ("index", table.Index),
            ("value", table.Value),
        ];

        var element = collection.Record is { } item ? Fields(item) : collection.Element;

        var written = options
            .Where(x => x.Name is not null)
            .Select(x => $"{x.Option}: {GoodbqlText.Quoted(x.Name!)}");

        return new MemberText(
            $"{collection.Name}: {collection.Kind}<{key}{element}>({string.Join(", ", written)})",
            []
        );
    }

    // The members of a record where it stands, each with its annotations.
    private static string Fields(RecordModel item)
    {
        var entity = new EntityModel(
            item.Name,
            item.Members,
            new EquatableArray<ReferenceModel>([]),
            NameOverride: null
        );

        var fields = item.Members.Select(x =>
        {
            var member = Member(entity, x.Name);

            return string.Join(" ", member.Annotations.Prepend(member.Signature)) + ";";
        });

        return $"record {{ {string.Join(" ", fields)} }}";
    }

    /// <summary>Whether an entity-level constraint is written on its single own member rather than in <c>rules</c> (085).</summary>
    public static bool IsWrittenOnMember(EntityModel entity, ConstraintModel constraint)
    {
        if (constraint.Kind == ConstraintKind.Primary)
        {
            return constraint.Targets.Count == 1
                && entity.Properties.Any(x =>
                    x.Name == constraint.Targets[0] && !x.IsValueCollection
                );
        }

        if (constraint.Kind == ConstraintKind.Unique)
        {
            return constraint.Targets.Count == 1
                && (
                    entity.Properties.Any(x =>
                        x.Name == constraint.Targets[0] && !x.IsValueCollection
                    )
                    || entity.References.Any(x =>
                        x.Name == constraint.Targets[0] && x.Kind == ReferenceKind.Ref
                    )
                );
        }

        if (
            constraint.Kind == ConstraintKind.Check
            && constraint.Sql is null
            && constraint.Check is { } check
        )
        {
            var referenced = check
                .DescendantsAndSelf()
                .OfType<SourceGeneration.Expressions.NameExpression>()
                .Select(x => x.Segments[0].Text)
                .Distinct(System.StringComparer.Ordinal)
                .ToList();

            return referenced.Count == 1
                && entity.Properties.Any(x => x.Name == referenced[0] && !x.IsValueCollection);
        }

        return false;
    }

    /// <summary>Whether an index can be written on its single own member in <c>create entity</c> rather than in <c>rules</c> (085).</summary>
    public static bool IsIndexWrittenOnMember(EntityModel entity, IndexModel index) =>
        !index.IsUnique
        && index.Where is null
        && index.Sql is null
        && index.Include.Count == 0
        && index.Members is [{ Descending: false, Name: var name }]
        && (
            entity.Properties.Any(x => x.Name == name)
            || entity.References.Any(x => x.Name == name && x.Kind == ReferenceKind.Ref)
        );

    /// <summary>
    /// A member restated whole (specs/031, 085), with the <c>unique</c> and the key that are over it alone however the
    /// schema wrote them. Pass <paramref name="memberIndexes"/> only when writing a whole entity body (<c>create</c>,
    /// <c>adopt</c>, <c>external</c>), never when restating a member in <c>alter</c> or <c>restore</c>.
    /// </summary>
    public static MemberText Member(
        EntityModel entity,
        string member,
        bool? isNullable = null,
        bool hasDefault = true,
        IReadOnlyList<IndexModel>? memberIndexes = null
    )
    {
        if (entity.References.FirstOrDefault(x => x.Name == member) is { } reference)
        {
            var referenceAnnotations = new List<string>();

            if (reference.NameOverride is { } named)
            {
                referenceAnnotations.Add($"@column({GoodbqlText.Quoted(named)})");
            }

            if (reference.DeleteRule != ForeignKeyDeleteRule.None)
            {
                referenceAnnotations.Add(
                    $"@{AnnotationCatalog.WhenDeleted}({DeleteRuleWords.WordOf(reference.DeleteRule)})"
                );
            }

            referenceAnnotations.AddRange(
                Written(
                    entity.Constraints.Where(x =>
                        x.Kind == ConstraintKind.Unique
                        && x.Targets.Count == 1
                        && x.Targets[0] == reference.Name
                    ),
                    ConstraintKind.Unique
                )
            );

            if (memberIndexes is not null)
            {
                referenceAnnotations.AddRange(
                    memberIndexes
                        .Where(x =>
                            IsIndexWrittenOnMember(entity, x) && x.Members[0].Name == reference.Name
                        )
                        .Select(OfMemberIndex)
                );
            }

            var optional = isNullable ?? !reference.IsRequired;

            var shared =
                reference.Shared.Count == 0
                    ? string.Empty
                    : $"({string.Join(", ", reference.Shared.Select(x => $"{x.Part}: {x.Member}"))})";

            return new MemberText(
                $"{member}: {reference.TargetWrittenIn(entity.Module)}{shared}{Mark(optional)}",
                referenceAnnotations
            );
        }

        var property = entity.Properties.First(x => x.Name == member);
        var annotations = Annotations(entity, property, hasDefault, memberIndexes);
        var type = property.DslType + property.Size + Mark(isNullable ?? property.IsNullable);

        return new MemberText($"{member}: {type}", annotations);
    }

    private static List<string> Annotations(
        EntityModel entity,
        PropertyModel property,
        bool hasDefault,
        IReadOnlyList<IndexModel>? memberIndexes
    )
    {
        var constraints = property
            .Constraints.Concat(
                entity.Constraints.Where(x =>
                    IsWrittenOnMember(entity, x) && IsForProperty(x, property.Name)
                )
            )
            .ToList();

        var annotations = Written(constraints, ConstraintKind.Primary).ToList();

        if (property.IsGenerated)
        {
            annotations.Add("@generated");
        }

        if (hasDefault)
        {
            annotations.AddRange(Written(constraints, ConstraintKind.Concurrency));
        }

        // What the size gives the column is said by the size.
        if (property.ColumnType is { } type && type != property.Size?.ColumnType)
        {
            annotations.Add(type.Annotation);
        }

        if (property.NameOverride is { } column)
        {
            annotations.Add($"@column({GoodbqlText.Quoted(column)})");
        }

        if (hasDefault && property.Default is { } value)
        {
            annotations.Add($"@default({GoodbqlText.Of(value)})");
        }

        annotations.AddRange(
            constraints
                .Where(x => x.Kind is not (ConstraintKind.Primary or ConstraintKind.Concurrency))
                .Select(OfMember)
        );

        if (memberIndexes is not null)
        {
            annotations.AddRange(
                memberIndexes
                    .Where(x =>
                        IsIndexWrittenOnMember(entity, x) && x.Members[0].Name == property.Name
                    )
                    .Select(OfMemberIndex)
            );
        }

        return [.. annotations.Distinct()];
    }

    private static bool IsForProperty(ConstraintModel constraint, string property) =>
        constraint.Kind is ConstraintKind.Primary or ConstraintKind.Unique
            ? constraint.Targets.Count == 1 && constraint.Targets[0] == property
            : constraint.Check is { } check
                && check
                    .DescendantsAndSelf()
                    .OfType<SourceGeneration.Expressions.NameExpression>()
                    .All(x => x.Segments[0].Text == property);

    // A key is declared once, whether the member says it, its entity or both.
    private static IEnumerable<string> Written(
        IEnumerable<ConstraintModel> constraints,
        ConstraintKind kind
    ) =>
        constraints
            .Where(x => x.Kind == kind)
            .OrderBy(x => x.SqlName is null)
            .Take(1)
            .Select(OfMember);

    private static string OfMember(ConstraintModel constraint) =>
        Annotation(
            constraint,
            ConditionOf(constraint)
                // Over one member, '@primary' and '@unique' name none.
                ?? (
                    constraint.Kind is ConstraintKind.Primary or ConstraintKind.Unique
                        ? []
                        : [.. constraint.Args.Select(x => GoodbqlText.Literal(x.Value, x.IsString))]
                )
        );

    // The condition of a check, in the language it was written in; null for another constraint.
    private static List<string>? ConditionOf(ConstraintModel constraint) =>
        constraint switch
        {
            { Sql: { } sql } => [GoodbqlText.Quoted(sql), "language: \"sql\""],
            { Check: { } check } => [GoodbqlText.Of(check)],
            _ => null,
        };

    private static string Annotation(ConstraintModel constraint, List<string> arguments)
    {
        if (constraint.SqlName is { } sqlName)
        {
            arguments.Add("name: " + GoodbqlText.Quoted(sqlName));
        }

        var name = NameOf(constraint);

        return arguments.Count == 0 ? name : $"{name}({string.Join(", ", arguments)})";
    }

    private static string Rule(ConstraintModel constraint, List<string> arguments)
    {
        if (constraint.SqlName is { } sqlName)
        {
            arguments.Add("name: " + GoodbqlText.Quoted(sqlName));
        }

        var name = RuleNameOf(constraint);

        return arguments.Count == 0 ? name : $"{name}({string.Join(", ", arguments)})";
    }

    /// <summary>The annotation of a constraint without its arguments, with its database when it has one.</summary>
    public static string NameOf(ConstraintModel constraint) => "@" + RuleNameOf(constraint);

    /// <summary>The unprefixed rule name of a constraint without its arguments, with its database when it has one.</summary>
    public static string RuleNameOf(ConstraintModel constraint)
    {
        var prefix = constraint.Database is { } database ? database.Value + "::" : "";

        return $"{prefix}{AnnotationCatalog.NameOf(constraint.Kind)}";
    }

    private static string Mark(bool isNullable) => isNullable ? "?" : string.Empty;
}
