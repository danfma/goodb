namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>The statement that makes a view (099), which the server has to be new enough for.</summary>
internal sealed record MakeViewSql(string Statement, StatementSource Source)
    : ChangeSql(Statement, Source);
