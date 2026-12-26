using Goodb.LanguageServer.Documents;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>What there is to diagnose at one moment. A change makes another.</summary>
/// <param name="Open">The documents that the client has open.</param>
/// <param name="Closed">The documents that were closed since the last state that was diagnosed.</param>
/// <param name="Moved">
/// What came to the disk or left it since then and is not a file that is read by its name: a folder, maybe.
/// </param>
/// <param name="DiskRevision">Another number when a file of a project may have changed on the disk.</param>
/// <param name="Openings">Another number when a document was opened or closed.</param>
internal sealed record WorkspaceState(
    IReadOnlyList<Document> Open,
    IReadOnlyList<DocumentUri> Closed,
    IReadOnlyList<DocumentUri> Moved,
    Revision DiskRevision,
    Revision Openings
)
{
    public static readonly WorkspaceState Empty = new([], [], [], Revision.First, Revision.First);

    public Document? Find(DocumentUri uri) => Open.FirstOrDefault(x => x.Uri == uri);

    /// <summary>With a document that was opened, or the state that an edit gave it.</summary>
    public WorkspaceState With(Document document) =>
        this with
        {
            Open = [.. Open.Where(x => x.Uri != document.Uri), document],
        };

    public WorkspaceState Without(DocumentUri uri) =>
        this with
        {
            Open = [.. Open.Where(x => x.Uri != uri)],
            Closed = [.. Closed.Append(uri).Distinct()],
        };

    public WorkspaceState WithMoved(IReadOnlyList<DocumentUri> moved) =>
        moved.Count == 0 ? this : this with { Moved = [.. Moved.Union(moved)] };

    public WorkspaceState WithChangedDisk() => this with { DiskRevision = DiskRevision.Next() };

    public WorkspaceState Reopened() => this with { Openings = Openings.Next() };

    /// <summary>The state from which the next one starts, once this one was handed over to be diagnosed.</summary>
    public WorkspaceState HandedOver() =>
        Closed.Count == 0 && Moved.Count == 0 ? this : this with { Closed = [], Moved = [] };

    /// <summary>This state in place of an earlier one that is not going to be diagnosed, or was given up.</summary>
    public WorkspaceState InPlaceOf(WorkspaceState passedOver) =>
        passedOver.Closed.Count == 0 && passedOver.Moved.Count == 0
            ? this
            : this with
            {
                Closed = [.. passedOver.Closed.Union(Closed)],
                Moved = [.. passedOver.Moved.Union(Moved)],
            };
}
