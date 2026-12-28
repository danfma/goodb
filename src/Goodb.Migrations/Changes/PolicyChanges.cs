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
/// A policy that stays while what it says takes another name, which PostgreSQL follows, while its table changes name or
/// schema, or while another policy of the table comes, goes or is made again: what says which policy of Goodb it is is
/// written anew, where the database has what said it before. A database taken over by 'baseline' or 'mark' may be
/// without the policy, and gets it. One of that name that a person wrote is left as it is, to be told.
/// </summary>
internal sealed class RestatePolicy : DatabaseChange
{
    public RestatePolicy(AddPolicy policy, PolicyDef was)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(was);

        Policy = policy;
        Was = was;
    }

    /// <summary>The change that would make it.</summary>
    public AddPolicy Policy { get; }

    /// <summary>The policy as the database was last given it.</summary>
    public PolicyDef Was { get; }

    public override IEnumerable<string> Schemas => Policy.Schemas;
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

/// <summary>
/// A policy that <c>adopt</c> says of a table that is there already (049). Nothing makes it: a script gives its
/// statements in comments, for a table that does not have it.
/// </summary>
internal sealed class StatedPolicy : DatabaseChange
{
    public StatedPolicy(AddPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        Policy = policy;
    }

    /// <summary>The change that would make it.</summary>
    public AddPolicy Policy { get; }

    // Nothing of it runs.
    public override IEnumerable<string> Schemas => [];
}

/// <summary>Turns <c>FORCE ROW LEVEL SECURITY</c> on for a table whose policy stays (082).</summary>
internal sealed class ForceRowSecurity : DatabaseChange
{
    public ForceRowSecurity(TableRef table)
    {
        ArgumentNullException.ThrowIfNull(table);

        Table = table;
    }

    public TableRef Table { get; }

    public override IEnumerable<string> Schemas => Table.Schema is { } schema ? [schema] : [];
}

/// <summary>Turns <c>FORCE ROW LEVEL SECURITY</c> off for a table that no longer declares <c>force: true</c> (082).</summary>
internal sealed class UnforceRowSecurity : DatabaseChange
{
    public UnforceRowSecurity(TableRef table)
    {
        ArgumentNullException.ThrowIfNull(table);

        Table = table;
    }

    public TableRef Table { get; }

    public override IEnumerable<string> Schemas => Table.Schema is { } schema ? [schema] : [];
}
