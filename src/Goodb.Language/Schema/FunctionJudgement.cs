using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The type of what a place of a function declares, as an editor shows it.</summary>
internal readonly record struct DeclaredValue(LocationInfo Location, string Type);

/// <summary>What the body of a function that is written in GoodbQL is found to be, once for all of its calls (103).</summary>
/// <param name="Problems">What is wrong with it, which is told there and at none of its calls.</param>
internal sealed record FunctionJudgement(IReadOnlyList<DiagnosticInfo> Problems)
{
    /// <summary>Whether no call of it has a meaning, for an error of it or of a function that it calls.</summary>
    public bool IsBroken { get; init; }

    /// <summary>The type of its result; null where it is broken.</summary>
    public GoodbType? ResultType { get; init; }

    /// <summary>Whether its result may have no value.</summary>
    public bool ResultCanBeNull { get; init; }

    /// <summary>Whether its result has a value only because the body asks first for what may be missing (#423).</summary>
    public bool IsResultShownToBeThere { get; init; }

    /// <summary>How often each parameter and each <c>let</c> is read to compute the result: 0, 1, or 2 for more.</summary>
    public IReadOnlyDictionary<string, int> Reads { get; init; } = new Dictionary<string, int>();

    /// <summary>Whether its result is missing wherever <c>this</c> is, for a computed member (106).</summary>
    public bool IsMissingWithThis { get; init; }

    /// <summary>Whether it has an <c>in []</c>, which is written as a constant without the value before it.</summary>
    public bool AsksOfNoValues { get; init; }

    /// <summary>
    /// Whether what a body reads of a row may have no value where the row is there, by the place of its last name (106).
    /// </summary>
    public IReadOnlyDictionary<LocationInfo, Absence> Absences { get; init; } =
        new Dictionary<LocationInfo, Absence>();

    /// <summary>The computed members that its body reads, each where it is named (106).</summary>
    public IReadOnlyList<ReadMember> Members { get; init; } = [];

    /// <summary>
    /// The databases that have no name for a function that it calls, itself or through others, one entry for each.
    /// </summary>
    public IReadOnlyList<UnavailableOn> Unavailable { get; init; } = [];

    /// <summary>The types of its result, its parameters and its <c>let</c>s.</summary>
    public IReadOnlyList<DeclaredValue> Values { get; init; } = [];

    /// <summary>Whether it was refused before its body was looked into.</summary>
    public static FunctionJudgement Refused(params DiagnosticInfo[] problems) =>
        new(problems.ToList()) { IsBroken = true };

    /// <summary>
    /// Whether what it computes is written for a value that is there alone (106): the body would give one for a missing
    /// value, or it does not read the value, which the statement then would not have either.
    /// </summary>
    public bool IsGuarded(bool canBeMissing) =>
        ReadsOf(WrittenFunction.This) == 0 || AsksOfNoValues || canBeMissing && !IsMissingWithThis;

    /// <summary>How often the value is written where the computed member is read, as <see cref="Reads"/> counts.</summary>
    public int WritesOfThis(bool canBeMissing) =>
        ReadsOf(WrittenFunction.This) + (IsGuarded(canBeMissing) ? 1 : 0);

    public int ReadsOf(string name) => Reads.TryGetValue(name, out var count) ? count : 0;
}
