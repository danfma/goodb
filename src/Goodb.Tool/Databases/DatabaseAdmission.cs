using System.Threading;
using System.Threading.Tasks;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.Tool.CommandLine;
using Goodb.Tool.Folders;
using Goodb.Tool.Projects;

namespace Goodb.Tool.Databases;

/// <summary>
/// Reads the migrations for a database, and refuses one that their schema does not run on (077, 095) before anything is
/// opened: what the files hold says so, and so does the project, where one is at hand.
/// </summary>
internal static class DatabaseAdmission
{
    /// <param name="database">The database that the command is for.</param>
    /// <param name="folder">The migrations that it would use.</param>
    /// <param name="request">
    /// The project that was named; without one, that of the current folder is asked, when there is one.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="CommandFailedException">
    /// Something is wrong with the files, or the schema does not run on the database.
    /// </exception>
    public static async Task<FolderReading> ReadAsync(
        IMigrationDatabase database,
        MigrationsFolder folder,
        ProjectRequest request,
        CancellationToken cancellationToken
    )
    {
        var declared = await DeclaredDatabases.AtHandAsync(
            request,
            $"{database.Translation.DialectName} is not refused",
            cancellationToken
        );

        // Files that a project of both databases has are held to the limits of PostgreSQL on SQLite too.
        var isForSqlite =
            declared is TargetDatabase.Sqlite
            || (declared is null && database.Translation.Database == DatabaseName.Sqlite);

        var reading = folder.ReadWithProblems(target: null, isForSqlite);
        Require(database, reading.Directory, declared);

        return reading;
    }

    /// <param name="database">The database that the command is for.</param>
    /// <param name="directory">The migrations that it would use.</param>
    /// <param name="declared">What the project says; null when none does.</param>
    /// <exception cref="CommandFailedException">The schema does not run on the database.</exception>
    public static void Require(
        IMigrationDatabase database,
        ReadableDirectory directory,
        TargetDatabase? declared
    )
    {
        var isPostgreSql = database.Translation.Database == DatabaseName.PostgreSql;
        var other = isPostgreSql ? TargetDatabase.Sqlite : TargetDatabase.PostgreSql;
        var name = isPostgreSql ? "SQLite" : "PostgreSQL";

        if (directory.Target == other)
        {
            throw new CommandFailedException(
                $"The migrations declare what only {name} can hold, so their schema runs on {name} alone "
                    + $"({TargetDatabases.PropertyName}). Nothing was run on {database.Translation.DialectName}."
            );
        }

        if (declared == other)
        {
            throw new CommandFailedException(
                $"The project says that its schema runs on {name} alone ({TargetDatabases.PropertyName}). "
                    + $"Nothing was run on {database.Translation.DialectName}."
            );
        }
    }
}
