using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Documentation;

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
    ) => In(name.FilePath, text, convention)(name);

    /// <summary>The declarations of one file, which is read once however many of them are asked for.</summary>
    public static System.Func<LocationInfo, WrittenDeclaration?> In(
        string path,
        string text,
        NamingConvention convention
    )
    {
        var index = new NameIndex(keepsDeclarations: true);
        index.Read(path, text);

        var file = FileDeclarations.Read(path, text);
        var names = WithModulesItWrites(ProjectNames.Resolve([file]).Of(path), file);
        var said = new ParserNames(index, path, file.ModuleName);
        SchemaReader.ReadBesideUnits(path, text, convention, names, FileImports.None, said);
        var readsUnits = false;

        return name =>
        {
            // The units, which cost the most to read, only for what the schema side does not declare.
            if (!readsUnits && index.DeclarationOf(name) is null)
            {
                UnitParser.Parse(path, text, names.Module, said);
                readsUnits = true;
            }

            return index.DeclarationOf(name) is { } span && span.End <= text.Length
                ? At(text, span)
                : null;
        };
    }

    // A file that is read alone knows no other module, and without them 'module.Name' is read as no name. A type is
    // written with a capital, which a member of a row is not.
    private static FileNames WithModulesItWrites(FileNames names, FileDeclarations file)
    {
        var written = file
            .Mentions.Select(QualifiedTypeName.Parse)
            .Where(x => x.Module is not null && x.Name.Length > 0 && char.IsUpper(x.Name[0]))
            .Select(x => x.Module!);

        return names with
        {
            Module = names.Module with
            {
                Modules = new EquatableArray<string>([
                    .. names.Module.Modules.Concat(written).Distinct(),
                ]),
            },
        };
    }

    private static WrittenDeclaration At(string text, TextSpan span)
    {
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

    // The comments that end where the declaration's line begins, with no blank line between them.
    private static string? CommentAbove(string text, int lineStart)
    {
        var comments = CommentsBefore(text, lineStart);
        var above = new List<(int Start, int End)>();
        var position = lineStart;

        for (var i = comments.Count - 1; i >= 0 && IsGap(text, comments[i].End, position); i--)
        {
            above.Add(comments[i]);
            position = comments[i].Start;
        }

        // What follows code on its line is that code's.
        while (above.Count > 0 && !IsFirstOfItsLine(text, above[above.Count - 1].Start))
        {
            above.RemoveAt(above.Count - 1);
        }

        above.Reverse();

        var said = string.Join(
                "\n",
                above.Select(x => WithoutMarks(text.Substring(x.Start, x.End - x.Start)))
            )
            .Trim();

        return said.Length == 0 ? null : said;
    }

    // Where each comment starts and ends, as the lexer tells them from the texts that hold their marks.
    private static List<(int Start, int End)> CommentsBefore(string text, int limit)
    {
        var comments = new List<(int Start, int End)>();

        for (var i = 0; i < limit; i++)
        {
            var next = i + 1 < text.Length ? text[i + 1] : '\0';

            if (text[i] == '"')
            {
                for (i++; i < text.Length && text[i] != '"'; i++)
                {
                    i += text[i] == '\\' ? 1 : 0;
                }
            }
            else if (text[i] == '#' || (text[i] == '/' && next == '/'))
            {
                var start = i;

                while (i < text.Length && !CSharpLexicalRules.IsNewLine(text[i]))
                {
                    i++;
                }

                comments.Add((start, i));
                i--;
            }
            else if (text[i] == '/' && next == '*')
            {
                var close = text.IndexOf("*/", i + 2, System.StringComparison.Ordinal);
                var end = close < 0 ? text.Length : close + 2;
                comments.Add((i, end));
                i = end - 1;
            }
        }

        return comments;
    }

    // Blanks with at most one end of a line: a blank line parts a comment from what follows.
    private static bool IsGap(string text, int start, int end)
    {
        var between = text.Substring(start, end - start);

        return string.IsNullOrWhiteSpace(between) && Lines(between).Length <= 2;
    }

    private static bool IsFirstOfItsLine(string text, int index)
    {
        var lineStart = LineStartBefore(text, index);

        return string.IsNullOrWhiteSpace(text.Substring(lineStart, index - lineStart));
    }

    private static string WithoutMarks(string comment)
    {
        if (!comment.StartsWith("/*", System.StringComparison.Ordinal))
        {
            return comment.TrimStart(comment[0]).Trim();
        }

        var isClosed =
            comment.Length >= 4 && comment.EndsWith("*/", System.StringComparison.Ordinal);

        var body = comment.Substring(2, comment.Length - (isClosed ? 4 : 2));

        return string.Join("\n", Lines(body).Select(x => x.Trim().TrimStart('*').Trim())).Trim();
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n").Split('\n', '\r');
}
