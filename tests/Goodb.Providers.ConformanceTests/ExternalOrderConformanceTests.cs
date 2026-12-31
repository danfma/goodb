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

        public Task<RecordingReport> BaselineAsync(params string[] files) =>
            new MigrationRecorder(Prepared(files), postgres?.DataSource ?? sqlite!.DataSource, "1")
                .BaselineAsync()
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
