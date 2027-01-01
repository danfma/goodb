using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.Migrations.Status;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>043: the extensions of PostgreSQL that migrations activate.</summary>
public sealed class ExtensionConformanceTests
{
    private const string Table = "create module app; create entity Item { id: Int @primary }";
    private const string Unaccent = "create postgres::extension unaccent @schema(\"public\")";

    private const string ItemTable = "SELECT coalesce(to_regclass('app.item')::text, '')";

    [Test]
    public async Task A_superuser_creates_the_extension_and_its_schema_once()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        string[] migrations =
        [
            "create postgres::extension unaccent @schema(\"Ext\")\n"
                + "create postgres::extension \"uuid-ossp\"\n"
                + Table,
        ];

        var report = await ExtensionDatabase.ApplyAsync(database.Superuser, migrations);
        var again = await ExtensionDatabase.ApplyAsync(database.Superuser, migrations);

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(again.Refusal).IsNull();
        await Assert.That(again.Applied).IsEmpty();

        await Assert
            .That(await database.ExtensionsAsync())
            .IsEquivalentTo(["unaccent in Ext", "uuid-ossp in public"]);
    }

    [Test]
    public async Task The_owner_of_the_database_creates_a_trusted_extension()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        var report = await ExtensionDatabase.ApplyAsync(
            database.Owner,
            "create postgres::extension unaccent @schema(\"ext\")\ncreate postgres::extension pg_trgm"
        );

        await Assert.That(report.Refusal).IsNull();

        await Assert
            .That(await database.ExtensionsAsync())
            .IsEquivalentTo(["pg_trgm in public", "unaccent in ext"]);
    }

    [Test]
    public async Task A_role_without_rights_passes_over_an_extension_that_is_there()
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        await ExtensionDatabase.ApplyAsync(database.Superuser, "module app");
        await database.GrantHistoryAsync();
        await database.ExecuteAsync("CREATE EXTENSION unaccent SCHEMA public");

        var report = await ExtensionDatabase.ApplyAsync(database.Plain, "module app", Unaccent);

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(report.Applied).IsEquivalentTo(["0002_m2"]);
    }

    [Test]
    public async Task One_in_another_schema_is_refused_before_the_first_migration_runs()
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        await database.ExecuteAsync("CREATE SCHEMA ext; CREATE EXTENSION unaccent SCHEMA ext");

        var report = await ExtensionDatabase.ApplyAsync(database.Superuser, Table, Unaccent);

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM252");
        await Assert.That(report.Refusal.Message).Contains("active in the schema \"ext\"");
        await Assert
            .That(report.Refusal.Message)
            .Contains("ALTER EXTENSION \"unaccent\" SET SCHEMA \"public\";");
        await Assert.That(report.Applied).IsEmpty();
        await Assert.That(await database.RowsAsync(ItemTable)).IsEquivalentTo([""]);
    }

    [Test]
    public async Task A_role_without_rights_is_told_the_command_for_an_administrator()
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        await ExtensionDatabase.ApplyAsync(database.Superuser, "module app");
        await database.GrantHistoryAsync();
        const string migration = "create postgres::extension unaccent @schema(\"ext\")";

        var report = await ExtensionDatabase.ApplyAsync(database.Plain, "module app", migration);

        const string command =
            "CREATE SCHEMA IF NOT EXISTS \"ext\"; CREATE EXTENSION \"unaccent\" SCHEMA \"ext\";";

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM253");
        await Assert.That(report.Refusal.Message).Contains(command);
        await Assert.That(report.Refusal.Message).Contains("Then run apply again.");
        await Assert.That(await database.ExtensionsAsync()).IsEmpty();

        await database.ExecuteAsync(command);
        var again = await ExtensionDatabase.ApplyAsync(database.Plain, "module app", migration);

        await Assert.That(again.Refusal).IsNull();
        await Assert.That(again.Applied).IsEquivalentTo(["0002_m2"]);
    }

    [Test]
    public async Task The_owner_of_the_database_cannot_create_an_extension_that_is_not_trusted()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        var report = await ExtensionDatabase.ApplyAsync(
            database.Owner,
            Table,
            "create postgres::extension dblink"
        );

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM253");
        await Assert.That(await database.RowsAsync(ItemTable)).IsEquivalentTo([""]);
    }

    [Test]
    public async Task One_that_the_server_does_not_have_is_refused_before_anything_runs()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        var report = await ExtensionDatabase.ApplyAsync(
            database.Superuser,
            Table,
            "create postgres::extension no_such_extension"
        );

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM254");
        await Assert.That(report.Refusal.Message).Contains("installed on the server");
        await Assert.That(await database.RowsAsync(ItemTable)).IsEquivalentTo([""]);
    }

    [Test]
    public async Task One_that_requires_another_is_created_after_it()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        var alone = await ExtensionDatabase.ApplyAsync(
            database.Superuser,
            "create postgres::extension earthdistance"
        );

        await Assert.That(alone.Refusal!.Code).IsEqualTo("ORM254");
        await Assert.That(alone.Refusal.Message).Contains("requires \"cube\"");

        var both = await ExtensionDatabase.ApplyAsync(
            database.Superuser,
            "create postgres::extension cube\ncreate postgres::extension earthdistance"
        );

        await Assert.That(both.Refusal).IsNull();
    }

    [Test]
    public async Task A_changed_schema_moves_the_extension()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        var report = await ExtensionDatabase.ApplyAsync(
            database.Superuser,
            Unaccent,
            "alter postgres::extension unaccent @schema(\"ext\")"
        );

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(await database.ExtensionsAsync()).IsEquivalentTo(["unaccent in ext"]);
    }

    [Test]
    public async Task The_owner_of_a_trusted_extension_is_told_that_it_cannot_move_it()
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        const string move = "alter postgres::extension unaccent @schema(\"ext\")";

        // Refused before anything, though the extension is not there yet.
        var both = await ExtensionDatabase.ApplyAsync(database.Owner, Unaccent, move);

        await Assert.That(both.Refusal!.Code).IsEqualTo("ORM253");
        await Assert.That(await database.ExtensionsAsync()).IsEmpty();

        await ExtensionDatabase.ApplyAsync(database.Owner, Unaccent);
        var report = await ExtensionDatabase.ApplyAsync(database.Owner, Unaccent, move);

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM253");

        const string command = "ALTER EXTENSION \"unaccent\" SET SCHEMA \"ext\";";
        await Assert.That(report.Refusal.Message).Contains(command);

        await database.ExecuteAsync("CREATE SCHEMA ext; " + command);
        var again = await ExtensionDatabase.ApplyAsync(database.Owner, Unaccent, move);

        await Assert.That(again.Refusal).IsNull();
        await Assert.That(again.Applied).IsEquivalentTo(["0002_m2"]);
    }

    [Test]
    public async Task One_that_the_same_run_creates_and_moves_is_created_where_it_ends()
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        const string move = "alter postgres::extension unaccent @schema(\"ext\")";

        var report = await ExtensionDatabase.ApplyAsync(database.Owner, Unaccent, move);

        const string command =
            "CREATE SCHEMA IF NOT EXISTS \"ext\"; CREATE EXTENSION \"unaccent\" SCHEMA \"ext\";";

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM253");
        await Assert.That(report.Refusal.Message).Contains(command);

        await database.ExecuteAsync(command);
        var again = await ExtensionDatabase.ApplyAsync(database.Owner, Unaccent, move);

        await Assert.That(again.Refusal).IsNull();
        await Assert.That(again.Applied.Count).IsEqualTo(2);
        await Assert.That(await database.ExtensionsAsync()).IsEquivalentTo(["unaccent in ext"]);
    }

    [Test]
    public async Task The_command_for_an_administrator_creates_the_last_schema_it_names()
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        await database.ExecuteAsync($"CREATE SCHEMA a AUTHORIZATION {database.OwnerRole}");

        string[] migrations =
        [
            Unaccent,
            "alter postgres::extension unaccent @schema(\"a\")",
            "alter postgres::extension unaccent @schema(\"b\")",
        ];

        var report = await ExtensionDatabase.ApplyAsync(database.Owner, migrations);

        const string command =
            "CREATE SCHEMA IF NOT EXISTS \"b\"; CREATE EXTENSION \"unaccent\" SCHEMA \"b\";";

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM253");
        await Assert.That(report.Refusal.Message).Contains(command);

        await database.ExecuteAsync(command);
        var again = await ExtensionDatabase.ApplyAsync(database.Owner, migrations);

        await Assert.That(again.Refusal).IsNull();
        await Assert.That(await database.ExtensionsAsync()).IsEquivalentTo(["unaccent in b"]);
    }

    [Test]
    [Arguments("create module other")]
    [Arguments("declare { create module other } run { postgres::sql { CREATE SCHEMA other; } }")]
    public async Task A_module_has_its_schema_when_the_extension_that_would_create_it_is_already_where_it_ends(
        string between
    )
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        await database.ExecuteAsync("CREATE SCHEMA ext; CREATE EXTENSION unaccent SCHEMA ext;");

        var report = await ExtensionDatabase.ApplyAsync(
            database.Owner,
            "create postgres::extension unaccent @schema(\"tools\")",
            between,
            "create module tools\nmodule tools\ncreate entity Hammer { id: Int @primary }",
            "alter postgres::extension unaccent @schema(\"ext\")"
        );

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(report.Applied.Count).IsEqualTo(4);
    }

    [Test]
    public async Task A_renamed_module_goes_to_a_schema_that_a_later_extension_already_has()
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        await database.ExecuteAsync(
            $"CREATE SCHEMA ext AUTHORIZATION {database.OwnerRole}; CREATE EXTENSION unaccent SCHEMA ext;"
        );

        var report = await ExtensionDatabase.ApplyAsync(
            database.Owner,
            Unaccent,
            "create module tools\nmodule tools\ncreate entity Hammer { id: Int @primary }",
            "rename module tools to ext",
            "alter postgres::extension unaccent @schema(\"ext\")"
        );

        await Assert.That(report.Refusal).IsNull();
        await Assert
            .That(await database.RowsAsync("SELECT to_regclass('ext.hammer')::text"))
            .IsEquivalentTo(["ext.hammer"]);
    }

    // The extension is already in 'ext', where the last migration takes it: the schema is not of the module alone.
    [Test]
    [Arguments("rename module ext to other")]
    [Arguments("drop module ext")]
    public async Task A_schema_that_may_hold_an_extension_is_neither_renamed_nor_dropped(string end)
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        await database.ExecuteAsync(
            $"CREATE SCHEMA ext AUTHORIZATION {database.OwnerRole}; CREATE EXTENSION unaccent SCHEMA ext;"
        );

        var report = await ExtensionDatabase.ApplyAsync(
            database.Owner,
            "create postgres::extension unaccent @schema(\"tools\")",
            "create module ext",
            end,
            "alter postgres::extension unaccent @schema(\"ext\")"
        );

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(await database.ExtensionsAsync()).IsEquivalentTo(["unaccent in ext"]);
    }

    [Test]
    public async Task The_command_for_a_move_of_an_extension_that_is_gone_creates_it()
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        const string move = "alter postgres::extension unaccent @schema(\"ext\")";

        await ExtensionDatabase.ApplyAsync(database.Superuser, Unaccent);
        await database.ExecuteAsync("DROP EXTENSION unaccent;");
        await database.GrantHistoryAsync();

        var report = await ExtensionDatabase.ApplyAsync(database.Plain, Unaccent, move);

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM253");

        await Assert
            .That(report.Refusal.Message)
            .Contains("CREATE EXTENSION \"unaccent\" SCHEMA \"ext\";");
    }

    [Test]
    public async Task A_role_that_may_move_makes_every_move_of_one_run()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        var report = await ExtensionDatabase.ApplyAsync(
            database.Superuser,
            Unaccent,
            "alter postgres::extension unaccent @schema(\"ext\")",
            "postgres::sql { CREATE TABLE public.seen AS SELECT ext.unaccent('é') AS word; }",
            "alter postgres::extension unaccent @schema(\"public\")"
        );

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(await database.ExtensionsAsync()).IsEquivalentTo(["unaccent in public"]);
    }

    [Test]
    public async Task Keep_leaves_the_extension_and_drop_needs_to_be_allowed()
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        const string keep = "keep postgres::extension unaccent";
        const string drop = "drop postgres::extension unaccent";

        await ExtensionDatabase.ApplyAsync(database.Superuser, Unaccent, keep);

        await Assert.That(await database.ExtensionsAsync()).IsEquivalentTo(["unaccent in public"]);

        var barred = await ExtensionDatabase.ApplyAsync(database.Superuser, Unaccent, keep, drop);

        await Assert.That(barred.Refusal!.Code).IsEqualTo("ORM245");

        var dropped = await ExtensionDatabase.ApplyAsync(
            database.Superuser,
            allowDestructive: true,
            Unaccent,
            keep,
            drop
        );

        await Assert.That(dropped.Refusal).IsNull();
        await Assert.That(await database.ExtensionsAsync()).IsEmpty();
    }

    [Test]
    public async Task What_the_catalogue_does_not_foretell_the_error_of_the_database_says()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        // A rule of its own, as a managed server has.
        await database.ExecuteAsync(
            "CREATE FUNCTION refuse() RETURNS event_trigger LANGUAGE plpgsql AS "
                + "$$ BEGIN RAISE insufficient_privilege USING MESSAGE = 'not on this server'; END $$;"
                + "CREATE EVENT TRIGGER refuse ON ddl_command_start WHEN TAG IN ('CREATE EXTENSION') "
                + "EXECUTE FUNCTION refuse()"
        );

        var report = await ExtensionDatabase.ApplyAsync(database.Superuser, Unaccent);

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM253");
        await Assert.That(report.Refusal.Message).Contains("not on this server");
        await Assert
            .That(report.Refusal.Message)
            .Contains("CREATE EXTENSION \"unaccent\" SCHEMA \"public\";");
    }

    [Test]
    public async Task A_script_guards_as_apply_does()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        var script = MigrationScript.Write(
            LanguageMigrations.Directory(Unaccent, Table).Sequence,
            AppliedDatabase.ToolVersion
        );

        await database.ExecuteAsync("CREATE SCHEMA ext; CREATE EXTENSION unaccent SCHEMA ext");
        var stopped = await database.RunWithPsqlAsync(script.Script!);

        await Assert.That(stopped).Contains("is active in the schema ext, not in public");
        await Assert.That(await database.RowsAsync(ItemTable)).IsEquivalentTo([""]);

        await database.ExecuteAsync("DROP EXTENSION unaccent");
        var ran = await database.RunWithPsqlAsync(script.Script!);

        await Assert.That(ran).DoesNotContain("ERROR");
        await Assert.That(await database.ExtensionsAsync()).IsEquivalentTo(["unaccent in public"]);
    }

    [Test]
    public async Task Sqlite_passes_over_extensions_in_silence()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.db");
        await using var source = GoodbSqlite.CreateDataSource($"Data Source={path};Pooling=False");

        var warnings = new List<string>();

        var report = await new MigrationApplier(source, AppliedDatabase.ToolVersion).ApplyAsync(
            LanguageMigrations.SqliteDirectory(
                Unaccent,
                "alter postgres::extension unaccent @schema(\"ext\")",
                "drop postgres::extension unaccent"
            ),
            onWarning: warnings.Add
        );

        File.Delete(path);

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(report.Applied.Count).IsEqualTo(3);
        await Assert.That(warnings).IsEmpty();
    }

    [Test]
    public async Task The_declared_functions_that_the_database_does_not_have_are_said()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        SchemaSource[] project =
        [
            new(
                "schema/app.goql",
                "module app\n"
                    + "function unaccent(value: String): String = \"public.unaccent\"\n"
                    + "function likeness(left: String, right: String?): Float? = \"similarity\"\n"
                    + "function by_hand(value: Int): Int = \"elsewhere.by_hand\"\n"
                    + "function only_sqlite(value: Int): Int = sqlite::\"only\"",
                "snake_case"
            ),
        ];

        var before = await MissingAsync(database, project);

        await ExtensionDatabase.ApplyAsync(
            database.Superuser,
            Unaccent + "\ncreate postgres::extension pg_trgm;"
        );

        var after = await MissingAsync(database, project);

        await Assert.That(before!.Count).IsEqualTo(3);
        await Assert.That(before[0]).StartsWith("public.unaccent(text), declared as app::unaccent");
        await Assert.That(after!.Count).IsEqualTo(1);
        await Assert
            .That(after[0])
            .StartsWith("elsewhere.by_hand(integer), declared as app::by_hand");
    }

    // 110: one that gives 'void' is there, and one that is missing is told as any other.
    [Test]
    public async Task A_function_without_a_result_is_looked_for_as_any_other()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        var missing = await MissingAsync(
            database,
            [
                new(
                    "schema/app.goql",
                    "module app\n"
                        + "function lock_key(key: Long) = \"pg_catalog.pg_advisory_xact_lock\"\n"
                        + "function gone(key: Long) = \"public.gone\"",
                    "snake_case"
                ),
            ]
        );

        await Assert.That(missing!.Count).IsEqualTo(1);
        await Assert.That(missing[0]).StartsWith("public.gone(bigint), declared as app::gone");
    }

    [Test]
    public async Task Functions_of_files_that_are_no_one_schema_are_not_said_to_be_there()
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        const string one = "module app\nfunction f(value: Int): Int = \"public.f\"";

        SchemaSource[] twoConventions =
        [
            new("schema/app.goql", one, "snake_case"),
            new("schema/other.goql", "module other", "preserve"),
        ];

        SchemaSource[] broken = [new("schema/app.goql", one + "\nentity {", "snake_case")];

        await Assert.That(await MissingAsync(database, twoConventions)).IsNull();
        await Assert.That(await MissingAsync(database, broken)).IsNull();
    }

    [Test]
    public async Task Ensure_created_activates_the_extensions_with_the_same_refusals()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        ExtensionSnapshot[] declared =
        [
            new("earthdistance", "public"),
            new("cube", "public"),
            new("unaccent", "ext"),
        ];

        await EnsureAsync(database.Superuser, declared);
        await EnsureAsync(database.Plain, declared);

        await Assert
            .That(await database.ExtensionsAsync())
            .IsEquivalentTo(["cube in public", "earthdistance in public", "unaccent in ext"]);

        await Assert
            .That(async () => await EnsureAsync(database.Superuser, [new("unaccent", "public")]))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("ORM252");

        await Assert
            .That(async () => await EnsureAsync(database.Plain, [new("pg_trgm", "public")]))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("call EnsureCreatedAsync again");
    }

    private static async Task EnsureAsync(
        IDataSource who,
        IReadOnlyList<ExtensionSnapshot> declared
    )
    {
        await using var session = await who.OpenAsync();

        await DeclaredExtensions.ActivateAsync(session, declared, CancellationToken.None);
    }

    private static async Task<IReadOnlyList<string>?> MissingAsync(
        ExtensionDatabase database,
        IReadOnlyList<SchemaSource> project
    ) =>
        await new MigrationStatusReader(
            ReadableDirectory.From(LanguageMigrations.Files([Table])).Directory!,
            PostgreSqlMigrationDatabase.Instance
        ).MissingFunctionsAsync(database.Superuser, project);
}
