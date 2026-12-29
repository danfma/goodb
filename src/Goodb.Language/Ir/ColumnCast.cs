using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir;

/// <summary>A cast to the type that <c>@postgres::column_type</c> gave a column (044).</summary>
/// <param name="Type">The type of the column.</param>
/// <param name="ValueType">The GoodbQL type of its values.</param>
internal sealed record ColumnCast(DatabaseColumnType Type, GoodbType ValueType)
{
    /// <summary>
    /// The type as the cast of a value writes it: without its modifiers, since an explicit cast to <c>varchar(n)</c>
    /// cuts a longer value without an error, and one to <c>numeric(p, s)</c> rounds it (079). A <c>Uuid</c> keeps them
    /// where the table takes the column type, which then holds it.
    /// </summary>
    public string Sql =>
        ValueType.Name == "Uuid" && ColumnTypeTable.IsTaken(Type, ValueType.Name)
            ? Type.Sql
            : Type.Unlimited;

    /// <summary>Null for a column of the type of its value type.</summary>
    public static ColumnCast? Of(StoredType stored) =>
        stored.Column is { } named ? new ColumnCast(named, stored.Value) : null;
}
