using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Changes;

/// <summary>Turns row security on for a table and creates its policy (041).</summary>
internal sealed class AddPolicy : DatabaseChange
{
    public AddPolicy(TableRef table, PolicyDef policy)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(policy);

        Table = table;
        Policy = policy;
    }

    public TableRef Table { get; }

    public PolicyDef Policy { get; }

    public override IEnumerable<string> Schemas => Table.Schema is { } schema ? [schema] : [];
}

/// <summary>
/// Drops the policy of a table. It comes back under another form in the same migration, or the table is left without
/// one, and then its row security goes too: a table with row security and no policy gives no row to anybody.
/// </summary>
internal sealed class DropPolicy : DatabaseChange
{
    public DropPolicy(TableRef table, string name, bool isReplaced)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Table = table;
        Name = name;
        IsReplaced = isReplaced;
    }

    public TableRef Table { get; }

    public string Name { get; }

    public bool IsReplaced { get; }

    public override IEnumerable<string> Schemas => Table.Schema is { } schema ? [schema] : [];
}
