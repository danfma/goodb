using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Hovers;

/// <summary>A declaration as its file writes it.</summary>
/// <param name="Text">The text, without the indentation of its first line.</param>
/// <param name="Comment">The comments directly above it, without their marks.</param>
internal sealed record WrittenDeclaration(string Text, string? Comment)
{
    /// <summary>
    /// The declaration of the name at <paramref name="name"/>, which the parsers find by reading its file again: a
    /// check keeps no text of the files that nothing asks about.
    /// </summary>
    public static WrittenDeclaration? Of(
        LocationInfo name,
        string text,
        NamingConvention convention
    )
    {
        var path = name.FilePath;
        var index = new NameIndex(keepsDeclarations: true);
        index.Read(path, text);

        var file = FileDeclarations.Read(path, text);
        var names = ProjectNames.Resolve([file]).Of(path);
        var said = new ParserNames(index, path, file.ModuleName);
        SchemaReader.ReadBesideUnits(path, text, convention, names, said);
        UnitParser.Parse(path, text, names.Module, said);

        if (index.DeclarationOf(name) is not { } span || span.End > text.Length)
        {
            return null;
        }

        var lineStart = LineStartBefore(text, span.Start);
        var indentation = text.Substring(lineStart, span.Start - lineStart);
        var isAlone = string.IsNullOrWhiteSpace(indentation);
        var written = text.Substring(span.Start, span.Length);

        return new WrittenDeclaration(
            isAlone ? Outdented(written, indentation) : written,
            isAlone ? CommentAbove(text, lineStart) : null
        );
    }

    private static int LineStartBefore(string text, int index)
    {
        while (index > 0 && !CSharpLexicalRules.IsNewLine(text[index - 1]))
        {
            index--;
        }

        return index;
    }

    private static string Outdented(string written, string indentation)
    {
        var lines = Lines(written);

        for (var i = 1; i < lines.Length; i++)
        {
            lines[i] = lines[i].StartsWith(indentation, System.StringComparison.Ordinal)
                ? lines[i].Substring(indentation.Length)
                : lines[i];
        }

        return string.Join("\n", lines);
    }

    // The comment lines that end where the declaration's line begins, with no blank line between.
    private static string? CommentAbove(string text, int lineStart)
    {
        var lines = Lines(text.Substring(0, lineStart));
        var comment = new List<string>();
        var isInBlock = false;
        var beforeBlock = 0;

        // The last piece is what stands before the declaration on its own line.
        for (var i = lines.Length - 2; i >= 0; i--)
        {
            var line = lines[i].Trim();

            if (isInBlock)
            {
                // A comment that opens after code is that code's, with every line of it.
                if (line.IndexOf("/*", System.StringComparison.Ordinal) > 0)
                {
                    comment.RemoveRange(beforeBlock, comment.Count - beforeBlock);
                    break;
                }

                isInBlock = !line.StartsWith("/*", System.StringComparison.Ordinal);
                comment.Add(isInBlock ? line.TrimStart('*').Trim() : line.Substring(2).Trim());
            }
            else if (line.StartsWith("//", System.StringComparison.Ordinal))
            {
                comment.Add(line.TrimStart('/').Trim());
            }
            else if (line.StartsWith("#", System.StringComparison.Ordinal))
            {
                comment.Add(line.TrimStart('#').Trim());
            }
            else if (line.EndsWith("*/", System.StringComparison.Ordinal))
            {
                var body = line.Substring(0, line.Length - 2);
                var opening = body.LastIndexOf("/*", System.StringComparison.Ordinal);

                // A comment that follows code is that code's.
                if (opening > 0)
                {
                    break;
                }

                isInBlock = opening < 0;
                beforeBlock = comment.Count;

                comment.Add(
                    opening == 0 ? body.Substring(2).Trim() : body.TrimStart().TrimStart('*').Trim()
                );
            }
            else
            {
                break;
            }
        }

        comment.Reverse();
        var said = string.Join("\n", comment).Trim();

        return said.Length == 0 ? null : said;
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n").Split('\n', '\r');
}
