using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Sessions;

/// <summary>
/// A request of the typed text whose document no analysis has yet: it waits for the diagnosis of what was handed over,
/// and then for the thread of the typed text, which alone answers it.
/// </summary>
internal sealed class AfterAnalysis(TypedTextRequest request, TypedTextThread typing)
    : ISnapshotQuestion
{
    public TypedTextRequest Request => request;

    public void Answer(WorkspaceSnapshot snapshot) => typing.Ask(request);

    public void Fail(Exception failure) => request.Fail(failure);
}
