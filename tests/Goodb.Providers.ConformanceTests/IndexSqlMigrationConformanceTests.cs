using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Migrations of indexes whose condition is written in SQL (061 over 063), on both databases.</summary>
public sealed class IndexSqlMigrationConformanceTests
{
    private const string Schema = """
        module moved;
        entity Item { id: Int @primary; code: String; n: Int; other: Int; rules { unique(code, where: "n > 0", language: "sql", name: "item_code"); } }
        """;

    private const string Coded = """
        create module moved;
        create
        entity Item { id: Int @primary; code: String; label: String; n: Int; other: Int; rules { unique(n, where: "code <> ''", language: "sql", name: "item_code"); } }
        """;

    private const string RenameCode = "rename code to sku;";

    private const string SayTheNewName = """
        remove index(name: "item_code");
        add unique(n, where: "sku <> ''", language: "sql", name: "item_code");
        """;

    private const string MakeOtherUnique = "alter other: Int @unique;";

    private static string Alter(params string[] changes) =>
        $"module moved; alter entity Item {{ {string.Join(' ', changes)} }}";

    [Test]
    public async Task What_is_created_is_applied_and_a_change_of_the_text_makes_the_index_again()
    {
        using var project = new AuthoredProject();
        var written = project.Create(Schema);

        await Assert.That(written).Contains("where: \"n > 0\", language: \"sql\"");
        await Assert.That(project.Create(Schema)).IsEqualTo(string.Empty);

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'a', 1, 1)");
        await databases.TakesAsync("INSERT INTO ITEM VALUES (2, 'a', 0, 2)");

        await RefusesRepeatedAsync(databases, "INSERT INTO ITEM VALUES (3, 'a', 2, 3)");

        var changed = Schema.Replace("n > 0", "n > 5", StringComparison.Ordinal);
        written = project.Create(changed);

        await Assert.That(written).Contains("remove index(name: \"item_code\")");
        await Assert.That(written).Contains("n > 5");
        await Assert.That(project.Create(changed)).IsEqualTo(string.Empty);

        await databases.ApplyAsync(project);

        await databases.TakesAsync("INSERT INTO ITEM VALUES (3, 'a', 2, 3)");
        await databases.TakesAsync("INSERT INTO ITEM VALUES (4, 'a', 6, 4)");
        await RefusesRepeatedAsync(databases, "INSERT INTO ITEM VALUES (5, 'a', 7, 5)");
    }

    [Test]
    public async Task A_renamed_column_leaves_the_SQL_as_it_was_and_the_database_follows_it()
    {
        var files = new[] { Coded, Alter(RenameCode) };

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(Coded), SqliteDirectory(Coded));
        await databases.ApplyAsync(Directory(files), SqliteDirectory(files));

        await databases.TakesAsync(
            "INSERT INTO ITEM (id, sku, label, n, other) VALUES (1, 'a', '', 1, 1)"
        );

        await RefusesRepeatedAsync(
            databases,
            "INSERT INTO ITEM (id, sku, label, n, other) VALUES (2, 'b', '', 1, 2)"
        );
    }

    [Test]
    [Arguments("in the same migration")]
    [Arguments("on its own")]
    public async Task SQL_that_says_the_new_name_lets_SQLite_build_the_table_again(string when)
    {
        var files =
            when == "in the same migration"
                ? new[] { Coded, Alter(RenameCode, SayTheNewName), Alter(MakeOtherUnique) }
                : [Coded, Alter(RenameCode), Alter(SayTheNewName), Alter(MakeOtherUnique)];

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(files), SqliteDirectory(files));

        await databases.TakesAsync(
            "INSERT INTO ITEM (id, sku, label, n, other) VALUES (1, 'a', '', 1, 1)"
        );

        await RefusesRepeatedAsync(
            databases,
            "INSERT INTO ITEM (id, sku, label, n, other) VALUES (2, 'b', '', 1, 2)"
        );
    }

    // The index that SQLite holds says the new name by then, and the next one made from the schema would not.
    [Test]
    [Arguments("rename code to sku;")]
    [Arguments("rename code to sku; rename label to code;")]
    public async Task SQLite_does_not_build_a_table_whose_index_SQL_names_a_column_that_moves(
        string change
    )
    {
        var together = new[] { Coded, Alter(change, MakeOtherUnique) };
        var later = new[] { Coded, Alter(change), Alter(MakeOtherUnique) };

        foreach (var files in new[] { together, later })
        {
            await using var database = SqliteAppliedDatabase.Create();
            var report = await database.ApplyAsync(SqliteDirectory(files));

            await Assert
                .That(report.Refusal?.Message ?? string.Empty)
                .Contains(
                    "index \"item_code\", whose condition in the database names a column that is renamed, or other columns"
                );
        }
    }

    [Test]
    public async Task SQLite_does_not_drop_a_column_that_an_index_condition_names()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var report = await database.ApplyAsync(
            SqliteDirectory(Coded, Alter("drop code;", MakeOtherUnique))
        );

        await Assert.That(report.Refusal?.Message ?? string.Empty).Contains("item_code");
    }

    [Test]
    public async Task SQLite_builds_a_table_whose_index_SQL_names_no_column_that_moves()
    {
        var files = new[] { Coded, Alter("rename label to title;", MakeOtherUnique) };

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(files), SqliteDirectory(files));

        await databases.TakesAsync(
            "INSERT INTO ITEM (id, code, title, n, other) VALUES (1, 'a', '', 1, 1)"
        );

        await RefusesRepeatedAsync(
            databases,
            "INSERT INTO ITEM (id, code, title, n, other) VALUES (2, 'b', '', 1, 2)"
        );
    }

    [Test]
    public async Task A_column_that_create_renames_is_said_to_leave_the_index_SQL_as_it_was()
    {
        using var project = new AuthoredProject();
        project.Create(Schema);

        var renamed = project.Create(
            Schema.Replace("code: String", "code: String @column(\"sku\")")
        );

        await Assert
            .That(renamed)
            .Contains("// A rename leaves SQL as it is written: the index \"item_code\"");
    }

    // SQLite names the columns of a unique index and not the index, PostgreSQL the index.
    private static async Task RefusesRepeatedAsync(BothAsync databases, string statement)
    {
        await Assert
            .That(async () =>
                await databases.PostgreSql.ExecuteAsync(
                    statement.Replace("ITEM", "moved.item", StringComparison.Ordinal)
                )
            )
            .Throws<Npgsql.PostgresException>()
            .And.HasMessageContaining("item_code");

        await Assert
            .That(async () =>
                await databases.Sqlite.ExecuteAsync(
                    statement.Replace("ITEM", "\"moved.item\"", StringComparison.Ordinal)
                )
            )
            .Throws<Microsoft.Data.Sqlite.SqliteException>()
            .And.HasMessageContaining("UNIQUE constraint failed");
    }
}
