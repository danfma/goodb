using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.Sqlite;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Applying.Sqlite;

/// <inheritdoc cref="IChangeWriter"/>
internal sealed class SqliteChangeWriter : IChangeWriter
{
    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    private SqliteChangeWriter() { }

    public static SqliteChangeWriter Instance { get; } = new();

    public IReadOnlyList<ChangeSql> Write(IReadOnlyList<SourcedChange> changes) =>
        [.. changes.SelectMany(x => Write(x.Change, x.Source))];

    public bool IsOneStatement(RunSql block) => block.StatementsFor(SqlDialects.Sqlite).Count <= 1;

    private static IEnumerable<ChangeSql> Write(DatabaseChange change, StatementSource source) =>
        change switch
        {
            CreateTable x => [Create(x.Table, source)],
            DropSqliteTable x =>
            [
                new SqliteDropTableStatement(
                    $"DROP TABLE {Renderer.QualifyTable(x.Table.Table)}",
                    source,
                    x
                ),
            ],
            RenameSqliteTable x =>
            [
                new ChangeSql(
                    $"ALTER TABLE {Renderer.Quote(x.From)} RENAME TO {Renderer.Quote(x.To)}",
                    source
                ),
            ],
            AlterSqliteTable x => Alter(x, source),
            RunSql x => x.StatementsFor(SqlDialects.Sqlite)
                .Select(y => new ChangeSql(y, source, IsAsWritten: true)),
            WriteRows x =>
            [
                new DataSql(
                    Renderer.RenderWritten(x.Statement, y => SqliteBoundLiteral.Of(x.Binds[y - 1])),
                    source
                ),
            ],
            CreateIndex x =>
            [
                new CreateIndexSql(
                    Renderer.Render(new CreateIndexStatement(x.Table, x.Index, IfNotExists: false)),
                    source,
                    x.Index.IsUnique ? Repeated(x) : null
                ),
            ],
            DropIndex x =>
            [
                new ChangeSql(
                    $"DROP INDEX IF EXISTS {Renderer.Quote(Renderer.IndexName(x.Table, x.Index))}",
                    source
                ),
            ],
            DropStated or StatedIndex => [],
            _ => throw new NotSupportedException($"Unknown change: {change.GetType().Name}"),
        };

    private static RowsThatRefuse Repeated(CreateIndex change) =>
        SqliteRefusals.Repeated(
            SqliteRenderer.TableName(change.Table),
            [.. change.Index.Columns.Select(Renderer.IndexKey)],
            change.Index.Condition is { } condition ? Renderer.IndexCondition(condition) : null
        );

    // Not with 'IF NOT EXISTS', which would take a table of that name for the one that is asked for.
    private static ChangeSql Create(CreateTableStatement table, StatementSource source) =>
        new(
            $"CREATE TABLE {Renderer.QualifyTable(table.Table)} ({Renderer.TableElements(table)})",
            source
        );

    private static IEnumerable<ChangeSql> Alter(AlterSqliteTable change, StatementSource source)
    {
        if (SqliteAlterationPlanner.Of(change) is not { } alteration)
        {
            return [];
        }

        var sql = alteration.MustRebuild
            ? $"-- rebuild of {Renderer.Quote(alteration.Table)}"
            : string.Join(";\n", alteration.Steps.Select(x => x.Sql));

        return [new SqliteAlterationStatement(sql, source, alteration)];
    }
}
