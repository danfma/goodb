using Goodb.LanguageServer.Logging;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>Calls the front end of GoodbQL. A failure of it over one text does not end the server.</summary>
internal sealed class AnalysisGuard(IServerLog log)
{
    /// <summary>What <paramref name="analyze"/> gives, or what <paramref name="onFailure"/> makes of its failure.</summary>
    /// <param name="path">What is analyzed: a file, or the folder of a project.</param>
    /// <param name="analyze">The call.</param>
    /// <param name="onFailure">Takes the diagnostic that says so in <paramref name="path"/>.</param>
    /// <exception cref="OperationCanceledException">The call was given up.</exception>
    public T Run<T>(string path, Func<T> analyze, Func<DiagnosticInfo, T> onFailure)
    {
        try
        {
            return analyze();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            log.Write($"{path}: {exception}");

            return onFailure(AnalysisFailure.Of(path, exception));
        }
    }
}
