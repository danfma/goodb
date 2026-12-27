using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The arguments a constraint takes: how many (ORM118), and written as a value of the member is
/// (ORM058). What the text of a date, a time, a decimal or a Uuid says is checked with the other literals.
/// </summary>
internal static class ConstraintArguments
{
    /// <summary>What is wrong with how many arguments there are and of what form, or null.</summary>
    public static DiagnosticInfo? ShapeProblem(ConstraintModel constraint)
    {
        var expected = ConstraintShape.Expected(constraint);

        return expected is null
            ? null
            : new DiagnosticInfo(
                DiagnosticDescriptors.ConstraintArgumentsMismatch,
                constraint.Location,
                new EquatableArray<string>([SchemaValidator.KindName(constraint.Kind), expected])
            );
    }

    /// <summary>ORM118 for a <c>@range</c> whose least is over its most, which no row could hold, or null.</summary>
    public static DiagnosticInfo? OrderProblem(ConstraintModel constraint) =>
        constraint.Kind == ConstraintKind.Range
        && RangeBounds.AreReversed(constraint.Args[0].Value, constraint.Args[1].Value)
            ? new DiagnosticInfo(
                DiagnosticDescriptors.ConstraintArgumentsMismatch,
                constraint.Location,
                new EquatableArray<string>([
                    SchemaValidator.KindName(constraint.Kind),
                    "takes the least and then the most, such as @range(0, 10)",
                ])
            )
            : null;

    /// <summary>
    /// ORM058 for each bound or allowed value that is not written as one of the member's type is, and for each allowed
    /// value that the type cannot hold, which no row could have. The other arguments are not values of the member.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> ValueProblems(
        ConstraintModel constraint,
        PropertyModel member
    ) =>
        constraint
            .Args.Where(x =>
                HoldsValues(constraint.Kind) && !IsValueFor(constraint.Kind, member, x)
            )
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.LiteralOfAnotherType,
                constraint.Location,
                new EquatableArray<string>([
                    x.Value,
                    member.TypeName,
                    member.Name,
                    HowToWrite(member.DslType),
                ])
            ));

    /// <summary>
    /// What is wrong with a text or a number that has to say a moment, a decimal or a Uuid of the member, or null.
    /// </summary>
    public static DiagnosticInfo? TextProblem(
        ConstraintArg argument,
        PropertyModel member,
        LocationInfo location
    )
    {
        var text = argument.Value;

        var descriptor = member.DslType switch
        {
            "DateTime" when !InstantLiteral.TryParse(text, out _) =>
                DiagnosticDescriptors.NotAnInstant,
            "LocalDateTime" when !LocalDateTimeLiteral.TryParse(text, out _) =>
                DiagnosticDescriptors.NotALocalDateTime,
            "Decimal" when !DecimalLiteral.TryParse(text, out _) =>
                DiagnosticDescriptors.NotADecimal,
            "Date" when !DateLiteral.TryParse(text, out _) =>
                DiagnosticDescriptors.LiteralOfAnotherType,
            "Time" when !TimeLiteral.TryParse(text, out _) =>
                DiagnosticDescriptors.LiteralOfAnotherType,
            "Uuid" when !UuidLiteral.TryParse(text, out _) =>
                DiagnosticDescriptors.LiteralOfAnotherType,
            _ => null,
        };

        if (descriptor is null)
        {
            return null;
        }

        var args =
            descriptor == DiagnosticDescriptors.LiteralOfAnotherType
                ? new[] { text, member.TypeName, member.Name, HowToWrite(member.DslType) }
                : new[] { text, member.Name };

        return new DiagnosticInfo(descriptor, location, new EquatableArray<string>(args));
    }

    /// <summary>
    /// What is wrong with the value of a <c>@default</c>, or null. It is checked as a bound is, and also for the range
    /// of its type, since it is stored.
    /// </summary>
    public static DiagnosticInfo? DefaultProblem(PropertyModel member, MemberDefault value)
    {
        var argument = new ConstraintArg(value.Text, value.IsString);

        return IsWrittenAs(member.DslType, argument) && IsStorableAs(member.DslType, value.Text)
            ? TextProblem(argument, member, value.Location)
            : new DiagnosticInfo(
                DiagnosticDescriptors.LiteralOfAnotherType,
                value.Location,
                new EquatableArray<string>([
                    value.Text,
                    member.TypeName,
                    member.Name,
                    HowToWrite(member.DslType),
                ])
            );
    }

    private static bool IsStorableAs(string dslType, string text) =>
        dslType switch
        {
            "Byte" or "Short" or "Int" or "Long" => LiteralTypes.Fits(
                text,
                GoodbType.From(dslType)
            ),
            "Char" => text.Length == 1,
            _ => true,
        };

    // A bound is only compared with, so it may be a number that the member cannot hold.
    private static bool IsValueFor(
        ConstraintKind kind,
        PropertyModel member,
        ConstraintArg argument
    ) =>
        IsWrittenAs(member.DslType, argument)
        && (kind != ConstraintKind.OneOf || IsStorableAs(member.DslType, argument.Value));

    private static bool HoldsValues(ConstraintKind kind) =>
        kind
            is ConstraintKind.Max
                or ConstraintKind.Min
                or ConstraintKind.MaxExclusive
                or ConstraintKind.MinExclusive
                or ConstraintKind.Range
                or ConstraintKind.OneOf;

    private static bool IsWrittenAs(string dslType, ConstraintArg argument) =>
        dslType switch
        {
            "Byte" or "Short" or "Int" or "Long" => IsNumber(argument),
            "Float" or "Double" => IsNumber(argument)
                && RealLiteral.IsInRange(argument.Value, dslType),
            "String" or "Char" => argument.IsString,
            "Bool" => !argument.IsString && argument.Value is "true" or "false",
            "Json" or "JsonText" => argument.IsString
                && JsonDocumentText.IsValid(argument.Value, dslType),
            _ => GoodbType.From(dslType).HasLiteral,
        };

    public static string HowToWrite(string dslType) =>
        dslType switch
        {
            "String" => "write it in quotes",
            "Char" => "write one character in quotes",
            "Bool" => "write true or false",
            "Bytes" => "Bytes has no literal; pass it as a parameter",
            "Json" or "JsonText" => JsonDocumentText.HowToWrite(dslType),
            "Uuid" => "write a Uuid in quotes",
            "Date" => "write \"yyyy-MM-dd\"",
            "Time" => "write \"HH:mm:ss\"",
            _ => "write a number in the range of the type",
        };

    // An argument that is neither a string nor a word is a number.
    private static bool IsNumber(ConstraintArg argument) =>
        !argument.IsString
        && argument.Value.Length > 0
        && !char.IsLetter(argument.Value[0])
        && argument.Value[0] != '_';
}
