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

        var (state, problems) = Replay(
            set.Files.Select(x => new MigrationDirectoryFile(x.Path, x.Text)),
            convention
        );

        return new ReplayedDirectory(set, state, [.. diagnostics, .. problems]);
    }

    /// <summary>
    /// Whether that is a reason to write no file. A 'todo' is work that is left, which a file that is written may hold.
    /// </summary>
    public static bool KeepsFromWriting(DiagnosticInfo problem) =>
        problem.IsError && problem.Descriptor != DiagnosticDescriptors.UndecidedChange;

    /// <summary>
    /// The schema that those migrations give in that order, whatever their numbers are, and what is wrong with them.
    /// </summary>
    public static (SchemaState State, IReadOnlyList<DiagnosticInfo> Diagnostics) Replay(
        IEnumerable<MigrationDirectoryFile> inOrder,
        NamingConvention convention
    )
    {
        var replay = MigrationReplay.Run(
            [.. inOrder.Select(x => MigrationParser.Parse(x.Path, x.Text.TrimStart('\uFEFF')))],
            convention
        );

        return (replay.Final, [.. replay.Diagnostics, .. HistoryProblems(replay, convention)]);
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
