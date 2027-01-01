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

/// <summary>
/// A value that C# holds and sends as it is, which a column that would round it refuses (079). What SQL computes is not
/// one. The values of a <see cref="RowColumnInput"/> are not here: one column of rows may have several limits.
/// </summary>
internal abstract record LimitableInput(ConvertedValue? Converted) : SqlInput(Converted)
{
    /// <summary>
    /// The digits after the point that the column holds which it is assigned to, or null where nothing is refused of it.
    /// </summary>
    public DecimalLimit? Limit { get; init; }
}

/// <summary>A parameter of the unit.</summary>
/// <param name="Name">The name it is declared with.</param>
/// <param name="ReadsValue">
/// Whether what is bound is the value that a parameter of a value type that may be missing holds, which its clause has made sure of.
/// </param>
/// <param name="Converted">What the value, or the part of it that is bound, is in C# where the user gives it a type.</param>
/// <param name="Part">The property of the composite key it holds that is bound; null for a value.</param>
internal sealed record ParameterInput(
    string Name,
    bool ReadsValue,
    ConvertedValue? Converted,
    ReferenceKeyPart? Part
) : LimitableInput(Converted)
{
    /// <summary>
    /// Whether it is declared <c>name: Type?</c> (052), so that it, or a <see cref="Part"/> of it, may not be there.
    /// </summary>
    public bool MayBeMissing { get; init; }

    /// <summary>
    /// Whether it is a list or a key of a map that a condition of the SQL asks for before it is read (#423). Without one any other may
    /// then be sent in its place, as that condition decides alone.
    /// </summary>
    public bool IsAskedForInSql { get; init; }
}

/// <summary>Whether a list that may be missing is there: true, or no value where it is not (#423).</summary>
/// <param name="Name">The name of the parameter.</param>
internal sealed record PresenceInput(string Name) : SqlInput;

/// <summary>The digits after the point that a column holds, in each database (079).</summary>
/// <param name="Member">The member that is assigned, as <c>Entity.member</c>.</param>
/// <param name="PostgreSql">The limit of PostgreSQL, which rounds what is over it, or null without one.</param>
/// <param name="Sqlite">That of SQLite, which only the size of the type gives.</param>
internal sealed record DecimalLimit(string Member, DecimalHeld? PostgreSql, DecimalHeld? Sqlite)
{
    /// <summary>
    /// The limit of a column, or null for one of none. Only a <c>Decimal</c> is held: a <c>String</c> may be kept in a
    /// <c>numeric</c>, and its value is a text.
    /// </summary>
    /// <param name="member">The member that is assigned, as <c>Entity.member</c>.</param>
    /// <param name="stored">What the column is kept as.</param>
    /// <param name="size">The size that the type says, which SQLite holds; null for a column that has no check.</param>
    public static DecimalLimit? Of(string member, StoredType stored, TypeSize? size)
    {
        if (stored.Value.Name != "Decimal")
        {
            return null;
        }

        var sqlite = size is { Scale: { } scale } sized
            ? new DecimalHeld(scale, $"Decimal{sized}")
            : null;

        var postgres = PostgreSqlHeld(stored.Column, size, sqlite);

        return postgres is null && sqlite is null
            ? null
            : new DecimalLimit(member, postgres, sqlite);
    }

    // A size that no column type replaces is said the same in both.
    private static DecimalHeld? PostgreSqlHeld(
        DatabaseColumnType? column,
        TypeSize? size,
        DecimalHeld? sqlite
    )
    {
        if (sqlite is not null && column == size?.ColumnType)
        {
            return sqlite;
        }

        return column is { Digits: { } digits } named
            ? new DecimalHeld(digits.Scale, named.Sql)
            : null;
    }
}

/// <summary>What one database holds of a number.</summary>
/// <param name="Places">The digits after the point.</param>
/// <param name="Size">The type as a message names it.</param>
internal sealed record DecimalHeld(int Places, string Size);

/// <summary>The result of an earlier <c>with</c> binding of the mutation.</summary>
/// <param name="Name">The name of the binding.</param>
/// <param name="Converted">What the value, or the part of it that is bound, is in C# where the user gives it a type.</param>
/// <param name="Part">The property of the composite key it holds that is bound; null for a binding of one value.</param>
internal sealed record BindingInput(string Name, ConvertedValue? Converted, ReferenceKeyPart? Part)
    : LimitableInput(Converted)
{
    /// <summary>Whether there may be no key to read the part of, as that of an optional reference.</summary>
    public bool MayBeMissing { get; init; }
}

/// <summary>The values of one member over the items of a list that an insert writes rows from (055).</summary>
/// <param name="Parameter">The parameter that holds the list.</param>
/// <param name="Member">
/// The path in C# from an item to the value: the property of the record, and for a reference the property of its key
/// too, such as <c>Venue.Id</c> or <c>Venue?.Id</c>.
/// </param>
/// <param name="Converted">What each value is in C# where the user gives it a type.</param>
internal sealed record RowColumnInput(string Parameter, string Member, ConvertedValue? Converted)
    : SqlInput(Converted)
{
    /// <summary>
    /// The digits after the point that each column holds which the values are assigned to (079): that of the insert, and
    /// one that the update of its conflict writes.
    /// </summary>
    public EquatableArray<DecimalLimit> Limits { get; init; } = new([]);
}

/// <summary>A value that the session holds (041).</summary>
/// <param name="RecordType">The generated record of the module, in full.</param>
/// <param name="Property">The property of the record.</param>
/// <param name="Converted">What the property is in C#, where the user gives it a type.</param>
internal sealed record SessionInput(string RecordType, string Property, ConvertedValue? Converted)
    : LimitableInput(Converted);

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
/// <param name="Guards">The parameters that have to be there for the clause that binds it.</param>
/// <param name="IsList">Whether it is the values of a list.</param>
internal sealed record SqlBind(
    SqlInput Input,
    GoodbType Type,
    IReadOnlyList<string> Guards,
    bool IsList = false
)
{
    /// <summary>
    /// Whether it is the name of a time zone (093). Generated code judges it before anything is sent where it is a
    /// parameter or a value of the session once the bindings are replaced.
    /// </summary>
    public bool NamesTimeZone { get; init; }
}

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
