using System.Collections.Generic;

namespace Goodb.SourceGeneration.Tests.DocumentationExamples;

internal enum DocumentationExampleKind
{
    Goql,
    Goml,
}

internal enum SnippetKind
{
    Goql,
    Goml,
    CSharp,
}

internal sealed record ExampleSnippet(SnippetKind Kind, string? FilePath, string Content);

internal sealed record DocumentationExample(
    string Page,
    int Line,
    string FenceLanguage,
    DocumentationExampleKind Kind,
    string Code,
    IReadOnlyList<ExampleSnippet> Snippets,
    string? WrapTemplate,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlySet<string> AllowedWarnings
);

internal sealed record ParsedDocumentationPage(
    IReadOnlyList<DocumentationExample> Examples,
    IReadOnlyList<string> Errors
);
