using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Files;
using Goodb.Migrations.Recording;
using Goodb.SourceGeneration.Emit;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Migrations of checks written in SQL and of checks of one database (061), on both databases.</summary>
public sealed class SqlCheckMigrationConformanceTests
{
    private const string First = """
        module moved;

        entity Item {
          id: Int @primary;
          code: String;
          amount: Int @check("amount <> 13", language: "sql", name: "item_amount") @postgres::check(amount > 0, name: "item_positive");

          rules {
            check("length(code) = 3", language: "sql", name: "item_code");
            postgres::check("code ~ '^[a-z]+$'", language: "sql", name: "item_letters");
            sqlite::check("code NOT GLOB '*[0-9]*'", language: "sql", name: "item_letters");
          }
        }
        """;

    private const string Coded = """
        create module moved;
        create entity Item {
          id: Int @primary;
          code: String @check("length(code) = 3", language: "sql", name: "item_code");
          n: Int;
        }
        """;

    private const string Quoted = """
        create module moved;
        create
        entity Item { id: Int @primary; code: String; label: String; n: Int; other: Int; rules { check("\"code\" <> ''", language: "sql", name: "item_code"); } }
        """;

    private const string RenameCode = "rename code to sku;";

    private const string SayTheNewName = """
        remove check(name: "item_code");
        add check("length(sku) = 3", language: "sql", name: "item_code");
        """;

    private const string MakeNumberUnique = "alter n: Int @unique;";

    private static string Alter(params string[] changes) =>
        $"module moved; alter entity Item {{ {string.Join(' ', changes)} }}";

    [Test]
    public async Task What_is_created_is_applied_and_a_second_create_writes_nothing()
    {
        using var project = new AuthoredProject();
        var written = project.Create(First);

        await Assert.That(written).Contains("language: \"sql\"");
        await Assert.That(written).Contains("postgres::check(\"code ~ '^[a-z]+$'\"");
        await Assert.That(written).Contains("sqlite::check(");

        await Assert
            .That(written)
            .Contains("@postgres::check(amount > 0, name: \"item_positive\")");

        await Assert.That(project.Create(First)).IsEqualTo(string.Empty);

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);

        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'abc', 5)");
        await databases.RefusesAsync("item_code", "INSERT INTO ITEM VALUES (2, 'ab', 5)");
        await databases.RefusesAsync("item_letters", "INSERT INTO ITEM VALUES (3, 'a1c', 5)");
        await databases.RefusesAsync("item_amount", "INSERT INTO ITEM VALUES (4, 'abc', 13)");

        await databases.PostgreSqlAloneRefusesAsync(
            "item_positive",
            "INSERT INTO ITEM VALUES (5, 'abc', -1)"
        );
    }

    [Test]
    public async Task A_change_of_the_text_the_database_or_the_name_changes_the_constraint()
    {
        using var project = new AuthoredProject();
        project.Create(First);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'abc', 5)");

        // Another text, another database and another name.
        var second = First
            .Replace("length(code) = 3", "length(code) >= 3")
            .Replace("@postgres::check(amount > 0", "@check(amount > 0")
            .Replace("\"item_amount\"", "\"item_not_13\"");

        var written = project.Create(second);

        await Assert.That(written).Contains("remove check(name: \"item_code\")");
        await Assert.That(written).Contains("alter amount: Int");
        await Assert.That(written).DoesNotContain("@postgres::check(amount > 0");
        await Assert.That(written).Contains("@check(amount > 0, name: \"item_positive\")");
        await Assert.That(written).Contains("item_not_13");
        await Assert.That(written).DoesNotContain("item_letters");
        await Assert.That(project.Create(second)).IsEqualTo(string.Empty);

        await databases.ApplyAsync(project);

        await databases.TakesAsync("INSERT INTO ITEM VALUES (2, 'abcd', 5)");
        await databases.RefusesAsync("item_positive", "INSERT INTO ITEM VALUES (3, 'abc', -1)");
        await databases.RefusesAsync("item_not_13", "INSERT INTO ITEM VALUES (4, 'abc', 13)");

        // One database changes what it alone has; the other keeps its own of the same name.
        var third = second.Replace("code ~ '^[a-z]+$'", "code ~ '^[a-y]+$'");

        written = project.Create(third);

        await Assert.That(written).Contains("remove postgres::check(name: \"item_letters\")");
        await Assert.That(written).DoesNotContain("sqlite::");

        await databases.ApplyAsync(project);

        await databases.PostgreSqlAloneRefusesAsync(
            "item_letters",
            "INSERT INTO ITEM VALUES (5, 'zzz', 5)"
        );

        await databases.RefusesAsync("item_letters", "INSERT INTO ITEM VALUES (6, 'a1c', 5)");
    }

    [Test]
    public async Task A_table_that_SQLite_builds_again_keeps_its_checks()
    {
        using var project = new AuthoredProject();
        project.Create(First);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'abc', 5)");

        // A new unique member is what SQLite adds by building the table again.
        var second = First.Replace("amount: Int @check", "amount: Int @unique @check");

        project.Create(second);
        await databases.ApplyAsync(project);

        await databases.RefusesAsync("item_code", "INSERT INTO ITEM VALUES (2, 'ab', 5)");
        await databases.RefusesAsync("item_letters", "INSERT INTO ITEM VALUES (3, 'a1c', 5)");
        await databases.RefusesAsync("item_amount", "INSERT INTO ITEM VALUES (4, 'abc', 13)");
        await databases.TakesAsync("INSERT INTO ITEM VALUES (5, 'abc', 6)");

        var table = await databases.Sqlite.TableSqlAsync("moved.item");

        await Assert.That(table).Contains("length(code) = 3");
        await Assert.That(table).DoesNotContain("item_positive");
    }

    [Test]
    public async Task A_row_that_a_new_check_refuses_stops_the_migration_on_both()
    {
        using var project = new AuthoredProject();
        project.Create(First);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'abc', 5)");

        project.Create(First.Replace("length(code) = 3", "length(code) = 4"));
        var (postgres, sqlite) = await databases.TryApplyAsync(project);

        await Assert.That(postgres.Refusal?.Message ?? string.Empty).Contains("item_code");
        await Assert.That(sqlite.Refusal?.Message ?? string.Empty).Contains("item_code");
    }

    // The two orders differ in whether the table has the check, of which SQLite has none either way.
    [Test]
    public async Task A_database_of_SQLite_in_another_order_takes_what_differs_by_a_check_of_PostgreSQL()
    {
        const string Created =
            "create module moved; create entity Item { id: Int @primary; n: Int; }";

        const string Checked =
            "module moved; alter entity Item { alter n: Int @postgres::check(n > 0, name: \"item_n\"); }";

        const string Restated = "module moved; alter entity Item { alter n: Int; }";

        var applied = new[] { ("base", Created), ("checked", Checked) };
        var rebased = new[] { ("base", Created), ("restated", Restated), ("checked", Checked) };
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(applied), SqliteDirectory(applied));

        var (postgres, sqlite) = await databases.TryApplyAsync(
            Directory(rebased),
            SqliteDirectory(rebased)
        );

        await Assert.That(postgres.Refusal?.Code).IsEqualTo("ORM242");
        await Assert.That(sqlite.Refusal?.Message ?? string.Empty).IsEqualTo("");
    }

    // A new default has SQLite build the table again, and the rows are looked for by the condition that SQLite holds,
    // though PostgreSQL has another of the same name.
    [Test]
    public async Task A_table_that_SQLite_builds_again_says_the_rows_that_its_own_check_refuses()
    {
        const string Created =
            "create module moved; create entity Item { id: Int @primary; code: String; n: Int; }";

        const string Checked = """
            module moved;
            alter entity Item {
              alter n: Int @default(1);
              add postgres::check("code ~ '^x'", language: "sql", name: "item_code");
              add sqlite::check("code GLOB 'x*'", language: "sql", name: "item_code");
            }
            """;

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(Created), SqliteDirectory(Created));
        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'abc', 5)");

        var (_, sqlite) = await databases.TryApplyAsync(
            Directory(Created, Checked),
            SqliteDirectory(Created, Checked)
        );

        await Assert.That(sqlite.Refusal?.Message ?? string.Empty).Contains("code GLOB 'x*'");
    }

    [Test]
    public async Task SQL_that_the_database_refuses_is_found_when_the_migration_runs()
    {
        using var project = new AuthoredProject();

        project.Create(
            """
            module moved;
            entity Item { id: Int @primary; rules { check("no_such_function(id) > 0", language: "sql", name: "item_unknown"); } }
            """
        );

        await using var databases = await BothAsync.CreateAsync();
        var (postgres, sqlite) = await databases.TryApplyAsync(project);

        await Assert.That(postgres.Refusal?.Message ?? string.Empty).Contains("no_such_function");
        await Assert.That(sqlite.Refusal?.Message ?? string.Empty).Contains("no_such_function");
    }

    [Test]
    public async Task A_renamed_column_leaves_the_SQL_as_it_was_and_the_database_follows_it()
    {
        const string Created = """
            create module moved;
            create entity Item {
              id: Int @primary;
              code: String @check("length(\"code\") = 3", language: "sql", name: "item_code");
            }
            """;

        const string Renamed = "module moved; alter entity Item { rename code to sku; }";

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(Created), SqliteDirectory(Created));
        await databases.ApplyAsync(Directory(Created, Renamed), SqliteDirectory(Created, Renamed));

        await databases.TakesAsync("INSERT INTO ITEM (id, sku) VALUES (1, 'abc')");
        await databases.RefusesAsync("item_code", "INSERT INTO ITEM (id, sku) VALUES (2, 'ab')");

        var final = Directory(Created, Renamed).InFileOrder.Replay.Final;

        var check = final.Modules.Single().Entities.Single().Properties[1].Constraints.Single();

        await Assert.That(check.Sql!.Value.Value).IsEqualTo("length(\"code\") = 3");
    }

    [Test]
    [Arguments("in the same migration")]
    [Arguments("on its own")]
    public async Task SQL_that_says_the_new_name_lets_SQLite_build_the_table_again(string when)
    {
        var files =
            when == "in the same migration"
                ? new[] { Coded, Alter(RenameCode, SayTheNewName), Alter(MakeNumberUnique) }
                : new[] { Coded, Alter(RenameCode), Alter(SayTheNewName), Alter(MakeNumberUnique) };

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(files), SqliteDirectory(files));

        await databases.RefusesAsync(
            "item_code",
            "INSERT INTO ITEM (id, sku, n) VALUES (1, 'ab', 1)"
        );

        await databases.TakesAsync("INSERT INTO ITEM (id, sku, n) VALUES (2, 'abc', 2)");
    }

    [Test]
    public async Task SQLite_does_not_build_again_a_table_whose_SQL_still_says_the_old_name()
    {
        var files = new[] { Coded, Alter(RenameCode), Alter(MakeNumberUnique) };

        await using var databases = await BothAsync.CreateAsync();

        var (postgres, sqlite) = await databases.TryApplyAsync(
            Directory(files),
            SqliteDirectory(files)
        );

        await Assert.That(postgres.Refusal).IsNull();

        await Assert
            .That(sqlite.Refusal?.Message ?? string.Empty)
            .Contains("check item_code (length ( sku ) = 3)");
    }

    // The new table would hold the rule over the column that has the name by then, or be refused in words of SQLite.
    [Test]
    [Arguments("rename code to sku;", "item_code")]
    [Arguments("drop code;", "item_code")]
    [Arguments("rename code to sku; rename label to code;", "item_code")]
    [Arguments("rename code to sku; rename label to code;", "CK_Item_Code")]
    public async Task SQLite_does_not_build_a_table_whose_SQL_names_a_column_that_moves_with_it(
        string change,
        string name
    )
    {
        var files = new[]
        {
            Quoted.Replace("item_code", name, StringComparison.Ordinal),
            Alter(change, "alter other: Int @unique;"),
        };

        await using var database = SqliteAppliedDatabase.Create();
        var report = await database.ApplyAsync(SqliteDirectory(files));

        await Assert
            .That(report.Refusal?.Message ?? string.Empty)
            .Contains("whose SQL names a column that is renamed or dropped");
    }

    // A table that lost it by hand has it again, as after every rebuild.
    [Test]
    public async Task SQLite_makes_again_a_check_in_SQL_that_the_table_lacks()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.ApplyAsync(SqliteDirectory(Quoted));

        await database.ExecuteAsync(
            """
            DROP TABLE "moved.item";
            CREATE TABLE "moved.item" (
                "id" INTEGER PRIMARY KEY NOT NULL, "code" TEXT NOT NULL, "label" TEXT NOT NULL,
                "n" INTEGER NOT NULL, "other" INTEGER NOT NULL
            );
            """
        );

        var report = await database.ApplyAsync(
            SqliteDirectory(Quoted, Alter("rename label to title;", "alter other: Int @unique;"))
        );

        await Assert.That(report.Refusal?.Message ?? string.Empty).IsEqualTo(string.Empty);

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO \"moved.item\" (id, code, title, n, other) VALUES (1, '', 'x', 1, 1)"
                )
            )
            .Throws<Microsoft.Data.Sqlite.SqliteException>()
            .And.HasMessageContaining("item_code");
    }

    [Test]
    public async Task SQLite_builds_a_table_whose_SQL_names_no_column_that_moves_with_it()
    {
        var files = new[] { Quoted, Alter("rename n to number;", "alter other: Int @unique;") };

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(files), SqliteDirectory(files));

        await databases.RefusesAsync(
            "item_code",
            "INSERT INTO ITEM (id, code, label, number, other) VALUES (1, '', 'x', 1, 1)"
        );
    }

    [Test]
    public async Task A_column_that_create_renames_is_said_to_leave_the_SQL_as_it_was()
    {
        const string Schema = """
            module moved;
            entity Item { id: Int @primary; code: String; rules { check("length(code) = 3", language: "sql", name: "item_code"); } }
            """;

        using var project = new AuthoredProject();
        project.Create(Schema);

        var renamed = project.Create(
            Schema.Replace("code: String", "code: String @column(\"sku\")")
        );

        await Assert
            .That(renamed)
            .Contains("// A rename leaves SQL as it is written: the check \"item_code\"");

        var suggested = project.Create(
            Schema.Replace("code: String", "label: String").Replace("length(code)", "length(label)")
        );

        await Assert.That(suggested).Contains("// rename code to label;");

        await Assert
            .That(suggested)
            .Contains("// A rename leaves SQL as it is written: the check \"item_code\"");
    }

    [Test]
    public async Task A_rename_that_create_writes_with_the_new_SQL_is_applied_on_both()
    {
        const string Schema = """
            module moved;
            entity Item {
              id: Int @primary;
              code: String @check("length(code) = 3", language: "sql", name: "item_code");
              n: Int;
            }
            """;

        using var project = new AuthoredProject();
        project.Create(Schema);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);

        var renamed = Schema
            .Replace("code: String", "code: String @column(\"sku\")")
            .Replace("length(code)", "length(sku)");

        project.Create(renamed);
        await databases.ApplyAsync(project);

        project.Create(renamed.Replace("n: Int;", "n: Int @unique;"));
        await databases.ApplyAsync(project);

        await databases.RefusesAsync(
            "item_code",
            "INSERT INTO ITEM (id, sku, n) VALUES (1, 'ab', 1)"
        );
    }

    [Test]
    public async Task A_remove_without_a_database_removes_that_of_every_database()
    {
        const string Created = """
            create module moved;
            create
            entity Item { id: Int @primary; code: String; rules { postgres::check("code <> 'a'", language: "sql", name: "item_code"); sqlite::check("code <> 'a'", language: "sql", name: "item_code"); } }
            """;

        const string Removed =
            "module moved; alter entity Item { remove check(name: \"item_code\"); }";

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(Created), SqliteDirectory(Created));
        await databases.RefusesAsync("item_code", "INSERT INTO ITEM VALUES (1, 'a')");

        await databases.ApplyAsync(Directory(Created, Removed), SqliteDirectory(Created, Removed));

        await databases.TakesAsync("INSERT INTO ITEM VALUES (2, 'a')");
    }

    [Test]
    public async Task A_baseline_does_not_look_for_the_checks_of_the_other_database()
    {
        using var project = new AuthoredProject();
        project.Create(First);
        await using var databases = await BothAsync.CreateAsync();

        await databases.PostgreSql.ExecuteAsync(
            "CREATE SCHEMA moved; CREATE TABLE moved.item (id integer CONSTRAINT item_pkey PRIMARY KEY, "
                + "code text NOT NULL, amount integer NOT NULL CONSTRAINT item_amount CHECK (amount <> 13), "
                + "CONSTRAINT item_code CHECK (length(code) = 3), "
                + "CONSTRAINT item_letters CHECK (code ~ '^[a-z]+$'), "
                + "CONSTRAINT item_positive CHECK (amount > 0))"
        );

        await databases.Sqlite.ExecuteAsync(
            "CREATE TABLE \"moved.item\" (id INTEGER NOT NULL CONSTRAINT item_pkey PRIMARY KEY, "
                + "code TEXT NOT NULL, amount INTEGER NOT NULL CONSTRAINT item_amount CHECK (amount <> 13), "
                + "CONSTRAINT item_code CHECK (length(code) = 3), "
                + "CONSTRAINT item_letters CHECK (code NOT GLOB '*[0-9]*'))"
        );

        var postgres = await new MigrationRecorder(
            project.Directory(PostgreSqlMigrationDatabase.Instance),
            databases.PostgreSql.DataSource,
            "1"
        ).BaselineAsync();

        var sqlite = await new MigrationRecorder(
            project.Directory(SqliteMigrationDatabase.Instance),
            databases.Sqlite.DataSource,
            "1"
        ).BaselineAsync();

        await Assert.That(postgres.Refusal?.Message).IsNull();
        await Assert.That(sqlite.Refusal?.Message).IsNull();
        await Assert.That(string.Join('\n', postgres.Notes)).IsEqualTo(string.Empty);
        await Assert.That(string.Join('\n', sqlite.Notes)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_rename_under_a_check_of_PostgreSQL_alone_says_nothing_of_SQLite()
    {
        const string Schema = """
            module moved;
            entity Item { id: Int @primary; code: String; rules { postgres::check("length(code) = 3", language: "sql", name: "item_code"); } }
            """;

        using var project = new AuthoredProject();
        project.Create(Schema);

        var renamed = project.Create(
            Schema.Replace("code: String", "code: String @column(\"sku\")")
        );

        await Assert.That(renamed).Contains("the check \"item_code\"");
        await Assert.That(renamed).DoesNotContain("SQLite");
    }

    [Test]
    public async Task A_rename_that_is_staged_over_rows_is_said_to_leave_the_SQL_too()
    {
        const string Schema = """
            module moved;
            entity Item { id: Int @primary; code: String?; rules { check("length(code) = 3", language: "sql", name: "item_code"); } }
            """;

        using var project = new AuthoredProject();
        project.Create(Schema);

        var renamed = project.Create(
            Schema.Replace("code: String?", "code: String @unique @column(\"sku\")")
        );

        await Assert.That(renamed).Contains("// A rename leaves SQL as it is written");
    }

    [Test]
    public async Task A_new_check_in_SQL_on_a_new_member_is_said_to_be_able_to_fail()
    {
        const string Schema = """
            module moved;
            entity Item { id: Int @primary; amount: Int; }
            """;

        using var project = new AuthoredProject();
        project.Create(Schema);

        var changed = project.Create(
            Schema.Replace(
                "amount: Int;",
                "amount: Int; note: String? @check(\"amount > 0\", language: \"sql\", name: \"item_note\");"
            )
        );

        await Assert.That(changed).Contains("Rows that exist may not satisfy this");
    }

    // PostgreSQL would validate the expression that it kept, with the casts of the old type.
    [Test]
    public async Task A_column_of_another_type_has_the_checks_in_SQL_written_again()
    {
        const string Created = """
            create module moved;
            create
            entity Item { id: Int @primary; code: String; rules { check("length(code) = 3", language: "sql", name: "item_code"); } }
            """;

        const string Retyped =
            "module moved; alter entity Item { alter code: String @postgres::column_type(\"varchar\"); }";

        var script = MigrationScript.Write(Directory(Created, Retyped).Sequence, "1");

        await Assert.That(script.Refusal).IsNull();
        await Assert.That(script.Script!).Contains("DROP CONSTRAINT \"item_code\"");

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(Created, Retyped), SqliteDirectory(Created, Retyped));

        await databases.RefusesAsync("item_code", "INSERT INTO ITEM VALUES (1, 'ab')");
    }

    // The check still says the old name, so to write it again would fail.
    [Test]
    public async Task A_column_that_a_check_in_SQL_does_not_name_changes_its_type_after_a_rename()
    {
        const string Created = """
            create module moved;
            create
            entity Item { id: Int @primary; code: String; note: String; rules { check("length(code) = 3", language: "sql", name: "item_code"); } }
            """;

        const string Retyped =
            "module moved; alter entity Item { alter note: String @postgres::column_type(\"varchar\"); }";

        var files = new[]
        {
            Created,
            "module moved; alter entity Item { rename code to sku; }",
            Retyped,
        };

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(files), SqliteDirectory(files));

        await databases.RefusesAsync(
            "item_code",
            "INSERT INTO ITEM (id, sku, note) VALUES (1, 'ab', '')"
        );
    }

    [Test]
    public async Task Two_checks_that_differ_only_in_their_database_are_each_written_with_theirs()
    {
        const string Schema = """
            module moved;
            entity Item {
              id: Int @primary;
              amount: Int;
              ceiling: Int;

              rules {
                postgres::check(amount > 0 && amount <= ceiling, name: "item_positive");
                sqlite::check(amount > 0 && amount <= ceiling, name: "item_positive");
              }
            }
            """;

        using var project = new AuthoredProject();
        var written = project.Create(Schema);

        await Assert.That(written).Contains("postgres::check(amount > 0 && amount <= ceiling");
        await Assert.That(written).Contains("sqlite::check(amount > 0 && amount <= ceiling");
        await Assert.That(project.Create(Schema)).IsEqualTo(string.Empty);

        var removed = project.Create(
            Schema.Replace(
                "sqlite::check(amount > 0 && amount <= ceiling, name: \"item_positive\");",
                ""
            )
        );

        await Assert.That(removed).Contains("remove sqlite::check(name: \"item_positive\")");
        await Assert.That(removed).DoesNotContain("postgres::");
    }

    [Test]
    public async Task A_change_to_a_check_of_PostgreSQL_alone_does_nothing_to_SQLite()
    {
        const string Created =
            "create module moved; create entity Item { id: Int @primary; code: String; }";

        const string Added =
            "module moved; alter entity Item { add postgres::check(\"code <> ''\", language: \"sql\", name: \"item_code\"); }";

        var script = MigrationScript.Write(SqliteDirectory(Created, Added).Sequence, "1");
        var before = MigrationScript.Write(SqliteDirectory(Created).Sequence, "1");

        await Assert.That(script.Refusal).IsNull();
        await Assert.That(before.Refusal).IsNull();
        await Assert.That(script.Script!).DoesNotContain("item_code");

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(Created, Added), SqliteDirectory(Created, Added));

        await databases.PostgreSqlAloneRefusesAsync("item_code", "INSERT INTO ITEM VALUES (1, '')");
    }

    [Test]
    public async Task The_script_of_the_migrations_writes_the_checks_of_its_database()
    {
        using var project = new AuthoredProject();
        project.Create(First);

        var postgres = MigrationScript.Write(
            project.Directory(PostgreSqlMigrationDatabase.Instance).Sequence,
            "1"
        );

        var sqlite = MigrationScript.Write(
            project.Directory(SqliteMigrationDatabase.Instance).Sequence,
            "1"
        );

        await Assert.That(postgres.Refusal).IsNull();
        await Assert.That(sqlite.Refusal).IsNull();

        await using var databases = await BothAsync.CreateAsync();

        var said = await databases.PostgreSql.RunWithPsqlAsync(
            postgres.Script!,
            stopsAtAnError: true
        );

        await Assert.That(said).IsEqualTo(string.Empty);

        await Assert
            .That(await databases.Sqlite.RunScriptAsync(sqlite.Script!))
            .IsEqualTo(string.Empty);

        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'abc', 5)");
        await databases.RefusesAsync("item_code", "INSERT INTO ITEM VALUES (2, 'ab', 5)");

        await databases.PostgreSqlAloneRefusesAsync(
            "item_positive",
            "INSERT INTO ITEM VALUES (3, 'abc', -1)"
        );
    }
}

/// <summary>A migrations folder that <c>create</c> writes in, from the text of one schema file.</summary>
internal sealed class AuthoredProject : IDisposable
{
    private readonly string _directory = System
        .IO.Directory.CreateTempSubdirectory("goodb-sql-checks-")
        .FullName;

    /// <summary>The migration that <c>create</c> writes for the schema, or nothing.</summary>
    public string Create(params string[] schemas)
    {
        var result = new MigrationAuthor(new AuthoredDirectory(_directory)).Create(
            new MigrationRequest([
                .. schemas.Select(
                    (schema, i) => new SchemaSource($"moved{i}.goql", schema, "snake_case")
                ),
            ])
        );

        if (result.HasErrors)
        {
            throw new InvalidOperationException(
                string.Join(" ", result.Diagnostics.Select(x => x.Message))
            );
        }

        return result.Written is { } written ? File.ReadAllText(written) : string.Empty;
    }

    /// <summary>The last migration, as a person leaves it after writing in it.</summary>
    public void Rewrite(string text)
    {
        var last = System
            .IO.Directory.EnumerateFiles(_directory, "*.goml", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Last();

        File.WriteAllText(last, text);
    }

    public PreparedDirectory Directory(IMigrationDatabase database)
    {
        var reading = ReadableDirectory.From(new MigrationDirectory(_directory).Read());

        return reading.Directory is { IsUndecided: false } readable
            ? PreparedDirectory.Of(readable, database)
            : throw new InvalidOperationException(
                string.Join(" ", reading.Diagnostics.Select(x => x.Message))
            );
    }

    public void Dispose() => System.IO.Directory.Delete(_directory, recursive: true);
}

/// <summary>One database of each, taken through the same migrations; <c>ITEM</c> in a statement is the table.</summary>
internal sealed class BothAsync : IAsyncDisposable
{
    private BothAsync(AppliedDatabase postgreSql, SqliteAppliedDatabase sqlite)
    {
        PostgreSql = postgreSql;
        Sqlite = sqlite;
    }

    public AppliedDatabase PostgreSql { get; }

    public SqliteAppliedDatabase Sqlite { get; }

    public static async Task<BothAsync> CreateAsync() =>
        new(await AppliedDatabase.CreateAsync(), SqliteAppliedDatabase.Create());

    public async Task<(ApplyReport PostgreSql, ApplyReport Sqlite)> TryApplyAsync(
        PreparedDirectory postgreSql,
        PreparedDirectory sqlite
    ) =>
        (
            await new MigrationApplier(PostgreSql.DataSource, "1").ApplyAsync(
                postgreSql,
                allowDestructive: true
            ),
            await Sqlite.ApplyAsync(sqlite)
        );

    public Task<(ApplyReport PostgreSql, ApplyReport Sqlite)> TryApplyAsync(
        AuthoredProject project
    ) =>
        TryApplyAsync(
            project.Directory(PostgreSqlMigrationDatabase.Instance),
            project.Directory(SqliteMigrationDatabase.Instance)
        );

    public async Task ApplyAsync(PreparedDirectory postgreSql, PreparedDirectory sqlite)
    {
        var reports = await TryApplyAsync(postgreSql, sqlite);

        await Assert.That(reports.PostgreSql.Refusal?.Message ?? string.Empty).IsEqualTo("");
        await Assert.That(reports.Sqlite.Refusal?.Message ?? string.Empty).IsEqualTo("");
    }

    public Task ApplyAsync(AuthoredProject project) =>
        ApplyAsync(
            project.Directory(PostgreSqlMigrationDatabase.Instance),
            project.Directory(SqliteMigrationDatabase.Instance)
        );

    public async Task TakesAsync(string statement)
    {
        await PostgreSql.ExecuteAsync(OnPostgreSql(statement));
        await Sqlite.ExecuteAsync(OnSqlite(statement));
    }

    public async Task RefusesAsync(string constraint, string statement)
    {
        await Assert
            .That(async () => await PostgreSql.ExecuteAsync(OnPostgreSql(statement)))
            .Throws<PostgresException>()
            .And.HasMessageContaining(constraint);

        await Assert
            .That(async () => await Sqlite.ExecuteAsync(OnSqlite(statement)))
            .Throws<Microsoft.Data.Sqlite.SqliteException>()
            .And.HasMessageContaining(constraint);
    }

    /// <summary>PostgreSQL refuses the row and SQLite, which does not hold the constraint, takes it.</summary>
    public async Task PostgreSqlAloneRefusesAsync(string constraint, string statement)
    {
        await Assert
            .That(async () => await PostgreSql.ExecuteAsync(OnPostgreSql(statement)))
            .Throws<PostgresException>()
            .And.HasMessageContaining(constraint);

        await Sqlite.ExecuteAsync(OnSqlite(statement));
    }

    public async ValueTask DisposeAsync()
    {
        await PostgreSql.DisposeAsync();
        await Sqlite.DisposeAsync();
    }

    private static string OnPostgreSql(string statement) =>
        statement.Replace("ITEM", "moved.item", StringComparison.Ordinal);

    private static string OnSqlite(string statement) =>
        statement.Replace("ITEM", "\"moved.item\"", StringComparison.Ordinal);
}
