using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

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

    /// <summary>
    /// The constraints of a table with a name for each check. Two can come to one name, as two checks of an entity, or
    /// to one given with <c>as</c>, which stays as it is. A check that says what an earlier one of its name says is left
    /// out, and one that says something else takes a number, so the name of each depends only on what is declared before
    /// it and on the written names.
    /// </summary>
    public static List<ConstraintDef> WithDistinctChecks(IReadOnlyList<ConstraintDef> constraints)
    {
        var written = new HashSet<string>(
            constraints.Where(x => x.IsNameWritten).Select(x => AsStored(x.Name)),
            SqliteNameComparer.Instance
        );

        var generated = new Dictionary<string, ConstraintDef>(SqliteNameComparer.Instance);
        var result = new List<ConstraintDef>(constraints.Count);

        foreach (var constraint in constraints)
        {
            var isCheck = constraint.Kind is ConstraintIrKind.Check or ConstraintIrKind.Regex;

            if (!isCheck || constraint.IsNameWritten)
            {
                result.Add(constraint);

                continue;
            }

            var name = constraint.Name;
            var number = 0;

            while (
                written.Contains(name)
                || (generated.TryGetValue(name, out var taken) && !SayTheSame(taken, constraint))
            )
            {
                number++;
                name = Of(constraint.Name, number.ToString(CultureInfo.InvariantCulture));
            }

            if (!generated.ContainsKey(name))
            {
                var named = constraint with { Name = name };
                generated.Add(name, named);
                result.Add(named);
            }
        }

        return result;
    }

    private static bool SayTheSame(ConstraintDef first, ConstraintDef second) =>
        first.Kind == second.Kind
        && first.CheckSql == second.CheckSql
        && first.Columns.SequenceEqual(second.Columns);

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
