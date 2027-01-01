using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The column types that each GoodbQL type may have (044, 079): those that hold every value of it, and compare and order
/// as C# does. A <c>String</c> takes any. It also says which of them go back to the type's own column, and
/// which PostgreSQL turns into that column by itself, a value that it rounds too (116).
/// </summary>
internal static class ColumnTypeTable
{
    // A 'Guid' is written as 36 characters.
    private const int UuidLength = 36;

    private static readonly string[] Numbers = ["numeric", "decimal"];
    private static readonly string[] Smallints = ["smallint", "int2"];
    private static readonly string[] Integers = ["integer", "int", "int4"];
    private static readonly string[] Bigints = ["bigint", "int8"];
    private static readonly string[] Texts = ["text", "varchar", "char", "character", "bpchar"];

    // The names of each type, those of PostgreSQL included. 'String' takes any and is not here.
    private static readonly Dictionary<string, string[]> Names = new(System.StringComparer.Ordinal)
    {
        ["Uuid"] = ["uuid", .. Texts],
        ["Byte"] = [.. Smallints, .. Integers, .. Bigints, .. Numbers],
        ["Short"] = [.. Smallints, .. Integers, .. Bigints, .. Numbers],
        ["Int"] = [.. Integers, .. Bigints, .. Numbers],
        ["Long"] = [.. Bigints, .. Numbers],
        ["Decimal"] = [.. Numbers],
        ["Float"] = ["real", "float4", "float8"],
        ["Double"] = ["float8"],
        // Not 'char(1)': PostgreSQL reads a space in it as no character.
        ["Char"] = ["text", "varchar"],
        ["Bool"] = ["boolean", "bool"],
        ["DateTime"] = ["timestamptz"],
        ["LocalDateTime"] = ["timestamp"],
        ["Date"] = ["date"],
        ["Time"] = ["time"],
        ["Json"] = ["jsonb"],
        ["JsonText"] = ["json"],
        ["Bytes"] = ["bytea"],
    };

    // What the column that a GoodbQL type has without an annotation holds every value of. 'String' holds any.
    private static readonly Dictionary<string, string[]> Held = new(System.StringComparer.Ordinal)
    {
        ["Byte"] = [.. Smallints],
        ["Short"] = [.. Smallints],
        ["Int"] = [.. Smallints, .. Integers],
        ["Long"] = [.. Smallints, .. Integers, .. Bigints],
        ["Decimal"] = [.. Smallints, .. Integers, .. Bigints, .. Numbers],
        ["Float"] = ["real", "float4"],
        ["Double"] = ["real", "float4", "float8"],
        ["Char"] = ["text", "varchar"],
        ["Bool"] = ["boolean", "bool"],
        ["DateTime"] = ["timestamptz"],
        ["LocalDateTime"] = ["timestamp"],
        ["Date"] = ["date"],
        ["Time"] = ["time"],
        ["Json"] = ["jsonb"],
        ["JsonText"] = ["json"],
        ["Bytes"] = ["bytea"],
    };

    private static readonly string[] AnyNumber =
    [
        .. Smallints,
        .. Integers,
        .. Bigints,
        .. Numbers,
        "real",
        "float4",
        "float8",
    ];

    private static readonly string[] Documents = ["jsonb", "json"];

    // What PostgreSQL converts to the column that a GoodbQL type has without an annotation, with no cast and by no time zone
    // of the session. It makes a text of any type.
    private static readonly Dictionary<string, string[]> Converted = new(
        System.StringComparer.Ordinal
    )
    {
        ["Uuid"] = ["uuid"],
        ["Byte"] = AnyNumber,
        ["Short"] = AnyNumber,
        ["Int"] = AnyNumber,
        ["Long"] = AnyNumber,
        ["Decimal"] = AnyNumber,
        ["Float"] = AnyNumber,
        ["Double"] = AnyNumber,
        ["Bool"] = ["boolean", "bool"],
        ["DateTime"] = ["timestamptz"],
        ["LocalDateTime"] = ["timestamp", "date"],
        ["Date"] = ["date", "timestamp"],
        ["Time"] = ["time", "timetz", "timestamp"],
        ["Json"] = Documents,
        ["JsonText"] = Documents,
        ["Bytes"] = ["bytea"],
    };

    // The names whose conversion is known: no other is judged.
    private static readonly HashSet<string> JudgedNames = new(
        [.. Texts, "nchar", "citext", .. Converted.Values.SelectMany(x => x)],
        System.StringComparer.Ordinal
    );

    /// <summary>
    /// Whether PostgreSQL puts a value of <paramref name="column"/> in the column that the type has without an annotation as
    /// it is. A type that the table does not know, as a domain, is taken: only the database says what it is.
    /// </summary>
    public static bool IsConvertedToItsOwn(DatabaseColumnType column, string dslType) =>
        !Converted.TryGetValue(dslType, out var names)
        || names.Contains(column.Name)
        || !JudgedNames.Contains(column.Name);

    /// <summary>Whether the table takes the column type for the type; none is the type's own.</summary>
    public static bool IsTaken(DatabaseColumnType? column, string dslType) =>
        column is not { } named || Refusal(named, dslType, size: null) is null;

    /// <summary>
    /// Whether every value of a column of <paramref name="column"/> goes back to the column that the type has without an
    /// annotation.
    /// </summary>
    public static bool IsHeldByItsOwn(DatabaseColumnType column, string dslType) =>
        dslType == "String"
        || (Held.TryGetValue(dslType, out var names) && names.Contains(column.Name));

    /// <summary>
    /// Why a column of <paramref name="column"/> does not hold every value of the type, or null when it does.
    /// </summary>
    public static string? Refusal(DatabaseColumnType column, string dslType, TypeSize? size)
    {
        if (dslType == "String")
        {
            return size is { } sized && column.Characters < sized.Length
                ? $"String{sized} holds {sized.Length} characters and {column.Sql} holds {column.Characters}; "
                    + "write a smaller size, or a larger column"
                : null;
        }

        if (!Names.TryGetValue(dslType, out var names))
        {
            return $"a {dslType} has no other column type";
        }

        return names.Contains(column.Name)
            ? ModifierRefusal(column, dslType, size)
            : $"{Takes(dslType)}; {column.Sql} {WhyNot(column, dslType)}";
    }

    // The modifiers of a type that the table takes for the GoodbQL type.
    private static string? ModifierRefusal(
        DatabaseColumnType column,
        string dslType,
        TypeSize? size
    )
    {
        var holds = dslType switch
        {
            "Uuid" => column.Name switch
            {
                "varchar" => column.Modifiers.Length == 0 || column.Length >= UuidLength,
                "char" or "character" or "bpchar" => column.Length == UuidLength,
                _ => column.Modifiers.Length == 0,
            },
            "Char" => column.Name == "varchar"
                ? column.Modifiers.Length == 0 || column.Length >= 1
                : column.Modifiers.Length == 0,
            "Decimal" => HoldsDigits(column, size),
            _ => column.Modifiers.Length == 0,
        };

        if (holds)
        {
            return null;
        }

        var why =
            dslType == "Decimal" && size is { } sized
                ? $"Decimal{sized} has {sized.Length - sized.Scale} digits before the point and {sized.Scale} after it, "
                    + $"which {column.Sql} does not hold; write a smaller size, or a larger column"
                : "does not hold every value by its size";

        return dslType == "Decimal" && size is not null
            ? why
            : $"{Takes(dslType)}; {column.Sql} {why}";
    }

    // A column without modifiers holds any number; 'numeric(p)' has no digits after the point.
    private static bool HoldsDigits(DatabaseColumnType column, TypeSize? size)
    {
        if (column.Modifiers.Length == 0 || size is not { Scale: { } scale } sized)
        {
            return true;
        }

        return column.Digits is { } digits
            && digits.Scale >= scale
            && digits.Precision - digits.Scale >= sized.Length - scale;
    }

    private static string Takes(string dslType) =>
        dslType switch
        {
            "Uuid" =>
                "a Uuid is kept in uuid, text, varchar, varchar(n) with n of 36 or more, or char(36)",
            "Char" => "a Char is kept in text, varchar or varchar(n)",
            "Decimal" => "a Decimal is kept in numeric or numeric(p,s)",
            _ => $"a {dslType} is kept in {string.Join(", ", Names[dslType])}",
        };

    private static string WhyNot(DatabaseColumnType column, string dslType)
    {
        if (!Names.Values.Any(x => x.Contains(column.Name)))
        {
            return "is a type that Goodb does not know";
        }

        if (dslType == "Char" && column.Name is "char" or "character" or "bpchar")
        {
            return "reads a space as no character";
        }

        if (Texts.Contains(column.Name))
        {
            return "would order the values as texts";
        }

        return (dslType, column.Name) switch
        {
            ("Int", _) when Smallints.Contains(column.Name) => "does not hold its range",
            ("Long", _) when Smallints.Contains(column.Name) || Integers.Contains(column.Name) =>
                "does not hold its range",
            ("Double", "real" or "float4") => "does not hold its range",
            _ => "has no conversion that keeps every value",
        };
    }
}
