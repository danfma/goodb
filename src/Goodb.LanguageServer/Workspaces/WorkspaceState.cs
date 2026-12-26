using Goodb.LanguageServer.Documents;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>What there is to diagnose at one moment. A change makes another.</summary>
/// <param name="Open">The documents that the client has open.</param>
/// <param name="Closed">The documents that were closed since the last state that was diagnosed.</param>
/// <param name="Changed">What the client told of the disk since then: files and folders.</param>
/// <param name="DiskRevision">Another number when anything on the disk may have changed, and nobody told what.</param>
/// <param name="Openings">Another number when a document was opened or closed.</param>
internal sealed record WorkspaceState(
    IReadOnlyList<Document> Open,
    IReadOnlyList<DocumentUri> Closed,
    IReadOnlyList<DiskChange> Changed,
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

    public WorkspaceState WithChanged(IReadOnlyList<DiskChange> changed) =>
        changed.Count == 0 ? this : this with { Changed = [.. Changed.Union(changed)] };

    public WorkspaceState WithChangedDisk() => this with { DiskRevision = DiskRevision.Next() };

    public WorkspaceState Reopened() => this with { Openings = Openings.Next() };

    /// <summary>The state from which the next one starts, once this one was handed over to be diagnosed.</summary>
    public WorkspaceState HandedOver() =>
        Closed.Count == 0 && Changed.Count == 0 ? this : this with { Closed = [], Changed = [] };

    /// <summary>This state in place of an earlier one that is not going to be diagnosed, or was given up.</summary>
    public WorkspaceState InPlaceOf(WorkspaceState passedOver) =>
        passedOver.Closed.Count == 0 && passedOver.Changed.Count == 0
            ? this
            : this with
            {
                Closed = [.. passedOver.Closed.Union(Closed)],
                Changed = [.. passedOver.Changed.Union(Changed)],
            };
}
