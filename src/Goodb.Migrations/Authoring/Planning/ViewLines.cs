using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>What takes the views of the migrations to those of the schema (099).</summary>
/// <param name="before">Those that the migrations give.</param>
/// <param name="after">Those that the schema declares, each after the ones that it reads.</param>
internal sealed class ViewLines(IReadOnlyList<ViewShape> before, IReadOnlyList<ViewShape> after)
{
    // A raw text over several lines holds the indentation of its lines.
    private const string RawText = "\"\"\"";

    /// <summary>Those that the schema has no more, those that read before those that are read.</summary>
    public IEnumerable<ViewShape> Dropped =>
        before.Where(x => !after.Any(y => IsSame(x, y))).Reverse();

    /// <summary>Those that are new, or say something else, each with its statement.</summary>
    public IEnumerable<(ViewShape View, IReadOnlyList<string> Lines)> Declared =>
        from view in after
        let known = before.FirstOrDefault(x => IsSame(x, view))
        where known is null || !known.Says(view)
        select (view, LinesOf(view, known is null ? "create" : "alter"));

    private static bool IsSame(ViewShape one, ViewShape other) =>
        one.Module == other.Module && one.Name == other.Name;

    private static IReadOnlyList<string> LinesOf(ViewShape view, string verb)
    {
        var table = DeclarationText.Table(view.Model);
        var head = table is null ? verb : $"{verb} {table}";

        return [$"{head} view {view.Name} {{", .. Body(view.Text), "}"];
    }

    // A text between two '"' may go over several lines too.
    private static bool HoldsLinesInAText(string text) =>
        text.Contains(RawText, StringComparison.Ordinal)
        || Lexer.Tokenize(text, out _).Any(x => x.Text.Contains('\n'));

    // As it stands in the schema, one step in from the statement, whatever its file indents it by.
    private static IEnumerable<string> Body(string text)
    {
        var lines = text.Split('\n').Select(x => x.TrimEnd('\r')).ToList();

        if (HoldsLinesInAText(text))
        {
            return lines.Select((x, i) => i == 0 ? "  " + x : x);
        }

        var indent = lines
            .Skip(1)
            .Where(x => x.Trim().Length > 0)
            .Select(x => x.Length - x.TrimStart().Length)
            .DefaultIfEmpty(0)
            .Min();

        return lines.Select(
            (x, i) => x.Trim().Length == 0 ? string.Empty : "  " + (i == 0 ? x : x[indent..])
        );
    }
}
