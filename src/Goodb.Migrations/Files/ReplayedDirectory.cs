using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Files;

/// <summary>A migration of a directory, read.</summary>
internal sealed record ReadMigration(
    MigrationFileName FileName,
    MigrationHash Hash,
    MigrationFile File
)
{
    public static ReadMigration Of(NumberedMigration migration) =>
        new(
            migration.FileName,
            MigrationHash.Of(migration.Text),
            MigrationParser.Parse(migration.Path, migration.Text)
        );
}

/// <summary>Migrations replayed in one order, with what the replay and the rules of the history say of them.</summary>
internal sealed record Replaying(ReplayResult Replay, IReadOnlyList<DiagnosticInfo> Diagnostics)
{
    public static Replaying Of(IEnumerable<MigrationFile> inOrder, NamingConvention convention)
    {
        var replay = MigrationReplay.Run([.. inOrder], convention);

        return new Replaying(
            replay,
            [.. replay.Diagnostics, .. HistorySchemaRule.Problems(replay, convention)]
        );
    }
}

/// <summary>A directory of migrations read and replayed.</summary>
/// <param name="Set">What its names, its numbers and its lock show.</param>
/// <param name="Convention">That of the project when it is given, and else that of the lock.</param>
/// <param name="Migrations">In the order of the files; none while the files are wrong.</param>
/// <param name="Replay">The replay of them; an empty one while the files are wrong.</param>
/// <param name="Diagnostics">Everything that is wrong or warned about, a <c>todo;</c> included.</param>
internal sealed record ReplayedDirectory(
    MigrationSet Set,
    NamingConvention Convention,
    IReadOnlyList<ReadMigration> Migrations,
    ReplayResult Replay,
    IReadOnlyList<DiagnosticInfo> Diagnostics
)
{
    /// <param name="files">The migrations and the lock, in any order.</param>
    /// <param name="project">The convention of the project, for who has one: the lock has to say the same.</param>
    public static ReplayedDirectory Read(
        IEnumerable<MigrationDirectoryFile> files,
        NamingConvention? project = null
    )
    {
        var set = MigrationSet.Read(files);
        var diagnostics = set.Diagnostics.ToList();

        if (project is { } meant && set.ConventionProblem(meant) is { } problem)
        {
            diagnostics.Add(problem);
        }

        var convention = project ?? set.Lock?.Convention ?? NamingConvention.SnakeCase;

        if (diagnostics.Any(x => x.IsError))
        {
            var nothing = new ReplayResult(SchemaState.Empty, [], []);

            return new ReplayedDirectory(set, convention, [], nothing, diagnostics);
        }

        var migrations = set.Files.Select(ReadMigration.Of).ToList();
        var replaying = Replaying.Of(migrations.Select(x => x.File), convention);

        return new ReplayedDirectory(
            set,
            convention,
            migrations,
            replaying.Replay,
            [.. diagnostics, .. replaying.Diagnostics]
        );
    }
}
