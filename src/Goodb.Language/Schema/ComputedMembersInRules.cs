using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Says of a rule that names a member that an extension computes (106) that it takes none, where the file that holds the
/// rule could only say that the entity has no such member: any file of the project may declare the extension.
/// </summary>
internal static class ComputedMembersInRules
{
    /// <param name="file">The file whose rules were judged.</param>
    /// <param name="project">Every file, which may extend an entity of this one.</param>
    public static SchemaModel Told(SchemaModel file, IReadOnlyList<SchemaModel> project)
    {
        if (
            file.Diagnostics.All(x => x.Descriptor != DiagnosticDescriptors.ConstraintUnknownMember)
        )
        {
            return file;
        }

        var computed = project
            .SelectMany(x => x.TypeExtensions)
            .Where(x => x.Type.HasRows)
            .SelectMany(x => x.Members)
            .ToLookup(x => x.MemberName, System.StringComparer.Ordinal);

        return computed.Count == 0
            ? file
            : file with
            {
                Diagnostics = new EquatableArray<DiagnosticInfo>([
                    .. file.Diagnostics.Select(x => Told(x, computed, project)),
                ]),
            };
    }

    private static DiagnosticInfo Told(
        DiagnosticInfo problem,
        ILookup<string, WrittenFunction> computed,
        IReadOnlyList<SchemaModel> project
    )
    {
        if (problem.Descriptor != DiagnosticDescriptors.ConstraintUnknownMember)
        {
            return problem;
        }

        var (member, entity) = (problem.MessageArgs[0], problem.MessageArgs[1]);
        var extended = NamesOf(entity, project);

        return
            computed[member]
                .FirstOrDefault(x =>
                    extended.Contains(QualifiedTypeName.Parse(x.Extends!.Name).Name)
                )
                is { } found
            ? new DiagnosticInfo(
                DiagnosticDescriptors.FunctionNotCalledHere,
                problem.Location,
                new EquatableArray<string>([
                    found.Name,
                    $"a rule of '{entity}'",
                    ReasonsOfNoCall.RuleKeepsNoBody,
                ])
            )
            : problem;
    }

    // The entity and all that it extends. By name alone, which is enough to say why a rule is refused.
    private static HashSet<string> NamesOf(string entity, IReadOnlyList<SchemaModel> project)
    {
        var extends = project
            .SelectMany(x => x.Entities)
            .ToLookup(x => x.Name, x => x.Extends, System.StringComparer.Ordinal);

        var found = new HashSet<string>(System.StringComparer.Ordinal);
        var pending = new Queue<string>([entity]);

        while (pending.Count > 0)
        {
            var next = pending.Dequeue();

            if (!found.Add(next))
            {
                continue;
            }

            foreach (var name in extends[next].SelectMany(x => x))
            {
                pending.Enqueue(QualifiedTypeName.Parse(name).Name);
            }
        }

        return found;
    }
}
