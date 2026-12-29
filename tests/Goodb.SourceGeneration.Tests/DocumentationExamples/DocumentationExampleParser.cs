using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Goodb.SourceGeneration.Tests.DocumentationExamples;

/// <summary>
/// Reads Markdown pages under <c>docs/</c> and extracts every GoodbQL and GOML code fence along with
/// any hidden <c>&lt;!-- example:... --&gt;</c> directives that declare what a partial block stands on.
/// </summary>
internal static partial class DocumentationExampleParser
{
    public const string BlockPlaceholder = "/* block */";

    public static ParsedDocumentationPage Parse(string page, string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var examples = new List<DocumentationExample>();
        var errors = new List<string>();
        var named = new Dictionary<string, ExampleSnippet>(StringComparer.Ordinal);
        var definedLines = new Dictionary<string, int>(StringComparer.Ordinal);
        var usedDefinitions = new HashSet<string>(StringComparer.Ordinal);
        var pending = new PendingDirectives();
        var index = 0;

        while (index < lines.Length)
        {
            var line = lines[index];

            if (string.IsNullOrWhiteSpace(line))
            {
                index += 1;
                continue;
            }

            if (TryReadHtmlComment(lines, index, out var commentBody, out var commentEnd))
            {
                var startLine = index + 1;

                if (TryExtractDirective(commentBody, out var directiveText))
                {
                    ApplyDirective(
                        page,
                        startLine,
                        directiveText,
                        named,
                        definedLines,
                        usedDefinitions,
                        pending,
                        errors
                    );
                }
                else if (pending.HasAny)
                {
                    // A non-example comment between a directive and its fence breaks attachment.
                    ReportDangling(page, pending, errors);
                }

                index = commentEnd + 1;
                continue;
            }

            if (TryReadFence(lines, index, out var fence, out var fenceEnd))
            {
                var fenceLine = index + 1;
                var kind = ClassifyLanguage(fence.Language);

                if (kind is { } exampleKind)
                {
                    if (fence.Language == "dql")
                    {
                        errors.Add(
                            $"{page}:{fenceLine}: fence uses retired language 'dql'; use 'goql' instead."
                        );
                    }

                    var example = BuildExample(
                        page,
                        fenceLine,
                        fence.Language,
                        exampleKind,
                        fence.Content,
                        pending
                    );

                    examples.Add(example);

                    if (pending.BlockName is { } blockName)
                    {
                        if (
                            !named.TryAdd(blockName, SnippetFromExample(exampleKind, fence.Content))
                        )
                        {
                            errors.Add(
                                $"{page}:{pending.FirstLine}: duplicate example name '{blockName}'."
                            );
                        }
                    }

                    pending.Clear();
                }
                else if (pending.HasAny)
                {
                    ReportDangling(page, pending, errors);
                }

                index = fenceEnd + 1;
                continue;
            }

            if (pending.HasAny)
            {
                ReportDangling(page, pending, errors);
            }

            index += 1;
        }

        if (pending.HasAny)
        {
            ReportDangling(page, pending, errors);
        }

        foreach (var (name, lineNumber) in definedLines)
        {
            if (!usedDefinitions.Contains(name))
            {
                errors.Add($"{page}:{lineNumber}: unused example definition '{name}'.");
            }
        }

        return new ParsedDocumentationPage(examples, errors);
    }

    private static DocumentationExample BuildExample(
        string page,
        int line,
        string language,
        DocumentationExampleKind kind,
        string content,
        PendingDirectives pending
    ) =>
        new(
            page,
            line,
            language,
            kind,
            content,
            [.. pending.Snippets],
            pending.WrapTemplate,
            new Dictionary<string, string>(pending.Properties, StringComparer.Ordinal),
            new HashSet<string>(pending.AllowedWarnings, StringComparer.Ordinal)
        );

    private static ExampleSnippet SnippetFromExample(
        DocumentationExampleKind kind,
        string content
    ) =>
        new(
            kind == DocumentationExampleKind.Goql ? SnippetKind.Goql : SnippetKind.Goml,
            FilePath: null,
            content
        );

    private static DocumentationExampleKind? ClassifyLanguage(string language) =>
        language switch
        {
            "goql" or "goodbql" or "dql" => DocumentationExampleKind.Goql,
            "goml" => DocumentationExampleKind.Goml,
            _ => null,
        };

    private static void ApplyDirective(
        string page,
        int line,
        string directiveText,
        Dictionary<string, ExampleSnippet> named,
        Dictionary<string, int> definedLines,
        HashSet<string> usedDefinitions,
        PendingDirectives pending,
        List<string> errors
    )
    {
        var (header, body) = SplitHeaderAndBody(directiveText);
        var parts = header.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0)
        {
            errors.Add($"{page}:{line}: empty example directive.");
            return;
        }

        var verb = parts[0];

        switch (verb)
        {
            case "define":
                ApplyDefine(page, line, parts, body, named, definedLines, errors);
                break;

            case "name":
                ApplyName(page, line, parts, body, pending, errors);
                break;

            case "uses":
                ApplyUses(page, line, header, body, named, usedDefinitions, pending, errors);
                break;

            case "goql":
                ApplyInlineSnippet(page, line, SnippetKind.Goql, parts, body, pending, errors);
                break;

            case "goml":
                ApplyInlineSnippet(page, line, SnippetKind.Goml, parts, body, pending, errors);
                break;

            case "csharp":
                ApplyInlineSnippet(page, line, SnippetKind.CSharp, parts, body, pending, errors);
                break;

            case "wrap":
                ApplyWrap(page, line, body, pending, errors);
                break;

            case "property":
                ApplyProperty(page, line, header, body, pending, errors);
                break;

            case "allow-warning":
                ApplyAllowWarning(page, line, header, body, pending, errors);
                break;

            default:
                errors.Add($"{page}:{line}: unknown example directive 'example:{verb}'.");
                break;
        }
    }

    private static void ApplyDefine(
        string page,
        int line,
        string[] parts,
        string body,
        Dictionary<string, ExampleSnippet> named,
        Dictionary<string, int> definedLines,
        List<string> errors
    )
    {
        if (parts.Length is < 3 or > 4)
        {
            errors.Add(
                $"{page}:{line}: 'example:define' requires '<name> <goql|goml|csharp> [path]'."
            );

            return;
        }

        var name = parts[1];
        var kind = ParseSnippetKind(parts[2]);

        if (kind is null)
        {
            errors.Add($"{page}:{line}: unknown snippet kind '{parts[2]}' in 'example:define'.");
            return;
        }

        var filePath = parts.Length == 4 ? parts[3] : null;

        if (filePath is not null && kind != SnippetKind.Goql)
        {
            errors.Add(
                $"{page}:{line}: explicit file path '{filePath}' is only supported for 'goql'."
            );

            return;
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            errors.Add($"{page}:{line}: 'example:define {name}' has an empty body.");
            return;
        }

        if (!named.TryAdd(name, new ExampleSnippet(kind.Value, filePath, body + "\n")))
        {
            errors.Add($"{page}:{line}: duplicate example definition '{name}'.");
            return;
        }

        definedLines[name] = line;
    }

    private static void ApplyName(
        string page,
        int line,
        string[] parts,
        string body,
        PendingDirectives pending,
        List<string> errors
    )
    {
        if (parts.Length != 2 || !string.IsNullOrWhiteSpace(body))
        {
            errors.Add($"{page}:{line}: 'example:name' takes a single identifier.");
            return;
        }

        if (pending.BlockName is not null)
        {
            errors.Add($"{page}:{line}: duplicate 'example:name' on the same block.");
            return;
        }

        pending.RecordLine(line);
        pending.BlockName = parts[1];
    }

    private static void ApplyUses(
        string page,
        int line,
        string header,
        string body,
        Dictionary<string, ExampleSnippet> named,
        HashSet<string> usedDefinitions,
        PendingDirectives pending,
        List<string> errors
    )
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            errors.Add($"{page}:{line}: 'example:uses' must be a single line.");
            return;
        }

        var namesText = header["uses".Length..].Trim();

        var names = namesText.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries).ToArray();

        if (names.Length == 0)
        {
            errors.Add($"{page}:{line}: 'example:uses' requires at least one name.");
            return;
        }

        pending.RecordLine(line);

        foreach (var name in names)
        {
            if (!named.TryGetValue(name, out var snippet))
            {
                errors.Add($"{page}:{line}: unknown example declaration '{name}'.");
                continue;
            }

            usedDefinitions.Add(name);
            pending.Snippets.Add(snippet);
        }
    }

    private static void ApplyInlineSnippet(
        string page,
        int line,
        SnippetKind kind,
        string[] parts,
        string body,
        PendingDirectives pending,
        List<string> errors
    )
    {
        var maxParts = kind == SnippetKind.Goql ? 2 : 1;

        if (parts.Length > maxParts)
        {
            errors.Add($"{page}:{line}: unexpected arguments on 'example:{parts[0]}'.");
            return;
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            errors.Add($"{page}:{line}: 'example:{parts[0]}' has an empty body.");
            return;
        }

        var filePath = parts.Length == 2 ? parts[1] : null;
        pending.RecordLine(line);
        pending.Snippets.Add(new ExampleSnippet(kind, filePath, body + "\n"));
    }

    private static void ApplyWrap(
        string page,
        int line,
        string body,
        PendingDirectives pending,
        List<string> errors
    )
    {
        if (pending.WrapTemplate is not null)
        {
            errors.Add($"{page}:{line}: duplicate 'example:wrap' on the same block.");
            return;
        }

        var first = body.IndexOf(BlockPlaceholder, StringComparison.Ordinal);

        if (first < 0)
        {
            errors.Add($"{page}:{line}: 'example:wrap' must contain '{BlockPlaceholder}'.");

            return;
        }

        var second = body.IndexOf(
            BlockPlaceholder,
            first + BlockPlaceholder.Length,
            StringComparison.Ordinal
        );

        if (second >= 0)
        {
            errors.Add(
                $"{page}:{line}: 'example:wrap' must contain '{BlockPlaceholder}' only once."
            );

            return;
        }

        pending.RecordLine(line);
        pending.WrapTemplate = body + "\n";
    }

    private static void ApplyProperty(
        string page,
        int line,
        string header,
        string body,
        PendingDirectives pending,
        List<string> errors
    )
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            errors.Add($"{page}:{line}: 'example:property' must be a single line.");
            return;
        }

        var assignment = header["property".Length..].Trim();
        var equals = assignment.IndexOf('=');

        if (equals <= 0 || equals == assignment.Length - 1)
        {
            errors.Add($"{page}:{line}: 'example:property' requires 'Name=Value'.");
            return;
        }

        var key = assignment[..equals].Trim();
        var value = assignment[(equals + 1)..].Trim();

        if (key.Length == 0 || value.Length == 0)
        {
            errors.Add($"{page}:{line}: 'example:property' requires 'Name=Value'.");
            return;
        }

        pending.RecordLine(line);
        pending.Properties[key] = value;
    }

    private static void ApplyAllowWarning(
        string page,
        int line,
        string header,
        string body,
        PendingDirectives pending,
        List<string> errors
    )
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            errors.Add($"{page}:{line}: 'example:allow-warning' must be a single line.");
            return;
        }

        var ids = header["allow-warning".Length..]
            .Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);

        if (ids.Length == 0)
        {
            errors.Add(
                $"{page}:{line}: 'example:allow-warning' requires at least one diagnostic ID."
            );

            return;
        }

        pending.RecordLine(line);

        foreach (var id in ids)
        {
            pending.AllowedWarnings.Add(id);
        }
    }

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

    private static bool TryReadHtmlComment(
        string[] lines,
        int startIndex,
        out string body,
        out int endIndex
    )
    {
        var first = lines[startIndex].TrimStart();

        if (!first.StartsWith("<!--", StringComparison.Ordinal))
        {
            body = string.Empty;
            endIndex = startIndex;
            return false;
        }

        var afterOpen = first["<!--".Length..];
        var sameLineClose = afterOpen.IndexOf("-->", StringComparison.Ordinal);

        if (sameLineClose >= 0)
        {
            body = afterOpen[..sameLineClose];
            endIndex = startIndex;
            return true;
        }

        var collected = new List<string> { afterOpen };

        for (var i = startIndex + 1; i < lines.Length; i++)
        {
            var closeAt = lines[i].IndexOf("-->", StringComparison.Ordinal);

            if (closeAt >= 0)
            {
                collected.Add(lines[i][..closeAt]);
                body = string.Join("\n", collected);
                endIndex = i;
                return true;
            }

            collected.Add(lines[i]);
        }

        body = string.Join("\n", collected);
        endIndex = lines.Length - 1;
        return true;
    }

    private static bool TryReadFence(
        string[] lines,
        int startIndex,
        out CodeFence fence,
        out int endIndex
    )
    {
        var match = FenceOpen().Match(lines[startIndex]);

        if (!match.Success)
        {
            fence = default;
            endIndex = startIndex;
            return false;
        }

        var indent = match.Groups[1].Value.Length;
        var marker = match.Groups[2].Value;
        var info = match.Groups[3].Value.Trim();
        var space = info.IndexOf(' ');
        var language = space >= 0 ? info[..space] : info;
        var body = new List<string>();
        var index = startIndex + 1;

        while (index < lines.Length && !IsFenceClose(lines[index], marker))
        {
            body.Add(StripIndent(lines[index], indent));
            index += 1;
        }

        fence = new CodeFence(language, string.Join("\n", body) + "\n");
        endIndex = index < lines.Length ? index : lines.Length - 1;
        return true;
    }

    private static bool IsFenceClose(string line, string marker)
    {
        var trimmed = line.Trim();

        return trimmed.Length >= marker.Length && trimmed.All(c => c == marker[0]);
    }

    private static string StripIndent(string line, int indent)
    {
        if (indent == 0 || line.Length == 0)
        {
            return line;
        }

        var removable = 0;

        while (removable < indent && removable < line.Length && line[removable] == ' ')
        {
            removable += 1;
        }

        return line[removable..];
    }

    private static void ReportDangling(string page, PendingDirectives pending, List<string> errors)
    {
        errors.Add(
            $"{page}:{pending.FirstLine}: example directive is not followed by a goql or goml code block."
        );

        pending.Clear();
    }

    [GeneratedRegex("^( *)(`{3,}|~{3,})(.*)$")]
    private static partial Regex FenceOpen();

    private readonly record struct CodeFence(string Language, string Content);

    private sealed class PendingDirectives
    {
        public int FirstLine { get; private set; }

        public string? BlockName { get; set; }

        public string? WrapTemplate { get; set; }

        public List<ExampleSnippet> Snippets { get; } = [];

        public Dictionary<string, string> Properties { get; } = new(StringComparer.Ordinal);

        public HashSet<string> AllowedWarnings { get; } = new(StringComparer.Ordinal);

        public bool HasAny =>
            BlockName is not null
            || WrapTemplate is not null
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
            WrapTemplate = null;
            Snippets.Clear();
            Properties.Clear();
            AllowedWarnings.Clear();
        }
    }
}
