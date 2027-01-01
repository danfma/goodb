using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Groups;

/// <summary>
/// ORM371 for two members of one name that a row has (106), where an extension computes one of them: the other is of
/// another extension, or the entity holds it. What comes by a trait or an abstract entity counts.
/// </summary>
internal static class RowMemberNameRules
{
    private const string Computed = "a computed member";

    /// <param name="schemas">The files of the project.</param>
    /// <param name="project">What the types of the extensions mean, and what each entity extends.</param>
    public static IEnumerable<DiagnosticInfo> Problems(
        IReadOnlyList<SchemaModel> schemas,
        ProjectEntities project
    )
    {
        var computed = ProjectFunctions
            .InOrder(schemas)
            .SelectMany(ComputedMemberNameRules.Members)
            .Where(x => x.Function.IsOfRows)
            .Select(x => new RowMember(x, project.Extended(x)))
            .Where(x => x.Owner is not null)
            .ToList();

        return computed.Count == 0
            ? []
            : project
                .Declarations.SelectMany(x => ProblemsOf(x, computed, project))
                // One that several entities inherit is told once, where it is written.
                .GroupBy(x => x.Location)
                .Select(x => x.First());
    }

    private static IEnumerable<DiagnosticInfo> ProblemsOf(
        ProjectEntity entity,
        IReadOnlyList<RowMember> computed,
        ProjectEntities project
    )
    {
        var origins = project.OriginsOf(entity.Module, entity.Model);

        var held = entity
            .Model.Properties.Select(x => (x.Name, x.NameLocation))
            .Concat(entity.Model.References.Select(x => (x.Name, x.NameLocation)))
            .ToLookup(x => x.Name, x => x.NameLocation, System.StringComparer.Ordinal);

        foreach (
            var named in computed
                .Where(x => origins.Contains(x.Owner!))
                .GroupBy(x => x.Member.Function.MemberName)
        )
        {
            var members = named.ToList();
            var isHeld = held.Contains(named.Key);

            if (!isHeld && members.Count == 1)
            {
                continue;
            }

            foreach (var member in members)
            {
                yield return Problem(
                    member.Member.Function.Name,
                    Computed,
                    isHeld
                        ? $"'{entity.Model.Name}' holds a member of that name"
                        : $"'{OtherThan(member, members)}' is a member of the same rows",
                    member.Member.Function.Location
                );
            }

            foreach (var location in held[named.Key].OfType<LocationInfo>())
            {
                yield return Problem(
                    named.Key,
                    $"a member of '{entity.Model.Name}'",
                    $"an 'extension' of '{members[0].Owner!.Model.Name}' computes one of that name",
                    location
                );
            }
        }
    }

    private static string OtherThan(RowMember member, IReadOnlyList<RowMember> members) =>
        members.First(x => !ReferenceEquals(x, member)).Member.Function.Name;

    private static DiagnosticInfo Problem(
        string name,
        string what,
        string holder,
        LocationInfo location
    ) =>
        new(
            DiagnosticDescriptors.FunctionNameTaken,
            location,
            new EquatableArray<string>([name, what, holder])
        );

    /// <summary>A computed member with the entity, the template or the view that its extension names.</summary>
    private sealed record RowMember(FunctionInModule Member, ProjectEntity? Owner);
}
