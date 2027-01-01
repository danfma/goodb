using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>A property that a value has.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Written">How it is written, with what it takes.</param>
/// <param name="Result">The type of what it gives, where that does not depend on what it is called on.</param>
internal sealed record MethodShape(string Name, string Written, string? Result = null)
{
    /// <summary>The part of a date or of a time that a member of it is (093).</summary>
    public MomentPart? Part { get; init; }

    /// <summary>What it takes and gives, as it is shown.</summary>
    public string Signature => Result is null ? Written : Written + ": " + Result;
}

/// <summary>
/// The properties of a value, which the translators and a completion read, and the names of the methods that were
/// removed (105) but are told by the type of what they are called on.
/// </summary>
internal static class MethodCatalog
{
    public const string Contains = "Contains";
    public const string ContainsKey = "ContainsKey";
    public const string Length = "Length";

    /// <summary>The members of a <c>LocalDateTime</c> (093).</summary>
    public static readonly IReadOnlyList<MethodShape> OfLocalDateTime =
    [
        Part("date", "Date", MomentPart.Date),
        Part("time", "Time", MomentPart.Time),
        Part("year", "Int", MomentPart.Year),
        Part("month", "Int", MomentPart.Month),
        Part("day", "Int", MomentPart.Day),
        Part("hour", "Int", MomentPart.Hour),
    ];

    /// <summary>The members of a <c>Date</c> (093).</summary>
    public static readonly IReadOnlyList<MethodShape> OfDate =
    [
        .. OfLocalDateTime.Where(x =>
            x.Part is MomentPart.Year or MomentPart.Month or MomentPart.Day
        ),
    ];

    /// <summary>The member of a <c>LocalDateTime</c> of that name, which a <c>Date</c> may have too, or null (093).</summary>
    public static MethodShape? MomentMember(string name) =>
        OfLocalDateTime.FirstOrDefault(x => x.Name == name);

    /// <summary>The properties that a value of the type has.</summary>
    public static IReadOnlyList<MethodShape> PropertiesOf(string type) =>
        type switch
        {
            "LocalDateTime" => OfLocalDateTime,
            "Date" => OfDate,
            _ => [],
        };

    /// <summary>The name of a part of a date or of a time on a wall.</summary>
    public static string NameOf(MomentPart part) => OfLocalDateTime.First(x => x.Part == part).Name;

    private static MethodShape Part(string name, string result, MomentPart part) =>
        new(name, name, result) { Part = part };
}
