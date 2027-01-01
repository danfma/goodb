using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>An aggregate function of the language (087).</summary>
internal enum AggregateKind
{
    Count,
    Any,
    All,
    Sum,
    Average,
    Min,
    Max,
}

/// <summary>Metadata of one aggregate function, shared by parsing, validation, completion, and hover.</summary>
/// <param name="Kind">Which aggregate function it is.</param>
/// <param name="Name">The lowercase function name written in GoodbQL.</param>
/// <param name="Signature">How the call is shown in completions and hover.</param>
/// <param name="Result">The fixed result type, or null when it depends on the aggregated value.</param>
/// <param name="Summary">Short description shown on hover and completion.</param>
/// <param name="AcceptsBareCollection">Whether a collection or query without <c>select</c> is accepted directly.</param>
/// <param name="AcceptsColumnValues">Whether a collection of values stored in a column is accepted directly.</param>
/// <param name="AcceptsEach">Whether the short form <c>collection.each.member</c> is accepted.</param>
internal sealed record AggregateShape(
    AggregateKind Kind,
    string Name,
    string Signature,
    GoodbType? Result,
    string Summary,
    bool AcceptsBareCollection = false,
    bool AcceptsColumnValues = false,
    bool AcceptsEach = false
)
{
    /// <summary>The signature with its result type when fixed.</summary>
    public string Detail => Result is null ? Signature : $"{Signature}: {Result.Value.Name}";
}

/// <summary>The seven built-in aggregate functions of GoodbQL (087).</summary>
internal static class AggregateFunctions
{
    public static readonly IReadOnlyList<AggregateShape> All =
    [
        new(
            AggregateKind.Count,
            "count",
            "count(collection | from x in … [where …])",
            GoodbType.Int,
            "Counts the rows or elements. Returns 0 when empty. Accepts a collection, a let-bound collection, or a query (no select required).",
            AcceptsBareCollection: true,
            AcceptsColumnValues: true
        ),
        new(
            AggregateKind.Any,
            "any",
            "any(collection | from x in … [where …])",
            GoodbType.Bool,
            "Returns true if the collection or query has at least one row. Accepts a collection, a let-bound collection, or a query (no select required).",
            AcceptsBareCollection: true
        ),
        new(
            AggregateKind.All,
            "all",
            "all(from x in … select condition)",
            GoodbType.Bool,
            "Returns true if the selected Bool condition holds for every row (and false when unknown/null). Returns true when empty."
        ),
        new(
            AggregateKind.Sum,
            "sum",
            "sum(from x in … select value)",
            null,
            "Sums the selected numeric values. Returns 0 when empty; skips null values. Byte/Short/Int sum to Int.",
            AcceptsEach: true
        ),
        new(
            AggregateKind.Average,
            "average",
            "average(from x in … select value)",
            null,
            "Averages the selected numeric values. Returns null when empty; skips null values. Whole numbers average to Double.",
            AcceptsEach: true
        ),
        new(
            AggregateKind.Min,
            "min",
            "min(from x in … select value)",
            null,
            "Returns the smallest selected numeric, text, or temporal value. Returns null when empty; skips null values.",
            AcceptsEach: true
        ),
        new(
            AggregateKind.Max,
            "max",
            "max(from x in … select value)",
            null,
            "Returns the largest selected numeric, text, or temporal value. Returns null when empty; skips null values.",
            AcceptsEach: true
        ),
    ];

    private static readonly Dictionary<string, AggregateShape> ByName = All.ToDictionary(
        x => x.Name,
        x => x,
        System.StringComparer.Ordinal
    );

    private static readonly Dictionary<AggregateKind, AggregateShape> ByKind = All.ToDictionary(
        x => x.Kind,
        x => x
    );

    /// <summary>Those that the <c>where</c> of an update and of a delete takes, over a query written in full (104).</summary>
    public static readonly IReadOnlyList<AggregateKind> OfAFilter =
    [
        AggregateKind.Any,
        AggregateKind.All,
    ];

    /// <summary>Those that the <c>set</c> of an update takes, over a query written in full (112).</summary>
    public static readonly IReadOnlyList<AggregateKind> OfAnAssignment =
    [
        .. All.Select(x => x.Kind),
    ];

    public static AggregateKind? Find(string name) =>
        ByName.TryGetValue(name, out var shape) ? shape.Kind : null;

    public static AggregateShape? ShapeOf(string name) =>
        ByName.TryGetValue(name, out var shape) ? shape : null;

    public static AggregateShape ShapeOf(AggregateKind kind) => ByKind[kind];

    public static bool IsName(string name) => ByName.ContainsKey(name);

    public static string NameOf(AggregateKind kind) => ShapeOf(kind).Name;

    /// <summary>Maps a removed PascalCase collection aggregate method name (026) to its function kind.</summary>
    public static AggregateKind? FromRemovedMethod(string method) =>
        method switch
        {
            "Count" => AggregateKind.Count,
            "Any" => AggregateKind.Any,
            "All" => AggregateKind.All,
            "Sum" => AggregateKind.Sum,
            "Average" => AggregateKind.Average,
            "Min" => AggregateKind.Min,
            "Max" => AggregateKind.Max,
            _ => null,
        };

    /// <summary>Whether <paramref name="kind"/> accepts element values of <paramref name="type"/>.</summary>
    public static bool Accepts(AggregateKind kind, GoodbType type) =>
        kind switch
        {
            AggregateKind.All => type == GoodbType.Bool,
            AggregateKind.Sum or AggregateKind.Average => type.IsNumeric,
            AggregateKind.Min or AggregateKind.Max => type.IsNumeric
                || type.IsText
                || type.IsTemporal,
            _ => true,
        };

    /// <summary>
    /// The result type produced when <paramref name="kind"/> aggregates values of <paramref name="valueType"/>, or
    /// <see langword="null"/> when <paramref name="valueType"/> is not accepted.
    /// </summary>
    public static GoodbType? ResultTypeOf(AggregateKind kind, GoodbType valueType)
    {
        if (!Accepts(kind, valueType))
        {
            return null;
        }

        return kind switch
        {
            AggregateKind.Count => GoodbType.Int,
            AggregateKind.Any or AggregateKind.All => GoodbType.Bool,
            AggregateKind.Sum when valueType.Name is "Byte" or "Short" => GoodbType.Int,
            AggregateKind.Average when valueType.IsInteger => GoodbType.Double,
            _ => valueType,
        };
    }
}
