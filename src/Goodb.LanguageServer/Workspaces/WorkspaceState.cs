using Goodb.LanguageServer.Documents;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>What there is to diagnose at one moment. A change makes another.</summary>
/// <param name="Open">The documents that the client has open.</param>
/// <param name="Closed">The documents that were closed since the last state that was diagnosed.</param>
/// <param name="DiskRevision">Another number when a file of a project may have changed on the disk.</param>
internal sealed record WorkspaceState(
    IReadOnlyList<Document> Open,
    IReadOnlyList<DocumentUri> Closed,
    DiskRevision DiskRevision
)
{
    public static readonly WorkspaceState Empty = new([], [], DiskRevision.First);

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

    /// <summary>The state from which the next one starts, once this one was handed over to be diagnosed.</summary>
    public WorkspaceState HandedOver() => Closed.Count == 0 ? this : this with { Closed = [] };

    /// <summary>This state in place of an earlier one that is not going to be diagnosed.</summary>
    public WorkspaceState InPlaceOf(WorkspaceState passedOver) =>
        passedOver.Closed.Count == 0
            ? this
            : this with
            {
                Closed = [.. passedOver.Closed.Union(Closed)],
            };

    public WorkspaceState WithChangedDisk() => this with { DiskRevision = DiskRevision.Next() };
}
