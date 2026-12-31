using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.Providers.ConformanceTests.Schema.IndexCalls;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 101: an index over the call of a function, on both databases: what it refuses, what a migration makes and
/// changes, and what <c>adopt</c> and <c>status</c> take for it.
/// </summary>
public sealed class IndexCallConformanceTests
{
    private const string Functions =
        "create module shop; create function lower(value: String): String = \"lower\"; "
        + "create function upper(value: String): String = \"upper\"; ";

    private const string Bare =
        Functions + "create entity Sale { id: Int @primary; code: String; at: Int }";

    private const string Indexed =
        Functions
        + "create entity Sale { id: Int @primary; code: String; at: Int; "
        + "rules { unique(lower(code)); index(lower(code) desc, at, name: \"by_code\") } }";

    private const string Adopted =
        "alter entity Sale { adopt unique(lower(code), name: \"by_lower\") }";

    private const string AdoptedPlain =
        "alter entity Sale { adopt index(code, name: \"by_lower\") }";

    private const string PostgreSqlKeys =
        "SELECT pg_get_indexdef(i.indexrelid) FROM pg_index i WHERE i.indrelid = 'shop.sale'::regclass "
        + "AND NOT i.indisprimary ORDER BY 1";

    private const string SqliteKeys =
        "SELECT sql FROM sqlite_master WHERE type = 'index' AND tbl_name = 'shop.sale' AND sql IS NOT NULL ORDER BY name";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_rows_whose_calls_give_one_value_are_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddAccount(1, "Ada@x.org", "Ada", false);

        await Assert
            .That(async () => await session.AddAccount(2, "ada@X.org", "Bea", false))
            .Throws<DbException>();

        await Assert
            .That(async () => await session.AddAccount(2, "bea@x.org", "ADA", false))
            .Throws<DbException>();

        // The condition leaves this one out, and a null is no value of the index.
        await session.AddAccount(3, "bea@x.org", "ADA", true);
        await session.AddAccount(4, "cid@x.org", null, false);
        await session.AddAccount(5, "dot@x.org", null, false);

        // 'else discard' meets it as any other unique key.
        await session.KeepAccount(6, "ADA@X.ORG");

        var found = await session.AccountByEmail("ADA@X.ORG");

        await Assert.That(found.Single().Id).IsEqualTo(1);
    }

    [Test]
    public async Task PostgreSql_answers_a_query_that_writes_the_call_by_the_index()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await harness.PlanWithIndexesAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AccountByEmail("ada@x.org");

        await Assert
            .That(await harness.ServerLogWithAsync("account_lower_email_key"))
            .Contains("account_lower_email_key");
    }

    [Test]
    public async Task PostgreSql_makes_changes_and_removes_it()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Indexed);

        await Assert
            .That(string.Join('\n', await database.RowsAsync(PostgreSqlKeys)))
            .IsEqualTo(
                "CREATE INDEX by_code ON shop.sale USING btree (lower(code) DESC, at)\n"
                    + "CREATE UNIQUE INDEX sale_lower_code_key ON shop.sale USING btree (lower(code))"
            );

        string[] texts =
        [
            Indexed,
            "alter entity Sale { rename code to label }",
            "alter function lower(value: String): String = \"upper\"",
            "alter entity Sale { remove index(name: \"by_code\") }",
        ];

        await AppliesAsync(database, texts);

        await Assert
            .That((await database.RowsAsync(PostgreSqlKeys)).Single())
            .IsEqualTo(
                "CREATE UNIQUE INDEX sale_lower_label_key ON shop.sale USING btree (upper(label))"
            );

        await Assert
            .That((await IndexDrift.StatusAsync(database, texts)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    [Test]
    public async Task Sqlite_makes_changes_and_removes_it()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Indexed);

        await Assert
            .That(string.Join('\n', await database.RowsAsync(SqliteKeys)))
            .Contains("\"lower\"(\"code\") DESC, \"at\"");

        string[] texts =
        [
            Indexed,
            "alter entity Sale { rename code to label }",
            "alter function lower(value: String): String = \"upper\"",
            "alter entity Sale { remove index(name: \"by_code\") }",
            // The table is made again, with its indexes.
            "alter entity Sale { alter at: Long? }",
        ];

        await database.AppliesAsync(texts);

        await Assert
            .That((await database.RowsAsync(SqliteKeys)).Single())
            .Contains("(\"upper\"(\"label\"))");

        await Assert
            .That((await IndexDrift.StatusAsync(database, texts)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    // 'upper', 'lower', 'trim' and 'length' are of the language, and no migration creates them (105).
    [Test]
    public async Task A_function_of_the_language_is_a_key_with_no_declaration()
    {
        const string created =
            "create module shop; create entity Sale { id: Int @primary; code: String; note: String?; "
            + "rules { unique(lower(code)); index(length(note)); index(trim(code), name: \"by_trim\"); "
            + "index(std.upper(code), name: \"by_upper\") } }";

        const string first = " (id, code) VALUES (1, 'Ab')";
        const string again = " (id, code) VALUES (2, 'aB')";

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, created);
        await sqlite.AppliesAsync(created);

        await postgres.ExecuteAsync("INSERT INTO shop.sale" + first);
        await sqlite.ExecuteAsync("INSERT INTO \"shop.sale\"" + first);

        await Assert
            .That(async () => await postgres.ExecuteAsync("INSERT INTO shop.sale" + again))
            .Throws<DbException>();

        await Assert
            .That(async () => await sqlite.ExecuteAsync("INSERT INTO \"shop.sale\"" + again))
            .Throws<DbException>();

        await Assert
            .That((await IndexDrift.StatusAsync(postgres, created)).Standing)
            .IsEqualTo(Standing.UpToDate);

        await Assert
            .That((await IndexDrift.StatusAsync(sqlite, created)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    // The call says the type of its parameter, so what the database has follows the type of the column.
    [Test]
    [Arguments("alter entity Sale { alter at: Long }")]
    [Arguments("alter entity Sale { alter at: Long? }", "Long?")]
    [Arguments("alter entity Sale { drop at }")]
    [Arguments("keep entity Sale")]
    [Arguments("rename entity Sale to Order")]
    public async Task It_stays_as_declared_when_what_it_reads_changes(
        string change,
        string parameter = "Long"
    )
    {
        var created =
            $"create module shop; create function size(value: {parameter}): Long = \"abs\"; "
            + "create entity Sale { id: Int @primary; code: String; at: Int; rules { index(size(at), code) } }";

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        const string row = " (id, code, at) VALUES (1, 'a', -7)";
        await AppliesAsync(postgres, created);
        await sqlite.AppliesAsync(created);
        await postgres.ExecuteAsync("INSERT INTO shop.sale" + row);
        await sqlite.ExecuteAsync("INSERT INTO \"shop.sale\"" + row);

        await AppliesAsync(postgres, created, change);
        await sqlite.AppliesAsync(created, change);

        await Assert
            .That((await IndexDrift.StatusAsync(postgres, created, change)).Standing)
            .IsEqualTo(Standing.UpToDate);

        await Assert
            .That((await IndexDrift.StatusAsync(sqlite, created, change)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    [Test]
    public async Task Rows_that_repeat_the_call_refuse_the_index()
    {
        const string rows = " (id, code, at) VALUES (1, 'A', 1), (2, 'a', 2)";
        const string added = "alter entity Sale { add unique(lower(code)) }";

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, Bare);
        await sqlite.AppliesAsync(Bare);
        await postgres.ExecuteAsync("INSERT INTO shop.sale" + rows);
        await sqlite.ExecuteAsync("INSERT INTO \"shop.sale\"" + rows);

        var refused = await ApplyAsync(postgres, Bare, added);
        var sqliteRefused = await sqlite.ApplyAsync(Bare, added);

        await Assert.That(refused.Refusal?.Message).Contains("23505");

        await Assert
            .That(sqliteRefused.Refusal?.Message)
            .Contains("SELECT \"lower\"(\"code\"), count(*) FROM \"shop.sale\"");
    }

    [Test]
    public async Task PostgreSql_refuses_a_function_that_may_give_another_value()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE FUNCTION public.unsteady(value text) RETURNS text LANGUAGE plpgsql VOLATILE "
                + "AS 'BEGIN RETURN value; END'"
        );

        var report = await ApplyAsync(
            database,
            Bare,
            "create function unsteady(value: String): String = \"public.unsteady\"; "
                + "alter entity Sale { add index(unsteady(code)) }"
        );

        await Assert.That(report.Refusal?.Message).Contains("IMMUTABLE");
    }

    // As the guide says: one that the program registers is taken when it is deterministic.
    [Test]
    [Arguments(true, null)]
    [Arguments(false, "non-deterministic functions prohibited")]
    public async Task Sqlite_takes_a_registered_function_that_is_deterministic(
        bool isDeterministic,
        string? refusal
    )
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("fold", (string x) => x.ToUpperInvariant(), isDeterministic);
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE t (a text); CREATE INDEX i ON t (\"fold\"(\"a\"))";

        var said = string.Empty;

        try
        {
            await command.ExecuteNonQueryAsync();
        }
        catch (SqliteException failure)
        {
            said = failure.Message;
        }

        await Assert.That(said).Contains(refusal ?? string.Empty);
        await Assert.That(said.Length == 0).IsEqualTo(refusal is null);
    }

    [Test]
    [Arguments("CREATE UNIQUE INDEX by_lower ON shop.sale (lower(code))", null)]
    [Arguments("CREATE UNIQUE INDEX by_lower ON shop.sale ((lower((code)::text)))", null)]
    [Arguments("CREATE UNIQUE INDEX by_lower ON shop.sale (upper(code))", "upper(code)")]
    [Arguments("CREATE UNIQUE INDEX by_lower ON shop.sale (code)", "its key is (code)")]
    [Arguments(
        "CREATE UNIQUE INDEX by_lower ON shop.sale (lower((code COLLATE \"C\")))",
        "COLLATE \"C\""
    )]
    [Arguments(
        "CREATE UNIQUE INDEX by_lower ON shop.sale (lower(code) COLLATE \"C\")",
        "the collation \"C\""
    )]
    public async Task PostgreSql_adopts_the_index_of_the_call_and_no_other(
        string byHand,
        string? said
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Bare);
        await database.ExecuteAsync(byHand);

        await SaysAsync(await ApplyAsync(database, Bare, Adopted), said);
    }

    [Test]
    [Arguments("CREATE UNIQUE INDEX by_lower ON \"shop.sale\" (LOWER([code]) ASC)", null)]
    [Arguments("CREATE UNIQUE INDEX by_lower ON \"shop.sale\" (upper(code))", "upper")]
    [Arguments(
        "CREATE UNIQUE INDEX by_lower ON \"shop.sale\" (lower(code COLLATE NOCASE))",
        "nocase"
    )]
    [Arguments(
        "CREATE UNIQUE INDEX by_lower ON \"shop.sale\" (lower(code) COLLATE NOCASE)",
        "nocase"
    )]
    public async Task Sqlite_adopts_the_index_of_the_call_and_no_other(string byHand, string? said)
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Bare);
        await database.ExecuteAsync(byHand);

        await SaysAsync(await database.ApplyAsync(Bare, Adopted), said);
    }

    // PostgreSQL makes no index over the function any more, so it cannot say what the declared one is.
    [Test]
    public async Task A_key_that_cannot_be_compared_is_not_adopted_and_is_a_warning_of_status()
    {
        const string function =
            "CREATE OR REPLACE FUNCTION public.steady(value text) RETURNS text LANGUAGE plpgsql {0} "
            + "AS 'BEGIN RETURN value; END'";

        const string declared =
            "create function steady(value: String): String = \"public.steady\"; alter entity Sale { ";

        await using var made = await AppliedDatabase.CreateAsync();
        await using var byHand = await AppliedDatabase.CreateAsync();

        foreach (var database in new[] { made, byHand })
        {
            await AppliesAsync(database, Bare);
            await database.ExecuteAsync(function.Replace("{0}", "IMMUTABLE"));
        }

        await AppliesAsync(made, Bare, declared + "add index(steady(code)) }");
        await byHand.ExecuteAsync("CREATE INDEX sale_steady_code_idx ON shop.sale (upper(code))");

        foreach (var database in new[] { made, byHand })
        {
            await database.ExecuteAsync(function.Replace("{0}", "VOLATILE"));
        }

        var status = await IndexDrift.StatusAsync(
            made,
            Bare,
            declared + "add index(steady(code)) }"
        );

        var refused = await ApplyAsync(byHand, Bare, declared + "adopt index(steady(code)) }");

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(string.Join('\n', status.Warnings)).Contains("was not compared");
        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM575");
        await Assert.That(refused.Refusal?.Message).Contains("was not compared");
    }

    // The second call cannot be read, which takes nothing from what the first one says.
    [Test]
    public async Task Status_tells_what_differs_before_a_call_that_cannot_be_compared()
    {
        const string function =
            "CREATE OR REPLACE FUNCTION public.steady(value text) RETURNS text LANGUAGE plpgsql {0} "
            + "AS 'BEGIN RETURN value; END'";

        const string declared =
            "create function steady(value: String): String = \"public.steady\"; "
            + "alter entity Sale { add index(lower(code), steady(code), name: \"by_both\") }";

        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Bare);
        await database.ExecuteAsync(function.Replace("{0}", "IMMUTABLE"));
        await AppliesAsync(database, Bare, declared);

        await database.ExecuteAsync(
            "DROP INDEX shop.by_both; "
                + "CREATE INDEX by_both ON shop.sale (upper(code), public.steady(code))"
        );

        await database.ExecuteAsync(function.Replace("{0}", "VOLATILE"));

        var status = await IndexDrift.StatusAsync(database, Bare, declared);

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);

        await Assert
            .That(string.Join('\n', status.Divergences.Select(x => x.Message)))
            .Contains("its key has upper(code)");
    }

    [Test]
    public async Task A_plain_column_of_another_collation_is_another_index()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, Bare);
        await sqlite.AppliesAsync(Bare);
        await postgres.ExecuteAsync("CREATE INDEX by_lower ON shop.sale (code COLLATE \"C\")");

        await sqlite.ExecuteAsync("CREATE INDEX by_lower ON \"shop.sale\" (code COLLATE NOCASE)");

        var refused = await ApplyAsync(postgres, Bare, AdoptedPlain);
        var sqliteRefused = await sqlite.ApplyAsync(Bare, AdoptedPlain);

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM575");
        await Assert.That(refused.Refusal?.Message).Contains("orders code by the collation \"C\"");
        await Assert.That(sqliteRefused.Refusal?.Code).IsEqualTo("ORM575");

        await Assert
            .That(sqliteRefused.Refusal?.Message)
            .Contains("orders code by the collation NOCASE");
    }

    [Test]
    public async Task Status_tells_an_index_that_became_another_one()
    {
        const string indexed =
            Functions
            + "create entity Sale { id: Int @primary; code: String @index; rules { index(lower(code)) } }";

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, indexed);
        await sqlite.AppliesAsync(indexed);

        await postgres.ExecuteAsync(
            "DROP INDEX shop.sale_lower_code_idx; DROP INDEX shop.sale_code_idx; "
                + "CREATE INDEX sale_lower_code_idx ON shop.sale (lower((code COLLATE \"C\"))); "
                + "CREATE INDEX sale_code_idx ON shop.sale (code COLLATE \"C\")"
        );

        await sqlite.ExecuteAsync(
            "DROP INDEX \"shop.sale_lower_code_idx\"; DROP INDEX \"shop.sale_code_idx\"; "
                + "CREATE INDEX \"shop.sale_lower_code_idx\" ON \"shop.sale\" (lower(code COLLATE NOCASE)); "
                + "CREATE INDEX \"shop.sale_code_idx\" ON \"shop.sale\" (code COLLATE NOCASE)"
        );

        foreach (
            var status in new[]
            {
                await IndexDrift.StatusAsync(postgres, indexed),
                await IndexDrift.StatusAsync(sqlite, indexed),
            }
        )
        {
            await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
            var said = string.Join('\n', status.Divergences.Select(x => x.Message));

            await Assert.That(said).Contains("sale_code_idx");
            await Assert.That(said).Contains("sale_lower_code_idx");
            await Assert.That(said).Contains("by the collation");
        }
    }

    // Adopted when nothing is said against it, and refused for what is said otherwise.
    private static async Task SaysAsync(ApplyReport report, string? said)
    {
        if (said is null)
        {
            await Assert.That(report.Refusal?.Message).IsNull();
            await Assert.That(report.Notes).IsEmpty();

            return;
        }

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM575");
        await Assert
            .That(report.Refusal?.Message)
            .Contains(said, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            Directory(texts),
            allowDestructive: true
        );

    private static async Task AppliesAsync(AppliedDatabase database, params string[] texts) =>
        await Assert.That((await ApplyAsync(database, texts)).Refusal?.Message).IsNull();
}
