namespace Goodb.LanguageServer.Sessions;

/// <summary>What the client may ask for next.</summary>
internal enum SessionStage
{
    /// <summary>Only <c>initialize</c>.</summary>
    Started,

    /// <summary>Anything.</summary>
    Initialized,

    /// <summary>Only <c>exit</c>, after <c>shutdown</c>.</summary>
    ShutDown,
}
