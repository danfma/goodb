using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The names the generator gives to constraints.</summary>
internal static class ConstraintNames
{
    // PostgreSQL cuts a longer name, so two that differ only past this would be one name.
    private const int NameBytes = 63;

    /// <summary>What PostgreSQL keeps of a name: two names that keep the same are one name.</summary>
    public static string AsStored(string name) => Start(name, NameBytes);

    /// <summary>
    /// The name PostgreSQL gives the key a column declares: <c>{table}_pkey</c>, with the table name cut so that the
    /// whole fits.
    /// </summary>
    public static string OfColumnKey(string table) => Start(table, NameBytes - 5) + "_pkey";

    /// <summary>
    /// <c>{stem}_{kind}</c>. One that does not fit 63 bytes keeps its beginning and its kind, and a hash of the
    /// whole of it takes the place of what is left out.
    /// </summary>
    public static string Of(string stem, string kind)
    {
        var name = $"{stem}_{kind}";

        if (Encoding.UTF8.GetByteCount(name) <= NameBytes)
        {
            return name;
        }

        var suffix = "_" + Hash(name) + "_" + kind;

        return Start(name, NameBytes - suffix.Length) + suffix;
    }

    // The longest beginning of the name that takes no more than `bytes` and splits no character.
    private static string Start(string name, int bytes)
    {
        var length = Math.Min(name.Length, bytes);

        while (
            Encoding.UTF8.GetByteCount(name.Substring(0, length)) > bytes
            || char.IsHighSurrogate(name[length - 1])
        )
        {
            length--;
        }

        return name.Substring(0, length);
    }

    // FNV-1a: the same in every build, which string.GetHashCode is not.
    private static string Hash(string name)
    {
        var hash = 2166136261u;

        foreach (var value in Encoding.UTF8.GetBytes(name))
        {
            hash = unchecked((hash ^ value) * 16777619u);
        }

        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }
}
