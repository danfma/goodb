namespace Goodb.Migrations.Changes;

/// <summary>A data statement of a migration, whose rows affected are told.</summary>
internal sealed record DataSql(string Sql, StatementSource Source) : ChangeSql(Sql, Source);
