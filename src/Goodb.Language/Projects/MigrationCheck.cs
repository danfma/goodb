using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;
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

        var files = GivenFiles.ReadOnce(given, settings, x => x.Path, x => x.Text);
        var set = MigrationSet.Read(files);

        return
        [
            .. new[] { set.ConventionProblem(settings.Naming) }.OfType<DiagnosticInfo>(),
            .. set.Diagnostics,
            .. files
                .Where(x => MigrationDirectoryFile.IsMigrationOfEitherExtension(x.Path))
                .SelectMany(x => LineEndWarnings.Of(x.Path, x.Text, isMigration: true)),
            .. set.Replayable is { } replayable
                ? ProblemsOfReplay(replayable, set.Added, settings.Database, cancellationToken)
                : [],
        ];
    }

    private static IEnumerable<DiagnosticInfo> ProblemsOfReplay(
        ReplayableMigrations replayable,
        IEnumerable<NumberedMigration> added,
        TargetDatabase database,
        CancellationToken cancellationToken
    )
    {
        var isAdded = new HashSet<string>(added.Select(x => x.Path), StringComparer.Ordinal);

        var parsed = replayable
            .Files.Select(x =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                return MigrationParser.Parse(x.Path, x.Text, isAdded.Contains(x.Path));
            })
            .ToList();

        cancellationToken.ThrowIfCancellationRequested();

        return MigrationReplay.Run(parsed, replayable.Convention, database).Diagnostics;
    }
}
