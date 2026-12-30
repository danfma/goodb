using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 063: no index that Goodb creates is taken for another one, whichever schema of the repository declares it and
/// whether <c>EnsureCreated</c> or a migration made it.
/// </summary>
public sealed class IndexAsDeclaredConformanceTests
{
    // Conditions, orders and included columns, and names that PostgreSQL cuts.
    private const string Created = """
        create module shop
        create                   entity Sale {
          id: Int @primary
          status: String @index
          at: Int
          code: String
          deleted: Int
          tags: List<String> @postgres::index(using: "gin")
          a_member_whose_name_is_long_enough_to_be_cut_by_postgresql_in_an_index: Int @index

          rules {
            index(status, at desc)
            unique(code, where: deleted == 0)
            postgres::index(code, include: (status, at))
            index(at, where: "at > 0", language: "sql", name: "ix_at")
            unique(at, where: status == "open" || code != "", name: "open_at")
          }
        }
        """;

    private static readonly string[] Changes =
    [
        "alter entity Sale { rename status to state; rename at to moment }",
        "rename entity Sale to Order",
        "alter entity Sale { alter at: Long; alter code: String? }",
        "alter module shop @schema(\"shop_two\")",
    ];

    public static IEnumerable<string> Projects() => RepositorySchemas.Projects;

    [Test]
    [MethodDataSource(nameof(Projects))]
    public async Task PostgreSql_has_each_index_of_the_schema_as_declared(string project)
    {
        var tables = TablesOf(project);
        await using var database = await ChangedDatabase.CreateAsync(LoweredSchema.From(tables));
        await using var dataSource = GoodbPostgres.CreateDataSource(database.ConnectionString);
        await using var session = await dataSource.OpenAsync();

        await Assert
            .That(await DifferencesAsync(new PostgreSqlIndexLookup(session), tables, x => true))
            .IsEqualTo(string.Empty);
    }

    [Test]
    [MethodDataSource(nameof(Projects))]
    public async Task Sqlite_has_each_index_of_the_schema_as_declared(string project)
    {
        var tables = TablesOf(project);
        await using var database = SqliteAppliedDatabase.Create();

        // A session of the provider has the functions that a schema calls.
        await using var session = await database.DataSource.OpenAsync();

        foreach (var sql in RepositorySchemas.Statements(tables, SqliteRenderer.Instance))
        {
            await session.ExecuteAsync(new AdmittedStatement(new SqlStatement(sql)));
        }

        await Assert
            .That(
                await DifferencesAsync(
                    new SqliteIndexLookup(session),
                    tables,
                    x => !x.IsPostgreSqlOnly
                )
            )
            .IsEqualTo(string.Empty);
    }

    [Test]
    public async Task The_indexes_of_the_migrations_are_as_declared_after_every_change()
    {
        foreach (var texts in Changes.Select(x => new[] { Created, x }).Prepend([Created]))
        {
            await using var postgres = await AppliedDatabase.CreateAsync();
            await using var sqlite = SqliteAppliedDatabase.Create();

            var applied = await new MigrationApplier(
                postgres.DataSource,
                AppliedDatabase.ToolVersion
            ).ApplyAsync(Directory(texts), allowDestructive: true);

            var sqliteApplied = await sqlite.ApplyAsync(texts);

            await Assert.That(applied.Refusal?.Message).IsNull();
            await Assert.That(sqliteApplied.Refusal?.Message).IsNull();
            await Assert.That(applied.Notes).IsEmpty();
            await Assert.That(sqliteApplied.Notes).IsEmpty();

            await Assert
                .That((await IndexDrift.StatusAsync(postgres, texts)).Divergences)
                .IsEmpty();

            await Assert.That((await IndexDrift.StatusAsync(sqlite, texts)).Divergences).IsEmpty();
        }
    }

    private static DatabaseTables TablesOf(string project) =>
        project == RepositorySchemas.Conformance
            ? RepositorySchemas.LowerInProcess()
            : RepositorySchemas.Lower(project);

    private static async Task<string> DifferencesAsync(
        IIndexLookup lookup,
        DatabaseTables tables,
        Func<IndexDef, bool> isHeld
    )
    {
        var differences = new List<string>();

        foreach (var index in RepositorySchemas.Indexes(tables).Where(x => isHeld(x.Index)))
        {
            var found = await lookup.LookForAsync(index.Table, index.Index, CancellationToken.None);

            differences.AddRange(found.Differences.Select(x => $"{found.Index}: {x}"));
        }

        return string.Join('\n', differences);
    }
}
