namespace Goodb.Migrations.Changes;

/// <summary>One statement of a migration, and what a person needs to be told when it fails.</summary>
/// <param name="Sql">The statement, without its <c>;</c>.</param>
/// <param name="Source">The statement of the file it comes from.</param>
/// <param name="Refusal">What it means when the rows that are there refuse the statement.</param>
/// <param name="IsAsWritten">Whether a person wrote it, in a <c>sql</c> block: it may end in a comment.</param>
/// <param name="EndsSqlBlock">Whether this statement is the last one of its <c>sql</c> block.</param>
internal record ChangeSql(
    string Sql,
    StatementSource Source,
    RowsThatRefuse? Refusal = null,
    bool IsAsWritten = false,
    bool EndsSqlBlock = false
)
{
    /// <summary>Why no script can hold it, or null: what has to be looked for in the database first.</summary>
    public virtual string? Unscriptable => null;

    /// <summary>
    /// The SQLSTATE of the failure by which it refuses in words of its own, which its SQL would add nothing to (112); null
    /// for a statement that has none.
    /// </summary>
    public string? RefusesWith { get; init; }

    /// <summary>
    /// The constraints that it removes where they are there, which <see cref="Sql"/> does not say: the database decides.
    /// </summary>
    public virtual IReadOnlyList<RemovalByName> RemovedByName => [];

    /// <summary>With its <c>;</c>, on a line of its own where a comment would swallow it.</summary>
    public string Terminated => IsAsWritten ? Sql + "\n;" : Sql + ";";
}

/// <summary>A constraint that is removed by its name, if it is there.</summary>
/// <param name="Name">The name, as the file says it.</param>
/// <param name="Drop">What the record of a run that removed it shows, without its <c>;</c>.</param>
internal sealed record RemovalByName(string Name, string Drop);

/// <summary>The failure by which the rows of a table refuse a statement, and the query that finds them.</summary>
/// <param name="SqlState">The SQLSTATE of that failure.</param>
/// <param name="Problem">What is wrong with the rows.</param>
/// <param name="Query">The query that lists them.</param>
internal sealed record RowsThatRefuse(string SqlState, string Problem, string Query);
