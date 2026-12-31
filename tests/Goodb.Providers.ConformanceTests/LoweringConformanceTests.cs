using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using Goodb.Testing.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031, piece C: the lowering of the library gives, for every schema of the repository, the tables that the generated
/// bindings create.
/// </summary>
public sealed class LoweringConformanceTests
{
    public static IEnumerable<string> Projects() => RepositorySchemas.Projects;

    [Test]
    [MethodDataSource(nameof(Projects))]
    public async Task The_statements_are_those_the_bindings_run(string project)
    {
        var database = TablesOf(project);

        foreach (var dialect in Enum.GetValues<DialectId>())
        {
            var renderer = RendererOf(dialect);
            var (schemas, tables, foreignKeys) = BindingsOf(project, dialect);

            await Assert
                .That(RepositorySchemas.Rendered(database.Schemas, renderer))
                .IsEquivalentTo(schemas);

            await Assert
                .That(RepositorySchemas.Rendered(database.Tables, renderer))
                .IsEquivalentTo(tables);

            await Assert
                .That(RepositorySchemas.Rendered(RepositorySchemas.ForeignKeys(database), renderer))
                .IsEquivalentTo(foreignKeys);
        }
    }

    [Test]
    [MethodDataSource(nameof(Projects))]
    public async Task PostgreSql_has_the_catalog_of_EnsureCreated(string project)
    {
        await using var created = await PostgresDatabase.CreateAsync();
        await using var lowered = await PostgresDatabase.CreateAsync();

        if (project == RepositorySchemas.Conformance)
        {
            await GoodbPostgres.EnsureCreatedAsync(created.ConnectionString);
        }
        else
        {
            await CompiledProject
                .Compile(project)
                .EnsureCreatedAsync(DialectId.PostgreSql, created.ConnectionString);
        }

        await using var connection = new NpgsqlConnection(lowered.ConnectionString);
        await connection.OpenAsync();

        foreach (
            var sql in StatementsOf(project, DialectId.PostgreSql)
                .Concat(SchemasOfViewsAlone(project))
        )
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        var expected = await DatabaseCatalog.OfPostgreSqlAsync(created.ConnectionString);
        var actual = await DatabaseCatalog.OfPostgreSqlAsync(lowered.ConnectionString);

        await Assert
            .That(expected.Count(x => x.StartsWith("column ", StringComparison.Ordinal)))
            .IsGreaterThan(0);

        await Assert.That(actual.Except(expected)).IsEmpty();
        await Assert.That(expected.Except(actual)).IsEmpty();
    }

    [Test]
    [MethodDataSource(nameof(Projects))]
    public async Task Sqlite_has_the_catalog_of_EnsureCreated(string project)
    {
        var created = InMemory();
        var lowered = InMemory();

        // A shared in-memory database lasts as long as a connection to it.
        await using var kept = new Microsoft.Data.Sqlite.SqliteConnection(created);
        await using var loweredSource = GoodbSqlite.CreateDataSource(lowered);
        await using var session = await loweredSource.OpenAsync();
        await kept.OpenAsync();

        if (project == RepositorySchemas.Conformance)
        {
            await GoodbSqlite.EnsureCreatedAsync(created);
        }
        else
        {
            await CompiledProject.Compile(project).EnsureCreatedAsync(DialectId.Sqlite, created);
        }

        foreach (var sql in StatementsOf(project, DialectId.Sqlite))
        {
            await session.ExecuteAsync(new AdmittedStatement(new SqlStatement(sql)));
        }

        var expected = await DatabaseCatalog.OfSqliteAsync(created);
        var actual = await DatabaseCatalog.OfSqliteAsync(lowered);

        await Assert
            .That(expected.Count(x => x.StartsWith("column ", StringComparison.Ordinal)))
            .IsGreaterThan(0);

        await Assert.That(actual.Except(expected)).IsEmpty();
        await Assert.That(expected.Except(actual)).IsEmpty();
    }

    // Against a project that is missed, which every other test would pass without.
    [Test]
    public async Task Every_project_with_a_schema_is_among_them()
    {
        await Assert.That(RepositorySchemas.Projects).Contains(RepositorySchemas.Conformance);
        await Assert.That(RepositorySchemas.Projects).Contains("tooling/grammar/fixtures");
        await Assert.That(RepositorySchemas.Projects.Count).IsGreaterThanOrEqualTo(8);
    }

    private static string InMemory() =>
        $"Data Source=lowering_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";

    private static IReadOnlyList<string> StatementsOf(string project, DialectId dialect) =>
        RepositorySchemas.Statements(TablesOf(project), RendererOf(dialect));

    // The lowering gives tables. The schema of a module that has none comes with the first of its views (099).
    private static IEnumerable<string> SchemasOfViewsAlone(string project) =>
        project == RepositorySchemas.Conformance ? ["CREATE SCHEMA \"revenue_apart\""] : [];

    private static DatabaseTables TablesOf(string project) =>
        project == RepositorySchemas.Conformance
            ? RepositorySchemas.LowerInProcess()
            : RepositorySchemas.Lower(project);

    private static ISqlDialectRenderer RendererOf(DialectId dialect) =>
        DialectRenderers.All.Single(x => x.EnumMember == dialect.ToString());

    private static (
        IReadOnlyList<string> Schemas,
        IReadOnlyList<string> Tables,
        IReadOnlyList<string> ForeignKeys
    ) BindingsOf(string project, DialectId dialect)
    {
        if (project != RepositorySchemas.Conformance)
        {
            return CompiledProject.Compile(project).Statements(dialect);
        }

        var bindings = EntityBindings.All();

        return (
            [
                .. bindings
                    .Select(x => x.CreateSchemaSql(dialect))
                    .Where(x => x.Length > 0)
                    .Distinct(),
            ],
            [.. bindings.Select(x => x.CreateTableSql(dialect)).Where(x => x.Length > 0)],
            [.. bindings.Select(x => x.AddForeignKeysSql(dialect)).Where(x => x.Length > 0)]
        );
    }
}
