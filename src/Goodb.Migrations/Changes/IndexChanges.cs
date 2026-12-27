using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Changes;

/// <summary>A change of one index of a table (063). It holds no rows of its own, so none of them deletes data.</summary>
internal abstract class IndexChange : DatabaseChange
{
    protected IndexChange(TableRef table, IndexDef index)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(index);

        Table = table;
        Index = index;
    }

    public TableRef Table { get; }

    public IndexDef Index { get; }

    public override IEnumerable<string> Schemas => Table.Schema is { } schema ? [schema] : [];
}

internal sealed class CreateIndex(TableRef table, IndexDef index) : IndexChange(table, index);

/// <summary>Removes an index, if it is there.</summary>
internal sealed class DropIndex(TableRef table, IndexDef index) : IndexChange(table, index);

/// <summary>Renames an index, if it is there: <see cref="IndexChange.Index"/> is what it is now.</summary>
internal sealed class RenameIndex : IndexChange
{
    public RenameIndex(TableRef table, IndexDef index, string name)
        : base(table, index)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Name = name;
    }

    public string Name { get; }
}
