using System.Collections.Generic;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The size that a type says of its column (079): <c>String(n)</c>, or <c>Decimal(p, s)</c>. It is a
/// <c>varchar(n)</c> or a <c>numeric(p,s)</c> on PostgreSQL, and a <c>CHECK</c> on SQLite.
/// </summary>
internal readonly record struct TypeSize
{
    public const int MostCharacters = 10485760;

    // What a 'decimal' of C# holds.
    public const int MostDigits = 28;

    private TypeSize(int length, int? scale)
    {
        Length = length;
        Scale = scale;
    }

    /// <summary>The characters of a text, or the digits of a number.</summary>
    public int Length { get; }

    /// <summary>The digits after the point of a number; null for a text.</summary>
    public int? Scale { get; }

    public DatabaseColumnType ColumnType =>
        DatabaseColumnType
            .From(Scale is { } scale ? $"numeric({Length},{scale})" : $"varchar({Length})")!
            .Value with
        {
            IsOfSize = true,
        };

    /// <summary>As it is written after the name of the type.</summary>
    public override string ToString() =>
        Scale is { } scale ? $"({Length}, {scale})" : $"({Length})";

    /// <summary>Whether a member of the size <paramref name="to"/> holds every value of one of <paramref name="from"/>.</summary>
    public static bool Holds(TypeSize? to, TypeSize? from)
    {
        if (to is not { } target)
        {
            return true;
        }

        return from is { } source
            && (target.Scale ?? 0) >= (source.Scale ?? 0)
            && target.Length - (target.Scale ?? 0) >= source.Length - (source.Scale ?? 0);
    }

    /// <summary>Whether a type takes a size at all.</summary>
    public static bool IsTakenBy(string dslType) => dslType is "String" or "Decimal";

    /// <summary>The size that the numbers say of a type that takes one, or null when they say none.</summary>
    public static TypeSize? From(string dslType, IReadOnlyList<int> numbers) =>
        dslType switch
        {
            "String" when numbers.Count == 1 && numbers[0] is >= 1 and <= MostCharacters =>
                new TypeSize(numbers[0], scale: null),
            "Decimal"
                when numbers.Count == 2
                    && numbers[0] is >= 1 and <= MostDigits
                    && numbers[1] >= 0
                    && numbers[1] <= numbers[0] => new TypeSize(numbers[0], numbers[1]),
            _ => null,
        };

    /// <summary>What a type that takes a size is told when the numbers are none of one.</summary>
    public static string Expected(string dslType) =>
        dslType == "String"
            ? $"a String takes one whole number from 1 to {MostCharacters}, as in String(120)"
            : $"a Decimal takes its digits, from 1 to {MostDigits}, and those after the point, "
                + "as in Decimal(18, 2); one of no digits after the point is Decimal(18, 0)";
}
