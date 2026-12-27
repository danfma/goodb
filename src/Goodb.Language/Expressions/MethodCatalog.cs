using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>A method or a property that a value or a collection has.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Written">How it is written, with what it takes.</param>
/// <param name="Result">The type of what it gives, where that does not depend on what it is called on.</param>
internal sealed record MethodShape(string Name, string Written, string? Result = null)
{
    /// <summary>Whether it is written without parentheses.</summary>
    public bool IsProperty { get; init; }

    /// <summary>The function that a method of a <c>String</c> is.</summary>
    public TextFunction? Function { get; init; }

    /// <summary>What it takes and gives, as it is shown.</summary>
    public string Signature => Result is null ? Written : Written + ": " + Result;
}

/// <summary>The methods and the properties of the language, which the translators and a completion read.</summary>
internal static class MethodCatalog
{
    public const string Contains = "Contains";
    public const string ContainsKey = "ContainsKey";
    public const string Count = "Count";
    public const string Length = "Length";

    public static readonly IReadOnlyList<MethodShape> OfText =
    [
        new(Contains, "Contains(text: String)", "Bool") { Function = TextFunction.Contains },
        new("StartsWith", "StartsWith(text: String)", "Bool")
        {
            Function = TextFunction.StartsWith,
        },
        new("EndsWith", "EndsWith(text: String)", "Bool") { Function = TextFunction.EndsWith },
        new("ToLower", "ToLower()", "String") { Function = TextFunction.ToLower },
        new("ToUpper", "ToUpper()", "String") { Function = TextFunction.ToUpper },
        new("Trim", "Trim()", "String") { Function = TextFunction.Trim },
        new(Length, "Length", "Int") { IsProperty = true },
    ];

    /// <summary>The function that each method of a <c>String</c> is.</summary>
    public static readonly IReadOnlyDictionary<string, TextFunction> TextFunctions = OfText
        .Where(x => x.Function is not null)
        .ToDictionary(x => x.Name, x => x.Function!.Value, System.StringComparer.Ordinal);

    /// <summary>The aggregates of a collection of entities or of the rows of a query.</summary>
    public static readonly IReadOnlyList<MethodShape> OfCollection =
    [
        new("Any", "Any(x => condition?)", "Bool"),
        new("All", "All(x => condition)", "Bool"),
        new(Count, "Count(x => condition?)", "Int"),
        new("Sum", "Sum(x => value)"),
        new("Average", "Average(x => value)"),
        new("Min", "Min(x => value)"),
        new("Max", "Max(x => value)"),
    ];

    /// <summary>What a <c>Bytes</c> has (054): its length, which it also takes as a call.</summary>
    public static readonly IReadOnlyList<MethodShape> OfBinary =
    [
        new(Length, "Length", "Int") { IsProperty = true },
    ];

    /// <summary>
    /// What a collection of values that an entity holds has (047): it is searched as a column of them, and aggregated as
    /// rows are.
    /// </summary>
    public static IEnumerable<MethodShape> OfReadValues(bool isMap) =>
        OfValues(isMap).Where(x => x.Name != Count).Concat(OfCollection);

    /// <summary>
    /// The methods of a collection with a table (048): it is asked about its rows, and searched for a key or, where it
    /// has none, for an item.
    /// </summary>
    public static IReadOnlyList<MethodShape> OfTable(ReferenceKind kind)
    {
        var isMap = kind == ReferenceKind.Map;
        var searched = isMap ? ContainsKey : Contains;
        var search = OfValues(isMap).Where(x => x.Name == searched);

        return [.. search, .. OfCollection.Where(x => x.Name is "Any" or "All" or Count)];
    }

    /// <summary>The methods of a collection of values (037).</summary>
    public static IReadOnlyList<MethodShape> OfValues(bool isMap) =>
        [
            isMap
                ? new(ContainsKey, "ContainsKey(key)", "Bool")
                : new(Contains, "Contains(value)", "Bool"),
            new(Count, "Count()", "Int"),
        ];
}
