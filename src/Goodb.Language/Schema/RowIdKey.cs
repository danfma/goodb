using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The member that SQLite takes as the number of a row: a key of one column of integers. SQLite finds no partial index
/// for a conflict target that names it (063).
/// </summary>
internal static class RowIdKey
{
    public static PropertyModel? Of(EntityModel entity) =>
        EntityColumns.SingleKey(entity) is { } key && IsNumber(key.DslType) ? key : null;

    /// <summary>
    /// Whether a key of one column of the type is the number of the row, which SQLite gives to a row that has none, whatever
    /// the <c>DEFAULT</c> of the column says (125).
    /// </summary>
    public static bool IsNumber(string dslType) =>
        SqliteRenderer.Instance.TypeName(dslType) == "INTEGER";
}
