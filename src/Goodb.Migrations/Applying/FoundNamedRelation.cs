namespace Goodb.Migrations.Applying;

/// <summary>
/// An index of a table, or whatever else holds the name that a constraint of it is to have. Read from PostgreSQL alone,
/// where a unique constraint shares its name with its index, and so with every relation of the schema.
/// </summary>
/// <param name="Name">Its name in the database.</param>
/// <param name="Index">The index, or null when it is a relation of another kind.</param>
internal sealed record FoundNamedRelation(string Name, FoundIndex? Index)
{
    /// <summary>The table of the index, without its schema, which is that of the index; empty when it is no index.</summary>
    public string Table { get; init; } = string.Empty;

    /// <summary>Whether it is an index of the table that is looked at.</summary>
    public bool IsOnTable { get; init; }

    /// <summary>The constraint that it is the index of, or null.</summary>
    public string? Constraint { get; init; }

    /// <summary>
    /// Whether PostgreSQL writes its key as the names of the columns alone, so that each has the operator class, the
    /// collation and the order that a constraint gives it.
    /// </summary>
    public bool HasPlainKey { get; init; }

    /// <summary>Whether its table is partitioned, or it is the part that a partition has of the index of such a table.</summary>
    public bool IsOfPartitions { get; init; }
}
