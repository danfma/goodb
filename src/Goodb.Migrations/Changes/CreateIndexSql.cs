namespace Goodb.Migrations.Changes;

/// <summary>The statement that creates an index (063), which fails where one of its name is there.</summary>
internal sealed record CreateIndexSql(
    string Sql,
    StatementSource Source,
    RowsThatRefuse? Refusal = null
) : ChangeSql(Sql, Source, Refusal);
