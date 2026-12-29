using System;
using System.Collections.Generic;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>The target kind of a typed value read inside a <c>Json</c> document (089).</summary>
internal enum JsonValueKind
{
    String,
    Bool,
    Byte,
    Short,
    Int,
    Long,
    Float,
    Double,
    Decimal,
}

/// <summary>The GoodbQL value types that reading inside a <c>Json</c> supports in this version (089).</summary>
internal static class JsonValueTypes
{
    public static readonly IReadOnlyList<string> All =
    [
        "String",
        "Bool",
        "Byte",
        "Short",
        "Int",
        "Long",
        "Float",
        "Double",
        "Decimal",
    ];

    private static readonly Dictionary<string, (JsonValueKind Kind, GoodbType Type)> Supported =
        new(StringComparer.Ordinal)
        {
            ["String"] = (JsonValueKind.String, GoodbType.String),
            ["Bool"] = (JsonValueKind.Bool, GoodbType.Bool),
            ["Byte"] = (JsonValueKind.Byte, GoodbType.Byte),
            ["Short"] = (JsonValueKind.Short, GoodbType.From("Short")),
            ["Int"] = (JsonValueKind.Int, GoodbType.Int),
            ["Long"] = (JsonValueKind.Long, GoodbType.Long),
            ["Float"] = (JsonValueKind.Float, GoodbType.From("Float")),
            ["Double"] = (JsonValueKind.Double, GoodbType.Double),
            ["Decimal"] = (JsonValueKind.Decimal, GoodbType.Decimal),
        };

    public static bool IsSupported(string typeName) => Supported.ContainsKey(typeName);

    public static (JsonValueKind Kind, GoodbType Type)? TryRead(string typeName) =>
        Supported.TryGetValue(typeName, out var entry) ? entry : null;
}
