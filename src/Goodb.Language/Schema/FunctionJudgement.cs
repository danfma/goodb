using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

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

    /// <summary>How often each parameter and each <c>let</c> is read to compute the result: 0, 1, or 2 for more.</summary>
    public IReadOnlyDictionary<string, int> Reads { get; init; } = new Dictionary<string, int>();

    /// <summary>
    /// The databases that have no name for a function that it calls, itself or through others, one entry for each.
    /// </summary>
    public IReadOnlyList<UnavailableOn> Unavailable { get; init; } = [];

    /// <summary>The types of its result, its parameters and its <c>let</c>s.</summary>
    public IReadOnlyList<DeclaredValue> Values { get; init; } = [];

    /// <summary>Whether it was refused before its body was looked into.</summary>
    public static FunctionJudgement Refused(params DiagnosticInfo[] problems) =>
        new(problems.ToList()) { IsBroken = true };

    public int ReadsOf(string name) => Reads.TryGetValue(name, out var count) ? count : 0;
}
