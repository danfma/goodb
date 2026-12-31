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
    /// <param name="migration">The file.</param>
    /// <param name="isAdded">Whether no lock records it yet.</param>
    public static ReadMigration Of(NumberedMigration migration, bool isAdded = false) =>
        new(
            migration.FileName,
            MigrationHash.Of(migration.Text),
            MigrationParser.Parse(migration.Path, migration.Text, isAdded)
        );
}

/// <summary>A directory of migrations read and replayed.</summary>
/// <param name="Set">What its names, its numbers and its lock show.</param>
/// <param name="Convention">That of the project when it is given, and else that of the lock.</param>
/// <param name="Migrations">In the order of the files; none while the files are wrong.</param>
/// <param name="Replay">The replay of them; an empty one while the files are wrong.</param>
/// <param name="Diagnostics">Everything that is wrong or warned about, a <c>todo;</c> included.</param>
/// <param name="Target">The databases that the replay is of (077).</param>
internal sealed record ReplayedDirectory(
    MigrationSet Set,
    NamingConvention Convention,
    IReadOnlyList<ReadMigration> Migrations,
    ReplayResult Replay,
    IReadOnlyList<DiagnosticInfo> Diagnostics,
    TargetDatabase Target
)
{
    /// <param name="files">The migrations and the lock, in any order.</param>
    /// <param name="project">The convention of the project, for who has one: the lock has to say the same.</param>
    /// <param name="target">The databases that the project says (077); null for who has no project.</param>
    /// <param name="isForSqlite">Without one, whether what is asked is for SQLite (095).</param>
    public static ReplayedDirectory Read(
        IEnumerable<MigrationDirectoryFile> files,
        NamingConvention? project = null,
        TargetDatabase? target = null,
        bool isForSqlite = false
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

            return new ReplayedDirectory(
                set,
                convention,
                [],
                nothing,
                diagnostics,
                target ?? TargetDatabase.Every
            );
        }

        var migrations = set.Files.Select(x => ReadMigration.Of(x)).ToList();
        var read = migrations.Select(x => x.File).ToList();

        // A project says where its files run; without one, the files do.
        var (replay, held) = target is { } said
            ? (MigrationReplay.Run(read, convention, said), said)
            : MigrationReplay.RunWhereverItHolds(read, convention, isForSqlite);

        return new ReplayedDirectory(
            set,
            convention,
            migrations,
            replay,
            [.. diagnostics, .. replay.Diagnostics],
            held
        );
    }
}
