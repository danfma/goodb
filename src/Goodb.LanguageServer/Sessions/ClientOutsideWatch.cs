using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Sessions;

/// <summary>Asks the client, by a registration of its own for each folder, with a pattern relative to it.</summary>
internal sealed class ClientOutsideWatch(MessageWriter client) : IOutsideWatch
{
    private int _asked;

    public void WatchProject(string folder) => WatchedFiles.AskForProject(client, NextId(), folder);

    public void WatchSharedFile(string folder) =>
        WatchedFiles.AskForSharedFile(client, NextId(), folder);

    private string NextId() => $"{WatchedFiles.RequestName}-{++_asked}";
}
