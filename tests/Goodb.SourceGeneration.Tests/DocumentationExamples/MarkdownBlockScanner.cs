using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Goodb.SourceGeneration.Tests.DocumentationExamples;

internal abstract record MarkdownBlock(int Line);

internal sealed record HtmlCommentBlock(int Line, string Body, bool IsClosed) : MarkdownBlock(Line);

internal sealed record CodeFenceBlock(int Line, string Language, string Content, bool IsClosed)
    : MarkdownBlock(Line);

internal sealed record ProseLineBlock(int Line) : MarkdownBlock(Line);

/// <summary>
/// Scans a Markdown page into top-level HTML comments, fenced code blocks, and non-blank prose lines,
/// reporting whether each comment or fence was properly closed before end-of-file.
/// </summary>
internal static partial class MarkdownBlockScanner
{
    public static List<MarkdownBlock> Scan(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var blocks = new List<MarkdownBlock>();
        var index = 0;

        while (index < lines.Length)
        {
            if (string.IsNullOrWhiteSpace(lines[index]))
            {
                index += 1;
                continue;
            }

            if (TryReadHtmlComment(lines, index, out var comment, out var commentEnd))
            {
                blocks.Add(comment);
                index = commentEnd + 1;
                continue;
            }

            if (TryReadFence(lines, index, out var fence, out var fenceEnd))
            {
                blocks.Add(fence);
                index = fenceEnd + 1;
                continue;
            }

            blocks.Add(new ProseLineBlock(index + 1));
            index += 1;
        }

        return blocks;
    }

    private static bool TryReadHtmlComment(
        string[] lines,
        int startIndex,
        out HtmlCommentBlock block,
        out int endIndex
    )
    {
        var first = lines[startIndex].TrimStart();

        if (!first.StartsWith("<!--", StringComparison.Ordinal))
        {
            block = null!;
            endIndex = startIndex;
            return false;
        }

        var lineNumber = startIndex + 1;
        var afterOpen = first["<!--".Length..];
        var sameLineClose = afterOpen.IndexOf("-->", StringComparison.Ordinal);

        if (sameLineClose >= 0)
        {
            block = new HtmlCommentBlock(lineNumber, afterOpen[..sameLineClose], IsClosed: true);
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

                block = new HtmlCommentBlock(
                    lineNumber,
                    string.Join("\n", collected),
                    IsClosed: true
                );

                endIndex = i;
                return true;
            }

            collected.Add(lines[i]);
        }

        block = new HtmlCommentBlock(lineNumber, string.Join("\n", collected), IsClosed: false);
        endIndex = lines.Length - 1;
        return true;
    }

    private static bool TryReadFence(
        string[] lines,
        int startIndex,
        out CodeFenceBlock block,
        out int endIndex
    )
    {
        var match = FenceOpen().Match(lines[startIndex]);

        if (!match.Success)
        {
            block = null!;
            endIndex = startIndex;
            return false;
        }

        var lineNumber = startIndex + 1;
        var indent = match.Groups[1].Value.Length;
        var marker = match.Groups[2].Value;
        var info = match.Groups[3].Value.Trim();

        // CommonMark: backtick fence info strings cannot contain backticks (those are inline code spans).
        if (marker[0] == '`' && info.Contains('`'))
        {
            block = null!;
            endIndex = startIndex;
            return false;
        }

        var space = info.IndexOf(' ');
        var language = space >= 0 ? info[..space] : info;
        var body = new List<string>();
        var index = startIndex + 1;

        while (index < lines.Length && !IsFenceClose(lines[index], marker))
        {
            body.Add(StripIndent(lines[index], indent));
            index += 1;
        }

        var isClosed = index < lines.Length;

        block = new CodeFenceBlock(lineNumber, language, string.Join("\n", body) + "\n", isClosed);

        endIndex = isClosed ? index : lines.Length - 1;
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

    [GeneratedRegex("^( *)(`{3,}|~{3,})(.*)$")]
    private static partial Regex FenceOpen();
}
