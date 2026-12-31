using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Matching;

/// <summary>
/// The views that wait until a person has dropped a table whose name one of them has (#308). While something is blocked
/// every view waits, which is not asked here.
/// </summary>
internal static class WaitingViews
{
    /// <summary>
    /// Those that have the name of such a table, or of what it refers to, those that read one of them, and those that call
    /// a function that such a view holds.
    /// </summary>
    /// <param name="replayed">What the migrations give.</param>
    /// <param name="project">What the schema declares.</param>
    /// <param name="gone">The live entities that the schema has no more.</param>
    /// <param name="underViews">Those that left, live or kept, whose name a view has.</param>
    /// <param name="externalReadersWait">
    /// Whether what reads an <c>external view</c> over a table that stays waits too: until then it reads the table, which
    /// a replay has to agree with.
    /// </param>
    /// <returns>
    /// Those that wait, and whether an external view was left for its readers to read the table of.
    /// </returns>
    public static (IReadOnlySet<QualifiedEntityName> Behind, bool LeftReadersToATable) BehindATable(
        ReplayedSchema replayed,
        SchemaShape project,
        IReadOnlyList<EntityShape> gone,
        IReadOnlyList<EntityShape> underViews,
        bool externalReadersWait
    )
    {
        var tables = underViews.Where(x => !x.Model.IsExternal).ToList();

        // What a table refers to is there as long as the table is.
        var left = tables
            .Concat(underViews.Where(x => tables.Any(y => y != x && y.RefersTo(x.QualifiedName))))
            .ToList();

        var named = project
            .Views.Where(view => left.Any(x => ViewLines.HasNameOf(view, x)))
            .ToList();

        // What reads an external one of these reads the table until then.
        var answered = externalReadersWait
            ? []
            : named
                .Where(x => x.External is not null && gone.Any(y => ViewLines.HasNameOf(x, y)))
                .ToList();

        var behind = ViewShape.WithReaders(
            project.Views,
            view => named.Contains(view) && !answered.Contains(view)
        );

        // A function that a waiting view calls keeps its parameters and its result, so that no other view calls the new
        // one before that either.
        while (true)
        {
            var held = replayed
                .Live.Views.Where(x => behind.Any(y => NameOf(y) == NameOf(x)))
                .SelectMany(x => x.Calls)
                .Where(x => IsDeclaredAnew(replayed, project, x.Module, x.Function))
                .ToHashSet();

            var callers = replayed
                .Live.Views.Concat(project.Views)
                .Where(x => x.Calls.Any(held.Contains))
                .Select(NameOf)
                .ToHashSet();

            var more = ViewShape.WithReaders(
                project.Views,
                view => behind.Contains(view) || callers.Contains(NameOf(view))
            );

            if (more.Count == behind.Count)
            {
                return (behind.Concat(answered).Select(NameOf).ToHashSet(), answered.Count > 0);
            }

            behind = more;
        }
    }

    private static bool IsDeclaredAnew(
        ReplayedSchema replayed,
        SchemaShape project,
        string module,
        string function
    ) =>
        replayed.FunctionsOf(module).FirstOrDefault(x => x.Name == function) is { } before
        && project.Module(module)?.Functions.FirstOrDefault(x => x.Name == function) is { } after
        && FunctionText.Signature(before) != FunctionText.Signature(after);

    private static QualifiedEntityName NameOf(ViewShape view) =>
        QualifiedEntityName.From(view.Module, view.Name);
}
