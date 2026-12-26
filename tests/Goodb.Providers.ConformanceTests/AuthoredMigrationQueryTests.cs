using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 031: the query that <c>migration create</c> writes over a reference that comes back lists, on each database,
/// the rows that refer to one that is gone.
/// </summary>
public sealed class AuthoredMigrationQueryTests
{
    private const string Project =
        "module app; entity Order { id: Int @primary; coupon: Coupon?; } entity Coupon { id: Int @primary; }";

    [Test]
    public async Task The_query_for_PostgreSql_lists_the_rows_without_their_target()
    {
        await using var database = await ProviderHarness.CreateEmptyAsync("postgres");

        await database.ExecuteAsync("CREATE SCHEMA \"app\"");
        await database.ExecuteAsync("CREATE TABLE \"app\".\"coupon\" (\"id\" integer PRIMARY KEY)");

        await database.ExecuteAsync(
            "CREATE TABLE \"app\".\"order\" (\"id\" integer PRIMARY KEY, \"coupon_id\" integer)"
        );

        await database.ExecuteAsync("INSERT INTO \"app\".\"coupon\" VALUES (1)");

        await database.ExecuteAsync(
            "INSERT INTO \"app\".\"order\" VALUES (10, 1), (11, 2), (12, NULL)"
        );

        var rows = await database.RowsAsync(QueryFor("PostgreSQL:"));

        await Assert.That(rows).Count().IsEqualTo(1);
        await Assert.That(rows[0]).StartsWith("11");
    }

    [Test]
    public async Task The_query_for_SQLite_lists_the_rows_without_their_target()
    {
        await using var database = await ProviderHarness.CreateEmptyAsync("sqlite");

        await database.ExecuteAsync("CREATE TABLE \"app.coupon\" (\"id\" INTEGER PRIMARY KEY)");

        await database.ExecuteAsync(
            "CREATE TABLE \"app.order\" (\"id\" INTEGER PRIMARY KEY, \"coupon_id\" INTEGER)"
        );

        await database.ExecuteAsync("INSERT INTO \"app.coupon\" VALUES (1)");

        await database.ExecuteAsync(
            "INSERT INTO \"app.order\" VALUES (10, 1), (11, 2), (12, NULL)"
        );

        var rows = await database.RowsAsync(QueryFor("SQLite:"));

        await Assert.That(rows).Count().IsEqualTo(1);
        await Assert.That(rows[0]).StartsWith("11");
    }

    // The query as it stands in the comment of the migration.
    private static string QueryFor(string database)
    {
        var line = Created()
            .Split('\n')
            .Select(x => x.Trim())
            .Single(x => x.StartsWith("// " + database, StringComparison.Ordinal));

        return line[(3 + database.Length)..].Trim();
    }

    private static string Created()
    {
        var replayed = MigrationReplay.Run(
            [
                MigrationParser.Parse(
                    "migrations/0001_create.goml",
                    "create module app; create entity Order { id: Int @primary; coupon: Coupon?; } "
                        + "create entity Coupon { id: Int @primary; }"
                ),
                MigrationParser.Parse(
                    "migrations/0002_keep.goml",
                    "module app; alter entity Order { keep coupon; }"
                ),
            ],
            NamingConvention.SnakeCase
        );

        var project = DeclaredSchema.Read(
            [new SchemaSource("schema/app.goql", Project, "snake_case")],
            NamingConvention.SnakeCase
        );

        return MigrationPlanner
            .Plan(
                replayed.Final,
                SchemaShape.Of(project.Modules, NamingConvention.SnakeCase),
                NamingConvention.SnakeCase,
                []
            )
            .Text;
    }
}
