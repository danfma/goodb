using Goodb.LanguageServer.Documents;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>Something that changed on the disk, as the client tells of it.</summary>
/// <param name="Uri">A file, or a folder.</param>
/// <param name="HasMoved">Whether it came or went, and did not only change.</param>
internal sealed record DiskChange(DocumentUri Uri, bool HasMoved);
