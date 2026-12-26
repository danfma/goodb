using Goodb.LanguageServer.Projects;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>Diagnoses the workspace, and tells of what changed.</summary>
internal sealed class WorkspaceDiagnosis(
    IProjectStore store,
    AnalysisGuard guard,
    IDiagnosticAudience audience,
    DiskSight sight
)
{
    private readonly Workspace _workspace = new(store, guard, sight);
    private readonly ShownDiagnostics _shown = new(audience);

    /// <returns>What the analysis found.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled, and nothing was told.</exception>
    public WorkspaceSnapshot Run(WorkspaceState state, CancellationToken cancellationToken)
    {
        var snapshot = _workspace.Analyze(state, cancellationToken);

        // What was found is of an older text when an edit came meanwhile.
        cancellationToken.ThrowIfCancellationRequested();
        _shown.Show(snapshot.Diagnoses);

        return snapshot;
    }

    /// <summary>Forgets what it keeps between two states, but not what the audience was told.</summary>
    public void StartOver() => _workspace.StartOver();
}
