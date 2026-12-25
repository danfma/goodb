using System;
using System.Globalization;
using System.Text;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The names the generator gives to constraints.</summary>
internal static class ConstraintNames
{
    // PostgreSQL cuts a longer name, so two that differ only past this would be one name.
    private const int NameBytes = 63;

    /// <summary>The part of a name that PostgreSQL keeps.</summary>
    public static string AsStored(string name)
    {
        var length = Math.Min(name.Length, NameBytes);

        while (Encoding.UTF8.GetByteCount(name.Substring(0, length)) > NameBytes)
        {
            length--;
        }

        return name.Substring(0, length);
    }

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
        var length = Math.Min(name.Length, NameBytes - suffix.Length);

        while (
            Encoding.UTF8.GetByteCount(name.Substring(0, length)) > NameBytes - suffix.Length
            || char.IsHighSurrogate(name[length - 1])
        )
        {
            length--;
        }

        return name.Substring(0, length) + suffix;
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
