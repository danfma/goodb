using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Groups;

/// <summary>
/// <c>ORM710</c> for each computed member with <c>@stored</c> that the database cannot keep (116): no table of the module has
/// the column, or no column holds what its body gives.
/// </summary>
internal static class KeptMemberRules
{
    /// <param name="schemas">The files of the project, whose entities have their kept members.</param>
    /// <param name="project">What the types of the extensions mean, and what each entity extends.</param>
    public static IEnumerable<DiagnosticInfo> Problems(
        IReadOnlyList<SchemaModel> schemas,
        ProjectEntities project
    )
    {
        var kept = ProjectFunctions
            .InOrder(schemas)
            .SelectMany(ComputedMemberNameRules.Members)
            .Where(x => x.Function is { IsOfRows: true, Kept: not null })
            .ToList();

        foreach (var member in kept)
        {
            if (ProblemOf(member, project) is { } problem)
            {
                yield return new DiagnosticInfo(
                    DiagnosticDescriptors.InvalidStoredMember,
                    member.Function.Kept!.Location,
                    new EquatableArray<string>([member.Function.Name, problem])
                );
            }
        }
    }

    private static string? ProblemOf(FunctionInModule member, ProjectEntities project)
    {
        // A type that no module has, or that several have, is told of the extension.
        if (project.Extended(member) is not { } owner)
        {
            return null;
        }

        if (owner.Model.IsView)
        {
            return $"'{owner.Model.Name}' is a view, which has no table to keep it in";
        }

        var having = project
            .Declarations.Where(x =>
                !x.Model.IsView && project.OriginsOf(x.Module, x.Model).Contains(owner)
            )
            .OrderBy(x => x.Module, System.StringComparer.Ordinal)
            .ThenBy(x => x.Model.Name, System.StringComparer.Ordinal)
            .ToList();

        if (having.FirstOrDefault(x => x.Model.IsExternal) is { } external)
        {
            return $"'{external.Model.Name}' is external, and its table is not of this project to change";
        }

        // A template of another module may have no entity yet, and the one that it gets may be of either.
        if (having.FirstOrDefault(x => x.Module != member.Module) is { } other)
        {
            return $"'{other.Module}.{other.Model.Name}' has it too, whose table the migrations of module '{other.Module}' make; "
                + $"write the extension in '{other.Module}', or leave '@stored' out";
        }

        return having
            .SelectMany(x => x.Model.KeptMembers)
            .Where(x => x.NameLocation == member.Function.Location)
            .Select(x => x.Kept!.Problem)
            .FirstOrDefault(x => x is not null);
    }
}
