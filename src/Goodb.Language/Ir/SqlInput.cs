using System;
using System.Collections.Generic;
using System.Globalization;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir;

/// <summary>
/// A value a statement binds: its content, in no language but for the C# type that the user names for it. Two with the
/// same content are equal, so that the uses of one value share one parameter.
/// </summary>
/// <param name="Converted">
/// What it is in C#, where that is a type of the user (045). Null for any other, and for what binds another input, which
/// says it itself.
/// </param>
internal abstract record SqlInput(ConvertedValue? Converted = null);

/// <summary>What a bound value is in C#, where that is a type of the user (045).</summary>
/// <param name="Type">The type.</param>
/// <param name="MayBeNull">Whether the expression may hold no value, which the converter is not given.</param>
internal sealed record ConvertedValue(CSharpType Type, bool MayBeNull)
{
    /// <summary>What a value of <paramref name="type"/> is, or null where the user gives it none.</summary>
    public static ConvertedValue? Of(CSharpType? type, bool mayBeNull) =>
        type is null ? null : new ConvertedValue(type, mayBeNull);
}

/// <summary>A parameter of the unit.</summary>
/// <param name="Name">The name it is declared with.</param>
/// <param name="ReadsValue">
/// Whether what is bound is the value that an optional parameter of a value type holds, which its clause has made sure of.
/// </param>
/// <param name="Converted">What the value, or the part of it that is bound, is in C# where the user gives it a type.</param>
/// <param name="Part">The property of the composite key it holds that is bound; null for a value.</param>
internal sealed record ParameterInput(
    string Name,
    bool ReadsValue,
    ConvertedValue? Converted,
    ReferenceKeyPart? Part
) : SqlInput(Converted)
{
    /// <summary>
    /// Whether it is declared <c>name: Type?</c> (052), so that it, or a <see cref="Part"/> of it, may not be there.
    /// </summary>
    public bool MayBeMissing { get; init; }
}

/// <summary>The result of an earlier <c>with</c> binding of the mutation.</summary>
/// <param name="Name">The name of the binding.</param>
/// <param name="Converted">What the value, or the part of it that is bound, is in C# where the user gives it a type.</param>
/// <param name="Part">The property of the composite key it holds that is bound; null for a binding of one value.</param>
internal sealed record BindingInput(string Name, ConvertedValue? Converted, ReferenceKeyPart? Part)
    : SqlInput(Converted);

/// <summary>The values of one member over the items of a list that an insert writes rows from (055).</summary>
/// <param name="Parameter">The parameter that holds the list.</param>
/// <param name="Member">
/// The path in C# from an item to the value: the property of the record, and for a reference the property of its key
/// too, such as <c>Venue.Id</c> or <c>Venue?.Id</c>.
/// </param>
/// <param name="Converted">What each value is in C# where the user gives it a type.</param>
internal sealed record RowColumnInput(string Parameter, string Member, ConvertedValue? Converted)
    : SqlInput(Converted);

/// <summary>A value that the session holds (041).</summary>
/// <param name="RecordType">The generated record of the module, in full.</param>
/// <param name="Property">The property of the record.</param>
/// <param name="Converted">What the property is in C#, where the user gives it a type.</param>
internal sealed record SessionInput(string RecordType, string Property, ConvertedValue? Converted)
    : SqlInput(Converted);

/// <summary>The one value that <c>+=</c> or <c>-=</c> gives a collection, bound as a collection of one (037).</summary>
internal sealed record ElementInput(SqlInput Value) : SqlInput;

/// <summary>The key of an item of a <c>Map</c>, bound as the text that names it.</summary>
/// <param name="Value">The key.</param>
/// <param name="Type">Its type.</param>
internal sealed record MapKeyInput(SqlInput Value, GoodbType Type) : SqlInput;

/// <summary>The value of an item of a <c>Map</c>, bound as its JSON.</summary>
/// <param name="Value">The value.</param>
/// <param name="Type">Its type.</param>
internal sealed record MapValueInput(SqlInput Value, GoodbType Type) : SqlInput;

/// <summary>A constant of the unit, read at build time. Its type is that of the <see cref="SqlBind"/> that holds it.</summary>
internal abstract record ConstantInput : SqlInput
{
    private const NumberStyles Real = NumberStyles.Float;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>The constant that a condition or an expression writes, a number with the digits it is written with.</summary>
    /// <param name="text">The literal, without its quotes. It has to be a value of the type.</param>
    /// <param name="type">The type.</param>
    public static ConstantInput Written(string text, GoodbType type) =>
        type.Name switch
        {
            "Byte" or "Short" or "Int" or "Long" or "Float" or "Double" or "Decimal" =>
                new NumberConstant(text),
            "Bool" => new BooleanConstant(bool.Parse(text)),
            _ => OfText(type.Name, text),
        };

    /// <summary>
    /// The constant that a member of <paramref name="type"/> is assigned: a number is that of its type, whatever digits
    /// wrote it.
    /// </summary>
    /// <param name="text">The literal, without its quotes. It has to be a value of the type.</param>
    /// <param name="type">The type of the member.</param>
    public static ConstantInput Assigned(string text, GoodbType type) =>
        type.Name switch
        {
            "Byte" => new NumberConstant(byte.Parse(text, Invariant).ToString(Invariant)),
            "Short" => new NumberConstant(short.Parse(text, Invariant).ToString(Invariant)),
            "Int" => new NumberConstant(int.Parse(text, Invariant).ToString(Invariant)),
            "Long" => new NumberConstant(long.Parse(text, Invariant).ToString(Invariant)),
            "Float" => new NumberConstant(
                float.Parse(text, Real, Invariant).ToString("R", Invariant)
            ),
            "Double" => new NumberConstant(
                double.Parse(text, Real, Invariant).ToString("R", Invariant)
            ),
            // In quotes or not.
            "Decimal" => new NumberConstant(
                decimal.Parse(text, Real, Invariant).ToString(Invariant)
            ),
            _ => OfText(type.Name, text),
        };

    private static ConstantInput OfText(string type, string text) =>
        type switch
        {
            "String" or "Json" or "JsonText" => new TextConstant(text),
            "Char" => new CharConstant(text[0]),
            "Uuid" when UuidLiteral.TryParse(text, out var id) => new UuidConstant(id),
            "DateTime" when InstantLiteral.TryParse(text, out var ticks) => new InstantConstant(
                ticks
            ),
            "LocalDateTime" when LocalDateTimeLiteral.TryParse(text, out var ticks) =>
                new LocalDateTimeConstant(ticks),
            "Date" when DateLiteral.TryParse(text, out var date) => new DateConstant(date),
            "Time" when TimeLiteral.TryParse(text, out var ticks) => new TimeConstant(ticks),
            // A literal that was not checked: a defect of the build, which must not be bound as some other value.
            _ => throw new InvalidOperationException(
                $"'{text}' was to be bound as a {type}, which it is not."
            ),
        };
}

/// <summary>A <c>String</c>, <c>Json</c> or <c>JsonText</c>.</summary>
internal sealed record TextConstant(string Text) : ConstantInput;

/// <summary>A <c>Char</c>.</summary>
internal sealed record CharConstant(char Value) : ConstantInput;

/// <summary>A number, as its digits.</summary>
internal sealed record NumberConstant(string Text) : ConstantInput;

/// <summary>A <c>Bool</c>.</summary>
internal sealed record BooleanConstant(bool Value) : ConstantInput;

/// <summary>A <c>Uuid</c>.</summary>
internal sealed record UuidConstant(Guid Value) : ConstantInput;

/// <summary>A <c>DateTime</c>: an instant, in the ticks of UTC.</summary>
internal sealed record InstantConstant(long Ticks) : ConstantInput;

/// <summary>A <c>LocalDateTime</c>: the ticks of a date and a time without a zone.</summary>
internal sealed record LocalDateTimeConstant(long Ticks) : ConstantInput;

/// <summary>A <c>Date</c>.</summary>
internal sealed record DateConstant(DateTime Value) : ConstantInput;

/// <summary>A <c>Time</c>: the ticks since midnight.</summary>
internal sealed record TimeConstant(long Ticks) : ConstantInput;

/// <summary>A value the statement binds, and the parameters its clause depends on.</summary>
/// <param name="Input">What is bound.</param>
/// <param name="Type">The type it is bound as, which may be the member's and not the value's own.</param>
/// <param name="Guards">The optional parameters that have to be there for the clause that binds it.</param>
/// <param name="IsList">Whether it is the values of a list.</param>
internal sealed record SqlBind(
    SqlInput Input,
    GoodbType Type,
    IReadOnlyList<string> Guards,
    bool IsList = false
);

/// <summary>One property of a composite key that a parameter or a binding holds (040).</summary>
/// <param name="Property">The property of the key type.</param>
internal sealed record ReferenceKeyPart(string Property)
{
    /// <summary>The C# type of the user that the property has (045), or null.</summary>
    public CSharpType? CSharp { get; init; }

    /// <summary>What it is as a bound value. A key that is there has all its parts.</summary>
    public ConvertedValue? Converted => ConvertedWhere(keyMayBeMissing: false);

    /// <summary>What it is as a bound value, where the key that holds it may be missing (052).</summary>
    public ConvertedValue? ConvertedWhere(bool keyMayBeMissing) =>
        ConvertedValue.Of(CSharp, keyMayBeMissing);
}
