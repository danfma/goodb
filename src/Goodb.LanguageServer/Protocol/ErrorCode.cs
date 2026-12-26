namespace Goodb.LanguageServer.Protocol;

/// <summary>The codes of JSON-RPC, and the one that LSP adds for a request that comes before <c>initialize</c>.</summary>
internal enum ErrorCode
{
    ParseError = -32700,
    InvalidRequest = -32600,
    MethodNotFound = -32601,
    InvalidParams = -32602,
    ServerNotInitialized = -32002,
}
