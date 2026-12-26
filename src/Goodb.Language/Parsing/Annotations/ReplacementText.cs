using System.Linq;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>What <c>ORM105</c> says to write in the place of a form that annotations replaced.</summary>
internal static class ReplacementText
{
    /// <summary>In the place of the <c>db("…")</c> of a module.</summary>
    public static string OfModule(string name, string? schema)
    {
        var annotation = schema is null ? string.Empty : $" @schema(\"{schema}\")";

        return $"'module {name}{annotation};'";
    }

    /// <summary>In the place of the <c>db("…")</c> of an entity.</summary>
    public static string OfTable(string entity, bool isAbstract, string? table, string? schema) =>
        (table, schema) switch
        {
            // It has no table of its own, so the name there said nothing and '@table' would be refused.
            _ when isAbstract => $"'abstract entity {entity}'",
            (null, _) => $"'entity {entity}'",
            (_, null) => $"'@table(\"{table}\")' before 'entity {entity}'",
            _ => $"'@table(\"{table}\", schema: \"{schema}\")' before 'entity {entity}'",
        };

    /// <summary>In the place of the block of a collection.</summary>
    public static string OfCollection(string name, string type) => $"'{name}: {type};'";

    /// <summary>Where the annotation that replaces a statement of an entity is written.</summary>
    public static string OfStatement(string declaration, string keyword, RemovedStatement removed)
    {
        if (removed.HasNoAnnotation)
        {
            return $"nothing, as no annotation says '{removed.Name}'";
        }

        if (keyword == "annotation")
        {
            return "nothing, as it had no effect on an entity";
        }

        if (removed.Refusal is not null)
        {
            return $"nothing, {removed.Refusal}";
        }

        if (
            removed.Constraint is
            { Kind: ConstraintKind.Primary or ConstraintKind.Unique, Targets.Count: 0 }
        )
        {
            return $"nothing, as '{removed.Name}' without 'on (…)' had no effect on an entity";
        }

        var isOfOneMember =
            removed.Constraint?.Kind
            is not (
                null
                or ConstraintKind.Primary
                or ConstraintKind.Unique
                or ConstraintKind.Check
            );

        return isOfOneMember
            ? $"'{removed.NewText}' after the type of the member"
            : $"'{removed.NewText}' before '{declaration}'";
    }

    // A scalar has no column and no members, so what named either is left out of the text to write.
    public static string OfScalar(
        string name,
        string baseType,
        IReadOnlyList<Annotation> annotations,
        RemovedBlock block
    )
    {
        var refused = block
            .Statements.Where(x => x.Column is { Length: > 0 })
            .Concat(block.OfTheEntity())
            // What no annotation is written for is told with its own reason.
            .Where(x => x.Refusal is null)
            .ToList();

        var staying = new RemovedBlock([.. block.Statements.Except(refused)]);
        var text = $"'scalar {name} extending {baseType}{Joined(annotations, staying)};'";

        return WithoutTheUnsaid(Without(text, refused, "a scalar"), block);
    }

    private static string Without(
        string text,
        List<RemovedStatement> refused,
        string declaration
    ) =>
        refused.Count == 0
            ? text
            : $"{text}, without '{string.Join(" ", refused.Select(x => x.NewText))}', which {declaration} does not take";

    // What no annotation says is not suggested, and is named so that nobody looks for it in the text to write.
    private static string WithoutTheUnsaid(string text, RemovedBlock block)
    {
        var unsaid = block.Statements.Where(x => x.HasNoAnnotation).Select(x => x.Name).ToList();

        var said =
            unsaid.Count == 0
                ? text
                : $"{text}, without '{string.Join(" ", unsaid)}', which no annotation says";

        return said
            + string.Concat(
                block
                    .Statements.Where(x => x.Refusal is not null)
                    .Select(x => $", without '{x.Name}', {x.Refusal}")
            );
    }

    // The new text of a member that had a block: what stays with it, what moves to the entity, and what a
    // reference cannot take.
    public static string OfMember(
        string declaration,
        string member,
        IReadOnlyList<Annotation> annotations,
        RemovedBlock block,
        bool isReference
    )
    {
        var staying = block.OfTheMember().Statements;

        var refused = staying
            .Where(x => isReference && x.Constraint is not null && x.Refusal is null)
            .ToList();

        var annotated =
            $"'{member}{Joined(annotations, new RemovedBlock([.. staying.Except(refused)]))};'";

        var moved = string.Join(
            " ",
            block.OfTheEntity().Select(x => x.NewText).Where(x => x.Length > 0)
        );

        var text =
            moved.Length == 0 ? annotated : $"{annotated} and '{moved}' before '{declaration}'";

        return WithoutTheUnsaid(Without(text, refused, "a reference"), block);
    }

    // The annotations already written, then those that the old block says, each after a space.
    private static string Joined(IReadOnlyList<Annotation> annotations, RemovedBlock block) =>
        string.Concat(
            annotations
                .Select(x => x.Text)
                .Concat(block.Statements.Select(x => x.NewText).Where(x => x.Length > 0))
                .Distinct()
                .Select(x => " " + x)
        );
}
