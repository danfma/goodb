using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A written value that <c>@one_of</c> does not list, with what it does list.</summary>
/// <param name="Listed">The values, as they are written.</param>
/// <param name="Meant">The one that the value is most likely a mistake for, or null.</param>
internal sealed record UnlistedValue(string Listed, string? Meant);

/// <summary>What the <c>@one_of</c> constraints of a member say of a value written in a unit.</summary>
internal static class ListedValues
{
    /// <summary>
    /// Why the member can neither hold nor be equal to the value, or null when it can, or when the build cannot tell.
    /// </summary>
    public static UnlistedValue? Refusal(PropertyModel member, string written)
    {
        // A column of another type may hold two texts to be one, as 'citext' does (044). The one of a size does not.
        var isOfAnotherType = member.ColumnType is { } column && column != member.Size?.ColumnType;

        if (isOfAnotherType || Value(member.DslType, written) is not { } value)
        {
            return null;
        }

        // Each constraint holds, so a value has to be in the list of each.
        foreach (var constraint in member.Constraints)
        {
            if (
                constraint is { Kind: ConstraintKind.OneOf, Database: null, Args.Count: > 0 }
                && constraint.Args.All(x => !value.Equals(Value(member.DslType, x.Value)))
            )
            {
                return new UnlistedValue(
                    string.Join(", ", constraint.Args.Select(Written)),
                    Meant(written, constraint.Args)
                );
            }
        }

        return null;
    }

    private static string Written(ConstraintArg value) =>
        value.IsString ? $"\"{value.Value}\"" : value.Value;

    // Only a text is mistyped: a number that is near another is another number.
    private static string? Meant(string written, IEnumerable<ConstraintArg> listed)
    {
        var texts = listed.Where(x => x.IsString).ToList();

        var otherCase = texts.FirstOrDefault(x =>
            string.Equals(x.Value, written, System.StringComparison.OrdinalIgnoreCase)
        );

        return otherCase is not null
            ? Written(otherCase)
            : ClosestName.To(written, texts.Select(x => (x.Value, Written(x))));
    }

    // What the databases compare: two spellings of one number, moment or identifier are one value. Null for a text that
    // is no value of the type, which has its own error, and for a document.
    private static object? Value(string dslType, string text) =>
        dslType switch
        {
            "String" or "Char" or "Bool" => text,
            "Byte" or "Short" or "Int" or "Long" or "Decimal" => DecimalLiteral.TryParse(
                text,
                out var number
            )
                ? number
                : null,
            "Float" => float.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var single
            )
                ? single
                : null,
            "Double" => double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var real
            )
                ? real
                : null,
            "Uuid" => UuidLiteral.TryParse(text, out var id) ? id : null,
            "Date" => DateLiteral.TryParse(text, out var date) ? date : null,
            "Time" => TimeLiteral.TryParse(text, out var time) ? time : null,
            "DateTime" => InstantLiteral.TryParse(text, out var instant) ? instant : null,
            "LocalDateTime" => LocalDateTimeLiteral.TryParse(text, out var local) ? local : null,
            _ => null,
        };
}
