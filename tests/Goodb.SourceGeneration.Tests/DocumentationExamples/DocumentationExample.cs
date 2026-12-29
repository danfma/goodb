using System;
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

internal readonly record struct WrapTemplate
{
    private const string Placeholder = "/* block */";

    private readonly string _template;

    private WrapTemplate(string template) => _template = template;

    public static bool TryCreate(string body, out WrapTemplate template, out string error)
    {
        var first = body.IndexOf(Placeholder, StringComparison.Ordinal);

        if (first < 0)
        {
            template = default;
            error = $"'example:wrap' must contain '{Placeholder}'.";
            return false;
        }

        var second = body.IndexOf(
            Placeholder,
            first + Placeholder.Length,
            StringComparison.Ordinal
        );

        if (second >= 0)
        {
            template = default;
            error = $"'example:wrap' must contain '{Placeholder}' only once.";
            return false;
        }

        template = new WrapTemplate(body + "\n");
        error = string.Empty;
        return true;
    }

    public string Apply(string code)
    {
        if (_template is null)
        {
            throw new InvalidOperationException("WrapTemplate must be created with TryCreate.");
        }

        return _template.Replace(Placeholder, code.TrimEnd('\n'), StringComparison.Ordinal);
    }
}

internal sealed record ExampleSnippet(SnippetKind Kind, string? FilePath, string Content);

internal sealed record DocumentationExample(
    string Page,
    int Line,
    string FenceLanguage,
    DocumentationExampleKind Kind,
    string Code,
    IReadOnlyList<ExampleSnippet> Snippets,
    WrapTemplate? Wrap,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlySet<string> AllowedWarnings
);

internal sealed record ParsedDocumentationPage(
    IReadOnlyList<DocumentationExample> Examples,
    IReadOnlyList<string> Errors
);
