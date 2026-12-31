using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>How many arguments each constraint takes, and of what form.</summary>
internal static class ConstraintShape
{
    /// <summary>The fewest positional arguments that must appear before any named argument.</summary>
    public static int MinimumPositionalArguments(ConstraintKind kind) =>
        kind switch
        {
            ConstraintKind.Primary
            or ConstraintKind.Concurrency
            or ConstraintKind.Unique
            or ConstraintKind.Check => 0,
            ConstraintKind.Range or ConstraintKind.Length => 2,
            _ => 1,
        };

    /// <summary>Whether the constraint takes no positional value arguments when placed on a member or scalar.</summary>
    public static bool TakesNoValueArguments(ConstraintKind kind) =>
        kind is ConstraintKind.Primary or ConstraintKind.Concurrency or ConstraintKind.Unique;

    /// <summary>What the constraint takes, when its arguments are something else; null when they fit.</summary>
    public static string? Expected(ConstraintModel constraint) =>
        constraint.Kind switch
        {
            ConstraintKind.Primary or ConstraintKind.Concurrency or ConstraintKind.Unique =>
                constraint.Args.Count == 0 ? null : "takes no argument",
            ConstraintKind.Check => constraint.Check is not null || constraint.Sql is not null
                ? null
                : $"takes an expression, such as {RuleNaming.PrefixOf(constraint.IsNamedAsRule)}check(a < b)",
            ConstraintKind.Min or ConstraintKind.MinExclusive => IsOne(constraint)
                ? null
                : "takes one bound, such as @min(5)",
            ConstraintKind.Max or ConstraintKind.MaxExclusive => IsOne(constraint)
                ? null
                : "takes one bound, such as @max(5)",
            ConstraintKind.Range => constraint.Args.Count == 2
                ? null
                : "takes two bounds, such as @range(0, 10)",
            ConstraintKind.OneOf => constraint.Args.Count > 0
                ? null
                : "takes the values it allows, such as @one_of(1, 2)",
            ConstraintKind.MaxLength or ConstraintKind.MinLength => IsOne(constraint)
            && IsCount(constraint.Args[0])
                ? null
                : "takes a whole number of characters, such as @max_length(30)",
            ConstraintKind.Length when IsLength(constraint) => IsInOrder(constraint)
                ? null
                : OutOfOrder(constraint),
            ConstraintKind.Length =>
                "takes the least and the most characters, such as @length(1, 30); for exactly 8, @length(8, 8)",
            ConstraintKind.Regex => IsOne(constraint) && constraint.Args[0].IsString
                ? null
                : "takes one regular expression in quotes",
            _ => null,
        };

    /// <summary>What a constraint of two bounds takes, when its least is over its most and no row could be held.</summary>
    public static string OutOfOrder(ConstraintModel constraint) =>
        $"takes the least and then the most, and {constraint.Args[0].Value} is over {constraint.Args[1].Value}";

    private static bool IsCount(ConstraintArg argument) =>
        !argument.IsString
        && int.TryParse(argument.Value, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    private static bool IsOne(ConstraintModel constraint) => constraint.Args.Count == 1;

    // One count, or the least and then the most of two.
    private static bool IsLength(ConstraintModel constraint) =>
        constraint.Args.Count is 1 or 2 && constraint.Args.All(IsCount);

    private static bool IsInOrder(ConstraintModel constraint) =>
        CountOf(constraint.Args[0]) <= CountOf(constraint.Args[constraint.Args.Count - 1]);

    private static int CountOf(ConstraintArg argument) =>
        int.Parse(argument.Value, CultureInfo.InvariantCulture);
}
