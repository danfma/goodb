using Goodb.Migrations.Applying;
using Goodb.Provider.PostgreSql;
using Testcontainers.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>099: the views of migrations on PostgreSQL, by <c>apply</c> and by <c>script</c>.</summary>
public sealed class ViewMigrationConformanceTests
{
    private const string Sales = """
        create module sales

        create entity Sale {
          id: Int @primary
          amount: Int
          status: String
        }

        create view PaidSale {
          from s in Sale where s.status == "paid" select { s.id; s.amount }
        }

        create view BigSale {
          from p in PaidSale where p.amount > 10 select { p.id; p.amount }
        }
        """;

    private const string Rows = """
        sql {
          INSERT INTO sales.sale (id, amount, status) VALUES (1, 5, 'paid'), (2, 20, 'paid'), (3, 30, 'open');
        }
        """;

    private const string Big = "SELECT id, amount FROM sales.big_sale ORDER BY id";

    private const string Views =
        "SELECT schemaname || '.' || viewname FROM pg_views WHERE schemaname NOT IN ('pg_catalog', 'information_schema') ORDER BY 1";

    private const string Table = "create module sales\ncreate entity Sale { id: Int @primary }";

    private const string View = "create view AnySale { from s in Sale select { s.id } }";

    private const string NeedsPostgreSql15 =
        "A view needs PostgreSQL 15, for 'security_invoker'; this server is 14.";

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Views_are_made_and_run_with_the_rights_of_who_reads(bool byScript)
    {
        await using var database = await GivenAsync(byScript, Sales, Rows);

        await Assert.That(await database.RowsAsync(Big)).IsEquivalentTo(["2|20"]);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT count(*) FROM pg_class WHERE relkind = 'v' AND 'security_invoker=true' = ANY (reloptions)"
                )
            )
            .IsEquivalentTo(["2"]);
    }

    [Test]
    [Arguments(true, "alter entity Sale { alter amount: Long }")]
    [Arguments(false, "alter entity Sale { alter amount: Long }")]
    [Arguments(
        true,
        "alter entity Sale { add note: String?; drop status }\nalter view PaidSale { from s in Sale where s.id > 0 select { s.id; s.amount } }"
    )]
    [Arguments(
        false,
        "alter entity Sale { add note: String?; drop status }\nalter view PaidSale { from s in Sale where s.id > 0 select { s.id; s.amount } }"
    )]
    public async Task A_table_changes_under_its_views(bool byScript, string change)
    {
        await using var database = await GivenAsync(
            byScript,
            Sales,
            Rows,
            "module sales\n" + change
        );

        await Assert.That((await database.RowsAsync(Big))[0]).IsEqualTo("2|20");

        await Assert
            .That(await database.RowsAsync(Views))
            .IsEquivalentTo(["sales.big_sale", "sales.paid_sale"]);
    }

    [Test]
    public async Task A_view_is_there_again_before_the_sql_of_a_person()
    {
        await using var database = await GivenAsync(
            byScript: false,
            Sales,
            Rows,
            """
            module sales
            alter entity Sale { alter amount: Long }
            sql { CREATE TABLE sales.seen AS SELECT id FROM sales.big_sale; }
            alter entity Sale { alter status: String @max_length(9) }
            """
        );

        await Assert
            .That(await database.RowsAsync("SELECT id FROM sales.seen"))
            .IsEquivalentTo(["2"]);

        await Assert.That(await database.RowsAsync(Big)).IsEquivalentTo(["2|20"]);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task What_a_person_gave_a_view_is_given_back(bool byScript)
    {
        var role = $"reader_{Guid.NewGuid():N}";
        await using var database = await GivenAsync(byScript, Sales, Rows);

        await database.ExecuteAsync(
            $"""
            CREATE ROLE {role};
            GRANT USAGE, CREATE ON SCHEMA sales TO {role};
            GRANT SELECT ON sales.sale TO {role};
            GRANT SELECT ON sales.paid_sale TO {role} WITH GRANT OPTION;
            GRANT SELECT ON sales.big_sale TO PUBLIC;
            GRANT SELECT (id) ON sales.paid_sale TO PUBLIC;
            COMMENT ON VIEW sales.paid_sale IS 'it''s paid';
            COMMENT ON COLUMN sales.paid_sale.amount IS 'in cents';
            ALTER VIEW sales.big_sale OWNER TO {role};
            GRANT SELECT ON sales.big_sale TO {role};
            """
        );

        const string Given = """
            SELECT c.relname, pg_get_userbyid(c.relowner), (SELECT string_agg(x::text, ',' ORDER BY x::text) FROM unnest(c.relacl) x),
              obj_description(c.oid, 'pg_class'), a.attname, a.attacl::text, col_description(c.oid, a.attnum)
            FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0
            WHERE c.relkind = 'v' AND c.relnamespace = 'sales'::regnamespace ORDER BY c.relname, a.attnum
            """;

        try
        {
            var before = await database.RowsAsync(Given);

            await GiveAsync(
                database,
                byScript,
                from: 3,
                [Sales, Rows, "module sales\nalter entity Sale { alter amount: Long }"]
            );

            await Assert
                .That(
                    await database.RowsAsync(
                        "SELECT data_type FROM information_schema.columns WHERE table_name = 'big_sale' AND column_name = 'amount'"
                    )
                )
                .IsEquivalentTo(["bigint"]);

            await Assert.That(await database.RowsAsync(Given)).IsEquivalentTo(before);
        }
        finally
        {
            await database.ExecuteAsync(
                $"REASSIGN OWNED BY {role} TO CURRENT_USER; DROP OWNED BY {role}; DROP ROLE {role}"
            );
        }
    }

    [Test]
    public async Task A_dropped_view_goes_without_leave_and_a_renamed_module_takes_its_own_with_it()
    {
        await using var database = await GivenAsync(
            byScript: false,
            Sales,
            Rows,
            "module sales\ndrop view BigSale\ncreate module reports\ncreate view Total { from s in sales.Sale select { s.id } }",
            "rename module sales to shop\nmodule reports\nalter view Total { from s in shop.Sale select { s.id } }",
            "drop view reports.Total"
        );

        await Assert.That(await database.RowsAsync(Views)).IsEquivalentTo(["shop.paid_sale"]);
    }

    [Test]
    [Arguments(true, "drop view BigSale\ncreate entity BigSale { id: Int @primary }")]
    [Arguments(false, "drop view BigSale\ncreate entity BigSale { id: Int @primary }")]
    [Arguments(
        false,
        "drop view BigSale\nrename entity Sale to BigSale\nalter view PaidSale { from s in BigSale select { s.id; s.amount } }"
    )]
    [Arguments(
        false,
        "drop view PaidSale\nalter view BigSale { from s in Sale select { s.id; s.amount } }\ncreate entity PaidSale { id: Int @primary }"
    )]
    public async Task A_table_takes_the_name_of_a_view_that_left(bool byScript, string change)
    {
        await using var database = await GivenAsync(
            byScript,
            Sales,
            Rows,
            "module sales\n" + change
        );

        await Assert
            .That(await database.RowsAsync("SELECT count(*) FROM sales.big_sale"))
            .IsNotEmpty();
    }

    [Test]
    [Arguments("ALTER VIEW sales.paid_sale SET (security_barrier = true)", "security_barrier")]
    [Arguments(
        "ALTER VIEW sales.paid_sale ALTER COLUMN amount SET DEFAULT 3",
        "the default of amount"
    )]
    [Arguments(
        "CREATE FUNCTION sales.nothing() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NULL; END'; CREATE TRIGGER mine INSTEAD OF INSERT ON sales.paid_sale FOR EACH ROW EXECUTE FUNCTION sales.nothing()",
        "the trigger mine"
    )]
    public async Task What_a_view_would_lose_stops_the_change(string sql, string lost)
    {
        await using var database = await GivenAsync(byScript: false, Sales, Rows);
        await database.ExecuteAsync(sql);

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(
                Sales,
                Rows,
                "module sales\nalter entity Sale { alter amount: Long }"
            ),
            allowDestructive: false
        );

        await Assert.That(report.Refusal?.Message).Contains(lost);

        // What Goodb asks the database is no help to who reads it (112).
        await Assert
            .That(report.Refusal!.Message)
            .Contains("P0001: The view \"sales\".\"paid_sale\" has to be made again")
            .And.Contains("remove it in a 'sql' block before")
            .And.DoesNotContain("SQL:")
            .And.DoesNotContain("pg_class");

        await Assert.That(report.Refusal.Message.Split('\n').Length).IsLessThanOrEqualTo(4);
        await Assert.That(await database.RowsAsync(Big)).IsEquivalentTo(["2|20"]);
    }

    [Test]
    public async Task A_view_that_no_migration_knows_stops_the_change()
    {
        await using var database = await GivenAsync(byScript: false, Sales, Rows);
        await database.ExecuteAsync("CREATE VIEW sales.mine AS SELECT id FROM sales.big_sale");

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(
                Sales,
                Rows,
                "module sales\nalter entity Sale { alter amount: Long }"
            ),
            allowDestructive: false
        );

        await Assert.That(report.Refusal?.Message).Contains("other objects depend on it");
        await Assert.That(await database.RowsAsync(Big)).IsEquivalentTo(["2|20"]);
    }

    [Test]
    public async Task A_server_without_security_invoker_is_refused_before_anything_is_applied()
    {
        await using var server = await OlderServerAsync();
        await using var dataSource = GoodbPostgres.CreateDataSource(server.GetConnectionString());

        var report = await new MigrationApplier(dataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(Table, "module sales\n" + View),
            allowDestructive: false
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM690");
        await Assert.That(report.Refusal?.Message).Contains(NeedsPostgreSql15);
        await Assert.That(report.Refusal?.Message).EndsWith("Nothing was applied.");
        await Assert.That(await TablesOfAsync(server)).IsEqualTo("0");
    }

    [Test]
    public async Task A_server_without_security_invoker_applies_what_has_no_view()
    {
        await using var server = await OlderServerAsync();
        await using var dataSource = GoodbPostgres.CreateDataSource(server.GetConnectionString());

        var report = await new MigrationApplier(dataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(Table),
            allowDestructive: false
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(await TablesOfAsync(server)).IsEqualTo("1");
    }

    [Test]
    public async Task A_script_says_that_the_server_is_too_old_and_makes_nothing_of_that_migration()
    {
        await using var server = await OlderServerAsync();

        var script = MigrationScript
            .Write(
                LanguageMigrations.Directory(Table + "\n" + View).Sequence,
                "1",
                from: 1,
                allowDestructive: false
            )
            .Script!;

        var run = await server.ExecScriptAsync("\\set ON_ERROR_STOP on\n" + script);

        await Assert.That(run.Stderr).Contains("ORM690: " + NeedsPostgreSql15);
        await Assert.That(await TablesOfAsync(server)).IsEqualTo("0");
    }

    private static async Task<PostgreSqlContainer> OlderServerAsync()
    {
        var server = new PostgreSqlBuilder("postgres:14-alpine").Build();
        await server.StartAsync();

        return server;
    }

    private static async Task<string> TablesOfAsync(PostgreSqlContainer server)
    {
        var run = await server.ExecScriptAsync(
            "\\pset tuples_only on\n\\pset format unaligned\nSELECT count(*) FROM pg_tables WHERE schemaname = 'sales';"
        );

        return run.Stdout.Trim().Split('\n')[^1];
    }

    private static async Task<AppliedDatabase> GivenAsync(bool byScript, params string[] texts)
    {
        var database = await AppliedDatabase.CreateAsync();
        await GiveAsync(database, byScript, from: 1, texts);

        return database;
    }

    private static async Task GiveAsync(
        AppliedDatabase database,
        bool byScript,
        int from,
        string[] texts
    )
    {
        var directory = LanguageMigrations.Directory(texts);

        if (byScript)
        {
            var script = MigrationScript
                .Write(directory.Sequence, "1", from, allowDestructive: true)
                .Script!;

            await Assert.That(await database.RunWithPsqlAsync(script)).IsEqualTo(string.Empty);
        }
        else
        {
            var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
                directory,
                allowDestructive: true
            );

            await Assert.That(report.Refusal?.Message).IsNull();
        }
    }
}
