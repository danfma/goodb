using System;
using System.Collections.Generic;
using System.Globalization;

namespace Goodb.ListInserts;

/// <summary>
/// What the generated SQL of a list upsert embeds in its failure text so the provider can turn it into a
/// <c>DuplicateKeyInListException</c> with the zero-based position of the second item and no data value.
/// </summary>
internal static class DuplicateKeyMarker
{
    private const string Opening = "goodb-duplicate-key|";

    /// <summary>The prefix up to and including the separator before the zero-based position.</summary>
    public static string Prefix(string entity, IReadOnlyList<string> members, string parameter) =>
        Opening + entity + "|" + string.Join(",", members) + "|" + parameter + "|";

    /// <summary>The entity, key members, parameter and zero-based position in <paramref name="failure"/>, or null.</summary>
    public static (string Entity, string[] Members, string Parameter, int Position)? Read(
        string failure
    )
    {
        var start = failure.IndexOf(Opening, StringComparison.Ordinal);

        if (start < 0)
        {
            return null;
        }

        var parts = failure.Substring(start + Opening.Length).Split('|');

        if (
            parts.Length <= 4
            || string.IsNullOrEmpty(parts[0])
            || string.IsNullOrEmpty(parts[1])
            || !int.TryParse(
                parts[3],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var position
            )
        )
        {
            return null;
        }

        var members = parts[1].Split(',');

        return (parts[0], members, parts[2], position);
    }
}
