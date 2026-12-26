namespace Goodb.LanguageServer.Logging;

/// <summary>Where the server says what the user of the editor does not have to know, and who looks for a fault does.</summary>
internal interface IServerLog
{
    void Write(string message);
}
