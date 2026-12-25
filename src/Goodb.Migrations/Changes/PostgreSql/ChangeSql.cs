namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>One statement of a migration on PostgreSQL, and what a person needs to be told when it fails.</summary>
/// <param name="Sql">The statement, without its <c>;</c>.</param>
/// <param name="Source">The statement of the file it comes from.</param>
/// <param name="Refusal">What it means when the rows that are there refuse the statement.</param>
/// <param name="IsAsWritten">Whether a person wrote it, in a <c>sql</c> block: it may end in a comment.</param>
internal sealed record ChangeSql(
    string Sql,
    StatementSource Source,
    RowsThatRefuse? Refusal = null,
    bool IsAsWritten = false
)
{
    /// <summary>With its <c>;</c>, on a line of its own where a comment would swallow it.</summary>
    public string Terminated => IsAsWritten ? Sql + "\n;" : Sql + ";";
}

/// <summary>The failure by which the rows of a table refuse a statement, and the query that finds them.</summary>
/// <param name="SqlState">The SQLSTATE of that failure.</param>
/// <param name="Problem">What is wrong with the rows.</param>
/// <param name="Query">The query that lists them.</param>
internal sealed record RowsThatRefuse(string SqlState, string Problem, string Query);
