using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// What a migration may open with where members become relations over the same column, or values again (086). The rest
/// is planned over what the opening gives, so that every other rule follows the member. One that does not replay is not
/// written so, and is a change as any other.
/// </summary>
internal static class ConversionOpenings
{
    /// <param name="given">What the migrations give.</param>
    /// <param name="project">The schema of the project.</param>
    /// <param name="convention">The naming convention of the project.</param>
    /// <param name="extensions">The extensions that the project declares.</param>
    /// <param name="target">The databases that the project says its schema runs on (077).</param>
    /// <param name="planned">The migration that an opening gives, or null where it does not replay.</param>
    /// <returns>The migration that opens with the most of them; null where there is none.</returns>
    public static MigrationPlan? Planned(
        SchemaState given,
        SchemaShape project,
        NamingConvention convention,
        IReadOnlyList<DatabaseExtension> extensions,
        TargetDatabase target,
        Func<WrittenStatements, MigrationPlan?> planned
    )
    {
        var replayed = new ReplayedSchema(given, convention, target);

        var converted = ConvertedMember.Among(
            SchemaMatch.Between(
                replayed,
                project.Beside(replayed.FunctionsOf),
                new HashSet<string>(),
                externalReadersWait: false
            )
        );

        if (converted.Count == 0)
        {
            return null;
        }

        if (With(converted) is { } whole)
        {
            return whole;
        }

        var last = default(MigrationPlan);
        var taken = new List<ConvertedMember>();

        // One that does not replay keeps none of the others from it.
        foreach (var member in converted.Count == 1 ? [] : converted)
        {
            if (With([.. taken, member]) is { } plan)
            {
                last = plan;
                taken.Add(member);
            }
        }

        return last;

        MigrationPlan? With(IReadOnlyList<ConvertedMember> members) =>
            Openings(members).Select(planned).FirstOrDefault(x => x is not null);

        // The key that a relation refers to may be new, and then comes before it.
        IEnumerable<WrittenStatements> Openings(IReadOnlyList<ConvertedMember> members)
        {
            if (
                members.All(x => replayed.Live.Entity(x.Target.Module, x.Target.Entity) is not null)
            )
            {
                yield return Following(WrittenStatements.None, members);
            }

            var targets = MigrationPlanner.Plan(
                given,
                WithTargets(replayed.Live, project, members),
                convention,
                extensions,
                target
            );

            if (targets is { Text.Length: > 0, Refused.Count: 0, HasDeclare: false })
            {
                yield return Following(targets.Statements, members);
            }
        }
    }

    // The conversions, after what they need.
    private static WrittenStatements Following(
        WrittenStatements before,
        IReadOnlyList<ConvertedMember> members
    )
    {
        var text = new MigrationText(before);

        foreach (var entity in members.GroupBy(x => x.Pair.QualifiedName))
        {
            text.AddBlock(
                entity.Key.Module,
                $"alter entity {entity.Key.Entity}",
                [.. entity.SelectMany(x => x.Lines())]
            );
        }

        return text.Written();
    }

    // What there is, with the targets of the relations as the project declares them, and nothing else of it.
    private static SchemaShape WithTargets(
        SchemaShape live,
        SchemaShape project,
        IReadOnlyList<ConvertedMember> members
    )
    {
        var targets = members
            .Select(x => project.Entity(x.Target.Module, x.Target.Entity))
            .OfType<EntityShape>()
            .Distinct()
            .ToList();

        var modules = live.Modules.Concat(
            project
                .Modules.Where(x => live.Module(x.Name) is null)
                .Select(x => x with { Entities = [], HasViews = false, ExternalViews = [] })
        );

        return live with
        {
            Modules =
            [
                .. modules.Select(module =>
                    module with
                    {
                        Entities =
                        [
                            .. module.Entities.Where(x =>
                                targets.All(y => y.QualifiedName != x.QualifiedName)
                            ),
                            .. targets.Where(x => x.Module == module.Name),
                        ],
                    }
                ),
            ],
        };
    }
}
