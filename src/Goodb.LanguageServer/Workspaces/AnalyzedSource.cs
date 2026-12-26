using Goodb.LanguageServer.Documents;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>A document with entities and units as an analysis read it, with what that analysis knows of its project.</summary>
/// <param name="Document">The state of the document that was analyzed.</param>
/// <param name="Path">The path that the library was given it by.</param>
/// <param name="Project">What is known of the project; <see langword="null"/> when the library failed over it.</param>
/// <param name="Names">What the names of the files of the project name; empty when the library failed over it.</param>
internal sealed record AnalyzedSource(
    Document Document,
    string Path,
    CheckedProject? Project,
    NameIndex Names
);
