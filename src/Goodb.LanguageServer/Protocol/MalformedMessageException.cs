namespace Goodb.LanguageServer.Protocol;

/// <summary>A message lacks what its method needs, or has it in another form.</summary>
internal sealed class MalformedMessageException(string reason) : Exception(reason);
