namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>
/// The rows of a table that a foreign key over its columns would refuse: every column has a value, and no row of the
/// referenced table holds them all.
/// </summary>
internal static class OrphanedRows
{
    /// <param name="table">The referencing table, qualified and quoted.</param>
    /// <param name="columns">Its columns, quoted, each with the column that it refers to.</param>
    /// <param name="referencedTable">The referenced table, qualified and quoted.</param>
    public static string Query(
        string table,
        IReadOnlyList<(string Column, string Referenced)> columns,
        string referencedTable
    )
    {
        var matches = columns.Select(x => $"parent.{x.Referenced} = child.{x.Column}");
        var present = columns.Select(x => $"child.{x.Column} IS NOT NULL");

        return $"SELECT child.* FROM {table} AS child LEFT JOIN {referencedTable} AS parent "
            + $"ON {string.Join(" AND ", matches)} WHERE {string.Join(" AND ", present)} "
            + $"AND parent.{columns[0].Referenced} IS NULL;";
    }
}
