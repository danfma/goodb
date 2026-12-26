namespace Goodb.LanguageServer.Workspaces;

/// <summary>What waits for an analysis to be answered from.</summary>
internal interface ISnapshotQuestion
{
    /// <summary>Answers from the analysis of the last state that was handed over.</summary>
    void Answer(WorkspaceSnapshot snapshot);

    /// <summary>Says that answering failed.</summary>
    void Fail(Exception failure);
}
