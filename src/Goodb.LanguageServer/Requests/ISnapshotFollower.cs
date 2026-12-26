using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Sessions;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Requests;

/// <summary>
/// A request whose answers a later analysis can make stale: of the same document, when another one changes what it
/// means.
/// </summary>
internal interface ISnapshotFollower
{
    /// <summary>Looks at each analysis, on the thread that answers, and tells the client what it has to ask again.</summary>
    void Follow(WorkspaceSnapshot snapshot, ClientAgreement agreement, MessageWriter client);
}
