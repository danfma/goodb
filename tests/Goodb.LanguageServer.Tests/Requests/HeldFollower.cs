using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Requests;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Tests.Requests;

/// <summary>A request that nobody makes, which keeps the diagnosis busy when it is told to.</summary>
internal sealed class HeldFollower : ILanguageRequest, ISnapshotFollower, IDisposable
{
    private readonly SemaphoreSlim _held = new(0);
    private readonly SemaphoreSlim _isHeld = new(0);

    private volatile bool _holds;

    public string Method => "test/held";

    public void Announce(Utf8JsonWriter capabilities) =>
        capabilities.WriteBoolean("testHeldProvider"u8, true);

    public IDocumentQuestion Read(
        DocumentUri document,
        JsonValue parameters,
        PositionEncoding encoding
    ) => throw new NotSupportedException("Nobody asks for it.");

    /// <summary>Has the next analysis held.</summary>
    public void Hold() => _holds = true;

    /// <summary>Waits until an analysis is held.</summary>
    public Task<bool> IsHeld() => _isHeld.WaitAsync(TimeSpan.FromSeconds(30));

    public void LetGo() => _held.Release();

    public void Follow(WorkspaceSnapshot snapshot, MessageWriter client)
    {
        if (!_holds)
        {
            return;
        }

        _holds = false;
        _isHeld.Release();
        _held.Wait(TimeSpan.FromSeconds(30));
    }

    public void Dispose()
    {
        _held.Dispose();
        _isHeld.Dispose();
    }
}
