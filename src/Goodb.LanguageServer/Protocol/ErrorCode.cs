namespace Goodb.LanguageServer.Protocol;

/// <summary>The codes of JSON-RPC, and those that LSP adds.</summary>
internal enum ErrorCode
{
    ParseError = -32700,
    InvalidRequest = -32600,
    MethodNotFound = -32601,
    InvalidParams = -32602,
    ServerNotInitialized = -32002,
    InternalError = -32603,
    RequestCancelled = -32800,
    ContentModified = -32801,
}
