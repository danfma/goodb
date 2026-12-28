using System.Threading;
using System.Threading.Tasks;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.Tool.CommandLine;
using Goodb.Tool.Presentation;
using Goodb.Tool.Projects;

namespace Goodb.Tool.Databases;

/// <summary>
/// Refuses SQLite for migrations of a schema that runs on PostgreSQL alone (077), before anything is opened: what the
/// files hold says so, and so does the project, where one is at hand.
/// </summary>
internal static class SqliteAdmission
{
    /// <param name="database">The database that the command is for.</param>
    /// <param name="directory">The migrations that it would use.</param>
    /// <param name="request">
    /// The project that was named; without one, that of the current folder is asked, when there is one.
    /// </param>
    /// <param name="said">What the project says, for a command that has read it already.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="CommandFailedException">The database is SQLite and the schema does not run there.</exception>
    public static async Task RequireAsync(
        IMigrationDatabase database,
        ReadableDirectory directory,
        ProjectRequest request,
        TargetDatabase? said,
        CancellationToken cancellationToken
    )
    {
        if (database.Translation.Database == DatabaseName.PostgreSql)
        {
            return;
        }

        if (directory.Target.IsPostgreSqlAlone())
        {
            throw new CommandFailedException(
                "The migrations declare what only PostgreSQL can hold, so their schema runs on PostgreSQL alone "
                    + $"({TargetDatabases.PropertyName}). Nothing was run on {database.Translation.DialectName}."
            );
        }

        var declared = said ?? await SaidByProjectAtHandAsync(request, cancellationToken);

        if (declared.IsPostgreSqlAlone())
        {
            throw new CommandFailedException(
                $"The project says that its schema runs on PostgreSQL alone ({TargetDatabases.PropertyName}). "
                    + $"Nothing was run on {database.Translation.DialectName}."
            );
        }
    }

    // Without a project nothing is said, and one that cannot be read does not keep the files from being used.
    private static async Task<TargetDatabase> SaidByProjectAtHandAsync(
        ProjectRequest request,
        CancellationToken cancellationToken
    )
    {
        if (!request.IsGiven && !ProjectFile.IsInCurrentFolder())
        {
            return TargetDatabase.Every;
        }

        try
        {
            var project = ProjectFile.From(request.Project);

            var said = await new ProjectEvaluation(project, request).DatabaseAsync(
                cancellationToken
            );

            if (said == TargetDatabase.Unrecognized)
            {
                ProblemPresenter.Warn([
                    $"{TargetDatabases.PropertyName} of the project is not a value that there is (ORM564), so "
                        + "SQLite is not refused.",
                ]);
            }

            return said;
        }
        catch (CommandFailedException exception)
        {
            ProblemPresenter.Warn([
                $"{TargetDatabases.PropertyName} of the project was not read: {exception.Message}",
            ]);

            return TargetDatabase.Every;
        }
    }
}
