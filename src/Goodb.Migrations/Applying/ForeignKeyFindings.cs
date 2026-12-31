using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying;

/// <summary>What a foreign key does with its rows, as read from a database catalog (084).</summary>
internal enum DatabaseReferentialAction
{
    NoAction,
    Cascade,
    SetNull,
    SetDefault,
    Restrict,
}

/// <summary>One foreign key read from a database catalog (084).</summary>
internal sealed record FoundForeignKey(
    string? Name,
    TableRef Target,
    IReadOnlyList<ForeignKeyColumn> Columns,
    DatabaseReferentialAction Action,
    IReadOnlyList<string> SetNullColumns,
    bool IsValid = true
)
{
    /// <summary>When the database checks it (097).</summary>
    public ForeignKeyCheckTime CheckTime { get; init; }

    /// <summary>
    /// Whether a transaction may change when it is checked, whatever <see cref="CheckTime"/> is. Read from PostgreSQL alone:
    /// in SQLite <c>PRAGMA defer_foreign_keys</c> does it for every key, so a clause that says it has nothing to lose.
    /// </summary>
    public bool IsDeferrable { get; init; }

    /// <summary>The <c>ON UPDATE</c> action, which GoodbQL has no word for.</summary>
    public DatabaseReferentialAction UpdateAction { get; init; }

    /// <summary>Whether it is <c>MATCH FULL</c>, which GoodbQL has no word for either.</summary>
    public bool IsMatchFull { get; init; }
}

/// <summary>What a database has of the foreign key delete rules of one table (084).</summary>
/// <param name="Table">The table, as a message names it.</param>
/// <param name="Mismatched">
/// Foreign keys where the database has a different delete rule or check time, or references a different key (<c>ORM598</c>).
/// </param>
/// <param name="Warnings">
/// Foreign keys where the schema declares no delete rule or check time and the database has a non-default one (remark only, never
/// a failure).
/// </param>
internal sealed record ForeignKeyFindings(
    string Table,
    IReadOnlyList<string> Mismatched,
    IReadOnlyList<string> Warnings
)
{
    /// <summary>Foreign keys declared by the schema that the database lacks completely (<c>ORM645</c>).</summary>
    public IReadOnlyList<string> Missing { get; init; } = [];

    /// <summary>Foreign keys present in PostgreSQL as <c>NOT VALID</c>.</summary>
    public IReadOnlyList<string> ValidationWarnings { get; init; } = [];
}
