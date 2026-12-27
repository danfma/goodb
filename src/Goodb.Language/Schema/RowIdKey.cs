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
        EntityColumns.SingleKey(entity) is { } key
        && SqliteRenderer.Instance.TypeName(key.DslType) == "INTEGER"
            ? key
            : null;
}
