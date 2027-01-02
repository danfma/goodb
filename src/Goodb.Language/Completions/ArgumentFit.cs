using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// Whether what is offered as the argument of a function of the language (105) is of a type that the function takes. A value
/// whose type is not known, as a row whose member may be meant, is left to the build.
/// </summary>
internal static class ArgumentFit
{
    /// <summary>In a unit, where what is true or false may be the condition of a <c>? :</c> that gives the type.</summary>
    /// <param name="taken">The type that the function takes there, or several with <c>|</c> between them.</param>
    /// <param name="item">What is offered.</param>
    public static bool InAUnit(string taken, Completion item) =>
        IsBool(item) || IsOfType(taken, item.ValueType);

    /// <summary>In a <c>check</c> (124), which has no <c>? :</c>.</summary>
    /// <param name="taken">The type that the function takes there, or null outside a call, where any item stands.</param>
    /// <param name="item">What is offered.</param>
    public static bool InACheck(string? taken, Completion item) =>
        taken is null || (!IsBool(item) && IsOfType(taken, item.ValueType));

    private static bool IsBool(Completion item) => item.ValueType == GoodbType.Bool.Name;

    private static bool IsOfType(string taken, string? given) =>
        given is null
        || !TypeMap.TryMap(given, out _)
        || taken.Split([" | "], System.StringSplitOptions.None).Contains(given)
        || HasPartOf(taken, given);

    // What begins with it gives the type: 'local.date', and '(at in zone tz).date' for an instant (109). Only a function of
    // the language says what its argument takes.
    private static bool HasPartOf(string taken, string given) =>
        taken is "Date" or "Time" && given is "DateTime" or "LocalDateTime";
}
