using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Emit;

/// <summary>Maps GoodbQL v1 value types to their build-time-known CLR types (spec FR-036).</summary>
internal static class TypeMap
{
    /// <summary>The value types as a message lists them, for a name that is none of them.</summary>
    public const string ValueTypes =
        "String, Char, Byte, Short, Int, Long, Float, Double, Decimal, Bool, Uuid, DateTime, LocalDateTime, Date, Time, Bytes, Json, JsonText";

    // Feature 012: PascalCase value-type vocabulary (cross-language friendly; not literal .NET type
    // names — Int/Long/Float are PascalCased C# keywords, Uuid is DB-neutral). The old lowercase
    // aliases (str/int/uuid/…) were removed (MAJOR clean break); a lowercase type now surfaces as
    // ORM003. Array<T> (e.g. Array<Byte>) and spatial types (Geometry/Point/…) are planned follow-ups.
    private static readonly Dictionary<string, string> Map = new(System.StringComparer.Ordinal)
    {
        ["String"] = "string",
        ["Char"] = "char",
        ["Byte"] = "byte",
        ["Bytes"] = "byte[]",
        ["Short"] = "short",
        ["Int"] = "int",
        ["Long"] = "long",
        ["Float"] = "float",
        ["Double"] = "double",
        ["Decimal"] = "decimal",
        ["Bool"] = "bool",
        ["Uuid"] = "global::System.Guid",
        ["DateTime"] = "global::System.DateTime",
        ["LocalDateTime"] = "global::System.DateTime",
        ["Date"] = "global::System.DateOnly",
        ["Time"] = "global::System.TimeOnly",
        ["Json"] = "string",
        ["JsonText"] = "string",
    };

    /// <summary>The value types of the language.</summary>
    public static IEnumerable<string> Names => Map.Keys;

    /// <summary>Attempts to map a GoodbQL value type to a CLR type.</summary>
    public static bool TryMap(string dslType, out string clrType)
    {
        if (Map.TryGetValue(dslType, out clrType!))
        {
            return true;
        }

        if (ValueCollectionType.Of(dslType) is { } collection)
        {
            clrType = collection.ClrType;

            return true;
        }

        return false;
    }

    // GoodbQL value type → SQL column type is now per-dialect (005 D6); each
    // Ir.Dialects.ISqlDialectRenderer.TypeName owns its mapping. The DDL IR carries the GoodbQL type.
}

/// <summary>Deterministic naming helpers (ordinal, culture-invariant) for generated code (research §5).</summary>
internal static class Naming
{
    /// <summary>Converts a GoodbQL identifier (e.g. <c>created_at</c>) to PascalCase (<c>CreatedAt</c>).</summary>
    public static string ToPascalCase(string name)
    {
        var sb = new StringBuilder(name.Length);
        var capitalizeNext = true;
        foreach (var c in name)
        {
            if (c is '_' or '-' or ' ')
            {
                capitalizeNext = true;
                continue;
            }

            sb.Append(capitalizeNext ? char.ToUpperInvariant(c) : c);
            capitalizeNext = false;
        }

        return sb.ToString();
    }

    /// <summary>
    /// Computes the generated namespace as <c>PascalCaseEachPart(rootNamespace + folders + module)</c>
    /// (FR-046), where folders are those the schema file has in its project (e.g. <c>schema/app.goql</c> in
    /// <c>Goodb.Sample.Quickstart</c> → <c>Goodb.Sample.Quickstart.Schema.App</c>). A part that is a keyword of C#
    /// is escaped, so the result is ready to be written.
    /// </summary>
    public static string ComputeNamespace(
        string? rootNamespace,
        IReadOnlyList<string> folders,
        string moduleName
    )
    {
        var parts = new List<string>();

        if (!string.IsNullOrEmpty(rootNamespace))
        {
            parts.AddRange(rootNamespace!.Split('.'));
        }

        parts.AddRange(folders);
        parts.Add(moduleName);

        // A dot in a folder name separates two parts, as it always has.
        return string.Join(
            ".",
            parts
                .SelectMany(x => ToPascalCase(x).Split('.'))
                .Where(x => x.Length > 0)
                .Select(ToIdentifier)
                .Select(EscapeKeyword)
        );
    }

    // Only the reserved words: the contextual ones, such as 'var', are names as they are.
    private static string EscapeKeyword(string identifier) =>
        CSharpLexicalRules.IsReservedKeyword(identifier) ? "@" + identifier : identifier;

    // As MSBuild names a folder in C#: what no identifier can hold becomes '_', and one that cannot start with its
    // first character starts with '_'.
    private static string ToIdentifier(string part)
    {
        var name = new StringBuilder(part.Length + 1);

        if (!CSharpLexicalRules.IsIdentifierStartCharacter(part[0]))
        {
            name.Append('_');
        }

        foreach (var c in part)
        {
            name.Append(CSharpLexicalRules.IsIdentifierPartCharacter(c) ? c : '_');
        }

        // The start is not doubled where the first character became '_' itself.
        return name.Length > part.Length && !CSharpLexicalRules.IsIdentifierPartCharacter(part[0])
            ? name.ToString(1, name.Length - 1)
            : name.ToString();
    }
}
