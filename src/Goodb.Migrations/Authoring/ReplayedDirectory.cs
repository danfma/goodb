using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring;

/// <summary>A directory of migrations read and replayed, under the convention of a project.</summary>
internal sealed record ReplayedDirectory(
    MigrationSet Set,
    SchemaState State,
    IReadOnlyList<DiagnosticInfo> Diagnostics
)
{
    public static ReplayedDirectory Read(
        IEnumerable<MigrationDirectoryFile> files,
        NamingConvention convention
    )
    {
        var set = MigrationSet.Read(files);
        var diagnostics = set.Diagnostics.ToList();

        if (set.ConventionProblem(convention) is { } problem)
        {
            diagnostics.Add(problem);
        }

        if (diagnostics.Any(x => x.IsError))
        {
            return new ReplayedDirectory(set, SchemaState.Empty, diagnostics);
        }

        var replay = MigrationReplay.Run(
            [.. set.Files.Select(x => MigrationParser.Parse(x.Path, x.Text.TrimStart('\uFEFF')))],
            convention
        );

        return new ReplayedDirectory(
            set,
            replay.Final,
            [.. diagnostics, .. replay.Diagnostics, .. HistoryProblems(replay, convention)]
        );
    }

    // As the build does. A 'todo;' stops no statement from doing what it says, and the file that create writes may
    // hold one, so it does not stop this rule either.
    private static IEnumerable<DiagnosticInfo> HistoryProblems(
        ReplayResult replay,
        NamingConvention convention
    ) =>
        HistorySchemaRule.Problems(
            replay with
            {
                Diagnostics =
                [
                    .. replay.Diagnostics.Where(x =>
                        x.Descriptor != DiagnosticDescriptors.UndecidedChange
                    ),
                ],
            },
            convention
        );
}
