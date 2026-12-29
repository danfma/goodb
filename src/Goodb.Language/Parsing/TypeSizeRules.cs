using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// What the size of a type, and that of the column, say of the rules of a member (079). Only the schema of a project is
/// held to it: a migration is history.
/// </summary>
internal static class TypeSizeRules
{
    /// <summary>Reports what is wrong with the rules of a scalar, against its size and its column.</summary>
    public static void Report(TokenStream tokens, ScalarTypeModel scalar)
    {
        foreach (var constraint in scalar.Constraints)
        {
            if (scalar.Size is { } size)
            {
                ReportAgainstSize(tokens, scalar.Name, constraint, size);
            }

            ReportAgainstColumn(
                tokens,
                $"Scalar '{scalar.Name}'",
                scalar.BaseDslType,
                scalar.Size,
                scalar.ColumnType,
                constraint
            );
        }
    }

    /// <summary>Reports what is wrong with the rules and the default of a member, against its size and its column.</summary>
    public static void Report(
        TokenStream tokens,
        PropertyModel member,
        IReadOnlyList<ConstraintModel> own,
        EquatableArray<ConstraintModel>? inheritedForOwnColumnType = null,
        LocationInfo? ownColumnLocation = null
    )
    {
        foreach (var constraint in own)
        {
            if (member.Size is { } size)
            {
                ReportAgainstSize(tokens, member.Name, constraint, size);
            }

            ReportAgainstColumn(
                tokens,
                $"Member '{member.Name}'",
                member.DslType,
                member.Size,
                member.ColumnType,
                constraint
            );
        }

        if (inheritedForOwnColumnType is { } inherited)
        {
            foreach (var constraint in inherited)
            {
                ReportAgainstColumn(
                    tokens,
                    $"Member '{member.Name}'",
                    member.DslType,
                    member.Size,
                    member.ColumnType,
                    constraint,
                    ownColumnLocation
                );
            }
        }

        ReportDefault(tokens, member);
    }

    /// <summary>
    /// Why a member does not hold a value that the schema or a unit writes, or null when it does: the database would
    /// refuse a longer text, and round a number without saying so.
    /// </summary>
    public static string? ValueFault(PropertyModel member, string written, bool isText)
    {
        var ofSize = member.Size switch
        {
            { Scale: { } scale } size => NumberFault(written, size.Length, scale, $"Decimal{size}"),
            { } size when isText && Characters(written) > size.Length =>
                $"is of more characters than String({size.Length}) holds",
            _ => null,
        };

        if (ofSize is not null)
        {
            return ofSize;
        }

        // A forced column may hold less than the size says.
        return member is { DslType: "Decimal", ColumnType: { Digits: { } digits } column }
            ? NumberFault(written, digits.Precision, digits.Scale, column.Sql)
            : null;
    }

    /// <summary>Refuses <c>@length(n)</c>, which everybody reads as "up to n" and means "exactly n".</summary>
    public static void ReportOneLength(
        TokenStream tokens,
        string dslType,
        IEnumerable<ConstraintModel> constraints
    )
    {
        foreach (
            var constraint in constraints.Where(x =>
                x.Kind == ConstraintKind.Length && x.Args.Count == 1 && Count(x, 0) is not null
            )
        )
        {
            var n = constraint.Args[0].Value;

            // Only a 'String' has a size to write instead.
            var size = dslType == "String" ? $"write String({n}) for the size, " : "write ";

            tokens.Report(
                DiagnosticDescriptors.ConstraintArgumentsMismatch,
                constraint.Location,
                SchemaValidator.KindName(constraint.Kind),
                $"of one number is refused: {size}@max_length({n}) for up to {n}, "
                    + $"or @length({n}, {n}) for exactly {n}"
            );
        }
    }

    private static void ReportAgainstSize(
        TokenStream tokens,
        string name,
        ConstraintModel constraint,
        TypeSize size
    )
    {
        var fault = FaultAgainst(constraint, size);

        if (fault is not null)
        {
            tokens.Report(
                DiagnosticDescriptors.RuleAgainstTypeSize,
                constraint.Location,
                "@" + SchemaValidator.KindName(constraint.Kind),
                name,
                fault
            );
        }
    }

    private static string? FaultAgainst(ConstraintModel constraint, TypeSize size)
    {
        if (size.Scale is null)
        {
            return LengthFault(constraint, size.Length) ?? ListedFault(constraint, size.Length);
        }

        var isOverValues =
            constraint.Kind
            is ConstraintKind.Min
                or ConstraintKind.Max
                or ConstraintKind.MinExclusive
                or ConstraintKind.MaxExclusive
                or ConstraintKind.Range
                or ConstraintKind.OneOf;

        return isOverValues
            ? constraint
                .Args.Select(x =>
                    NumberFault(x.Value, size.Length, size.Scale.Value, $"Decimal{size}")
                )
                .FirstOrDefault(x => x is not null)
            : null;
    }

    // What a rule over the length says of a String(n). '@length(n, n)' is exactly n, which the size does not say.
    private static string? LengthFault(ConstraintModel constraint, int size)
    {
        var most = constraint.Kind switch
        {
            ConstraintKind.MaxLength => Count(constraint, 0),
            ConstraintKind.Length when constraint.Args.Count == 2 => Count(constraint, 1),
            _ => null,
        };

        var least = constraint.Kind switch
        {
            ConstraintKind.MinLength => Count(constraint, 0),
            ConstraintKind.Length when constraint.Args.Count == 2 => Count(constraint, 0),
            _ => null,
        };

        if (least > size)
        {
            return $"asks for more characters than String({size}) holds";
        }

        return most >= size && !(least == size && most == size)
            ? $"says nothing that String({size}) does not: take it away, or make it less than {size}"
            : null;
    }

    private static string? ListedFault(ConstraintModel constraint, int size) =>
        constraint.Kind == ConstraintKind.OneOf
        && constraint.Args.Any(x => x.IsString && Characters(x.Value) > size)
            ? $"lists a value of more characters than String({size}) holds"
            : null;

    // A bound or a value of a number of that precision and scale with more digits than it holds, before or after the point.
    private static string? NumberFault(string written, int precision, int scale, string holder)
    {
        if (
            !decimal.TryParse(
                written,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var value
            )
        )
        {
            return null;
        }

        // A 'numeric' takes more digits than a 'decimal' has, which it then holds.
        var whole = precision - scale;
        var hasRoom = whole > TypeSize.MostDigits;

        return
            (scale > TypeSize.MostDigits || decimal.Round(value, scale) == value)
            && (value == 0m || hasRoom || System.Math.Abs(value) < PowerOfTen(whole))
            ? null
            : $"has the value {written}, which {holder} does not hold";
    }

    // A rule that asks for more than the column holds, where '@column_type' gave it a column.
    private static void ReportAgainstColumn(
        TokenStream tokens,
        string holder,
        string dslType,
        TypeSize? size,
        DatabaseColumnType? columnType,
        ConstraintModel constraint,
        LocationInfo? reportAt = null
    )
    {
        if (
            dslType != "String"
            || columnType is not { IsForced: false, Characters: { } held } column
            || size?.ColumnType == column
        )
        {
            return;
        }

        var asked = constraint.Kind switch
        {
            ConstraintKind.MaxLength or ConstraintKind.MinLength => Count(constraint, 0),
            ConstraintKind.Length when constraint.Args.Count == 2 => Count(constraint, 1),
            _ => null,
        };

        if (asked > held)
        {
            tokens.Report(
                DiagnosticDescriptors.UnusableColumnType,
                reportAt ?? constraint.Location,
                holder,
                column.Sql,
                $"@{SchemaValidator.KindName(constraint.Kind)} asks for {asked} characters and {column.Sql} holds "
                    + $"{held}; write a smaller rule, or a larger column. 'force: true' takes it anyway"
            );
        }
    }

    private static void ReportDefault(TokenStream tokens, PropertyModel member)
    {
        if (member.Default is not { Session: null, Call: null, IsNow: false } value)
        {
            return;
        }

        var fault = ValueFault(member, value.Text, value.IsString);

        if (fault is not null)
        {
            tokens.Report(
                DiagnosticDescriptors.RuleAgainstTypeSize,
                value.Location,
                "@default",
                member.Name,
                fault
            );
        }
    }

    private static int? Count(ConstraintModel constraint, int at) =>
        constraint.Args.Count > at
        && int.TryParse(
            constraint.Args[at].Value,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var count
        )
            ? count
            : null;

    // PostgreSQL counts code points, not the units of UTF-16.
    private static int Characters(string text) => text.Count(x => !char.IsLowSurrogate(x));

    private static decimal PowerOfTen(int digits)
    {
        if (digits < -TypeSize.MostDigits)
        {
            return 0m;
        }

        var power = 1m;

        if (digits < 0)
        {
            for (var i = 0; i < -digits; i++)
            {
                power /= 10m;
            }

            return power;
        }

        for (var i = 0; i < digits; i++)
        {
            power *= 10m;
        }

        return power;
    }
}
