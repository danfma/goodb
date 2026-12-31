using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>What the one column of a member holds, be it that of a value or that of a reference.</summary>
/// <param name="Type">The type of its values.</param>
/// <param name="Size">The size that the type says (079), or null.</param>
/// <param name="ColumnType">The type of the column on PostgreSQL where it is not that of the values (044), or null.</param>
internal sealed record HeldColumn(string Type, TypeSize? Size, DatabaseColumnType? ColumnType)
{
    public static HeldColumn Of(ReferenceColumn column) =>
        new(column.DslType, column.Size, column.ColumnType);
}
