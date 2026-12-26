using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Requests;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Tests.Requests;

/// <summary>A request of the tests whose look at each analysis fails.</summary>
internal sealed class ThrowingFollower : ILanguageRequest, ISnapshotFollower
{
    public string Method => "test/follow";

    public void Announce(Utf8JsonWriter capabilities) { }

    public IDocumentQuestion Read(
        DocumentUri document,
        JsonValue parameters,
        PositionEncoding encoding
    ) => throw new NotSupportedException("It is never asked.");

    public void Follow(WorkspaceSnapshot snapshot, MessageWriter client) =>
        throw new InvalidOperationException("asked to fail");
}
