using System;
using System.Collections.Generic;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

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

    private static readonly HashSet<string> Supported = new(All, StringComparer.Ordinal);

    public static bool IsSupported(string typeName) => Supported.Contains(typeName);

    public static GoodbType? TryGet(string typeName) =>
        Supported.Contains(typeName) ? GoodbType.From(typeName) : null;
}
