using System.Linq;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>Why an annotation has no meaning where it stands.</summary>
internal static class AnnotationPlacement
{
    /// <summary><see langword="null"/> when <paramref name="annotation"/> may be one of <paramref name="target"/>.</summary>
    public static string? Refusal(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        if (target.Kind == DeclarationKind.Alias)
        {
            return $"'@{definition.Name}' does not go on an alias, which is another name for a type; a type "
                + "with rules is a 'scalar'";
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
                : "'@policy' goes before an 'entity', an 'abstract entity' or a 'trait'";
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
            DeclarationKind.Reference => definition.Name == AnnotationCatalog.Column
                ? null
                : $"'@{definition.Name}' is not supported on reference member '{target.Name}'",
            DeclarationKind.Entity or DeclarationKind.AbstractEntity or DeclarationKind.Trait =>
                OverEntity(definition, annotation, target),
            _ => OverValue(definition, annotation, target),
        };
    }

    // An index is of a table: on an entity it names its members, and on a member it is of that one.
    private static string? OfAnIndex(Annotation annotation, AnnotationTarget target)
    {
        var namesNone = annotation.Arguments.All(x => x.Name is not null);

        if (target.IsEntity)
        {
            return namesNone
                ? $"'@index' over an entity says which members: write '@index(a, b)' before 'entity {target.Name}', "
                    + "or '@index' after the type of the member"
                : null;
        }

        if (
            target.Kind
            is DeclarationKind.Member
                or DeclarationKind.Reference
                or DeclarationKind.ValueCollection
        )
        {
            return namesNone
                ? null
                : $"'{annotation.Text}' names members, and on a member an index is of that member; "
                    + $"write it before 'entity {target.Entity ?? "…"}'";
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
                + $"write '{annotation.Text}' before 'entity {target.Entity ?? "…"}'"
            : null;
    }

    private static string? OverEntity(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        if (definition.Name == AnnotationCatalog.Table)
        {
            return target.Kind == DeclarationKind.Entity
                ? null
                : $"'@table' means nothing on {NounOf(target.Kind)} '{target.Name}', which has no table";
        }

        if (definition.Constraint is ConstraintKind.Check)
        {
            return null;
        }

        if (definition.Constraint is not (ConstraintKind.Primary or ConstraintKind.Unique))
        {
            return $"'@{definition.Name}' is about one member; write it after the type of the member";
        }

        return annotation.Arguments.Any(x => x.Name is null)
            ? null
            : $"'@{definition.Name}' over an entity says which members: write '@{definition.Name}(a, b)' before "
                + $"'entity {target.Name}', or '@{definition.Name}' after the type of the member";
    }

    private static string NounOf(DeclarationKind kind) =>
        (kind == DeclarationKind.Trait ? EntityKind.Trait : EntityKind.Abstract).Noun();

    private static bool NamesMembers(AnnotationDefinition definition, Annotation annotation) =>
        definition.Constraint is ConstraintKind.Primary or ConstraintKind.Unique
        && annotation.Arguments.Any(x => x.Name is null)
        && annotation.Arguments.Where(x => x.Name is null).All(x => x.Kind == TokenKind.Identifier);
}
