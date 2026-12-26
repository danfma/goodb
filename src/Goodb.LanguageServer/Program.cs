using Goodb.LanguageServer;

// Nothing is disposed: other threads may be reading and writing when the session ends, and they end with the process.
var isGoodbye = LanguageServerHost.Run(Console.OpenStandardInput(), Console.OpenStandardOutput());

return isGoodbye ? 0 : 1;
