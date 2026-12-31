using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a key writes to name one part of a reference alone, <c>reference.part</c> (040): the columns that the reference
/// holds for that member of its target, one of its owner's for a shared part. A member of an entity has no <c>.</c>, so
/// that the two kinds of name stand in one list of members.
/// </summary>
internal static class PartName
{
    private const char Separator = '.';

    public static string Of(string reference, string part) => reference + Separator + part;

    /// <summary>The member of the owner that a name of a key names, or names a part of.</summary>
    public static string MemberOf(string name) =>
        name.IndexOf(Separator) is var end and >= 0 ? name.Substring(0, end) : name;

    /// <summary>The part that is named, all that follows the first <c>.</c>; null for a whole member.</summary>
    public static string? PartOf(string name) =>
        name.IndexOf(Separator) is var end and >= 0 ? name.Substring(end + 1) : null;

    /// <summary>The name once <paramref name="from"/>, a member of the owner, is called <paramref name="to"/>.</summary>
    public static string WithMemberRenamed(string name, string from, string to) =>
        MemberOf(name) == from ? to + name.Substring(from.Length) : name;

    /// <summary>The name once a part of <paramref name="reference"/> is called otherwise.</summary>
    public static string WithPartRenamed(string name, string reference, string from, string to) =>
        name == Of(reference, from) ? Of(reference, to) : name;

    /// <summary>
    /// Those of the columns of a reference that <paramref name="name"/> names: all of them, or those of its part.
    /// </summary>
    public static IEnumerable<ReferenceColumn> Named(
        string name,
        IReadOnlyList<ReferenceColumn> columns
    ) => PartOf(name) is { } part ? columns.Where(x => x.Part == part) : columns;

    /// <summary>The names of the parts of a reference that has those columns.</summary>
    public static IEnumerable<string> AllOf(
        string reference,
        IReadOnlyList<ReferenceColumn> columns
    ) => columns.Select(x => x.Part).OfType<string>().Select(x => Of(reference, x)).Distinct();

    /// <summary>
    /// The names that a condition of a check or of an index reads a part by (096); none for one that is not in GoodbQL.
    /// </summary>
    public static IEnumerable<string> ReadBy(Expression? condition) =>
        condition
            ?.DescendantsAndSelf()
            .OfType<NameExpression>()
            .Where(x => x.Segments.Count > 1)
            .Select(x => Of(x.Segments[0].Text, x.Segments[1].Text))
            .Distinct()
        ?? [];

    /// <summary>
    /// The <c>reference.part</c> names of <paramref name="columns"/> that each identify a single column.
    /// </summary>
    public static IReadOnlyList<string> SingleColumnParts(
        string reference,
        IReadOnlyList<ReferenceColumn> columns
    ) =>
        [
            .. columns
                .Where(x => x.Part is not null)
                .GroupBy(x => x.Part!, StringComparer.Ordinal)
                .Where(x => x.Count() == 1)
                .Select(x => Of(reference, x.Key)),
        ];
}
