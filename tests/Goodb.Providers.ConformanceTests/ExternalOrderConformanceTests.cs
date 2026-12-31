using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 099 and 049: what is external is asked of the database when what the files before its declaration make is there (#331).
/// </summary>
public sealed class ExternalOrderConformanceTests
{
    private const string Tables = """
        create module app
        create entity Booking { id: Int @primary; shop: Int }
        """;

    // A view over a function of the project, which only SQL can write.
    private const string MadeBySql = """
        postgres::sql {
          CREATE FUNCTION app.pending_all_fn() RETURNS TABLE (id int, shop int) LANGUAGE sql
            AS $$ SELECT id, shop FROM app.booking $$;
          CREATE VIEW app.pending_all AS SELECT * FROM app.pending_all_fn();
        }
        sqlite::sql { CREATE VIEW "pending_all" AS SELECT id, shop FROM "app.booking"; }
        """;

    private const string TableBySql = """
        postgres::sql { CREATE TABLE app.pending_all (id int PRIMARY KEY, shop int); }
        sqlite::sql { CREATE TABLE "pending_all" (id INTEGER PRIMARY KEY, shop INTEGER); }
        """;

    private const string Unrelated = "sql { SELECT 1; }";

    private const string View =
        "external @table(\"pending_all\") view app.Pending { id: Int; shop: Int }";

    private const string Entity =
        "external @table(\"pending_all\") entity app.Pending { id: Int @primary; shop: Int }";

    private const string Late = "create entity app.Late { id: Int @primary }";

    private const string Modules = """
        create module platform
        create module app
        create entity app.Note { id: Int @primary }
        """;

    private const string Ticket =
        "create entity app.Ticket { id: Int @primary; operator: platform.Operator }";

    [Test]
    [MatrixDataSource]
    public async Task What_the_files_before_make_is_there_when_it_is_asked_for(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix(MadeBySql, TableBySql)] string made,
        [Matrix] bool hasTheFirst,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);
        string[] files = [Tables, made, made == MadeBySql ? View : Entity, Late];

        if (hasTheFirst)
        {
            await target.GiveAsync(byScript: false, from: 1, Tables);
        }

        var said = await target.GiveAsync(byScript, from: hasTheFirst ? 2 : 1, files);

        await Assert.That(said).IsEqualTo(string.Empty);
        await Assert.That(await target.RecordedAsync()).IsEqualTo(4);
        await Assert.That((await target.StatusAsync(files)).Standing).IsEqualTo(Standing.UpToDate);
    }

    [Test]
    [MatrixDataSource]
    public async Task What_is_otherwise_then_stops_the_run_at_the_file_that_declares_it(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix(Unrelated, MadeBySql, TableBySql)] string made
    )
    {
        await using var target = await Target.CreateAsync(provider);

        // Of what each makes: nothing, a view without a declared column, and a table.
        const string Wider =
            "external @table(\"pending_all\") view app.Pending { id: Int; guest: Int }";

        string[] files = [Tables, made, Wider + "\n" + Late];

        var report = await target.ApplyAsync(files);

        var expected = made switch
        {
            Unrelated => "is not there",
            MadeBySql => "column \"guest\" of ",
            _ => "is a table; write 'external entity Pending'",
        };

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM436");
        await Assert.That(report.Refusal!.Message).StartsWith("0003_m3 was not applied: ");
        await Assert.That(report.Refusal.Message).Contains(expected);

        await Assert
            .That(report.Refusal.Message)
            .EndsWith("Nothing of it ran. Applied before it: 0001_m1, 0002_m2.");

        await Assert.That(report.Applied).IsEquivalentTo(["0001_m1", "0002_m2"]);
        await Assert.That(await target.RecordedAsync()).IsEqualTo(2);
        await Assert.That(await target.HasAsync("late")).IsFalse();
    }

    [Test]
    [MatrixDataSource]
    public async Task What_is_otherwise_then_stops_a_script_there_too(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix(Unrelated, MadeBySql, TableBySql)] string made
    )
    {
        await using var target = await Target.CreateAsync(provider);

        const string Wider =
            "external @table(\"pending_all\") view app.Pending { id: Int; guest: Int }";

        var said = await target.GiveAsync(
            byScript: true,
            from: 1,
            Tables,
            made,
            Wider + "\n" + Late
        );

        await Assert.That(said).Contains("ORM436: 0003_m3 was not applied: ");
        await Assert.That(await target.RecordedAsync()).IsEqualTo(2);
        await Assert.That(await target.HasAsync("late")).IsFalse();
    }

    // No file before it could make it: none has SQL for this database, or that SQL comes after.
    [Test]
    [MatrixDataSource]
    public async Task What_no_file_before_could_make_is_asked_for_before_anything_runs(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix(0, 1, 2)] int order,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);
        var other = provider == "postgres" ? "sqlite" : "postgres";

        string[] files = order switch
        {
            0 => [Tables, Late, View],
            1 => [Tables, $"{other}::sql {{ SELECT 1; }}", View],
            _ => [Tables, View, MadeBySql],
        };

        var said = await target.GiveAsync(byScript, from: 1, files);

        await Assert.That(said).Contains("ORM436: ");

        if (!byScript)
        {
            await Assert.That(said).EndsWith("Nothing was applied.");
        }

        await Assert.That(await target.HasAsync("booking")).IsFalse();
    }

    // That SQL of a file that ran already makes nothing any more.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Sql_that_ran_before_the_run_does_not_put_the_question_off(string provider)
    {
        await using var target = await Target.CreateAsync(provider);
        await target.GiveAsync(byScript: false, from: 1, Tables, Unrelated);

        var report = await target.ApplyAsync(Tables, Unrelated, Late, View);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM436");
        await Assert.That(report.Applied).IsEmpty();
        await Assert.That(await target.HasAsync("late")).IsFalse();
    }

    // What the files declared earlier may be what the database no longer has: the last declaration is asked for.
    [Test]
    [MatrixDataSource]
    public async Task One_that_is_declared_twice_is_asked_for_at_the_last(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);

        const string Again = """
            postgres::sql {
              DROP VIEW app.pending_all;
              CREATE VIEW app.pending_all AS SELECT id, 'x'::text AS guest FROM app.booking;
            }
            sqlite::sql {
              DROP VIEW "pending_all";
              CREATE VIEW "pending_all" AS SELECT id, 'x' AS guest FROM "app.booking";
            }
            """;

        const string Other =
            "external @table(\"pending_all\") view app.Pending { id: Int; guest: String }";

        var said = await target.GiveAsync(byScript, from: 1, Tables, MadeBySql, View, Again, Other);

        await Assert.That(said).IsEqualTo(string.Empty);
        await Assert.That(await target.RecordedAsync()).IsEqualTo(5);
    }

    // What the files between two declarations make refers to the table of the first, so that one is looked at too.
    [Test]
    [MatrixDataSource]
    public async Task One_that_is_declared_twice_is_asked_for_at_the_first_too(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix("0001", "0003")] string sqlIn,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);
        await target.GiveOperatorsAsync(idType: "bigint", sqliteIdType: "text", "name");

        string[] files =
        [
            Modules + (sqlIn == "0001" ? "\n" + Unrelated : string.Empty),
            Operator("id: Int @primary"),
            (sqlIn == "0003" ? Unrelated + "\n" : string.Empty) + Ticket,
            Operator("id: Int @primary; name: String"),
        ];

        var said = await target.GiveAsync(byScript, from: 1, files);

        await Assert.That(said).Contains("ORM436: ");
        await Assert.That(await target.HasAsync("ticket")).IsFalse();
        await Assert.That(await target.HasAsync("note")).IsEqualTo(sqlIn == "0001");

        if (!byScript)
        {
            await Assert.That(said).Contains("column \"id\" of ");
        }
    }

    // The database is past the first declaration, or not there yet: what either one says of a column is held.
    [Test]
    [MatrixDataSource]
    public async Task What_a_database_past_the_first_declaration_has_is_held(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix("name", "id")] string changed,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);
        var isRenamed = changed == "name";

        await target.GiveOperatorsAsync(
            idType: isRenamed ? "integer" : "text",
            sqliteIdType: isRenamed ? "integer" : "text",
            "full_name"
        );

        var said = await target.GiveAsync(
            byScript,
            from: 1,
            Modules + "\n" + Unrelated,
            Operator("id: Int @primary; name: String"),
            Unrelated,
            Operator($"id: {(isRenamed ? "Int" : "String")} @primary; full_name: String")
        );

        await Assert.That(said).DoesNotContain("ORM436");
        await Assert.That(await target.RecordedAsync()).IsEqualTo(4);
    }

    [Test]
    [MatrixDataSource]
    public async Task A_column_that_is_as_no_declaration_says_is_refused_at_the_first(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);
        await target.GiveOperatorsAsync(idType: "text", sqliteIdType: "text", "name");

        var said = await target.GiveAsync(
            byScript,
            from: 1,
            Modules,
            Operator("id: Int @primary"),
            Ticket,
            Unrelated,
            Operator("id: Long @primary")
        );

        await Assert.That(said).Contains("ORM436: ");
        await Assert.That(await target.HasAsync("note")).IsFalse();
    }

    // The table got another name before the last declaration says so, and the first is applied and cannot be edited.
    [Test]
    [Arguments("postgres", true)]
    [Arguments("sqlite", true)]
    [Arguments("postgres", false)]
    [Arguments("sqlite", false)]
    public async Task One_that_the_last_declaration_names_otherwise_may_have_either_name(
        string provider,
        bool isThere
    )
    {
        await using var target = await Target.CreateAsync(provider);
        await target.GiveOperatorsAsync("integer", "integer", "name");
        string[] first = [Modules, Operator("id: Int @primary")];
        await target.GiveAsync(byScript: false, from: 1, first);

        await target.ExecuteAsync(
            (provider, isThere) switch
            {
                ("postgres", true) => "ALTER TABLE platform.operator RENAME TO staff",
                ("postgres", false) => "DROP TABLE platform.operator",
                (_, true) => "ALTER TABLE \"platform.operator\" RENAME TO \"staff\"",
                _ => "DROP TABLE \"platform.operator\"",
            }
        );

        var report = await target.ApplyAsync([
            .. first,
            Unrelated,
            "external @table(\"staff\") entity platform.Operator { id: Int @primary }",
        ]);

        await Assert.That(report.Refusal?.Code).IsEqualTo(isThere ? null : "ORM436");
        await Assert.That(await target.RecordedAsync()).IsEqualTo(isThere ? 4 : 2);
    }

    // The declaration of a view in place of that of an entity: a database may have either.
    [Test]
    [MatrixDataSource]
    public async Task One_that_the_last_declaration_says_is_a_view_may_be_one_already(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);

        var said = await target.GiveAsync(
            byScript,
            from: 1,
            Tables,
            MadeBySql,
            Entity,
            Unrelated,
            View
        );

        await Assert.That(said).IsEqualTo(string.Empty);
        await Assert.That(await target.RecordedAsync()).IsEqualTo(5);
    }

    // One that the database has already, or that is older, makes no room for what a newer one does not say.
    [Test]
    [MatrixDataSource]
    public async Task One_that_two_others_stand_around_is_asked_for_as_it_says(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix] bool hasTheFirst,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);
        await target.GiveOperatorsAsync(idType: "integer", sqliteIdType: "integer", "name");

        string[] files =
        [
            Modules,
            Operator("id: Int @primary"),
            Operator("id: String @primary"),
            Ticket,
            Unrelated,
            Operator("id: String @primary; name: String"),
        ];

        if (hasTheFirst)
        {
            await target.GiveAsync(byScript: false, from: 1, files[..2]);
        }

        var said = await target.GiveAsync(byScript, from: hasTheFirst ? 3 : 1, files);

        await Assert.That(said).Contains("ORM436: ");
        await Assert.That(await target.HasAsync("ticket")).IsFalse();
        await Assert.That(await target.HasAsync("note")).IsEqualTo(hasTheFirst);
    }

    // Its owner left a view under the name of before. It matters only while the later name does not have what both say.
    [Test]
    [MatrixDataSource]
    public async Task What_is_left_under_a_former_name_matters_while_the_later_one_does_not_fit(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix("integer", "text")] string idType,
        [Matrix] bool hasTheFirst,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);
        await target.GiveOperatorsAsync(idType: "integer", sqliteIdType: "integer", "name");
        string[] first = [Modules, Operator("id: Int @primary")];

        if (hasTheFirst)
        {
            await target.GiveAsync(byScript: false, from: 1, first);
        }

        await target.ExecuteAsync(
            provider == "postgres"
                ? $"""
                DROP TABLE platform.operator;
                CREATE TABLE platform.staff (id {idType} PRIMARY KEY);
                CREATE VIEW platform.operator AS SELECT id FROM platform.staff;
                """
                : $"""
                DROP TABLE "platform.operator";
                CREATE TABLE "staff" (id {idType} PRIMARY KEY);
                CREATE VIEW "platform.operator" AS SELECT id FROM "staff";
                """
        );

        string[] files =
        [
            .. first,
            Late,
            Unrelated,
            "external @table(\"staff\") entity platform.Operator { id: Int @primary }",
        ];

        var said = await target.GiveAsync(byScript, from: hasTheFirst ? 3 : 1, files);

        var fits = idType == "integer";
        await Assert.That(said.Contains("ORM436", StringComparison.Ordinal)).IsEqualTo(!fits);
        await Assert.That(await target.HasAsync("late")).IsEqualTo(fits);
    }

    // It has the later name alone, and what a file between the two makes refers to the first.
    [Test]
    [MatrixDataSource]
    public async Task What_refers_to_a_name_that_is_gone_is_not_recorded(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);

        await target.ExecuteAsync(
            provider == "postgres"
                ? "CREATE SCHEMA platform; CREATE TABLE platform.staff (id integer PRIMARY KEY)"
                : "CREATE TABLE \"staff\" (id integer PRIMARY KEY)"
        );

        await target.GiveAsync(
            byScript,
            from: 1,
            Modules,
            Operator("id: Int @primary"),
            Ticket,
            Unrelated,
            "external @table(\"staff\") entity platform.Operator { id: Int @primary }"
        );

        await Assert.That(await target.HasAsync("ticket")).IsFalse();
        await Assert.That(await target.RecordedAsync()).IsEqualTo(2);
    }

    // Only a view has a column that SQLite knows no type of; one of a table without it holds anything.
    [Test]
    [MatrixDataSource]
    public async Task A_column_without_a_type_is_held_of_a_view_alone(
        [Matrix(
            "TABLE \"pending_all\" (id INTEGER PRIMARY KEY, shop)",
            "VIEW \"pending_all\" AS SELECT 1 AS id, 2 AS shop"
        )]
            string made,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync("sqlite");

        var said = await target.GiveAsync(
            byScript,
            from: 1,
            Tables,
            $"sqlite::sql {{ CREATE {made}; }}",
            Entity,
            Late,
            Unrelated,
            View
        );

        var isView = made.StartsWith("VIEW", StringComparison.Ordinal);
        await Assert.That(said.Contains("ORM436", StringComparison.Ordinal)).IsEqualTo(!isView);
        await Assert.That(await target.RecordedAsync()).IsEqualTo(isView ? 6 : 2);
    }

    // The files make the view and declare it external, and a file after those of the script renames its module.
    [Test]
    [MatrixDataSource]
    public async Task A_script_makes_what_it_declares_though_a_later_file_renames_the_module(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix(3, 4)] int to
    )
    {
        await using var target = await Target.CreateAsync(provider);

        string[] files =
        [
            Tables,
            "create view app.Daily { from b in Booking select { b.id; b.shop } }",
            "external view app.Daily { id: Int; shop: Int }",
            "rename module app to shop",
        ];

        var said = await target.RunAsync(target.ScriptOf(files, from: 1, to));

        await Assert.That(said).DoesNotContain("ORM436");
        await Assert.That(await target.RecordedAsync()).IsEqualTo(to);
    }

    // No later file declares it: it is adopted or forgotten there, and the script leaves it declared.
    [Test]
    [MatrixDataSource]
    public async Task A_script_asks_for_what_a_later_file_adopts_or_forgets(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix(
            "adopt entity platform.Operator { id: Int @primary }",
            "drop entity platform.Operator"
        )]
            string after
    )
    {
        await using var target = await Target.CreateAsync(provider);
        string[] files = [Modules, Operator("id: Int @primary"), after];

        var said = await target.RunAsync(target.ScriptOf(files, from: 1, to: 2));

        await Assert.That(said).Contains("ORM436: ");
        await Assert.That(await target.HasAsync("note")).IsFalse();
    }

    // Then the first is asked for by its name and its kind alone.
    [Test]
    [MatrixDataSource]
    public async Task Two_declarations_may_have_no_column_in_common(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix] bool isMade,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);

        var said = await target.GiveAsync(
            byScript,
            from: 1,
            Tables,
            isMade ? MadeBySql : Unrelated,
            "external @table(\"pending_all\") view app.Pending { former: Int }",
            Unrelated,
            "external @table(\"pending_all\") view app.Pending { shop: Int }"
        );

        await Assert.That(said.Contains("ORM436", StringComparison.Ordinal)).IsEqualTo(!isMade);
        await Assert.That(await target.RecordedAsync()).IsEqualTo(isMade ? 5 : 2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_baseline_asks_for_what_its_files_declare_though_a_later_one_does_again(
        string provider
    )
    {
        await using var target = await Target.CreateAsync(provider);
        await target.GiveAsync(byScript: false, from: 1, Modules);
        await target.ForgetEverythingAsync();

        var baseline = await target.BaselineAsync(
            through: 1,
            Modules + "\n" + Operator("id: Int @primary"),
            Unrelated,
            Operator("id: Int @primary; name: String")
        );

        await Assert.That(baseline.Refusal?.Code).IsEqualTo("ORM436");
        await Assert.That(baseline.Refusal!.Message).EndsWith("Nothing was recorded.");
    }

    // Only PostgreSQL has the schema of a module, which goes with it: on SQLite the name of the view stays.
    [Test]
    [MatrixDataSource]
    public async Task A_rename_of_the_module_does_not_declare_it_again(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);

        var said = await target.GiveAsync(
            byScript,
            from: 1,
            Tables,
            View,
            Unrelated,
            "rename module app to shop"
        );

        await Assert.That(said).Contains("ORM436: ");
        await Assert.That(await target.HasAsync("booking")).IsFalse();
    }

    // The script knows what the files after it say of the same table, as 'apply' does.
    [Test]
    [MatrixDataSource]
    public async Task A_script_of_some_files_takes_a_database_that_is_past_them(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix("integer", "text")] string idType
    )
    {
        await using var target = await Target.CreateAsync(provider);
        await target.GiveOperatorsAsync(idType, idType, "full_name");

        string[] files =
        [
            Modules,
            Operator("id: Int @primary; name: String"),
            Operator("id: Int @primary; full_name: String"),
        ];

        var said = await target.RunAsync(target.ScriptOf(files, from: 1, to: 2));

        if (idType == "integer")
        {
            await Assert.That(said).DoesNotContain("ORM436");
            await Assert.That(await target.RecordedAsync()).IsEqualTo(2);
        }
        else
        {
            await Assert.That(said).Contains("ORM436: ");
            await Assert.That(await target.HasAsync("note")).IsFalse();
        }
    }

    // A script holds what its own files declare, and what those before them did.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_script_does_not_ask_for_what_a_later_file_declares(string provider)
    {
        await using var target = await Target.CreateAsync(provider);
        string[] files = [Tables, Late, View];

        var first = await target.RunAsync(target.ScriptOf(files, from: 1, to: 2));
        var rest = await target.RunAsync(target.ScriptOf(files, from: 3));

        await Assert.That(first).IsEqualTo(string.Empty);
        await Assert.That(rest).Contains("ORM436: ");
        await Assert.That(await target.RecordedAsync()).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_baseline_does_not_ask_for_what_a_pending_file_may_make(string provider)
    {
        await using var target = await Target.CreateAsync(provider);
        await target.GiveAsync(byScript: false, from: 1, Tables);
        await target.ForgetEverythingAsync();
        string[] files = [Tables, MadeBySql, View];

        var baseline = await target.BaselineAsync(files);
        var report = await target.ApplyAsync(files);

        await Assert.That(baseline.Refusal?.Message).IsNull();
        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(await target.RecordedAsync()).IsEqualTo(3);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Status_says_what_the_database_does_not_have_yet(string provider)
    {
        await using var target = await Target.CreateAsync(provider);

        var status = await target.StatusAsync(Tables, MadeBySql, View);

        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM436"]);
    }

    // The view goes with the schema of its module, so it has the name that the module had before.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task One_of_a_module_that_a_pending_file_renames_is_asked_for_where_it_is(
        bool byScript
    )
    {
        await using var target = await Target.CreateAsync("postgres");
        string[] files = [Tables, MadeBySql, View, "rename module app to shop"];

        var said = await target.GiveAsync(byScript, from: 1, files);

        await Assert.That(said).IsEqualTo(string.Empty);
        await Assert.That((await target.StatusAsync(files)).Standing).IsEqualTo(Standing.UpToDate);
    }

    // What isolates the rows is asked about once the view is there, and takes back all that its file did.
    [Test]
    [MatrixDataSource]
    public async Task Row_security_under_it_is_asked_about_before_a_view_keeps_its_rows(
        [Matrix] bool byScript,
        [Matrix] bool inOneFile
    )
    {
        await using var target = await Target.CreateAsync("postgres");

        const string Secured = """
            postgres::sql {
              ALTER TABLE app.booking ENABLE ROW LEVEL SECURITY;
              CREATE VIEW app.pending_all AS SELECT id, shop FROM app.booking;
            }
            """;

        const string Kept =
            Late
            + "\ncreate @materialized view app.Daily { from p in Pending select { p.id; p.shop } }";

        string[] files = inOneFile
            ? [Tables, Secured, View + "\n" + Kept]
            : [Tables, Secured, View, Kept];

        var said = await target.GiveAsync(byScript, from: 1, files);

        await Assert
            .That(said)
            .Contains("ORM699: ")
            .And.Contains("'Daily' is materialized and reads");

        await Assert.That(await target.RecordedAsync()).IsEqualTo(files.Length - 1);
        await Assert.That(await target.HasAsync("late")).IsFalse();
        await Assert.That(await target.HasAsync("daily")).IsFalse();
    }

    // The block of the first file is aborted by its record, and what it asked with it; a tool goes on to the next.
    [Test]
    public async Task A_script_that_runs_again_over_its_first_file_asks_at_the_others()
    {
        await using var target = await Target.CreateAsync("postgres");
        await target.GiveAsync(byScript: false, from: 1, Tables);

        var said = await target.GiveAsync(byScript: true, from: 1, Tables, Late, View);

        await Assert.That(said).Contains("ORM436: 0003_m3 was not applied: ");
        await Assert.That(await target.RecordedAsync()).IsEqualTo(2);
    }

    // Whether a member may be missing, and its name, are nothing that the database is asked.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_declaration_that_asks_the_same_again_does_not_put_the_question_off(
        string provider
    )
    {
        await using var target = await Target.CreateAsync(provider);

        const string Again =
            "external @table(\"pending_all\") view app.Pending { id: Int; place: Int? @column(\"shop\") }";

        var report = await target.ApplyAsync(Tables, View, Unrelated, Again);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM436");
        await Assert.That(report.Applied).IsEmpty();
    }

    // SQLite joins 500 queries at most.
    [Test]
    [MatrixDataSource]
    public async Task One_of_many_columns_is_compared_whole(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix] bool byScript
    )
    {
        await using var target = await Target.CreateAsync(provider);
        var numbers = Enumerable.Range(0, 1200).ToList();
        var columns = string.Join(", ", numbers.Select(x => $"id AS c{x}"));
        var members = string.Join("; ", numbers.Select(x => $"c{x}: Int"));

        var made =
            $"postgres::sql {{ CREATE VIEW app.wide AS SELECT {columns} FROM app.booking; }}\n"
            + $"sqlite::sql {{ CREATE VIEW \"wide\" AS SELECT {columns} FROM \"app.booking\"; }}";

        var held = $"external @table(\"wide\") view app.Wide {{ {members} }}";
        var other = $"external @table(\"wide\") view app.Wide {{ {members}; y: Int; x: Int }}";

        var refused = await target.GiveAsync(byScript, from: 1, Tables, made, other);
        var taken = await target.GiveAsync(byScript, from: 3, Tables, made, held);

        await Assert.That(refused).Contains("ORM436: ");
        await Assert.That(taken).IsEqualTo(string.Empty);
        await Assert.That(await target.RecordedAsync()).IsEqualTo(3);

        if (provider == "postgres")
        {
            var isInOrder =
                refused.IndexOf("column \"y\"", StringComparison.Ordinal)
                < refused.IndexOf("column \"x\"", StringComparison.Ordinal);

            await Assert.That(isInOrder).IsTrue();
        }
    }

    // The question reads the types too, in a script as in 'apply'.
    [Test]
    [Arguments("String", "text", true)]
    [Arguments("String", "varchar(5)", true)]
    [Arguments("String(10)", "varchar(5)", false)]
    [Arguments("String(10)", "varchar(10)", true)]
    [Arguments("String(10)", "text", true)]
    [Arguments("Decimal(10, 2)", "numeric(10, 1)", false)]
    [Arguments("Decimal(10, 2)", "numeric(9, 2)", false)]
    [Arguments("Decimal(10, 2)", "numeric(12, 3)", true)]
    [Arguments("Decimal(10, 2)", "numeric", true)]
    [Arguments("Int", "bigint", false)]
    [Arguments("Int", "pg_catalog.int4", true)]
    public async Task A_script_compares_the_types_as_apply_does(
        string declared,
        string actual,
        bool isHeld
    )
    {
        await using var target = await Target.CreateAsync("postgres");

        string[] files =
        [
            Tables,
            $"sql {{ CREATE VIEW app.typed AS SELECT NULL::{actual} AS code; }}",
            $"external @table(\"typed\") view app.Typed {{ code: {declared} }}",
        ];

        var byScript = await target.RunAsync(target.ScriptOf(files, from: 1));
        var recorded = await target.RecordedAsync();
        await target.ExecuteAsync("DROP SCHEMA app CASCADE; DROP SCHEMA goodb CASCADE");
        var byApply = await target.ApplyAsync(files);

        await Assert.That(recorded).IsEqualTo(isHeld ? 3 : 2);
        await Assert.That(byApply.Refusal?.Code).IsEqualTo(isHeld ? null : "ORM436");

        if (!isHeld)
        {
            await Assert.That(byScript).Contains(byApply.Refusal!.Message.Split('\n')[1].Trim());
        }
    }

    [Test]
    [MatrixDataSource]
    public async Task A_script_asks_for_the_default_that_an_external_entity_declares(
        [Matrix("postgres", "sqlite")] string provider,
        [Matrix] bool isFilled
    )
    {
        await using var target = await Target.CreateAsync(provider);
        var filled = isFilled ? " DEFAULT 3" : string.Empty;
        var name = provider == "postgres" ? "app.pending_all" : "\"pending_all\"";

        var said = await target.GiveAsync(
            byScript: true,
            from: 1,
            Tables,
            $"{provider}::sql {{ CREATE TABLE {name} (id integer PRIMARY KEY, shop integer{filled}); }}",
            "external @table(\"pending_all\") entity app.Pending { id: Int @primary; shop: Int @default(3) }"
        );

        await Assert.That(await target.RecordedAsync()).IsEqualTo(isFilled ? 3 : 2);
        await Assert.That(said.Contains("ORM436", StringComparison.Ordinal)).IsEqualTo(!isFilled);
    }

    private static string Operator(string members) =>
        $"external entity platform.Operator {{ {members} }}";

    /// <summary>An empty database of one of the two kinds.</summary>
    private sealed class Target(AppliedDatabase? postgres, SqliteAppliedDatabase? sqlite)
        : IAsyncDisposable
    {
        public static async Task<Target> CreateAsync(string provider) =>
            provider == "postgres"
                ? new Target(await AppliedDatabase.CreateAsync(), sqlite: null)
                : new Target(postgres: null, SqliteAppliedDatabase.Create());

        public async Task<ApplyReport> ApplyAsync(params string[] files) =>
            postgres is null
                ? await sqlite!.ApplyAsync(files)
                : await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(Prepared(files));

        /// <summary>Applies the files, or runs the script of those from a number on, and gives what was refused.</summary>
        public async Task<string> GiveAsync(bool byScript, int from, params string[] files)
        {
            if (byScript)
            {
                return await RunAsync(ScriptOf(files, from));
            }

            var refusal = (await ApplyAsync(files)).Refusal;

            return refusal is null ? string.Empty : $"{refusal.Code}: {refusal.Message}";
        }

        public string ScriptOf(string[] files, int from, int to = int.MaxValue) =>
            MigrationScript.Write(Prepared(files).Sequence, "1", from, to).Script!;

        // Without a stop at an error, so that what a script leaves is what a tool that goes on leaves.
        public Task<string> RunAsync(string script) =>
            postgres is null ? sqlite!.RunScriptAsync(script) : postgres.RunWithPsqlAsync(script);

        public Task ExecuteAsync(string sql) =>
            postgres is null ? sqlite!.ExecuteAsync(sql) : postgres.ExecuteAsync(sql);

        public Task<MigrationStatus> StatusAsync(params string[] files) =>
            new MigrationStatusReader(
                Prepared(files).Directory,
                postgres is null
                    ? SqliteMigrationDatabase.Instance
                    : PostgreSqlMigrationDatabase.Instance
            )
                .ReadAsync(postgres?.DataSource ?? sqlite!.DataSource, project: null)
                .AsTask();

        /// <summary>Gives it the table that the project declares external, as another project left it.</summary>
        public Task GiveOperatorsAsync(string idType, string sqliteIdType, string named) =>
            ExecuteAsync(
                postgres is null
                    ? $"CREATE TABLE \"platform.operator\" (id {sqliteIdType} PRIMARY KEY, {named} text)"
                    : $"CREATE SCHEMA platform; CREATE TABLE platform.operator (id {idType} PRIMARY KEY, {named} text)"
            );

        public Task<RecordingReport> BaselineAsync(params string[] files) =>
            BaselineAsync(through: null, files);

        public Task<RecordingReport> BaselineAsync(int? through, params string[] files) =>
            new MigrationRecorder(Prepared(files), postgres?.DataSource ?? sqlite!.DataSource, "1")
                .BaselineAsync(through)
                .AsTask();

        public Task ForgetEverythingAsync() =>
            ExecuteAsync(
                postgres is null
                    ? "DROP TABLE goodb_migration_history"
                    : "DROP TABLE goodb.migration_history"
            );

        public async Task<int> RecordedAsync() =>
            (
                await RowsAsync(
                    postgres is null
                        ? "SELECT name FROM goodb_migration_history"
                        : "SELECT name FROM goodb.migration_history"
                )
            ).Count;

        /// <summary>Whether a table or a view of the module has the name.</summary>
        public async Task<bool> HasAsync(string name) =>
            (
                await RowsAsync(
                    postgres is null
                        ? $"SELECT 1 FROM sqlite_schema WHERE name = 'app.{name}'"
                        : $"SELECT 1 FROM pg_class WHERE relname = '{name}'"
                )
            ).Count > 0;

        public async ValueTask DisposeAsync()
        {
            if (postgres is not null)
            {
                await postgres.DisposeAsync();
            }

            if (sqlite is not null)
            {
                await sqlite.DisposeAsync();
            }
        }

        private Task<List<string>> RowsAsync(string sql) =>
            postgres is null ? sqlite!.RowsAsync(sql) : postgres.RowsAsync(sql);

        private PreparedDirectory Prepared(string[] files) =>
            postgres is null ? SqliteDirectory(files) : Directory(files);
    }
}
