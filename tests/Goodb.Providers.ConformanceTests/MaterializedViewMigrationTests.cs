using System.Text.RegularExpressions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Status;
using Goodb.Provider.PostgreSql;
using Npgsql;
using Testcontainers.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>099: the <c>@materialized</c> views of migrations, by <c>apply</c>, by <c>script</c> and by <c>status</c>.</summary>
public sealed class MaterializedViewMigrationTests
{
    private const string Sales = """
        create module sales
        create entity Sale { id: Int @primary; shop: Int; amount: Int; note: String? }
        create view Counted { from s in Sale where s.amount > 1 select { s.shop; s.amount } }
        """;

    private const string Rows = """
        sql {
          INSERT INTO sales.sale (id, shop, amount) VALUES (1, 1, 5), (2, 1, 20), (3, 2, 30);
        }
        """;

    private const string Query =
        "from c in Counted group c by c.shop into g select { g.shop; total = sum(from c in g select c.amount) }";

    private const string Rules = "rules { primary(shop); index(total desc) }";

    private const string Daily =
        $"module sales\ncreate @materialized view Daily {{ {Query} {Rules} }}";

    private const string Total = "SELECT shop, total FROM sales.daily ORDER BY shop";

    private const string Indexes =
        "SELECT indexname FROM pg_indexes WHERE tablename = 'daily' ORDER BY 1";

    private const string Kind = "SELECT relkind FROM pg_class WHERE relname = 'daily'";

    private const string Another =
        "external @table(\"seen\") view sales.Seen { shop: Int; amount: Int }";

    private const string OverAnother =
        "module sales\ncreate view Between { from s in Seen select { s.shop } }\ncreate @materialized view Daily { from b in Between select { b.shop } }";

    private const string Direct =
        "module sales\ncreate @materialized view Daily { from s in Sale select { s.shop } }";

    private const string Secured = """
        create module sales
        create session shop_id: Int
        create entity Sale { id: Int @primary; shop: Int; amount: Int }
        """;

    private const string Policy =
        "module sales\nalter entity Sale { add postgres::policy(shop == session::shop_id) }";

    private const string OverSeen =
        "module sales\ncreate @materialized view Daily { from s in Seen select { s.shop } }";

    private const string ExternalDaily = "external view sales.Daily { shop: Int }";

    private const string Seen = "!CREATE VIEW sales.seen AS SELECT shop, amount FROM sales.sale";

    private const string KeyAtCommit = """
        create module sales
        create entity Shop { id: Int @primary }
        create entity Sale { id: Int @primary; shop: Int; at: Shop @checked_at(commit) }
        """;

    private const string RowSecurity = "ALTER TABLE sales.sale ENABLE ROW LEVEL SECURITY; ";

    private const string Refused =
        "'Daily' is materialized and reads \"sales\".\"sale\" through 'external view Seen', and that table has row level security: it would show the rows of every tenant; remove '@materialized'";

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task It_is_made_with_its_rows_and_its_indexes(bool byScript)
    {
        await using var database = await GivenAsync(byScript, Sales, Rows, Daily);

        await Assert.That(await database.RowsAsync(Total)).IsEquivalentTo(["1|25", "2|30"]);
        await Assert.That(await database.RowsAsync(Kind)).IsEquivalentTo(["m"]);

        await Assert
            .That(await database.RowsAsync(Indexes))
            .IsEquivalentTo(["daily_pkey", "daily_total_idx"]);
    }

    // A 'unique' that takes two nulls for one value (101) is a key of the view too, and finds the rows of a refresh.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Its_key_may_take_nulls_for_the_same(bool byScript)
    {
        const string noted =
            "module sales\ncreate @materialized view Daily { from s in Sale where s.id < 3 select { s.shop; s.note } rules { unique(note, nulls: same) } }";

        await using var database = await GivenAsync(
            byScript,
            Sales,
            "sql { INSERT INTO sales.sale (id, shop, amount, note) VALUES (1, 1, 5, NULL), (2, 1, 20, 'a'); }",
            noted
        );

        await database.ExecuteAsync(
            "UPDATE sales.sale SET shop = 7; REFRESH MATERIALIZED VIEW CONCURRENTLY sales.daily"
        );

        await Assert
            .That(await database.RowsAsync("SELECT shop, note FROM sales.daily ORDER BY note"))
            .IsEquivalentTo(["7|a", "7|"]);

        await database.ExecuteAsync("UPDATE sales.sale SET note = NULL");

        await Assert
            .That(async () =>
                await database.ExecuteAsync("REFRESH MATERIALIZED VIEW CONCURRENTLY sales.daily")
            )
            .Throws<PostgresException>();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_table_changes_under_it_and_what_a_person_gave_it_is_given_back(
        bool byScript
    )
    {
        var role = $"reader_{Guid.NewGuid():N}";
        await using var database = await GivenAsync(byScript, Sales, Rows, Daily);

        await database.ExecuteAsync(
            $"""
            CREATE ROLE {role};
            GRANT USAGE, CREATE ON SCHEMA sales TO {role};
            GRANT SELECT ON sales.sale, sales.counted TO {role};
            GRANT SELECT ON sales.daily TO PUBLIC;
            COMMENT ON MATERIALIZED VIEW sales.daily IS 'it''s daily';
            COMMENT ON COLUMN sales.daily.total IS 'in cents';
            ALTER MATERIALIZED VIEW sales.daily OWNER TO {role};
            """
        );

        const string given = """
            SELECT c.relkind, pg_get_userbyid(c.relowner), (SELECT string_agg(x::text, ',' ORDER BY x::text) FROM unnest(c.relacl) x),
              obj_description(c.oid, 'pg_class'), a.attname, col_description(c.oid, a.attnum)
            FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 WHERE c.relname = 'daily' ORDER BY a.attnum
            """;

        try
        {
            var before = await database.RowsAsync(given);

            await GiveAsync(
                database,
                byScript,
                from: 4,
                [Sales, Rows, Daily, "module sales\nalter entity Sale { alter amount: Long }"]
            );

            await Assert.That(await database.RowsAsync(given)).IsEquivalentTo(before);
            await Assert.That(await database.RowsAsync(Total)).IsEquivalentTo(["1|25", "2|30"]);

            await Assert
                .That(await database.RowsAsync(Indexes))
                .IsEquivalentTo(["daily_pkey", "daily_total_idx"]);
        }
        finally
        {
            await database.ExecuteAsync(
                $"REASSIGN OWNED BY {role} TO CURRENT_USER; DROP OWNED BY {role}; DROP ROLE {role}"
            );
        }
    }

    // PostgreSQL 17 has a privilege for who refreshes, which goes with the view as the others do.
    [Test]
    public async Task Who_may_refresh_it_still_may_after_it_is_made_again()
    {
        await using var server = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await server.StartAsync();
        await using var dataSource = GoodbPostgres.CreateDataSource(server.GetConnectionString());
        await using var connection = new NpgsqlConnection(server.GetConnectionString());
        await connection.OpenAsync();

        await new MigrationApplier(dataSource, "1").ApplyAsync(Directory(Sales, Rows, Daily));

        await using (
            var grant = new NpgsqlCommand(
                "CREATE ROLE refresher; GRANT MAINTAIN ON sales.daily TO refresher",
                connection
            )
        )
        {
            await grant.ExecuteNonQueryAsync();
        }

        var report = await new MigrationApplier(dataSource, "1").ApplyAsync(
            Directory(Sales, Rows, Daily, "module sales\nalter entity Sale { alter amount: Long }")
        );

        await using var ask = new NpgsqlCommand(
            "SELECT has_table_privilege('refresher', 'sales.daily', 'MAINTAIN')",
            connection
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That((bool)(await ask.ExecuteScalarAsync())!).IsTrue();
    }

    // The table is written after the view was made, so rows that are read again would show it.
    [Test]
    [Arguments("rules { primary(shop); index(shop, total) }", "daily_pkey", "daily_shop_total_idx")]
    [Arguments(
        "rules { primary(shop, name: \"by_shop\"); index(total desc) }",
        "by_shop",
        "daily_total_idx"
    )]
    [Arguments("rules { primary(shop); index(total) }", "daily_pkey", "daily_total_idx")]
    [Arguments("")]
    public async Task Rules_that_change_alone_leave_its_rows(string rules, params string[] expected)
    {
        await using var database = await GivenAsync(byScript: false, Sales, Rows, Daily);
        await database.ExecuteAsync("UPDATE sales.sale SET amount = 100");
        var oid = await database.RowsAsync("SELECT 'sales.daily'::regclass::oid");

        await GiveAsync(
            database,
            byScript: false,
            from: 4,
            [
                Sales,
                Rows,
                Daily,
                $"module sales\nalter @materialized view Daily {{ {Query} {rules} }}",
            ]
        );

        await Assert
            .That(await database.RowsAsync("SELECT 'sales.daily'::regclass::oid"))
            .IsEquivalentTo(oid);

        await Assert.That(await database.RowsAsync(Total)).IsEquivalentTo(["1|25", "2|30"]);
        await Assert.That(await database.RowsAsync(Indexes)).IsEquivalentTo(expected);
    }

    [Test]
    public async Task It_becomes_a_view_and_a_view_becomes_it()
    {
        string[] files =
        [
            Sales,
            Rows,
            Daily,
            $"module sales\nalter view Daily {{ {Query} }}",
            $"module sales\nalter @materialized view Daily {{ {Query} {Rules} }}",
            "drop view sales.Daily",
        ];

        await using var database = await GivenAsync(byScript: false, files[..3]);
        await GiveAsync(database, byScript: false, from: 4, files[..4]);
        var asView = await database.RowsAsync(Kind);
        await GiveAsync(database, byScript: false, from: 5, files[..5]);
        var again = await database.RowsAsync(Kind);
        await GiveAsync(database, byScript: false, from: 6, files);

        await Assert.That(asView).IsEquivalentTo(["v"]);
        await Assert.That(again).IsEquivalentTo(["m"]);
        await Assert.That(await database.RowsAsync(Kind)).IsEmpty();
    }

    [Test]
    public async Task An_index_that_no_file_knows_stops_what_would_lose_it()
    {
        await using var database = await GivenAsync(byScript: false, Sales, Rows, Daily);
        await database.ExecuteAsync("CREATE INDEX mine ON sales.daily (total, shop)");

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(Sales, Rows, Daily, "module sales\nalter entity Sale { alter amount: Long }")
        );

        await Assert.That(report.Refusal?.Message).Contains("the index mine");
        await Assert.That(await database.RowsAsync(Total)).IsEquivalentTo(["1|25", "2|30"]);
    }

    [Test]
    public async Task Rows_that_repeat_its_key_are_told()
    {
        await using var database = await GivenAsync(byScript: false, Sales, Rows);

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(
                Sales,
                Rows,
                "module sales\ncreate @materialized view Daily { from s in Sale select { s.shop } rules { primary(shop) } }"
            )
        );

        await Assert
            .That(report.Refusal?.Message)
            .Contains("\"sales\".\"daily\" has rows that repeat (\"shop\")");

        await Assert.That(await database.RowsAsync(Kind)).IsEmpty();
    }

    // Each view of another lets the rows through or keeps them; what is kept of them by the materialized one is not.
    [Test]
    [Arguments("CREATE VIEW sales.seen AS SELECT shop, amount FROM sales.sale")]
    [Arguments(
        "CREATE VIEW sales.seen WITH (security_invoker = true) AS SELECT shop, amount FROM sales.sale"
    )]
    [Arguments(
        "CREATE VIEW sales.under AS SELECT shop, amount FROM sales.sale; CREATE VIEW sales.seen AS SELECT * FROM sales.under"
    )]
    [Arguments(
        "CREATE MATERIALIZED VIEW sales.under AS SELECT shop, amount FROM sales.sale; CREATE VIEW sales.seen AS SELECT * FROM sales.under"
    )]
    public async Task One_over_what_another_makes_is_refused_where_a_table_has_row_security(
        string views
    )
    {
        await using var database = await GivenAsync(byScript: false, Sales, Rows);
        await database.ExecuteAsync(RowSecurity + views);
        var directory = Directory(Sales, Rows, Another, OverAnother);

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);

        var script = MigrationScript
            .Write(directory.Sequence, "1", 4, allowDestructive: false)
            .Script!;

        var byPsql = await database.RunWithPsqlAsync(script);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM699");
        await Assert.That(report.Refusal!.Message).Contains(Refused);
        await Assert.That(byPsql).Contains($"ORM699: {Refused}");
        await Assert.That(await database.RowsAsync(Kind)).IsEmpty();
    }

    // A person may give row security to a table of the project, of which the schema says nothing.
    [Test]
    public async Task One_over_a_table_that_got_row_security_by_hand_is_refused()
    {
        await using var database = await GivenAsync(byScript: false, Sales, Rows);
        await database.ExecuteAsync(RowSecurity);
        var directory = Directory(Sales, Rows, Daily);

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);

        var script = MigrationScript
            .Write(directory.Sequence, "1", 3, allowDestructive: false)
            .Script!;

        var byPsql = await database.RunWithPsqlAsync(script);

        const string refused =
            "'Daily' is materialized and reads \"sales\".\"sale\", and that table has row level security";

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM699");
        await Assert.That(report.Refusal!.Message).Contains(refused);
        await Assert.That(byPsql).Contains($"ORM699: {refused}");
        await Assert.That(await database.RowsAsync(Kind)).IsEmpty();
    }

    // The SQL of a person may turn it on after the view was made, in its file or in a later one: the view would keep the
    // rows of every tenant. The migration that does it is refused whole.
    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task Row_security_that_comes_after_it_is_refused(
        bool isInItsFile,
        bool isUnderAView
    )
    {
        const string direct =
            "module sales\ncreate @materialized view Daily { from s in Sale select { s.shop } }";

        var made = isUnderAView ? Daily : direct;
        const string secured = $"sql {{ {RowSecurity} }}";

        string[] files = isInItsFile
            ? [Sales, Rows, $"{made}\n{secured}"]
            : [Sales, Rows, made, secured];

        await using var applied = await AppliedDatabase.CreateAsync();
        await using var scripted = await AppliedDatabase.CreateAsync();

        var directory = Directory(files);

        var report = await new MigrationApplier(applied.DataSource, "1").ApplyAsync(directory);

        var script = MigrationScript
            .Write(directory.Sequence, "1", 1, allowDestructive: false)
            .Script!;

        var byPsql = await scripted.RunWithPsqlAsync(script);

        const string refused =
            "'Daily' is materialized and reads \"sales\".\"sale\", and that table has row level security";

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM699");
        await Assert.That(report.Refusal!.Message).Contains(refused);
        await Assert.That(byPsql).Contains($"ORM699: {refused}");

        foreach (var database in new[] { applied, scripted })
        {
            await Assert
                .That(
                    await database.RowsAsync(
                        "SELECT relrowsecurity FROM pg_class WHERE oid = 'sales.sale'::regclass"
                    )
                )
                .IsEquivalentTo(["False"]);

            await Assert
                .That((await database.RowsAsync(Kind)).Count)
                .IsEqualTo(isInItsFile ? 0 : 1);
        }
    }

    /// <summary>
    /// What gives row security to a table under a materialized view: the last step of each, after the files and the SQL of
    /// somebody else (<c>!</c>) that came before it. However it comes, the file that ends with it is refused whole.
    /// </summary>
    public static IEnumerable<Func<(string Case, bool ByScript, string[] Steps)>> Leaks()
    {
        const string adopt =
            "module sales\nadopt @materialized view Daily { from s in Sale select { s.shop } }";

        const string made =
            "!CREATE MATERIALIZED VIEW sales.daily AS SELECT s.shop FROM sales.sale s";

        const string madeOverSeen =
            "!CREATE MATERIALIZED VIEW sales.daily AS SELECT s.shop FROM sales.seen s";

        const string adoptOverSeen =
            "adopt @materialized view Daily { from s in Seen select { s.shop } }";

        const string between =
            "module sales\ncreate view Between { from s in Seen select { s.shop } }\ncreate @materialized view Daily { from b in Between select { b.shop } }";

        const string another =
            "CREATE TABLE sales.sale (id int PRIMARY KEY, shop int NOT NULL, amount int NOT NULL);";

        const string direct =
            "create @materialized view Daily { from s in Sale select { s.shop } }";

        (string Case, string[] Steps)[] cases =
        [
            (
                "the file makes the view and leaves it, and then a block",
                [Secured, $"module sales\n{direct}\n{ExternalDaily}\nsql {{ {RowSecurity} }}"]
            ),
            (
                "the file makes the view, and then a block, and leaves it",
                [Secured, $"module sales\n{direct}\nsql {{ {RowSecurity} }}\n{ExternalDaily}"]
            ),
            (
                "the file adopts the view and leaves it, and then a block",
                [Secured, made, ExternalDaily, $"{adopt}\n{ExternalDaily}\nsql {{ {RowSecurity} }}"]
            ),
            (
                "the file makes the view and leaves it, and then a policy",
                [
                    Secured,
                    Seen,
                    Another,
                    $"{OverSeen}\n{ExternalDaily}\nalter entity Sale {{ add postgres::policy(shop == session::shop_id) }}",
                ]
            ),
            ("a policy, through an external view", [Secured, Seen, Another, OverSeen, Policy]),
            ("a policy, through two views", [Secured, Seen, Another, between, Policy]),
            (
                "a policy, through a materialized external view",
                [Secured, Seen.Replace("CREATE", "CREATE MATERIALIZED"), Another, OverSeen, Policy]
            ),
            (
                "a policy, beside a change of its rules",
                [
                    Secured,
                    Seen,
                    Another,
                    OverSeen,
                    $"{Policy}\nalter @materialized view Daily {{ from s in Seen select {{ s.shop }} rules {{ index(shop) }} }}",
                ]
            ),
            (
                "a block before the adopt",
                [Secured, made, ExternalDaily, $"sql {{ {RowSecurity} }}\n{adopt}"]
            ),
            (
                "a policy before the adopt",
                [Secured, Seen, madeOverSeen, Another, ExternalDaily, $"{Policy}\n{adoptOverSeen}"]
            ),
            (
                "by hand, before the adopt",
                [Secured, $"{made}; {RowSecurity}", ExternalDaily, adopt]
            ),
            (
                "by hand, before a change of the table",
                [
                    Sales,
                    Direct,
                    $"!{RowSecurity}",
                    "module sales\nalter entity Sale { add extra: Int? }",
                ]
            ),
            (
                "by hand, before a data statement",
                [
                    Sales,
                    Direct,
                    $"!{RowSecurity}",
                    "module sales\ninsert Sale s { s.id = 4; s.shop = 3; s.amount = 40 }",
                ]
            ),
            (
                "by hand, before a fill",
                [
                    Sales,
                    Direct,
                    $"!{RowSecurity}",
                    "module sales\nalter entity Sale { alter note: String? = \"none\" }",
                ]
            ),
            (
                "by hand, before what does not run here",
                [Sales, Direct, $"!{RowSecurity}", "sqlite::sql { SELECT 1; }"]
            ),
            (
                "the table took another name, and another one its own",
                [
                    Sales,
                    Direct,
                    $"sql {{ ALTER TABLE sales.sale RENAME TO former; {another} ALTER TABLE sales.former ENABLE ROW LEVEL SECURITY; }}",
                ]
            ),
            (
                "the external view took another name, and another one its own",
                [
                    Sales,
                    Seen,
                    Another,
                    OverSeen,
                    $"sql {{ ALTER VIEW sales.seen RENAME TO former; CREATE VIEW sales.seen AS SELECT 1 AS shop, 2 AS amount; {RowSecurity} }}",
                ]
            ),
            (
                "the file leaves the view to something else",
                [Secured, Direct, $"sql {{ {RowSecurity} }}\n{ExternalDaily}"]
            ),
        ];

        foreach (var (name, steps) in cases)
        {
            yield return () => (name, true, steps);
            yield return () => (name, false, steps);
        }
    }

    [Test]
    [MethodDataSource(nameof(Leaks))]
    public async Task No_file_ends_with_row_security_under_it(
        string name,
        bool byScript,
        string[] steps
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var files = await TakeAsync(database, byScript, steps[..^1]);
        string[] all = [.. files, steps[^1]];

        var said = await RefusedAsync(database, byScript, all.Length, all);

        await Assert
            .That(said)
            .Contains("'Daily' is materialized and reads \"sales\".")
            .Because(name);
        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(files.Count);
    }

    // The view goes to another schema with its module. By 'apply', an external view of a module that a pending file renames
    // is looked for under its new name and not found (ORM436), so nothing runs.
    [Test]
    public async Task One_that_is_left_is_found_under_the_new_name_of_its_module()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var files = await TakeAsync(database, byScript: true, [Secured, Seen, Another, OverSeen]);

        var last = $"{Policy}\n{ExternalDaily}\nrename module sales to trade";
        var said = await RefusedAsync(database, byScript: true, from: 4, [.. files, last]);

        await Assert.That(said).Contains("'Daily' is materialized and reads \"trade\".\"sale\"");
        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(3);
    }

    /// <summary>What gives no row of a table with row security to a materialized view, or none of the migrations.</summary>
    public static IEnumerable<Func<(string Case, bool ByScript, string[] Steps)>> Harmless()
    {
        const string booking = "external entity sales.Booking { id: Int @primary; shop: Int }";

        const string overBooking =
            "module sales\ncreate @materialized view Daily { from b in Booking select { b.shop } }";

        (string Case, string[] Steps)[] cases =
        [
            (
                "turned off, and then adopted",
                [
                    Sales,
                    $"!CREATE MATERIALIZED VIEW sales.daily AS SELECT s.shop FROM sales.sale s; {RowSecurity}",
                    ExternalDaily,
                    "module sales\nsql { ALTER TABLE sales.sale DISABLE ROW LEVEL SECURITY; }\nadopt @materialized view Daily { from s in Sale select { s.shop } }",
                ]
            ),
            (
                "an earlier file left the view to something else",
                [Sales, Direct, ExternalDaily, $"sql {{ {RowSecurity} }}"]
            ),
            (
                "on a child that the view does not name",
                [
                    Sales,
                    "!CREATE TABLE sales.booking (id int, shop int) PARTITION BY LIST (shop); "
                        + "CREATE TABLE sales.one PARTITION OF sales.booking FOR VALUES IN (1); ALTER TABLE sales.one ENABLE ROW LEVEL SECURITY",
                    booking,
                    overBooking,
                ]
            ),
            (
                "on a parent that the view does not name",
                [
                    Sales,
                    "!CREATE TABLE sales.parent (id int, shop int); CREATE TABLE sales.booking () INHERITS (sales.parent); "
                        + "ALTER TABLE sales.parent ENABLE ROW LEVEL SECURITY",
                    booking,
                    overBooking,
                ]
            ),
        ];

        foreach (var (name, steps) in cases)
        {
            yield return () => (name, true, steps);
            yield return () => (name, false, steps);
        }
    }

    [Test]
    [MethodDataSource(nameof(Harmless))]
    public async Task What_is_no_leak_is_taken(string name, bool byScript, string[] steps)
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var files = await TakeAsync(database, byScript, steps);

        await Assert
            .That((await database.RecordedAsync()).Count)
            .IsEqualTo(files.Count)
            .Because(name);
    }

    // One statement asks for all of them, and each is told.
    [Test]
    public async Task Every_view_that_keeps_such_rows_is_told_by_one_statement()
    {
        const string both =
            $"{Direct}\ncreate @materialized view Best {{ from s in Sale select {{ s.amount }} }}";

        string[] files = [Sales, both, $"sql {{ {RowSecurity} }}"];
        await using var database = await GivenAsync(byScript: false, files[..2]);
        var said = await RefusedAsync(database, byScript: false, from: 3, files);

        await Assert.That(said).Contains("'Best' is materialized");
        await Assert.That(said).Contains("'Daily' is materialized");
        await Assert.That(QuestionsOf(ScriptOf(files, from: 3))).IsEqualTo(1);
    }

    [Test]
    public async Task Without_one_a_script_asks_nothing()
    {
        string[] files = [Sales, Rows, Daily.Replace("@materialized ", "").Replace(Rules, "")];

        string[] later =
        [
            "without transaction;\nsql { CREATE INDEX CONCURRENTLY sale_shop ON sales.sale (shop); }",
            "module sales\nalter entity Sale { alter amount: Long }",
            Daily.Replace("Daily", "Kept"),
            "drop view sales.Kept",
        ];

        var before = ScriptOf([.. files, .. later[..2]], from: 1);

        await Assert.That(QuestionsOf(before)).IsEqualTo(0);

        // One before it is made and one at the end of its file, one where it goes, and none once it is gone.
        await Assert.That(QuestionsOf(ScriptOf([.. files, .. later], from: 6))).IsEqualTo(3);
        await Assert.That(QuestionsOf(ScriptOf([.. files, .. later], from: 7))).IsEqualTo(1);
        await Assert.That(QuestionsOf(ScriptOf([.. files, .. later, Rows], from: 8))).IsEqualTo(0);

        await Assert
            .That(ScriptOf([.. files, .. later], from: 1))
            .StartsWith(
                before[..before.LastIndexOf("\nSELECT pg_advisory", StringComparison.Ordinal)]
            );
    }

    [Test]
    [Arguments(true, Sales)]
    [Arguments(false, Sales)]
    [Arguments(true, KeyAtCommit)]
    [Arguments(false, KeyAtCommit)]
    public async Task A_file_without_a_transaction_runs_beside_it(bool byScript, string sales)
    {
        const string index =
            "without transaction;\nsql { CREATE INDEX CONCURRENTLY sale_shop ON sales.sale (shop); }";

        await using var database = await GivenAsync(byScript, sales, Direct, index);

        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(3);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT indexname FROM pg_indexes WHERE indexname = 'sale_shop'"
                )
            )
            .HasSingleItem();
    }

    // Nothing of it can be taken back, and it is not recorded: neither by a tool that goes on after an error. A migration
    // before it that drops the view lets it through.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_file_without_a_transaction_that_leaves_one_is_not_recorded(bool byScript)
    {
        const string secured = $"without transaction;\nsql {{ {RowSecurity} }}";
        await using var database = await GivenAsync(byScript, Sales, Direct);

        var said = await RefusedAsync(database, byScript, from: 3, [Sales, Direct, secured]);

        await Assert.That(said).Contains("'Daily' is materialized and reads \"sales\".\"sale\"");
        await Assert.That(said).Contains("with 'drop view sales.Daily'");
        await Assert.That(said).Contains("each has to bear running twice");
        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(2);

        await GiveAsync(
            database,
            byScript,
            from: 3,
            [Sales, Direct, "drop view sales.Daily", secured]
        );

        await Assert.That(await database.RowsAsync(Kind)).IsEmpty();
        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(4);
    }

    // Somebody turned it on before the file: nothing of it runs, so nothing is there twice when it is applied again. The
    // statement that the message gives, in a migration before it, lets it through, and so does turning it off.
    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task A_file_without_a_transaction_does_not_begin_over_one(
        bool byScript,
        bool isDropped
    )
    {
        const string index =
            "without transaction;\nsql { CREATE INDEX CONCURRENTLY sale_shop ON sales.sale (shop); }";

        const string made = "SELECT indexname FROM pg_indexes WHERE indexname = 'sale_shop'";

        await using var database = await GivenAsync(byScript, Sales, Direct);
        await database.ExecuteAsync(RowSecurity);

        var said = byScript
            ? await database.RunWithPsqlAsync(
                ScriptOf([Sales, Direct, index], from: 3),
                stopsAtAnError: true
            )
            : await RefusedAsync(database, byScript, from: 3, [Sales, Direct, index]);

        await Assert.That(said).Contains("'Daily' is materialized and reads \"sales\".\"sale\"");
        await Assert.That(said).Contains("asked before its first statement");
        await Assert.That(await database.RowsAsync(made)).IsEmpty();
        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(2);

        if (isDropped)
        {
            var drop = Regex.Match(said, "with '(drop view [^']+)'").Groups[1].Value;
            await GiveAsync(database, byScript, from: 3, [Sales, Direct, drop, index]);
        }
        else
        {
            await database.ExecuteAsync("ALTER TABLE sales.sale DISABLE ROW LEVEL SECURITY");
            await GiveAsync(database, byScript, from: 3, [Sales, Direct, index]);
        }

        await Assert.That(await database.RowsAsync(made)).HasSingleItem();
        await Assert.That((await database.RowsAsync(Kind)).Count).IsEqualTo(isDropped ? 0 : 1);
    }

    // It may turn it on where the view is gone when the file ends, or is no longer one that keeps its rows.
    [Test]
    [Arguments("drop view Daily")]
    [Arguments($"alter view Daily {{ {Query} }}")]
    public async Task Row_security_is_taken_where_no_view_keeps_the_rows(string change)
    {
        await using var database = await GivenAsync(
            byScript: false,
            Sales,
            Rows,
            Daily,
            $"module sales\nsql {{ {RowSecurity} }}\n{change}"
        );

        await Assert.That(await database.RowsAsync(Kind)).DoesNotContain("m");
    }

    // A statement about a table fills a column that the view reads, after SQL of another database had the view made.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task What_a_file_fills_after_it_is_in_its_rows(bool byScript)
    {
        const string noted =
            "module sales\ncreate @materialized view Daily { from s in Sale select { s.id; s.note } }";

        await using var database = await GivenAsync(
            byScript,
            Sales,
            Rows,
            $"{noted}\nsqlite::sql {{ SELECT 1; }}\nalter entity Sale {{ alter note: String? = \"none\" }}"
        );

        await Assert
            .That(await database.RowsAsync("SELECT id, note FROM sales.daily ORDER BY id"))
            .IsEquivalentTo(["1|none", "2|none", "3|none"]);
    }

    // The second view was made after the rows were written, over the first one, which had the former rows.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task One_made_over_another_that_is_behind_is_read_again_too(bool byScript)
    {
        await using var database = await GivenAsync(
            byScript,
            Sales,
            Rows,
            $"{Daily}\ninsert Sale s {{ s.id = 4; s.shop = 3; s.amount = 40 }}\n"
                + "create @materialized view Best { from d in Daily where d.total > 26 select { d.shop } }"
        );

        await Assert
            .That(await database.RowsAsync("SELECT shop FROM sales.best ORDER BY 1"))
            .IsEquivalentTo(["2", "3"]);
    }

    // What the same file writes after it made the view is in the view when it ends, and in one that reads that one.
    [Test]
    [Arguments("insert Sale s { s.id = 4; s.shop = 3; s.amount = 40 }", true)]
    [Arguments("insert Sale s { s.id = 4; s.shop = 3; s.amount = 40 }", false)]
    [Arguments("sql { INSERT INTO sales.sale (id, shop, amount) VALUES (4, 3, 40); }", true)]
    [Arguments("sql { INSERT INTO sales.sale (id, shop, amount) VALUES (4, 3, 40); }", false)]
    public async Task What_a_file_writes_after_it_is_in_its_rows(string written, bool byScript)
    {
        const string over =
            "create @materialized view Best { from d in Daily where d.total > 26 select { d.shop } }";

        await using var database = await GivenAsync(
            byScript,
            Sales,
            Rows,
            $"{Daily}\n{over}\n{written}"
        );

        await Assert.That(await database.RowsAsync(Total)).IsEquivalentTo(["1|25", "2|30", "3|40"]);

        await Assert
            .That(await database.RowsAsync("SELECT shop FROM sales.best ORDER BY 1"))
            .IsEquivalentTo(["2", "3"]);
    }

    // A mutation says when one that was there is read again, and so does a migration that makes it again.
    [Test]
    public async Task What_a_later_file_writes_waits_for_a_refresh()
    {
        await using var database = await GivenAsync(
            byScript: false,
            Sales,
            Rows,
            Daily,
            "module sales\ninsert Sale s { s.id = 4; s.shop = 3; s.amount = 40 }"
        );

        await Assert.That(await database.RowsAsync(Total)).IsEquivalentTo(["1|25", "2|30"]);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Its_rules_change_beside_a_view_that_is_adopted(bool byScript)
    {
        const string external = "external view sales.Seen { shop: Int }";
        var altered =
            $"module sales\nalter @materialized view Daily {{ {Query} rules {{ index(total) }} }}\nadopt view Seen {{ from s in Sale select {{ s.shop }} }}";

        await using var database = await GivenAsync(byScript, Sales, Rows, Daily);

        await database.ExecuteAsync(
            "CREATE VIEW sales.seen WITH (security_invoker = true) AS SELECT s.shop FROM sales.sale s"
        );

        await GiveAsync(database, byScript, from: 4, [Sales, Rows, Daily, external, altered]);

        await Assert.That(await database.RowsAsync(Indexes)).IsEquivalentTo(["daily_total_idx"]);

        await Assert
            .That((await StatusAsync(database, Sales, Rows, Daily, external, altered)).Divergences)
            .IsEmpty();
    }

    [Test]
    public async Task Status_says_that_a_table_under_it_has_row_security_since()
    {
        await using var database = await GivenAsync(byScript: false, Sales, Rows);

        await database.ExecuteAsync(
            "CREATE VIEW sales.seen AS SELECT shop, amount FROM sales.sale"
        );

        await GiveAsync(database, byScript: false, from: 3, [Sales, Rows, Another, OverAnother]);
        var before = await StatusAsync(database, Sales, Rows, Another, OverAnother);
        await database.ExecuteAsync(RowSecurity);

        var status = await StatusAsync(database, Sales, Rows, Another, OverAnother);

        await Assert.That(before.Divergences).IsEmpty();
        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM699"]);
        await Assert.That(status.Divergences[0].Message).IsEqualTo(Refused);
    }

    // It looks at what the view reads, whatever has the name now.
    [Test]
    public async Task Status_says_it_of_a_table_that_took_another_name()
    {
        await using var database = await GivenAsync(byScript: false, Sales, Direct);

        await database.ExecuteAsync(
            "ALTER TABLE sales.sale RENAME TO former; ALTER TABLE sales.former ENABLE ROW LEVEL SECURITY; "
                + "CREATE TABLE sales.sale (LIKE sales.former INCLUDING ALL)"
        );

        var status = await StatusAsync(database, Sales, Direct);

        await Assert
            .That(status.Divergences.Single(x => x.Code == "ORM699").Message)
            .Contains("reads \"sales\".\"former\"");
    }

    // It shows the rows that it keeps, whatever else of it is another.
    [Test]
    [Arguments(Daily, "lacks the columns \"total\"", "; remove '@materialized'")]
    [Arguments(
        $"module sales\ncreate view Daily {{ {Query} }}",
        "is a materialized view, and the migrations made a view",
        "is materialized in the database alone"
    )]
    public async Task Status_says_it_of_one_that_also_differs(
        string made,
        string difference,
        string refused
    )
    {
        await using var database = await GivenAsync(byScript: false, Sales, made);
        var kind = made == Daily ? "MATERIALIZED VIEW" : "VIEW";

        await database.ExecuteAsync(
            $"DROP {kind} sales.daily; CREATE MATERIALIZED VIEW sales.daily AS SELECT s.shop FROM sales.sale s; "
                + RowSecurity
        );

        var status = await StatusAsync(database, Sales, made);

        await Assert
            .That(status.Divergences.Single(x => x.Code == "ORM691").Message)
            .Contains(difference);

        await Assert
            .That(status.Divergences.Single(x => x.Code == "ORM699").Message)
            .Contains(refused);
    }

    [Test]
    [Arguments("SELECT 1", null)]
    [Arguments(
        "DROP INDEX sales.daily_total_idx",
        "\"sales\".\"daily\" does not have the index \"daily_total_idx\""
    )]
    [Arguments("DROP MATERIALIZED VIEW sales.daily", "made. Run its 'CREATE MATERIALIZED VIEW'")]
    [Arguments(
        "DROP MATERIALIZED VIEW sales.daily; CREATE VIEW sales.daily AS SELECT 1 AS shop, 2 AS total",
        "is a view, and the migrations made a materialized view"
    )]
    public async Task Status_compares_it_with_what_was_made(string sql, string? expected)
    {
        await using var database = await GivenAsync(byScript: false, Sales, Rows, Daily);
        await database.ExecuteAsync(sql);

        var status = await StatusAsync(database, Sales, Rows, Daily);

        await Assert.That(status.Warnings).IsEmpty();
        await Assert.That(status.Divergences.Count).IsEqualTo(expected is null ? 0 : 1);

        if (expected is not null)
        {
            await Assert.That(status.Divergences[0].Message).Contains(expected);
        }
    }

    [Test]
    [Arguments("CREATE UNIQUE INDEX daily_pkey ON sales.daily (shop)", null)]
    [Arguments("SELECT 1", "of its index \"daily_pkey\", there is no such index")]
    [Arguments(
        "CREATE UNIQUE INDEX daily_pkey ON sales.daily (shop); " + RowSecurity,
        "has row level security"
    )]
    public async Task One_that_another_made_is_adopted_as_it_is(string sql, string? refused)
    {
        const string external = "external view sales.Daily { shop: Int; total: Int }";
        const string adopt =
            "module sales\nadopt @materialized view Daily { from s in Sale select { s.shop; total = s.amount } rules { primary(shop) } }";

        await using var database = await GivenAsync(byScript: false, Sales);

        await database.ExecuteAsync(
            "CREATE MATERIALIZED VIEW sales.daily AS SELECT s.shop, s.amount AS total FROM sales.sale s; "
                + sql
        );

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(Sales, external, adopt)
        );

        if (refused is null)
        {
            await Assert.That(report.Refusal?.Message).IsNull();
        }
        else
        {
            await Assert.That(report.Refusal?.Message).Contains(refused);
        }
    }

    // SQLite keeps no rows of a view, so nothing is made but a view, and its rules change nothing.
    [Test]
    public async Task SQLite_makes_a_view_whose_rows_are_the_present_ones()
    {
        await using var database = SqliteAppliedDatabase.Create();

        string[] files =
        [
            Sales,
            Daily,
            $"module sales\nalter @materialized view Daily {{ {Query} rules {{ index(total) }} }}",
            $"module sales\nalter view Daily {{ {Query} }}",
            "module sales\nalter entity Sale { alter amount: Long }",
        ];

        await database.AppliesAsync(files);

        await database.ExecuteAsync(
            "INSERT INTO \"sales.sale\" (id, shop, amount) VALUES (1, 1, 5), (2, 1, 20)"
        );

        var status = await new MigrationStatusReader(
            SqliteDirectory(files).Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert
            .That(await database.RowsAsync("SELECT shop, total FROM \"sales.daily\""))
            .IsEquivalentTo(["1|25"]);

        await Assert
            .That(
                await database.RowsAsync("SELECT type FROM sqlite_schema WHERE name LIKE '%daily%'")
            )
            .IsEquivalentTo(["view"]);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
    }

    [Test]
    public async Task SQLite_is_told_to_make_a_view_as_its_script_does()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Sales, Daily);
        await database.ExecuteAsync("DROP VIEW \"sales.daily\"");

        var status = await new MigrationStatusReader(
            SqliteDirectory(Sales, Daily).Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(status.Divergences[0].Message).Contains("Run its 'CREATE VIEW'");
    }

    private static async Task<MigrationStatus> StatusAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationStatusReader(
            Directory(texts).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, null);

    // Runs the steps, those with a '!' as somebody else does, and gives the files among them.
    private static async Task<IReadOnlyList<string>> TakeAsync(
        AppliedDatabase database,
        bool byScript,
        string[] steps
    )
    {
        var files = new List<string>();

        foreach (var step in steps)
        {
            if (step.StartsWith('!'))
            {
                await database.ExecuteAsync(step[1..]);

                continue;
            }

            files.Add(step);
            await GiveAsync(database, byScript, from: files.Count, [.. files]);
        }

        return files;
    }

    // What is said of the last file, which 'apply' runs alone after the others and the script holds from there on.
    private static async Task<string> RefusedAsync(
        AppliedDatabase database,
        bool byScript,
        int from,
        string[] texts
    )
    {
        if (byScript)
        {
            return await database.RunWithPsqlAsync(ScriptOf(texts, from));
        }

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(texts)
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM699");

        return report.Refusal!.Message;
    }

    private static string ScriptOf(string[] texts, int from) =>
        MigrationScript
            .Write(Directory(texts).Sequence, "1", from, allowDestructive: false)
            .Script!;

    // The record of a migration holds its statements too, in a literal, where each quote is two.
    private static int QuestionsOf(string script) =>
        script.Split("MESSAGE = 'ORM699: '").Length - 1;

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
        var directory = Directory(texts);

        if (byScript)
        {
            var script = MigrationScript
                .Write(directory.Sequence, "1", from, allowDestructive: false)
                .Script!;

            await Assert.That(await database.RunWithPsqlAsync(script)).IsEqualTo(string.Empty);

            return;
        }

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);

        await Assert.That(report.Refusal?.Message).IsNull();
    }
}
