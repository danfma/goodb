using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The arguments a constraint takes: how many, under which names (ORM118), and written as a value of the member is
/// (ORM058). What the text of a date, a time, a decimal or a Uuid says is checked with the other literals.
/// </summary>
internal static class ConstraintArguments
{
    /// <summary>What is wrong with how many arguments there are and how they are named, or null.</summary>
    public static DiagnosticInfo? ShapeProblem(ConstraintModel constraint)
    {
        var expected = constraint.Kind switch
        {
            ConstraintKind.Primary or ConstraintKind.Concurrency or ConstraintKind.Unique =>
                constraint.Args.Count == 0 ? null : "takes no argument",
            ConstraintKind.Check => constraint.CheckTokens.Count > 0
                ? null
                : "takes an expression, such as check (a < b)",
            ConstraintKind.Min or ConstraintKind.MinExclusive => IsOne(constraint, "min")
                ? null
                : "takes one bound, such as min(5)",
            ConstraintKind.Max or ConstraintKind.MaxExclusive => IsOne(constraint, "max")
                ? null
                : "takes one bound, such as max(5)",
            ConstraintKind.Range => IsRange(constraint)
                ? null
                : "takes two bounds, such as range(0, 10) or range(min = 0, max = 10)",
            ConstraintKind.OneOf => constraint.Args.Count > 0
            && constraint.Args.All(x => x.Name is null)
                ? null
                : "takes the values it allows, such as one_of(1, 2)",
            ConstraintKind.MaxLength or ConstraintKind.MinLength or ConstraintKind.Length => IsOne(
                constraint,
                "value"
            ) && IsCount(constraint.Args[0])
                ? null
                : "takes a whole number of characters, such as max_length(30)",
            ConstraintKind.Regex => IsOne(constraint, "pattern") && constraint.Args[0].IsString
                ? null
                : "takes one regular expression in quotes",
            _ => null,
        };

        return expected is null
            ? null
            : new DiagnosticInfo(
                DiagnosticDescriptors.ConstraintArgumentsMismatch,
                constraint.Location,
                new EquatableArray<string>([SchemaValidator.KindName(constraint.Kind), expected])
            );
    }

    /// <summary>
    /// ORM058 for each bound or allowed value that is not written as one of the member's type is. The other arguments are
    /// not values of the member.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> ValueProblems(
        ConstraintModel constraint,
        PropertyModel member
    ) =>
        constraint
            .Args.Where(x => HoldsValues(constraint.Kind) && !IsWrittenAs(member.DslType, x))
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.LiteralOfAnotherType,
                constraint.Location,
                new EquatableArray<string>([
                    x.Value,
                    member.DslType,
                    member.Name,
                    HowToWrite(member.DslType),
                ])
            ));

    private static bool HoldsValues(ConstraintKind kind) =>
        kind
            is ConstraintKind.Max
                or ConstraintKind.Min
                or ConstraintKind.MaxExclusive
                or ConstraintKind.MinExclusive
                or ConstraintKind.Range
                or ConstraintKind.OneOf;

    /// <summary>
    /// Whether the literal is written as a value of the type is. What the text of a date, a time, a decimal or a Uuid
    /// says is not looked at here.
    /// </summary>
    public static bool IsWrittenAs(string dslType, ConstraintArg argument) =>
        dslType switch
        {
            "Byte" or "Short" or "Int" or "Long" => IsNumber(argument),
            "Float" or "Double" => IsNumber(argument)
                && FloatingPointLiteral.IsInRange(dslType, argument.Value),
            "String" or "Char" => argument.IsString,
            "Bool" => !argument.IsString && argument.Value is "true" or "false",
            "Json" => argument.IsString && JsonDocumentText.IsValid(argument.Value),
            _ => true,
        };

    public static string HowToWrite(string dslType) =>
        dslType switch
        {
            "String" or "Char" => "write it in quotes",
            "Bool" => "write true or false",
            "Json" => "write a JSON document in quotes",
            _ => "write a number in the range of the type",
        };

    // An argument that is neither a string nor a word is a number.
    private static bool IsNumber(ConstraintArg argument) =>
        !argument.IsString
        && argument.Value.Length > 0
        && !char.IsLetter(argument.Value[0])
        && argument.Value[0] != '_';

    private static bool IsCount(ConstraintArg argument) =>
        !argument.IsString
        && int.TryParse(argument.Value, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    private static bool IsOne(ConstraintModel constraint, string name) =>
        constraint.Args.Count == 1
        && (constraint.Args[0].Name is null || constraint.Args[0].Name == name);

    // Both by position, or both by name.
    private static bool IsRange(ConstraintModel constraint) =>
        constraint.Args.Count == 2
        && (
            constraint.Args.All(x => x.Name is null)
            || (
                constraint.Args.Any(x => x.Name == "min")
                && constraint.Args.Any(x => x.Name == "max")
            )
        );
}
