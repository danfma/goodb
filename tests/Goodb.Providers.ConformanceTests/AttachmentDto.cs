namespace Goodb.Providers.ConformanceTests;

/// <summary>A record of the user that a query of <c>Bytes</c> fills (054).</summary>
public sealed record AttachmentDto(byte[] Content, byte[]? Preview);
