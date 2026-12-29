namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a column is kept as (044). The two go together, so that who reads a column cannot leave out the type that the
/// database gives it: PostgreSQL then compares it with a value of another type, or hands it to a reader of another.
/// </summary>
/// <param name="Value">The GoodbQL type of its values.</param>
/// <param name="Column">The type that <c>@postgres::column_type</c> gave it, or null for that of its values.</param>
internal sealed record StoredType(GoodbType Value, DatabaseColumnType? Column)
{
    /// <summary>
    /// Whether the database may find a value of the column equal to a text that is not the same, as a column of another
    /// type (044) does with <c>citext</c> and <c>char(n)</c>. A <c>text</c> and a <c>varchar</c>, sized or not, do not.
    /// </summary>
    public bool MayEqualAnotherText =>
        Value == GoodbType.String && Column is { Name: not ("text" or "varchar") };

    public static StoredType Of(string dslType, DatabaseColumnType? column) =>
        new(GoodbType.From(dslType), column);

    /// <summary>The type of a column that a statement makes for itself, which no annotation types.</summary>
    public static StoredType Plain(GoodbType value) => new(value, null);
}
