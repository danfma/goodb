using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// The XML documentation of a mutation: what its commands write without saying so, and who fills it (029 FR-020).
/// </summary>
internal static class FilledDocumentation
{
    private const string UnorderedReturning =
        "The order of the rows is not guaranteed. Return the key to match them with the items.";

    private const string OrderedReturning = "The rows follow the order of the list.";

    private const string OrderedReturningIgnoring =
        "The rows follow the order of the list; ignored items do not come back.";

    /// <summary>The documentation line, or null when nothing is implicit.</summary>
    /// <param name="steps">The statements of the mutation, in the order they run.</param>
    public static string? Of(IReadOnlyList<PlannedCommand> steps)
    {
        // With one command the member alone says which it is.
        string Name(EntityModel entity, PropertyModel member) =>
            steps.Count == 1 ? $"<c>{member.Name}</c>" : $"<c>{entity.Name}.{member.Name}</c>";

        var database = new List<string>();
        var schema = new List<string>();
        var incremented = new List<string>();
        var onConflict = new List<string>();

        foreach (var step in steps)
        {
            var command = step.Command;
            var entity = step.Root.Model;
            var versions = entity.Properties.Where(x => x.Fill == MemberFill.Version).ToList();

            if (command.Kind == CommandKind.Insert)
            {
                database.AddRange(step.Omitted.ByDatabase.Select(x => Name(entity, x)));

                // What the database has a DEFAULT for, beside what it has to be given (125).
                foreach (var member in step.Omitted.BySchema)
                {
                    var isByTheDatabase =
                        member.Fill == MemberFill.Default && member.Default?.Session is null;

                    (isByTheDatabase ? database : schema).Add(
                        Name(entity, member) + " = " + Value(member)
                    );
                }

                schema.AddRange(
                    step.Omitted.ByPosition.Select(x =>
                        Name(entity, x.Member) + " = next in " + x.Position.Owner.Name
                    )
                );

                if (command.Conflict is { IsUpdate: true })
                {
                    onConflict.AddRange(versions.Select(x => Name(entity, x)));
                }
            }
            else if (command.Kind == CommandKind.Update)
            {
                incremented.AddRange(versions.Select(x => Name(entity, x)));
            }
        }

        var sentences = new[]
        {
            Sentence("Filled by the database: ", database, "."),
            Sentence("Filled by the schema: ", schema, "."),
            Sentence(string.Empty, incremented, Incremented(incremented)),
            Sentence("On conflict, ", onConflict, Incremented(onConflict)),
            ListReturningOrder(steps),
        }
            .OfType<string>()
            .ToList();

        return sentences.Count == 0
            ? null
            : "/// <summary>" + string.Join(" ", sentences) + "</summary>";
    }

    private static string? ListReturningOrder(IReadOnlyList<PlannedCommand> steps)
    {
        var list = steps.FirstOrDefault(x => x.ReturnsRowsFromList);

        if (list is null)
        {
            return null;
        }

        if (list.Command.OrderByItem is null)
        {
            return UnorderedReturning;
        }

        return list.Command.Conflict is { MayDiscard: true }
            ? OrderedReturningIgnoring
            : OrderedReturning;
    }

    // A member that two commands fill is named once.
    private static string? Sentence(string start, List<string> members, string end) =>
        members.Count == 0 ? null : start + string.Join(", ", members.Distinct()) + end;

    private static string Incremented(List<string> members) =>
        members.Distinct().Count() == 1 ? " is incremented." : " are incremented.";

    // As the schema writes it, on one line and as XML takes it.
    private static string Value(PropertyModel member) =>
        member.Default switch
        {
            null => "0",
            { IsNow: true } => "now",
            { IsString: true } value => "\"" + Escaped(value.Text) + "\"",
            { } value => Escaped(value.Text),
        };

    private static string Escaped(string text) =>
        text.Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\r", "\\r")
            .Replace("\n", "\\n")
            .Replace("\u2028", "\\u2028")
            .Replace("\u2029", "\\u2029")
            .Replace("\u0085", "\\u0085");
}
