using System;
using System.Collections.Generic;
using System.Linq;

namespace Goodb.Migrations.Authoring.Writing;

/// <summary>One change of a block, with the lines of comment over it and the one beside it.</summary>
/// <param name="Code">The change, or what of it stands before the annotations of its member.</param>
/// <param name="Comments">The lines of comment over it.</param>
/// <param name="Aside">The comment beside it.</param>
internal sealed record ChangeLine(
    string Code,
    IReadOnlyList<string>? Comments = null,
    string? Aside = null
) : IWrittenLines
{
    // The column that the comments beside the changes start at.
    private const int AsideColumn = 21;

    // A member is one line while it has at most this many columns (038).
    private const int LineWidth = 100;

    // What the lines of the annotations after the first are indented by.
    private const string Continuation = "  ";

    /// <summary>The annotations of a member, which may go on lines of their own.</summary>
    private IReadOnlyList<string> Annotations { get; init; } = [];

    /// <summary>What follows them.</summary>
    private string Ending { get; init; } = string.Empty;

    /// <summary>A change that writes a member.</summary>
    /// <param name="verb">What is done to it, or none where a member is declared.</param>
    /// <param name="member">The member.</param>
    /// <param name="ending">What follows its annotations, with the <c>;</c>.</param>
    /// <param name="comments">The lines of comment over it.</param>
    public static ChangeLine Writing(
        string? verb,
        MemberText member,
        string ending = ";",
        IReadOnlyList<string>? comments = null
    ) =>
        new(verb is null ? member.Signature : $"{verb} {member.Signature}", comments)
        {
            Annotations = member.Annotations,
            Ending = ending,
        };

    /// <summary>A comment ends with its line, so nothing in it may end one.</summary>
    public static string OneLine(string text) => text.ReplaceLineEndings(" ");

    public IEnumerable<string> Lines(int indent) =>
        (Comments ?? [])
            .Select(x => "// " + OneLine(x))
            .Concat(CodeLines(indent))
            .Where(x => x.Length > 0);

    private List<string> CodeLines(int indent)
    {
        var whole = string.Join(" ", Annotations.Prepend(Code)) + Ending;

        if (Annotations.Count < 2 || indent + whole.Length <= LineWidth)
        {
            return [WithAside(whole)];
        }

        var wrapped = Annotations
            .Skip(1)
            .Select(x => Continuation + x)
            .Prepend($"{Code} {Annotations[0]}")
            .ToList();

        // Beside the line that names the change.
        wrapped[0] = WithAside(wrapped[0]);
        wrapped[^1] += Ending;

        return wrapped;
    }

    private string WithAside(string line) =>
        Aside is null
            ? line
            : $"{line.PadRight(Math.Max(AsideColumn, line.Length + 1))}// {OneLine(Aside)}";
}
