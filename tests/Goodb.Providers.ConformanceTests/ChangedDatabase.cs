using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.Provider.PostgreSql;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using Goodb.Testing.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A schema written in a test, as the tables the library lowers it to.</summary>
internal sealed class LoweredSchema
{
    private LoweredSchema(DatabaseTables database) => Database = database;

    public DatabaseTables Database { get; }

    public static LoweredSchema Of(params string[] modules)
    {
        var read = modules
            .Select(x =>
                SchemaReader.Read("schema.goql", x, NamingConvention.SnakeCase)
                    is { IsValid: true } schema
                    ? schema
                    : throw new InvalidOperationException(
                        $"Not a valid schema: {x} {string.Join(';', SchemaReader.Read("schema.goql", x, NamingConvention.SnakeCase).Diagnostics)}"
                    )
            )
            .ToList();

        return new LoweredSchema(DatabaseLowering.Lower(read, NamingConvention.SnakeCase));
    }

    public static LoweredSchema From(DatabaseTables database) => new(database);

    /// <summary>The table of an entity, written <c>module.Entity</c> or <c>Entity</c>.</summary>
    public CreateTableStatement Entity(string entity) =>
        Database.Tables.Single(x =>
            x.Entity == entity || x.Entity!.EndsWith("." + entity, StringComparison.Ordinal)
        );

    public TableRef Table(string entity) => Entity(entity).Table;

    public ColumnDef Column(string entity, string column) =>
        Entity(entity).Columns.Single(x => x.Name == column);

    public ConstraintDef Constraint(string entity, string name) =>
        Entity(entity).TableConstraints!.Single(x => x.Name == name);

    public ForeignKeyDef ForeignKey(string entity, string column) =>
        Entity(entity).ForeignKeys!.Single(x => x.Columns[0].Column == column);
}

/// <summary>
/// A database made of one schema, to be taken to another by changes, and compared with one that is made of that other
/// schema at once.
/// </summary>
internal sealed class ChangedDatabase : IAsyncDisposable
{
    private readonly PostgresDatabase _database;

    private ChangedDatabase(PostgresDatabase database) => _database = database;

    public string ConnectionString => _database.ConnectionString;

    public static async Task<ChangedDatabase> CreateAsync(LoweredSchema schema)
    {
        var database = new ChangedDatabase(await PostgresDatabase.CreateAsync());

        foreach (
            var sql in RepositorySchemas.Statements(schema.Database, PostgreSqlRenderer.Instance)
        )
        {
            await database.ExecuteAsync(sql);
        }

        return database;
    }

    public static IReadOnlyList<ChangeSql> Written(params DatabaseChange[] changes) =>
        PostgreSqlChangeSql.Write(
            changes.Select(x => new SourcedChange(x, StatementSource.From("0002_change.goml(1)")))
        );

    /// <summary>Runs the changes in one transaction, as a migration does.</summary>
    public async Task RunAsync(params DatabaseChange[] changes)
    {
        await using var dataSource = GoodbPostgres.CreateDataSource(ConnectionString);
        await using var session = await dataSource.OpenAsync();
        await session.BeginAsync();

        foreach (var statement in Written(changes))
        {
            await session.ExecuteAsync(
                new AdmittedStatement(PostgreSqlVerbatimStatement.Of(statement.Sql))
            );
        }

        await session.CommitAsync();
    }

    /// <summary>The statement that fails, with what the database says of it; nothing of the changes stays.</summary>
    public async Task<(ChangeSql Statement, PostgresException Failure)> RefusedAsync(
        params DatabaseChange[] changes
    )
    {
        await using var dataSource = GoodbPostgres.CreateDataSource(ConnectionString);
        await using var session = await dataSource.OpenAsync();
        await session.BeginAsync();

        foreach (var statement in Written(changes))
        {
            try
            {
                await session.ExecuteAsync(
                    new AdmittedStatement(PostgreSqlVerbatimStatement.Of(statement.Sql))
                );
            }
            catch (PostgresException exception)
            {
                await session.RollbackAsync();

                return (statement, exception);
            }
        }

        throw new InvalidOperationException("Every statement ran.");
    }

    /// <summary>Asserts that the catalog is that of a database made of <paramref name="schema"/>.</summary>
    public async Task ShouldBeAsync(LoweredSchema schema)
    {
        await using var created = await CreateAsync(schema);
        var expected = await DatabaseCatalog.OfChangedPostgreSqlAsync(created.ConnectionString);
        var actual = await DatabaseCatalog.OfChangedPostgreSqlAsync(ConnectionString);

        await Assert
            .That(expected.Count(x => x.StartsWith("column ", StringComparison.Ordinal)))
            .IsGreaterThan(0);

        await Assert.That(string.Join('\n', actual.Except(expected))).IsEqualTo(string.Empty);
        await Assert.That(string.Join('\n', expected.Except(actual))).IsEqualTo(string.Empty);
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Each row as its values, joined by <c>|</c>, with <c>~</c> for NULL.</summary>
    public async Task<List<string>> RowsAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql.TrimEnd(';');
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            rows.Add(
                string.Join(
                    '|',
                    Enumerable
                        .Range(0, reader.FieldCount)
                        .Select(x =>
                            reader.IsDBNull(x)
                                ? "~"
                                : Convert.ToString(
                                    reader.GetValue(x),
                                    System.Globalization.CultureInfo.InvariantCulture
                                )
                        )
                )
            );
        }

        return rows;
    }

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();
}
