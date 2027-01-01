using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>Why an annotation has no meaning where it stands.</summary>
internal static class AnnotationPlacement
{
    /// <summary>What is said of <c>@pure</c> on anything but a function (111).</summary>
    public const string OfFunctionsAlone = "'@pure' goes before a 'function' of the database";

    /// <summary>What is said of an annotation before what takes none.</summary>
    public static DiagnosticInfo Dangling(Annotation annotation) =>
        annotation.Name == AnnotationCatalog.Pure
            ? new DiagnosticInfo(
                DiagnosticDescriptors.InvalidAnnotationOrTarget,
                annotation.Location,
                new EquatableArray<string>([OfFunctionsAlone])
            )
            : new DiagnosticInfo(
                DiagnosticDescriptors.AnnotationWithoutDeclaration,
                annotation.Location,
                new EquatableArray<string>([
                    RuleNaming.Quoted(annotation.IsNamedAsRule, annotation.Name),
                ])
            );

    // A migration writes the member as a column with its expression, and a schema as a member of an extension.
    private static string? OfStored(AnnotationTarget target) =>
        target.Kind == DeclarationKind.ComputedMember
        || target is { Kind: DeclarationKind.Member, RepeatsConstraints: true }
            ? null
            : "'@stored' goes after the name or the type of a member that an 'extension' computes, as in 'moment @stored { … }'";

    private static string? OfPure(AnnotationTarget target) =>
        target.Kind switch
        {
            DeclarationKind.Function => null,
            DeclarationKind.FunctionWithoutResult =>
                $"'{target.Name}' gives nothing, so it is called for its effect: remove '@pure', or write its type",
            DeclarationKind.WrittenFunction =>
                $"'{target.Name}' is as pure as what it calls: write '@pure' on the functions of the database that it calls",
            _ => OfFunctionsAlone,
        };

    // What another makes is kept or not by who makes it.
    private static string? OfView(AnnotationDefinition definition, AnnotationTarget target) =>
        definition.Name == AnnotationCatalog.Table ? null
        : target.IsExternal
            ? $"'@{definition.Name}' does not go on an external view, which takes '@table(\"…\")'"
        : definition.Name == AnnotationCatalog.Materialized ? null
        : $"'@{definition.Name}' does not go on a view, which takes '@table(\"…\")' and '@materialized'";

    /// <summary><see langword="null"/> when <paramref name="annotation"/> may be one of <paramref name="target"/>.</summary>
    public static string? Refusal(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        if (definition.Name == AnnotationCatalog.Pure)
        {
            return OfPure(target);
        }

        if (definition.Name == AnnotationCatalog.Stored)
        {
            return OfStored(target);
        }

        // That of a column type is told as of every body, which has none.
        if (target.Kind == DeclarationKind.ComputedMember)
        {
            return definition.Name is AnnotationCatalog.Column or AnnotationCatalog.ColumnType
                ? null
                : $"'@{definition.Name}' does not go on a computed member, which takes '@stored' and '@column(\"…\")'";
        }

        if (
            target.Kind
            is DeclarationKind.Function
                or DeclarationKind.FunctionWithoutResult
                or DeclarationKind.WrittenFunction
        )
        {
            return $"'@{definition.Name}' does not go before a function, which takes '@pure'";
        }

        if (target.Kind == DeclarationKind.Alias)
        {
            return $"'@{definition.Name}' does not go on an alias, which is another name for a type; a type "
                + "with rules is a 'scalar'";
        }

        if (target.Kind == DeclarationKind.View)
        {
            return OfView(definition, target);
        }

        if (definition.Name == AnnotationCatalog.Materialized)
        {
            return $"'@{definition.Name}' goes before a 'view', whose rows it keeps";
        }

        if (definition.Name == AnnotationCatalog.ForeignKey)
        {
            return target.Kind == DeclarationKind.Reference
                ? null
                : $"'@foreign_key' names the foreign key of a reference to one entity, which '{target.Name}' is not; "
                    + "write it after the type of a reference, as in 'room: Room @foreign_key(name: \"…\")'";
        }

        if (target.Kind == DeclarationKind.Extension && definition.Name != AnnotationCatalog.Schema)
        {
            return $"'@{definition.Name}' does not go on an extension, which takes '@schema(\"…\")'";
        }

        if (
            target.Kind == DeclarationKind.FunctionValue
            && definition.Name != AnnotationCatalog.ColumnType
        )
        {
            return $"'@{definition.Name}' does not go on a function, whose parameters and result take "
                + "'@postgres::column_type(\"…\")'";
        }

        if (definition.Name == AnnotationCatalog.Setting)
        {
            return target.Kind == DeclarationKind.SessionValue
                ? null
                : "'@setting' goes after the type of a session value";
        }

        if (definition.Name == AnnotationCatalog.Policy)
        {
            return target.IsEntity
                ? null
                : "'policy' goes in the 'rules' block of an 'entity', an 'abstract entity' or a 'trait'";
        }

        if (definition.Name == AnnotationCatalog.NoOverlap)
        {
            return target.IsEntity
                ? null
                : "'no_overlap' is about two members and goes in the 'rules' block of an 'entity', an 'abstract entity' "
                    + "or a 'trait'";
        }

        if (target.Kind == DeclarationKind.SessionValue)
        {
            return $"'@{definition.Name}' does not go on a session value, which takes '@setting(\"…\")'";
        }

        if (definition.Name == AnnotationCatalog.CSharp)
        {
            return target.Kind == DeclarationKind.Scalar
                ? null
                : "'@csharp' goes on a 'scalar', whose C# type it names";
        }

        if (definition.Name == AnnotationCatalog.Schema)
        {
            return target.Kind is DeclarationKind.Module or DeclarationKind.Extension
                ? null
                : "'@schema' goes after the name of a module; an entity takes '@table(schema: \"…\")'";
        }

        if (!annotation.IsMalformed && LacksMembers(definition, annotation, target))
        {
            var named = RuleNaming.Quoted(annotation.IsNamedAsRule, definition.Name);

            if (target.IsOfAView)
            {
                return $"{named} of a view says which members: write '{definition.Name}(a, b)' in the 'rules' block of 'view {target.Name}'";
            }

            return $"{named} over an entity says which members: write '{definition.Name}(a, b)' in "
                + $"the 'rules' block of 'entity {target.Name}', or '@{definition.Name}' after the type of the member";
        }

        if (definition.Name == AnnotationCatalog.Index)
        {
            return OfAnIndex(annotation, target);
        }

        if (
            target.Kind == DeclarationKind.Scalar
            && AnnotationArguments.IsIndex(definition, annotation)
        )
        {
            return $"'@{definition.Name}' with 'where:' is a partial unique index, which is of a table and not of a scalar";
        }

        return target.Kind switch
        {
            DeclarationKind.Module => $"'@{definition.Name}' does not go on a module",
            DeclarationKind.Collection =>
                $"'@{definition.Name}' is not supported on collection member '{target.Name}', which has no column",
            DeclarationKind.ValueCollection => definition.Name == AnnotationCatalog.Column
                ? null
                : $"'@{definition.Name}' is not supported on collection member '{target.Name}', which takes '@column'",
            DeclarationKind.Reference => OverReference(definition, annotation, target),
            DeclarationKind.Entity or DeclarationKind.AbstractEntity or DeclarationKind.Trait =>
                OverEntity(definition, annotation, target),
            _ => OverValue(definition, annotation, target),
        };
    }

    // An index is of a table: on an entity it names its members, and on a member it is of that one.
    private static string? OfAnIndex(Annotation annotation, AnnotationTarget target)
    {
        if (target.IsEntity)
        {
            return null;
        }

        if (
            target.Kind
            is DeclarationKind.Member
                or DeclarationKind.Reference
                or DeclarationKind.ValueCollection
        )
        {
            return NamesNone(annotation)
                ? null
                : $"'{annotation.Text}' names members, and on a member an index is of that member; "
                    + $"write it in the 'rules' block of 'entity {target.Entity ?? "…"}'";
        }

        return target.Kind == DeclarationKind.Collection
            ? $"'@index' is not supported on collection member '{target.Name}', which has no column"
            : $"'@index' does not go on {(target.Kind == DeclarationKind.Scalar ? "a scalar" : "a module")}";
    }

    // A value member and a scalar: the annotation is about them, so it names no member.
    private static string? OverValue(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        var isScalar = target.Kind == DeclarationKind.Scalar;

        if (definition.Name == AnnotationCatalog.WhenDeleted)
        {
            return isScalar
                ? $"'@when_deleted' means nothing on scalar '{target.Name}'; write it on a reference to an entity"
                : $"'@when_deleted' only applies to a reference to an entity, not value member '{target.Name}'";
        }

        if (definition.Name == AnnotationCatalog.CheckedAt)
        {
            return isScalar
                ? $"'@checked_at' means nothing on scalar '{target.Name}'; write it on a reference to an entity"
                : $"'@checked_at' says when a foreign key is checked, so it only applies to a reference to an entity, not value member '{target.Name}'";
        }

        if (isScalar && definition.Name is AnnotationCatalog.Generated or AnnotationCatalog.Default)
        {
            return $"'@{definition.Name}' means nothing on scalar '{target.Name}'; write it after the type of a member";
        }

        if (
            definition.Name == AnnotationCatalog.Table
            || (isScalar && definition.Name == AnnotationCatalog.Column)
        )
        {
            return isScalar
                ? $"'@{definition.Name}' means nothing on scalar '{target.Name}', which takes constraints"
                : "'@table' goes before an entity; a member takes '@column(\"…\")'";
        }

        return NamesMembers(definition, annotation)
            ? $"'{annotation.Text}' names members, and on a member an annotation is about that member; "
                + $"write '{EntityRulePlacement.AsRuleStatement(annotation)}' in the 'rules' block of 'entity {target.Entity ?? "…"}'"
            : null;
    }

    // A to-one reference takes '@column', '@when_deleted', '@checked_at', '@foreign_key', '@unique' (over all its
    // columns) and '@index'.
    private static string? OverReference(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        if (
            definition.Name
            is AnnotationCatalog.Column
                or AnnotationCatalog.WhenDeleted
                or AnnotationCatalog.CheckedAt
        )
        {
            return null;
        }

        if (definition.Name == AnnotationCatalog.Unique)
        {
            return NamesMembers(definition, annotation)
                ? $"'{annotation.Text}' names members, and on a member an annotation is about that member; "
                    + $"write '{EntityRulePlacement.AsRuleStatement(annotation)}' in the 'rules' block of 'entity {target.Entity ?? "…"}'"
                : null;
        }

        return $"'@{definition.Name}' is not supported on reference member '{target.Name}'";
    }

    private static string? OverEntity(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        if (definition.Name == AnnotationCatalog.Table)
        {
            if (target.IsRuleBlock)
            {
                return target.Kind == DeclarationKind.Entity
                    ? $"'table' goes before 'entity {target.Name}' as '@table(…)', not in 'rules'"
                    : $"'@table' means nothing on {NounOf(target.Kind)} '{target.Name}', which has no table";
            }

            return target.Kind == DeclarationKind.Entity
                ? null
                : $"'@table' means nothing on {NounOf(target.Kind)} '{target.Name}', which has no table";
        }

        if (definition.Constraint is ConstraintKind.Check)
        {
            return null;
        }

        return IsAboutMembers(definition)
            ? null
            : $"'@{definition.Name}' is about one member; write it after the type of the member";
    }

    /// <summary>Whether it has to say which members of the entity it is about, before anything else, and does not.</summary>
    public static bool LacksMembers(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    ) => TakesMembers(definition, target) && NamesNone(annotation);

    /// <summary>Whether it takes members of the entity as positional arguments there.</summary>
    public static bool TakesMembers(AnnotationDefinition definition, AnnotationTarget target) =>
        target.IsEntity && IsAboutMembers(definition);

    /// <summary>Whether a positional argument must stand before any named argument, and is not written yet.</summary>
    public static bool LacksPositionalArgument(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget? target
    )
    {
        if (definition.HasCondition && !annotation.IsConditional)
        {
            return true;
        }

        var positional = annotation.Arguments.Count(x => x.Name is null);

        var required =
            (target is not null && TakesMembers(definition, target))
            || definition.IsArgumentRequired
                ? 1
            : definition.Constraint is { } kind ? ConstraintShape.MinimumPositionalArguments(kind)
            : 0;

        return positional < required;
    }

    private static bool IsAboutMembers(AnnotationDefinition definition) =>
        definition.Name is AnnotationCatalog.Index or AnnotationCatalog.NoOverlap
        || definition.Constraint is ConstraintKind.Primary or ConstraintKind.Unique;

    private static bool NamesNone(Annotation annotation) =>
        annotation.Arguments.All(x => x.Name is not null);

    private static string NounOf(DeclarationKind kind) =>
        (kind == DeclarationKind.Trait ? EntityKind.Trait : EntityKind.Abstract).Noun();

    private static bool NamesMembers(AnnotationDefinition definition, Annotation annotation) =>
        definition.Constraint is ConstraintKind.Primary or ConstraintKind.Unique
        && annotation.Arguments.Any(x => x.Name is null)
        && annotation.Arguments.Where(x => x.Name is null).All(x => x.Kind == TokenKind.Identifier);
}
