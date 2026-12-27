using Goodb.LanguageServer.Documents;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>A document with entities and units as an analysis read it, with what that analysis knows of its project.</summary>
/// <param name="Document">The state of the document that was analyzed.</param>
/// <param name="Path">The path that the library was given it by.</param>
/// <param name="Project">What is known of the project; <see langword="null"/> when the library failed over it.</param>
/// <param name="Names">What the names of the files of the project name; empty when the library failed over it.</param>
/// <param name="Files">The files of the project as they were read, by the path that the library was given them by.</param>
/// <param name="Settings">What the build says of the project.</param>
internal sealed record AnalyzedSource(
    Document Document,
    string Path,
    CheckedProject? Project,
    NameIndex Names,
    IReadOnlyDictionary<string, Document> Files,
    ProjectSettings Settings
)
{
    /// <summary>The naming convention of the project.</summary>
    public NamingConvention Naming => Settings.Naming;

    /// <summary>The name written at a place of the document.</summary>
    public Name? NameAt(TextPosition position, PositionEncoding encoding) =>
        Names.At(Path, Document.Text.OffsetOf(position, encoding));

    /// <summary>The text of a file of the project as it was read.</summary>
    public string? TextOf(string path) =>
        Files.TryGetValue(path, out var file) ? file.Text.Content : null;
}
