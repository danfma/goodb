namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>
/// What fails, before a materialized view is made, where it would keep the rows of a table with row level security (099,
/// <c>ORM699</c>).
/// </summary>
internal sealed record RefuseRowSecuritySql(string Statement, StatementSource Source)
    : ChangeSql(Statement, Source);
