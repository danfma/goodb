using Goodb.LanguageServer;

// The streams are not disposed: other threads may be reading and writing when the session ends, and end with the process.
var isGoodbye = LanguageServerHost.Run(Console.OpenStandardInput(), Console.OpenStandardOutput());

return isGoodbye ? 0 : 1;
