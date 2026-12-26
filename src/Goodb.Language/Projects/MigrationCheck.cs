using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.SourceGeneration.Projects;

/// <summary>
/// Everything that the migrations of a project and their lock are told (specs/039): what <c>ProjectCheck</c> is for the
/// schema and the units. The generator says the same in steps of its own, so that an edit parses one file again.
/// </summary>
internal static class MigrationCheck
{
    /// <param name="given">The migrations and the lock, in any order.</param>
    /// <param name="settings">What the build would say of the project.</param>
    /// <param name="cancellationToken">Looked at between files and before the replay.</param>
    /// <exception cref="System.OperationCanceledException">The token was cancelled.</exception>
    public static IReadOnlyList<DiagnosticInfo> Run(
        IReadOnlyList<MigrationDirectoryFile> given,
        ProjectSettings settings,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var set = MigrationSet.Read(GivenFiles.ReadOnce(given, settings, x => x.Path, x => x.Text));

        return
        [
            .. new[] { set.ConventionProblem(settings.Naming) }.OfType<DiagnosticInfo>(),
            .. set.Diagnostics,
            .. set.Replayable is { } replayable
                ? ProblemsOfReplay(replayable, cancellationToken)
                : [],
        ];
    }

    private static IEnumerable<DiagnosticInfo> ProblemsOfReplay(
        ReplayableMigrations replayable,
        CancellationToken cancellationToken
    )
    {
        var parsed = replayable
            .Files.Select(x =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                return MigrationParser.Parse(x.Path, x.Text);
            })
            .ToList();

        cancellationToken.ThrowIfCancellationRequested();

        return OfReplay(parsed, replayable.Convention);
    }

    /// <summary>What replaying the parsed migrations tells, for this and for the generator.</summary>
    public static IEnumerable<DiagnosticInfo> OfReplay(
        IReadOnlyList<MigrationFile> parsed,
        NamingConvention convention
    )
    {
        var replay = MigrationReplay.Run(parsed, convention);

        return replay.Diagnostics.Concat(HistorySchemaRule.Problems(replay, convention));
    }
}
