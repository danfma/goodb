using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 066: the migrations of a <c>@default</c> that a function of the database gives.</summary>
public sealed class DefaultCallMigrationConformanceTests
{
    // Functions that both databases have, so that a migration needs none of an application.
    private const string Declarations = """
        module moved;

        function dice(): Double = postgres::"pg_catalog.random", sqlite::"random";
        function swapped(text: String, old: String, by: String): String = postgres::"pg_catalog.replace", sqlite::"replace";
        """;

    private const string Plain =
        Declarations
        + """

            entity Item {
              id: Int @primary;
              code: String;
            }
            """;

    private const string Called =
        Declarations
        + """

            entity Item {
              id: Int @primary;
              code: String @default(swapped("a-b", "-", "+"));
            }
            """;

    [Test]
    public async Task A_function_comes_into_the_migrations_before_the_column_that_calls_it()
    {
        using var project = new AuthoredProject();

        var written = project.Create(Called);

        await Assert.That(written).Contains("create function swapped(");
        await Assert.That(written).DoesNotContain("create function dice");
        await Assert
            .That(written.IndexOf("create function", StringComparison.Ordinal))
            .IsLessThan(written.IndexOf("create entity", StringComparison.Ordinal));
        await Assert.That(project.Create(Called)).IsEqualTo(string.Empty);

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM (id) VALUES (1)");
        await ExpectCodes(databases, "a+b");
    }

    [Test]
    public async Task A_default_is_added_changed_and_removed()
    {
        using var project = new AuthoredProject();
        project.Create(Plain);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'own')");

        project.Create(Called);
        await Assert.That(project.Create(Called)).IsEqualTo(string.Empty);
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM (id) VALUES (2)");
        await ExpectCodes(databases, "own", "a+b");

        var other = Called.Replace("\"+\"", "\"*\"", StringComparison.Ordinal);
        project.Create(other);
        await Assert.That(project.Create(other)).IsEqualTo(string.Empty);
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM (id) VALUES (3)");
        await ExpectCodes(databases, "own", "a+b", "a*b");

        project.Create(Plain);
        await Assert.That(project.Create(Plain)).IsEqualTo(string.Empty);
        await databases.ApplyAsync(project);

        await Assert
            .That(async () =>
                await databases.PostgreSql.ExecuteAsync("INSERT INTO moved.item (id) VALUES (4)")
            )
            .Throws<Npgsql.PostgresException>();

        await Assert
            .That(async () =>
                await databases.Sqlite.ExecuteAsync("INSERT INTO \"moved.item\" (id) VALUES (4)")
            )
            .Throws<Microsoft.Data.Sqlite.SqliteException>();
    }

    [Test]
    public async Task A_function_under_another_name_is_altered_and_the_default_calls_it()
    {
        using var project = new AuthoredProject();
        project.Create(Called);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);

        // 'concat_ws' joins with its first argument, which tells the two apart: "-" and "+" around "a-b".
        var renamed = Called.Replace(
            "postgres::\"pg_catalog.replace\", sqlite::\"replace\"",
            "\"concat_ws\"",
            StringComparison.Ordinal
        );

        var written = project.Create(renamed);

        await Assert.That(written).Contains("alter function swapped(");
        await Assert.That(project.Create(renamed)).IsEqualTo(string.Empty);
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM (id) VALUES (1)");
        await ExpectCodes(databases, "-a-b+");
    }

    [Test]
    [Arguments("")]
    [Arguments(" @unique")]
    public async Task A_required_member_added_to_rows_gives_each_its_own_value(string constraint)
    {
        using var project = new AuthoredProject();
        project.Create(Plain);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'a'), (2, 'b'), (3, 'c')");

        var scored = Plain.Replace(
            "code: String;",
            $"code: String;\n  score: Double @default(dice()){constraint};",
            StringComparison.Ordinal
        );

        var written = project.Create(scored);

        await Assert.That(written).DoesNotContain("todo");
        await databases.ApplyAsync(project);

        await Assert
            .That(
                await databases.PostgreSql.RowsAsync("SELECT count(DISTINCT score) FROM moved.item")
            )
            .IsEquivalentTo(["3"]);

        await Assert
            .That(
                await databases.Sqlite.RowsAsync("SELECT count(DISTINCT score) FROM \"moved.item\"")
            )
            .IsEquivalentTo(["3"]);
    }

    // What the database has not yet, a block of the same migration makes, in the order of the file.
    [Test]
    public async Task A_block_of_the_same_migration_creates_the_function_before_the_column()
    {
        const string Own = """
            module moved;

            function stamp(): String = postgres::"public.stamp", sqlite::"upper";

            entity Item {
              id: Int @primary;
              code: String @default(stamp());
            }
            """;

        const string Block =
            "postgres::sql { CREATE FUNCTION public.stamp() RETURNS text LANGUAGE sql AS 'SELECT ''made'''; }\n";

        await using var database = await AppliedDatabase.CreateAsync();
        using var project = new AuthoredProject();
        var written = project.Create(Own);
        var at = written.IndexOf("create entity", StringComparison.Ordinal);

        project.Rewrite(written.Insert(at, Block));

        var report = await new Goodb.Migrations.Applying.MigrationApplier(
            database.DataSource,
            "1"
        ).ApplyAsync(
            project.Directory(PostgreSqlMigrationDatabase.Instance),
            allowDestructive: false
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await database.ExecuteAsync("INSERT INTO moved.item (id) VALUES (1)");
        await Assert
            .That(await database.RowsAsync("SELECT code FROM moved.item"))
            .IsEquivalentTo(["made"]);
    }

    // 'migration apply' has none of the functions of an application: what has to call one for a row is refused whole.
    [Test]
    public async Task A_function_of_the_application_cannot_fill_the_rows_that_SQLite_has()
    {
        const string Own = """
            module moved;

            function app_code(): String = "app_code";

            entity Item {
              id: Int @primary;
              code: String @default(app_code());
            }
            """;

        await using var database = SqliteAppliedDatabase.Create();
        using var project = new AuthoredProject();
        project.Create("module moved;\n\nentity Item { id: Int @primary; }");
        await database.ApplyAsync(project.Directory(SqliteMigrationDatabase.Instance));
        await database.ExecuteAsync("INSERT INTO \"moved.item\" VALUES (1)");
        project.Create(Own);

        var report = await database.ApplyAsync(project.Directory(SqliteMigrationDatabase.Instance));

        await Assert.That(report.Refusal?.Message).Contains("app_code");

        await Assert
            .That(await database.RowsAsync("SELECT count(*) FROM pragma_table_info('moved.item')"))
            .IsEquivalentTo(["1"]);
    }

    // PostgreSQL 18 has 'uuidv7()'; the images of the other tests do not.
    [Test]
    public async Task A_key_is_a_UUID_of_version_7_of_PostgreSQL_18()
    {
        const string Ordered = """
            module moved;

            function uuidv7(): Uuid = postgres::"pg_catalog.uuidv7";

            entity Item {
              id: Uuid @primary @default(uuidv7());
              code: Int;
            }
            """;

        using var project = new AuthoredProject();
        project.Create(Ordered);

        await using var postgres = await ProviderHarness.StartPostgresAsync(
            "postgres:18-alpine",
            async connectionString =>
            {
                await using var source = Goodb.Provider.PostgreSql.GoodbPostgres.CreateDataSource(
                    connectionString
                );

                var report = await new Goodb.Migrations.Applying.MigrationApplier(
                    source,
                    "1"
                ).ApplyAsync(
                    project.Directory(PostgreSqlMigrationDatabase.Instance),
                    allowDestructive: false
                );

                await Assert.That(report.Refusal?.Message).IsNull();
            }
        );

        await postgres.ExecuteAsync("INSERT INTO moved.item (code) VALUES (1), (2)");

        var versions = await postgres.RowsAsync(
            "SELECT DISTINCT uuid_extract_version(id) FROM moved.item"
        );

        await Assert.That(versions).IsEquivalentTo(["7"]);
    }

    // 072: the function of a trait of another module, for the insert and for a row of another program.
    [Test]
    [Arguments("a_shared")]
    [Arguments("z_shared")]
    public async Task A_default_calls_a_function_of_another_module(string shared)
    {
        var platform = $$"""
            module {{shared}};

            function swapped(text: String, old: String, by: String): String = postgres::"pg_catalog.replace", sqlite::"replace";

            trait Coded { code: String @default(swapped("a-b", "-", "+")); }
            """;

        var item = $$"""
            module moved;

            entity Item extending {{shared}}.Coded { id: Int @primary; }
            """;

        using var project = new AuthoredProject();
        project.Create(platform, item);
        await Assert.That(project.Create(platform, item)).IsEqualTo(string.Empty);

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM (id) VALUES (1)");
        await ExpectCodes(databases, "a+b");

        var other = platform.Replace("\"+\"", "\"*\"", StringComparison.Ordinal);
        project.Create(other, item);
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM (id) VALUES (2)");
        await ExpectCodes(databases, "a+b", "a*b");
    }

    private static async Task ExpectCodes(BothAsync databases, params string[] codes)
    {
        await Assert
            .That(await databases.PostgreSql.RowsAsync("SELECT code FROM moved.item ORDER BY id"))
            .IsEquivalentTo(codes);

        await Assert
            .That(await databases.Sqlite.RowsAsync("SELECT code FROM \"moved.item\" ORDER BY id"))
            .IsEquivalentTo(codes);
    }
}
