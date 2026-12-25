using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>The modules that take another database schema, each after the one that leaves the schema it takes.</summary>
internal static class ModuleMoveOrder
{
    /// <summary>Two that exchange their schemas are written in the order they come in.</summary>
    public static IReadOnlyList<ModuleShape> Of(
        IEnumerable<ModuleShape> modules,
        ReplayedSchema replayed
    )
    {
        var waiting = modules.ToList();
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
