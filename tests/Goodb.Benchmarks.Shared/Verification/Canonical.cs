using System.Collections;
using System.Globalization;
using System.Text;

namespace Goodb.Benchmarks.Verification;

/// <summary>
/// One text for the same data, whatever types a library returns it in. The shape names the members to compare, by
/// name: <c>title comments{body score}*</c>. A trailing <c>*</c> says that a collection has no order; a leading
/// <c>[]</c> that the rows of the result have one.
/// </summary>
public static class Canonical
{
    public static string Of(object? result, string shape)
    {
        var isOrdered = shape.StartsWith("[]", StringComparison.Ordinal);

        var tokens = shape[(isOrdered ? 2 : 0)..]
            .Replace("{", " { ", StringComparison.Ordinal)
            .Replace("}*", " }* ", StringComparison.Ordinal)
            .Replace("}", " } ", StringComparison.Ordinal)
            .Replace("} *", "}*", StringComparison.Ordinal)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var at = 0;
        var members = Parse(tokens, ref at);
        var text = new StringBuilder();
        Write(text, result, members, isUnordered: !isOrdered);

        return text.ToString();
    }

    private static List<Member> Parse(string[] tokens, ref int at)
    {
        var members = new List<Member>();

        while (at < tokens.Length && !tokens[at].StartsWith('}'))
        {
            members.Add(ParseMember(tokens, ref at));
        }

        return members;
    }

    private static Member ParseMember(string[] tokens, ref int at)
    {
        var name = tokens[at++];

        if (at < tokens.Length && tokens[at] == "{")
        {
            at++;
            var children = Parse(tokens, ref at);
            var isUnordered = tokens[at++] == "}*";

            return new Member(name.TrimEnd('*'), children, isUnordered);
        }

        return new Member(name.TrimEnd('*'), [], name.EndsWith('*'));
    }

    private static void Write(
        StringBuilder text,
        object? value,
        List<Member> members,
        bool isUnordered
    )
    {
        switch (value)
        {
            case null:
                text.Append("null");
                break;

            case string x:
                text.Append('"').Append(x).Append('"');
                break;

            case IEnumerable items:
                WriteItems(text, items, members, isUnordered);
                break;

            case DateTime x:
                text.Append(x.Ticks);
                break;

            case Guid x:
                text.Append(x);
                break;

            // Decimals of different scales, and the integer types of the drivers, are the same number.
            case byte
            or short
            or int
            or long
            or float
            or double
            or decimal:
                var number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                text.Append(number.ToString("0.############", CultureInfo.InvariantCulture));
                break;

            default:
                WriteMembers(text, value, members);
                break;
        }
    }

    private static void WriteItems(
        StringBuilder text,
        IEnumerable items,
        List<Member> members,
        bool isUnordered
    )
    {
        var written = new List<string>();

        foreach (var item in items)
        {
            var one = new StringBuilder();
            Write(one, item, members, isUnordered: false);
            written.Add(one.ToString());
        }

        if (isUnordered)
        {
            written.Sort(StringComparer.Ordinal);
        }

        text.Append('[').AppendJoin(',', written).Append(']');
    }

    private static void WriteMembers(StringBuilder text, object value, List<Member> members)
    {
        if (members.Count == 0)
        {
            text.Append(value);

            return;
        }

        text.Append('{');

        foreach (var member in members)
        {
            var property =
                value
                    .GetType()
                    .GetProperties()
                    .SingleOrDefault(x =>
                        string.Equals(x.Name, member.Name, StringComparison.OrdinalIgnoreCase)
                    )
                ?? throw new InvalidOperationException(
                    $"{value.GetType().Name} has no member {member.Name}."
                );

            text.Append(member.Name).Append(':');
            Write(text, property.GetValue(value), member.Members, member.IsUnordered);
            text.Append(';');
        }

        text.Append('}');
    }

    private sealed record Member(string Name, List<Member> Members, bool IsUnordered);
}
