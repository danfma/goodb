using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir;

/// <summary>A cast to the type that <c>@postgres::column_type</c> gave a column (044).</summary>
/// <param name="Type">The type of the column.</param>
/// <param name="ValueType">The GoodbQL type of its values.</param>
internal sealed record ColumnCast(DatabaseColumnType Type, GoodbType ValueType)
{
    /// <summary>
    /// The type as the cast of a value writes it. A text is written without the length, since an explicit cast to
    /// <c>varchar(n)</c> cuts a longer value without an error; a <c>Uuid</c> always fits.
    /// </summary>
    public string Sql => ValueType == GoodbType.String ? Type.Unlimited : Type.Sql;

    /// <summary>Null for a column of the type of its value type.</summary>
    public static ColumnCast? Of(DatabaseColumnType? type, GoodbType valueType) =>
        type is { } named ? new ColumnCast(named, valueType) : null;
}
