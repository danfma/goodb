using System.Text;
using Goodb.SourceGeneration.Hovers;
using Goodb.SourceGeneration.Names;

namespace Goodb.LanguageServer.Requests.Hovers;

/// <summary>
/// A hover as the client shows it: the declaration, what it is, its type or columns, its comment and its method in C#.
/// What a file or a user wrote is never read as markdown.
/// </summary>
internal static class HoverText
{
    // What can start a markdown form, or end one.
    private const string Marks = "\\`*_{}[]<>()#+-.!|~&=";

    public static string Markdown(Hover hover) => Of(hover, isMarkdown: true);

    public static string Plain(Hover hover) => Of(hover, isMarkdown: false);

    private static string Of(Hover hover, bool isMarkdown)
    {
        var parts = new List<string>();

        if (hover.Declaration is { } declaration)
        {
            parts.Add(isMarkdown ? Fenced("goodbql", declaration) : declaration);
        }

        parts.Add(WhatIs(hover.Kind));

        if (hover.Type is { } type)
        {
            parts.Add($"Type: {Code(type, isMarkdown)}");
        }

        parts.AddRange(hover.Places.Select(x => Told(x, isMarkdown)));

        if (hover.Comment is { } comment)
        {
            parts.Add(isMarkdown ? Escaped(comment) : comment);
        }

        if (hover.Signature is { } signature)
        {
            parts.Add(isMarkdown ? Fenced("csharp", signature) : signature);
        }

        return string.Join("\n\n", parts);
    }

    private static string WhatIs(NameKind kind) =>
        kind switch
        {
            NameKind.Module => "module",
            NameKind.Group => "group of units",
            NameKind.Query => "query",
            NameKind.Mutation => "mutation",
            NameKind.Entity => "entity",
            NameKind.Trait => "trait",
            NameKind.Scalar => "scalar type",
            NameKind.Record => "record",
            NameKind.Alias => "alias of a type",
            NameKind.Member => "member",
            NameKind.Parameter => "parameter",
            NameKind.Let => "value of a let",
            NameKind.Binding => "result of a with",
            NameKind.AtomicBlock => "block of commands that are all or nothing",
            NameKind.JsonCast => "JSON value read",
            NameKind.InZone => "time on the clocks of a time zone",
            NameKind.ValueCast => "cast",
            NameKind.RowAlias => "alias of a row",
            NameKind.GroupAlias => "group of rows",
            NameKind.GroupKey => "group key",
            NameKind.ResultMember => "member of the result",
            NameKind.DatabaseFunction => "function of the database",
            NameKind.WrittenFunction => "function written where it is called",
            NameKind.ComputedMember => "computed member, written where it is read",
            NameKind.AggregateFunction => "aggregate function",
            NameKind.Function => "function of the language",
            NameKind.SessionValue => "session value",
            NameKind.Annotation => "annotation",
            NameKind.Rules => "rules of the entity",
            NameKind.Rule => "rule",
            // No file declares the other kinds, which have no hover.
            _ => throw new NotSupportedException($"Unknown kind of declaration: {kind}"),
        };

    private static string Told(MemberPlace place, bool isMarkdown)
    {
        var noun = place.Columns.Count == 1 ? "column" : "columns";
        var columns = string.Join(", ", place.Columns.Select(x => Code(x, isMarkdown)));
        var table = Code($"{place.Schema}.{place.Table}", isMarkdown);

        var type = place.ColumnType is { } written
            ? $", {Code(written, isMarkdown)} on PostgreSQL"
            : string.Empty;

        var told = $"{noun} {columns} of {table}{type}";

        var clause = place.ForeignKeyClause is { } foreignKey
            ? $" ({Code(foreignKey, isMarkdown)})"
            : string.Empty;

        return place.IsOfElements
            ? $"Held by {Code(place.Owner, isMarkdown)}: {told}{clause}"
            : char.ToUpperInvariant(told[0]) + told[1..] + clause;
    }

    // A span of code, whose fence is longer than any run of backticks in it.
    private static string Code(string text, bool isMarkdown)
    {
        if (!isMarkdown)
        {
            return text;
        }

        var line = text.ReplaceLineEndings(" ");
        var fence = new string('`', LongestBackticks(line) + 1);
        var pad = line.StartsWith('`') || line.EndsWith('`') ? " " : string.Empty;

        return fence + pad + line + pad + fence;
    }

    private static string Fenced(string language, string text)
    {
        var fence = new string('`', Math.Max(3, LongestBackticks(text) + 1));

        return $"{fence}{language}\n{text}\n{fence}";
    }

    private static int LongestBackticks(string text)
    {
        var (longest, run) = (0, 0);

        foreach (var c in text)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    // Each line is one of the text, and none begins a block of markdown: the spaces that would indent code are cut.
    private static string Escaped(string text)
    {
        var escaped = new StringBuilder(text.Length);

        foreach (var (index, line) in text.ReplaceLineEndings("\n").Split('\n').Index())
        {
            escaped.Append(index == 0 ? string.Empty : "  \n");

            foreach (var c in line.TrimStart())
            {
                if (Marks.Contains(c, StringComparison.Ordinal))
                {
                    escaped.Append('\\');
                }

                escaped.Append(c);
            }
        }

        return escaped.ToString();
    }
}
