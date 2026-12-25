using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Matching;

/// <summary>The modules that take another database schema, each after the one that leaves the schema it takes.</summary>
internal static class ModuleMoveOrder
{
    /// <summary>
    /// The modules of the project that move, but for those that stay. Two that exchange their schemas come in the order
    /// of the project.
    /// </summary>
    public static IReadOnlyList<ModuleShape> Of(
        SchemaShape project,
        SchemaMatch match,
        ReplayedSchema replayed,
        IReadOnlySet<string> stationary
    )
    {
        var waiting = project
            .Modules.Where(x => match.Moved.Contains(x.Name) && !stationary.Contains(x.Name))
            .ToList();

        var ordered = new List<ModuleShape>();

        while (waiting.Count > 0)
        {
            var next =
                waiting.FirstOrDefault(x =>
                    !waiting.Any(y =>
                        y != x
                        && MemberDeclarations.IsSameName(
                            x.DatabaseSchema,
                            replayed.SchemaOf(y.Name)
                        )
                    )
                ) ?? waiting[0];

            ordered.Add(next);
            waiting.Remove(next);
        }

        return ordered;
    }
}
