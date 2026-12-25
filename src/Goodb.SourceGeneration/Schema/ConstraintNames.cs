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

    /// <summary>What PostgreSQL keeps of a name: two names that keep the same are one name.</summary>
    public static string Kept(string name) => Start(name, NameBytes);

    /// <summary>
    /// The constraints of a table with a name each. Two of the generator can come to one name, as two checks of an
    /// entity: one that says the same as the other is left out, and one that says something else takes a number. A
    /// name in <paramref name="written"/> was given with <c>as</c> and is left as it is. A unique constraint over
    /// <paramref name="keyColumn"/>, the column that declares the key, is left out too: PostgreSQL would keep one
    /// constraint for both, under the name of the unique one.
    /// </summary>
    public static List<ConstraintDef> Distinct(
        IReadOnlyList<ConstraintDef> constraints,
        IEnumerable<string> written,
        string? keyColumn
    )
    {
        var explicitNames = new HashSet<string>(written, StringComparer.Ordinal);
        var byName = new Dictionary<string, ConstraintDef>(StringComparer.Ordinal);
        var result = new List<ConstraintDef>(constraints.Count);

        foreach (var constraint in constraints)
        {
            if (explicitNames.Contains(constraint.Name))
            {
                result.Add(constraint);

                continue;
            }

            if (
                constraint.Kind == ConstraintIrKind.Unique
                && constraint.Columns.Count == 1
                && constraint.Columns[0] == keyColumn
            )
            {
                continue;
            }

            var name = constraint.Name;
            var number = 0;

            while (byName.TryGetValue(name, out var taken) && !SayTheSame(taken, constraint))
            {
                number++;
                name = Of(constraint.Name, number.ToString(CultureInfo.InvariantCulture));
            }

            if (!byName.ContainsKey(name))
            {
                var named = constraint with { Name = name };
                byName.Add(name, named);
                result.Add(named);
            }
        }

        return result;
    }

    private static bool SayTheSame(ConstraintDef first, ConstraintDef second) =>
        first.Kind == second.Kind
        && first.CheckSql == second.CheckSql
        && first.Columns.SequenceEqual(second.Columns);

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
