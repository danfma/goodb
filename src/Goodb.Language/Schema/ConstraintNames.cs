using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The names the generator gives to constraints.</summary>
internal static class ConstraintNames
{
    // PostgreSQL cuts a longer name, so two that differ only past this would be one name.
    public const int NameBytes = 63;

    /// <summary>What PostgreSQL keeps of a name: two names that keep the same are one name.</summary>
    public static string AsStored(string name) => Start(name, NameBytes);

    /// <summary>
    /// What tells a name apart from another on the databases of a project: SQLite keeps the whole of it (095).
    /// </summary>
    public static string AsKept(string name, TargetDatabase database) =>
        database.IsSqliteAlone() ? name : AsStored(name);

    /// <summary>Whether PostgreSQL keeps the whole of a name.</summary>
    public static bool Fits(string name) => Encoding.UTF8.GetByteCount(name) <= NameBytes;

    /// <summary>
    /// The name PostgreSQL gives the key a column declares: <c>{table}_pkey</c>, with the table name cut so that the
    /// whole fits.
    /// </summary>
    public static string OfColumnKey(string table) => Start(table, NameBytes - 5) + "_pkey";

    /// <summary>The name of a constraint of a member that was given none, over the column of that member.</summary>
    public static string OfMember(ConstraintKind kind, string table, string column) =>
        kind == ConstraintKind.Primary
            ? OfColumnKey(table)
            : Of($"{table}_{column}", SuffixOf(kind));

    /// <summary>The name of a constraint of an entity that was given none, over the columns it names.</summary>
    public static string OfEntity(
        ConstraintKind kind,
        string table,
        IReadOnlyList<string> columns
    ) =>
        kind switch
        {
            // A key of one column has the name PostgreSQL would give it on the column, wherever it is declared.
            ConstraintKind.Primary when columns.Count == 1 => OfColumnKey(table),
            ConstraintKind.Primary => Of(table, SuffixOf(kind)),
            ConstraintKind.Check => Of(table, SuffixOf(kind)),
            _ => Of($"{table}_{string.Join("_", columns)}", SuffixOf(kind)),
        };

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

        var suffix = "_" + StableHash.Of(name) + "_" + kind;

        return Start(name, NameBytes - suffix.Length) + suffix;
    }

    private static string SuffixOf(ConstraintKind kind) =>
        kind switch
        {
            ConstraintKind.Primary => "pkey",
            ConstraintKind.Unique => "key",
            ConstraintKind.Check => "check",
            ConstraintKind.Max => "max",
            ConstraintKind.Min => "min",
            ConstraintKind.MaxExclusive => "maxx",
            ConstraintKind.MinExclusive => "minx",
            ConstraintKind.MaxLength => "maxlen",
            ConstraintKind.MinLength => "minlen",
            ConstraintKind.Length => "len",
            ConstraintKind.Range => "range",
            ConstraintKind.OneOf => "oneof",
            ConstraintKind.Regex => "regex",
            _ => throw new NotSupportedException($"A '{kind}' is no constraint with a name."),
        };

    // The longest beginning of the name that takes no more than `bytes` and splits no character.
    private static string Start(string name, int bytes)
    {
        var length = Math.Min(name.Length, bytes);

        while (
            length > 0
            && (
                Encoding.UTF8.GetByteCount(name.Substring(0, length)) > bytes
                || char.IsHighSurrogate(name[length - 1])
            )
        )
        {
            length--;
        }

        return name.Substring(0, length);
    }
}
