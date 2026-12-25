using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// The XML documentation of a mutation: what its commands write without saying so, and who fills it (029 FR-020).
/// </summary>
internal static class FilledDocumentation
{
    /// <summary>The documentation line, or null when nothing is implicit.</summary>
    public static string? Of(
        CommandModel mutation,
        System.Func<CommandModel, CatalogEntity> entityOf,
        System.Func<CatalogEntity, IReadOnlyList<ListPosition>> positionsOf
    )
    {
        var commands = mutation.Bindings.Select(x => x.Command).Append(mutation).ToList();

        // With one command the member alone says which it is.
        string Name(EntityModel entity, PropertyModel member) =>
            commands.Count == 1 ? $"<c>{member.Name}</c>" : $"<c>{entity.Name}.{member.Name}</c>";

        var database = new List<string>();
        var schema = new List<string>();
        var incremented = new List<string>();
        var onConflict = new List<string>();

        foreach (var command in commands)
        {
            var entity = entityOf(command).Model;
            var versions = entity.Properties.Where(x => x.Fill == MemberFill.Version).ToList();

            if (command.Kind == CommandKind.Insert)
            {
                var left = entity
                    .Properties.Where(x => command.Assignments.All(a => a.Column != x.Name))
                    .ToList();

                database.AddRange(
                    left.Where(x => x.Fill == MemberFill.Database).Select(x => Name(entity, x))
                );

                schema.AddRange(
                    left.Where(x => x.Fill is MemberFill.Version or MemberFill.Default)
                        .Select(x => Name(entity, x) + " = " + Value(x))
                );

                schema.AddRange(
                    from position in positionsOf(entityOf(command))
                    where command.Assignments.All(a => a.Column != position.Member)
                    let member = entity.Properties.First(x => x.Name == position.Member)
                    select Name(entity, member) + " = next in " + position.Owner.Name
                );

                if (command.Conflict is { IsIgnore: false })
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
        }
            .OfType<string>()
            .ToList();

        return sentences.Count == 0
            ? null
            : "/// <summary>" + string.Join(" ", sentences) + "</summary>";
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
