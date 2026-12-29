using System;
using System.Collections.Generic;

namespace Goodb.SourceGeneration.Tests.DocumentationExamples;

/// <summary>
/// Extracts GoodbQL and GOML examples from a Markdown page along with their hidden
/// <c>&lt;!-- example:... --&gt;</c> context directives.
/// </summary>
internal sealed class DocumentationExampleParser
{
    private readonly string _page;
    private readonly List<DocumentationExample> _examples = [];
    private readonly List<string> _errors = [];
    private readonly Dictionary<string, ExampleSnippet> _named = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _definedLines = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedDefinitions = new(StringComparer.Ordinal);
    private readonly PendingDirectives _pending = new();

    private DocumentationExampleParser(string page) => _page = page;

    private void ReadAll(List<MarkdownBlock> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case HtmlCommentBlock comment:
                    HandleComment(comment);
                    break;

                case CodeFenceBlock fence:
                    HandleFence(fence);
                    break;

                default:
                    FlushDangling();
                    break;
            }
        }

        FlushDangling();

        foreach (var (name, lineNumber) in _definedLines)
        {
            if (!_usedDefinitions.Contains(name))
            {
                _errors.Add($"{_page}:{lineNumber}: unused example definition '{name}'.");
            }
        }
    }

    private void HandleComment(HtmlCommentBlock comment)
    {
        if (!comment.IsClosed)
        {
            _errors.Add($"{_page}:{comment.Line}: unclosed HTML comment.");
            FlushDangling();
            return;
        }

        if (TryExtractDirective(comment.Body, out var directiveText))
        {
            ApplyDirective(comment.Line, directiveText);
            return;
        }

        // A non-example comment between a directive and its fence breaks attachment.
        FlushDangling();
    }

    private void HandleFence(CodeFenceBlock fence)
    {
        if (!fence.IsClosed)
        {
            _errors.Add($"{_page}:{fence.Line}: unclosed code fence.");
            FlushDangling();
            return;
        }

        var normalizedLanguage = fence.Language.ToLowerInvariant();
        var kind = ClassifyLanguage(normalizedLanguage);

        if (kind is not { } exampleKind)
        {
            FlushDangling();
            return;
        }

        if (normalizedLanguage == "dql")
        {
            _errors.Add(
                $"{_page}:{fence.Line}: fence uses retired language '{fence.Language}'; use 'goql' instead."
            );
        }

        var example = new DocumentationExample(
            _page,
            fence.Line,
            normalizedLanguage,
            exampleKind,
            fence.Content,
            [.. _pending.Snippets],
            _pending.Wrap,
            new Dictionary<string, string>(_pending.Properties, StringComparer.Ordinal),
            new HashSet<string>(_pending.AllowedWarnings, StringComparer.Ordinal)
        );

        _examples.Add(example);

        if (_pending.BlockName is { } blockName)
        {
            var storedContent = _pending.Wrap is { } wrap
                ? wrap.Apply(fence.Content)
                : fence.Content;

            var snippet = new ExampleSnippet(
                exampleKind == DocumentationExampleKind.Goql ? SnippetKind.Goql : SnippetKind.Goml,
                FilePath: null,
                storedContent
            );

            if (!_named.TryAdd(blockName, snippet))
            {
                _errors.Add(
                    $"{_page}:{_pending.BlockNameLine}: duplicate example name '{blockName}'."
                );
            }
            else
            {
                _definedLines[blockName] = _pending.BlockNameLine;
            }
        }

        _pending.Clear();
    }

    private void ApplyDirective(int line, string directiveText)
    {
        var (header, body) = SplitHeaderAndBody(directiveText);
        var parts = header.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0)
        {
            _errors.Add($"{_page}:{line}: empty example directive.");
            return;
        }

        var verb = parts[0];

        switch (verb)
        {
            case "define":
                ApplyDefine(line, parts, body);
                break;

            case "name":
                ApplyName(line, parts, body);
                break;

            case "uses":
                ApplyUses(line, header, body);
                break;

            case "goql":
                ApplyInlineSnippet(line, SnippetKind.Goql, parts, body);
                break;

            case "goml":
                ApplyInlineSnippet(line, SnippetKind.Goml, parts, body);
                break;

            case "csharp":
                ApplyInlineSnippet(line, SnippetKind.CSharp, parts, body);
                break;

            case "wrap":
                ApplyWrap(line, body);
                break;

            case "property":
                ApplyProperty(line, header, body);
                break;

            case "allow-warning":
                ApplyAllowWarning(line, header, body);
                break;

            default:
                _errors.Add($"{_page}:{line}: unknown example directive 'example:{verb}'.");
                break;
        }
    }

    private void ApplyDefine(int line, string[] parts, string body)
    {
        if (parts.Length is < 3 or > 4)
        {
            _errors.Add(
                $"{_page}:{line}: 'example:define' requires '<name> <goql|goml|csharp> [path]'."
            );

            return;
        }

        var name = parts[1];
        var kind = ParseSnippetKind(parts[2]);

        if (kind is null)
        {
            _errors.Add($"{_page}:{line}: unknown snippet kind '{parts[2]}' in 'example:define'.");
            return;
        }

        var filePath = parts.Length == 4 ? parts[3] : null;

        if (filePath is not null && kind != SnippetKind.Goql)
        {
            _errors.Add(
                $"{_page}:{line}: explicit file path '{filePath}' is only supported for 'goql'."
            );

            return;
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            _errors.Add($"{_page}:{line}: 'example:define {name}' has an empty body.");
            return;
        }

        if (!_named.TryAdd(name, new ExampleSnippet(kind.Value, filePath, body + "\n")))
        {
            _errors.Add($"{_page}:{line}: duplicate example definition '{name}'.");
            return;
        }

        _definedLines[name] = line;
    }

    private void ApplyName(int line, string[] parts, string body)
    {
        if (parts.Length != 2 || !string.IsNullOrWhiteSpace(body))
        {
            _errors.Add($"{_page}:{line}: 'example:name' takes a single identifier.");
            return;
        }

        if (_pending.BlockName is not null)
        {
            _errors.Add($"{_page}:{line}: duplicate 'example:name' on the same block.");
            return;
        }

        _pending.RecordLine(line);
        _pending.BlockName = parts[1];
        _pending.BlockNameLine = line;
    }

    private void ApplyUses(int line, string header, string body)
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            _errors.Add($"{_page}:{line}: 'example:uses' must be a single line.");
            return;
        }

        var namesText = header["uses".Length..].Trim();
        var names = namesText.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);

        if (names.Length == 0)
        {
            _errors.Add($"{_page}:{line}: 'example:uses' requires at least one name.");
            return;
        }

        foreach (var name in names)
        {
            if (!_named.TryGetValue(name, out var snippet))
            {
                _errors.Add($"{_page}:{line}: unknown example declaration '{name}'.");
                continue;
            }

            _usedDefinitions.Add(name);
            _pending.RecordLine(line);
            _pending.Snippets.Add(snippet);
        }
    }

    private void ApplyInlineSnippet(int line, SnippetKind kind, string[] parts, string body)
    {
        var maxParts = kind == SnippetKind.Goql ? 2 : 1;

        if (parts.Length > maxParts)
        {
            _errors.Add($"{_page}:{line}: unexpected arguments on 'example:{parts[0]}'.");
            return;
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            _errors.Add($"{_page}:{line}: 'example:{parts[0]}' has an empty body.");
            return;
        }

        var filePath = parts.Length == 2 ? parts[1] : null;
        _pending.RecordLine(line);
        _pending.Snippets.Add(new ExampleSnippet(kind, filePath, body + "\n"));
    }

    private void ApplyWrap(int line, string body)
    {
        if (_pending.Wrap is not null)
        {
            _errors.Add($"{_page}:{line}: duplicate 'example:wrap' on the same block.");
            return;
        }

        if (!WrapTemplate.TryCreate(body, out var template, out var error))
        {
            _errors.Add($"{_page}:{line}: {error}");
            return;
        }

        _pending.RecordLine(line);
        _pending.Wrap = template;
    }

    private void ApplyProperty(int line, string header, string body)
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            _errors.Add($"{_page}:{line}: 'example:property' must be a single line.");
            return;
        }

        var assignment = header["property".Length..].Trim();
        var equals = assignment.IndexOf('=');

        if (equals <= 0 || equals == assignment.Length - 1)
        {
            _errors.Add($"{_page}:{line}: 'example:property' requires 'Name=Value'.");
            return;
        }

        var key = assignment[..equals].Trim();
        var value = assignment[(equals + 1)..].Trim();

        if (key.Length == 0 || value.Length == 0)
        {
            _errors.Add($"{_page}:{line}: 'example:property' requires 'Name=Value'.");
            return;
        }

        _pending.RecordLine(line);
        _pending.Properties[key] = value;
    }

    private void ApplyAllowWarning(int line, string header, string body)
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            _errors.Add($"{_page}:{line}: 'example:allow-warning' must be a single line.");
            return;
        }

        var ids = header["allow-warning".Length..]
            .Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);

        if (ids.Length == 0)
        {
            _errors.Add(
                $"{_page}:{line}: 'example:allow-warning' requires at least one diagnostic ID."
            );

            return;
        }

        _pending.RecordLine(line);

        foreach (var id in ids)
        {
            _pending.AllowedWarnings.Add(id);
        }
    }

    private void FlushDangling()
    {
        if (!_pending.HasAny)
        {
            return;
        }

        _errors.Add(
            $"{_page}:{_pending.FirstLine}: example directive is not followed by a goql or goml code block."
        );

        _pending.Clear();
    }

    public static ParsedDocumentationPage Parse(string page, string markdown)
    {
        var parser = new DocumentationExampleParser(page);
        parser.ReadAll(MarkdownBlockScanner.Scan(markdown));

        return new ParsedDocumentationPage(parser._examples, parser._errors);
    }

    private static DocumentationExampleKind? ClassifyLanguage(string language) =>
        language switch
        {
            "goql" or "goodbql" or "dql" => DocumentationExampleKind.Goql,
            "goml" => DocumentationExampleKind.Goml,
            _ => null,
        };

    private static SnippetKind? ParseSnippetKind(string value) =>
        value switch
        {
            "goql" => SnippetKind.Goql,
            "goml" => SnippetKind.Goml,
            "csharp" => SnippetKind.CSharp,
            _ => null,
        };

    private static (string Header, string Body) SplitHeaderAndBody(string text)
    {
        var newline = text.IndexOf('\n');

        return newline < 0
            ? (text.Trim(), string.Empty)
            : (text[..newline].Trim(), text[(newline + 1)..].TrimEnd());
    }

    private static bool TryExtractDirective(string commentBody, out string directiveText)
    {
        var trimmed = commentBody.Trim();

        if (trimmed.StartsWith("example:", StringComparison.Ordinal))
        {
            directiveText = trimmed["example:".Length..];
            return true;
        }

        directiveText = string.Empty;
        return false;
    }

    private sealed class PendingDirectives
    {
        public int FirstLine { get; private set; }

        public string? BlockName { get; set; }

        public int BlockNameLine { get; set; }

        public WrapTemplate? Wrap { get; set; }

        public List<ExampleSnippet> Snippets { get; } = [];

        public Dictionary<string, string> Properties { get; } = new(StringComparer.Ordinal);

        public HashSet<string> AllowedWarnings { get; } = new(StringComparer.Ordinal);

        public bool HasAny =>
            BlockName is not null
            || Wrap is not null
            || Snippets.Count > 0
            || Properties.Count > 0
            || AllowedWarnings.Count > 0;

        public void RecordLine(int line)
        {
            if (FirstLine == 0)
            {
                FirstLine = line;
            }
        }

        public void Clear()
        {
            FirstLine = 0;
            BlockName = null;
            BlockNameLine = 0;
            Wrap = null;
            Snippets.Clear();
            Properties.Clear();
            AllowedWarnings.Clear();
        }
    }
}
