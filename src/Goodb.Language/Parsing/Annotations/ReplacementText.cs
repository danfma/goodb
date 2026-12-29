using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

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
    /// <param name="entity">The name of the entity.</param>
    /// <param name="isAbstract">Whether it is abstract.</param>
    /// <param name="table">The table that the old form names, if it does.</param>
    /// <param name="schema">The schema that it names, if it does.</param>
    /// <param name="isNamedBefore">Whether an <c>@table</c> names the table as well.</param>
    public static string OfTable(
        string entity,
        bool isAbstract,
        string? table,
        string? schema,
        bool isNamedBefore
    ) =>
        (table, schema) switch
        {
            // It has no table of its own, so the name there said nothing and '@table' would be refused.
            _ when isAbstract => $"'abstract entity {entity}'",
            (null, _) => $"'entity {entity}'",
            _ when isNamedBefore => "one '@table', as the declaration takes it once",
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
            : $"'{WithoutAt(removed.NewText)};' in 'rules' of '{declaration}'";
    }

    // A scalar has no column and no members, so what named either is left out of the text to write.
    public static string OfScalar(
        string name,
        string baseType,
        IReadOnlyList<Annotation> annotations,
        RemovedBlock block
    )
    {
        var refused = OfNoScalar(block);
        var staying = new RemovedBlock([.. block.Statements.Except(refused)]);

        var text =
            TakenOnce(annotations, staying)
            ?? $"'scalar {name} extending {baseType}{Joined(annotations, staying)};'";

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

        var refused = isReference ? OfNoReference(block) : [];
        var written = new RemovedBlock([.. staying.Except(refused)]);

        var annotated =
            TakenOnce(annotations, written) ?? $"'{member}{Joined(annotations, written)};'";

        var moved = string.Join(
            " ",
            block
                .OfTheEntity()
                .Select(x => x.NewText)
                .Where(x => x.Length > 0)
                .Select(x => WithoutAt(x) + ";")
        );

        var text =
            moved.Length == 0
                ? annotated
                : $"{annotated} and 'rules {{ {moved} }}' in '{declaration}'";

        return WithoutTheUnsaid(Without(text, refused, "a reference"), block);
    }

    /// <summary>Where what the new text of a scalar does not write stands.</summary>
    public static IReadOnlyList<TextSpan> LeftOutOfScalar(RemovedBlock block) =>
        LeftOut(block, OfNoScalar(block));

    /// <summary>Where what the new text of a member does not write stands.</summary>
    public static IReadOnlyList<TextSpan> LeftOutOfMember(RemovedBlock block, bool isReference) =>
        LeftOut(block, isReference ? OfNoReference(block) : []);

    private static IReadOnlyList<TextSpan> LeftOut(
        RemovedBlock block,
        IReadOnlyList<RemovedStatement> omitted
    ) =>
        [
            .. block
                .Statements.Where(x => x.Refusal is not null || x.HasNoAnnotation)
                .Concat(omitted)
                .Select(x => x.Span),
        ];

    // What the block says that a scalar does not take: a column, and what names members. What no annotation is written
    // for is told with its own reason.
    private static List<RemovedStatement> OfNoScalar(RemovedBlock block) =>
        [
            .. block
                .Statements.Where(x => x.Column is { Length: > 0 })
                .Concat(block.OfTheEntity())
                .Where(x => x.Refusal is null),
        ];

    // What the block says that a reference does not take: a constraint of its value.
    private static List<RemovedStatement> OfNoReference(RemovedBlock block) =>
        [
            .. block
                .OfTheMember()
                .Statements.Where(x => x.Constraint is not null && x.Refusal is null),
        ];

    // Instead of a text with an annotation twice, which would be refused: nothing says which of the two is meant. A
    // check is the one that a member takes many times.
    private static string? TakenOnce(IReadOnlyList<Annotation> annotations, RemovedBlock block)
    {
        var repeated = annotations
            .Select(x => (x.Name, x.Text))
            .Concat(
                block
                    .Statements.Where(x => x.NewText.Length > 0)
                    .Select(x => (x.Name, Text: x.NewText))
            )
            .Distinct()
            .GroupBy(x => x.Name)
            .FirstOrDefault(x => x.Key != "check" && x.Count() > 1);

        return repeated is null ? null : $"one '@{repeated.Key}', as the declaration takes it once";
    }

    internal static string WithoutAt(string text) =>
        text.StartsWith("@", System.StringComparison.Ordinal) ? text.Substring(1) : text;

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
