using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <inheritdoc cref="IChangeWriter"/>
internal sealed class PostgreSqlChangeWriter : IChangeWriter
{
    private PostgreSqlChangeWriter() { }

    public static PostgreSqlChangeWriter Instance { get; } = new();

    public IReadOnlyList<ChangeSql> Write(IReadOnlyList<SourcedChange> changes) =>
        PostgreSqlChangeSql.Write(changes);

    public bool IsOneStatement(RunSql block) =>
        block.StatementsFor(SqlDialects.PostgreSql).Count <= 1;
}
