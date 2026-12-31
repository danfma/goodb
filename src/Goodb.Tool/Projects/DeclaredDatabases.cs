using System.Threading;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.Tool.CommandLine;
using Goodb.Tool.Presentation;

namespace Goodb.Tool.Projects;

/// <summary>The databases that the project at hand says its schema runs on (077, 095).</summary>
internal static class DeclaredDatabases
{
    /// <summary>
    /// What the project that was named says, or that of the current folder; null when there is none or it does not say
    /// them. One that cannot be read does not keep the files from being used.
    /// </summary>
    /// <param name="request">The project that was named.</param>
    /// <param name="consequence">What follows from not knowing them, to be told.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<TargetDatabase?> AtHandAsync(
        ProjectRequest request,
        string consequence,
        CancellationToken cancellationToken
    )
    {
        if (!request.IsGiven && !ProjectFile.IsInCurrentFolder())
        {
            return null;
        }

        try
        {
            var project = ProjectFile.From(request.Project);

            var said = await new ProjectEvaluation(project, request).DatabaseAsync(
                cancellationToken
            );

            if (said.Problem == DatabasesProblem.Unrecognized)
            {
                ProblemPresenter.Warn([
                    $"{TargetDatabases.PropertyName} of the project names a database that there is not (ORM564), so "
                        + $"{consequence}.",
                ]);
            }

            return said.Problem is DatabasesProblem.Missing or DatabasesProblem.Unrecognized
                ? null
                : said.Database;
        }
        catch (CommandFailedException exception)
        {
            ProblemPresenter.Warn([
                $"{TargetDatabases.PropertyName} of the project was not read: {exception.Message}",
            ]);

            return null;
        }
    }
}
