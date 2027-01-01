using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.Provider.PostgreSql;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 041 and 049: a table that the application made, with a policy of its own, goes from <c>external entity</c> to a
/// managed one with a policy. <c>adopt</c> makes nothing in it, and nobody is left without protection unaware.
/// </summary>
public sealed class AdoptedPolicyConformanceTests
{
    private const string Mine = "11111111-1111-1111-1111-111111111111";
    private const string Other = "22222222-2222-2222-2222-222222222222";

    private const string Members = "tenant_id: Uuid; id: Uuid; color: String;";

    private const string External =
        "create module app; external @table(\"brand\") entity Brand { "
        + Members
        + " rules { primary(tenant_id, id); } }";

    private const string Policy = "postgres::policy(tenant_id == session.tenant_id);";

    private const string Session = "session tenant_id: Uuid @setting(\"app.tenant_id\");";

    private const string Adopted =
        "module app; create "
        + Session
        + " adopt @table(\"brand\") entity Brand { "
        + Members
        + " rules { primary(tenant_id, id); "
        + Policy
        + " } }";

    private const string Managed =
        "module app; "
        + Session
        + " @table(\"brand\") entity Brand { "
        + Members
        + " rules { primary(tenant_id, id); "
        + Policy
        + " } }";

    private const string Table =
        "CREATE SCHEMA app; CREATE TABLE app.brand (tenant_id uuid NOT NULL, id uuid NOT NULL, "
        + "color text NOT NULL, CONSTRAINT brand_pkey PRIMARY KEY (tenant_id, id)); "
        + "ALTER TABLE app.brand ENABLE ROW LEVEL SECURITY; "
        + "CREATE POLICY tenant_isolation ON app.brand USING (tenant_id = current_setting('app.other', true)::uuid); "
        + $"INSERT INTO app.brand VALUES ('{Mine}', '{Mine}', 'red'), ('{Other}', '{Other}', 'blue');";

    // A role that every server has, and that policies hold.
    private const string Role = "pg_monitor";

    private const string Grants =
        "GRANT USAGE ON SCHEMA app TO PUBLIC; GRANT SELECT ON app.brand TO PUBLIC;";

    private const string DropOld = "DROP POLICY tenant_isolation ON app.brand;";

    private const string SqliteTable =
        "CREATE TABLE \"brand\" (tenant_id TEXT NOT NULL, id TEXT NOT NULL, color TEXT NOT NULL, "
        + "PRIMARY KEY (tenant_id, id))";

    private const string OwnPolicies =
        "SELECT p.polname || ': ' || coalesce(obj_description(p.oid, 'pg_policy'), '') FROM pg_policy p ORDER BY 1";

    [Test]
    public async Task Apply_changes_nothing_of_the_table_and_says_what_it_lacks()
    {
        await using var database = await TableOfTheApplicationAsync();

        var report = await ApplyAsync(database, External, Adopted);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Applied.Count).IsEqualTo(2);
        await SaysWhatIsMissing(string.Join('\n', report.Notes));

        await Assert
            .That(await RefusalOfTheProgramAsync(database))
            .Contains("in comments for one that 'adopt' took");

        await Assert
            .That(await database.RowsAsync(OwnPolicies))
            .IsEquivalentTo(["tenant_isolation: "]);

        // With nothing pending it is as true.
        var again = await ApplyAsync(database, External, Adopted);

        await Assert.That(again.Applied).IsEmpty();
        await SaysWhatIsMissing(string.Join('\n', again.Notes));
    }

    // What ran before the refusal stays, and so does what it left without its policy.
    [Test]
    public async Task An_apply_that_stops_after_the_adoption_says_what_the_table_lacks()
    {
        await using var database = await TableOfTheApplicationAsync();

        var report = await ApplyAsync(
            database,
            External,
            Adopted,
            "postgres::sql { SELECT 1 / 0; }"
        );

        await Assert.That(report.Refusal).IsNotNull();
        await Assert.That(report.Applied.Count).IsEqualTo(2);
        await SaysWhatIsMissing(string.Join('\n', report.Notes));
    }

    // Every migration is committed by then, so what is asked after them does not take that back.
    [Test]
    public async Task A_cancellation_after_the_last_migration_does_not_hide_what_was_applied()
    {
        await using var database = await TableOfTheApplicationAsync();
        using var canceling = new CancellationTokenSource();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(External, Adopted),
            onApplied: (migration, _) =>
            {
                if (migration.StartsWith("0002", StringComparison.Ordinal))
                {
                    canceling.Cancel();
                }
            },
            cancellationToken: canceling.Token
        );

        await Assert.That(report.Applied.Count).IsEqualTo(2);

        await Assert
            .That(report.Notes.Single())
            .Contains("could not be asked")
            .And.Contains("policies, indexes and foreign keys");
    }

    // A 'declare' gives the table another name, and leaves the policy as it is: no script has it under that name.
    [Test]
    public async Task Each_table_without_its_policy_is_told_how_to_get_it()
    {
        await using var database = await TableOfTheApplicationAsync();

        string[] migrations =
        [
            External,
            Adopted.Replace("session.tenant_id)", "session.tenant_id, name: \"own\")"),
            "module app; create "
                + "entity Shelf { tenant_id: Uuid; id: Uuid @primary; rules { postgres::policy(tenant_id == session.tenant_id) } }",
            "module app; declare { alter @table(\"label\") entity Brand } "
                + "run { postgres::sql { ALTER TABLE app.brand RENAME TO label; } }",
        ];

        await ApplyAsync(database, migrations);
        await database.ExecuteAsync("DROP POLICY shelf_policy ON app.shelf");

        var said = string.Join('\n', (await ApplyAsync(database, migrations)).Notes);

        await Assert.That(said).Contains("\"app\".\"label\" is not held by the policy \"own\"");
        await Assert
            .That(said)
            .Contains("\"app\".\"shelf\" is not held by the policy \"shelf_policy\"");
        await Assert.That(said).Contains("--from 3 --to 3'").And.DoesNotContain("--from 1 --to 1'");
        await Assert.That(said).Contains("No script has the policy \"own\" for \"app\".\"label\"");
    }

    [Test]
    public async Task Status_does_not_say_that_it_is_up_to_date()
    {
        await using var database = await TableOfTheApplicationAsync();
        await ApplyAsync(database, External, Adopted);

        var status = await StatusAsync(database, External, Adopted);

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM554"]);

        await SaysWhatIsMissing(
            string.Join('\n', status.Divergences.Select(x => x.Message).Concat(status.Warnings))
        );
    }

    // What is pending is not there yet, and nobody has to be told of it.
    [Test]
    public async Task Status_looks_for_the_policies_of_the_applied_migrations_alone()
    {
        await using var database = await TableOfTheApplicationAsync();
        await ApplyAsync(database, External);

        var status = await StatusAsync(database, External, Adopted);

        await Assert.That(status.Standing).IsEqualTo(Standing.Pending);
        await Assert.That(status.Warnings).IsEmpty();
    }

    [Test]
    public async Task A_baseline_says_the_same()
    {
        await using var database = await TableOfTheApplicationAsync();

        var report = await new MigrationRecorder(
            Directory(External, Adopted),
            database.DataSource,
            "1"
        ).BaselineAsync(through: 2);

        await Assert.That(report.Refusal?.Message).IsNull();
        await SaysWhatIsMissing(string.Join('\n', report.Notes));
    }

    // #417, as the guide has it: the policy of before is of the role of the application, and that of Goodb is for every one.
    [Test]
    public async Task A_policy_of_a_role_is_exchanged_after_a_baseline_and_the_role_reads_the_same()
    {
        const string first =
            "create module app; create "
            + Session
            + " create @table(\"brand\") entity Brand { "
            + Members
            + " rules { primary(tenant_id, id); "
            + Policy
            + " } }";

        await using var database = await TableOfTheApplicationAsync();

        await database.ExecuteAsync(
            DropOld
                + $"CREATE POLICY tenant ON app.brand TO {Role} "
                + "USING (tenant_id = current_setting('app.tenant_id')::uuid);"
        );

        var recorded = await new MigrationRecorder(
            Directory(first),
            database.DataSource,
            "1"
        ).BaselineAsync(through: 1);

        await Assert.That(recorded.Refusal?.Message).IsNull();

        await Assert
            .That(string.Join('\n', recorded.Notes))
            .Contains($"\"tenant\" for \"{Role}\"")
            .And.Contains("'A Table Whose Policy Is For A Role'");

        var diverged = await StatusAsync(database, first);

        await Assert.That(diverged.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM554"]);
        await Assert.That(await RefusalOfTheProgramAsync(database)).IsNotNull();
        await ReadsItsOwnRowsAsync(database);

        var statements = MigrationScript
            .Write(Directory(first).Sequence, "1")
            .Script!.Split("\nCREATE SCHEMA ")[^1] // The record of the history has them too, as text.
            .Split('\n')
            .Where(x =>
                x.StartsWith("ALTER TABLE \"app\"", StringComparison.Ordinal)
                || x.StartsWith("CREATE POLICY", StringComparison.Ordinal)
                || x.StartsWith("COMMENT ON POLICY", StringComparison.Ordinal)
            )
            .ToList();

        await database.ExecuteAsync(
            $"BEGIN; DROP POLICY tenant ON app.brand; {string.Join('\n', statements)} COMMIT;"
        );

        var status = await StatusAsync(database, first);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Warnings).IsEmpty();
        await IsHeldAsync(database);
    }

    // The statements of the script are those of the policy: out of their comments, they are all that is missing.
    [Test]
    public async Task The_script_has_the_statements_of_the_policy_in_comments()
    {
        await using var database = await TableOfTheApplicationAsync();
        await ApplyAsync(database, External);

        var script = MigrationScript
            .Write(Directory(External, Adopted).Sequence, "1", from: 2)
            .Script!;

        await Assert
            .That(script)
            .Contains("-- CREATE POLICY \"brand_policy\" ON \"app\".\"brand\"");
        await Assert.That(script).DoesNotContain("\nCREATE POLICY");
        await Assert.That(script).Contains("'adopt' takes the table as it is");

        await database.RunWithPsqlAsync(script, stopsAtAnError: true);

        await Assert
            .That(await database.RowsAsync(OwnPolicies))
            .IsEquivalentTo(["tenant_isolation: "]);

        var statements = script
            .Split('\n')
            .Where(x => x.StartsWith("-- ", StringComparison.Ordinal) && x.EndsWith(';'))
            .Select(x => x[3..])
            .ToList();

        await Assert.That(statements.Count).IsEqualTo(3);
        await database.ExecuteAsync(DropOld + string.Join('\n', statements));
        await IsHeldAsync(database);

        var status = await StatusAsync(database, External, Adopted);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Warnings).IsEmpty();
    }

    // PostgreSQL ends a comment at either character of a line end, and so the statements after a name with one would run.
    [Test]
    [Arguments("\r")]
    [Arguments("\n")]
    [Arguments("\r\n")]
    public async Task No_name_of_a_policy_ends_the_comment_that_it_is_in(string lineEnd)
    {
        var adopted = Adopted.Replace(
            "session.tenant_id)",
            $"session.tenant_id, name: \"own{lineEnd}SELECT 1;\")",
            StringComparison.Ordinal
        );

        var script = MigrationScript
            .Write(Directory(External, adopted).Sequence, "1", from: 2)
            .Script!;

        var lines = script
            .Split(['\r', '\n'])
            .SkipWhile(x => !x.StartsWith("-- 'adopt' takes", StringComparison.Ordinal))
            .TakeWhile(x => x != "COMMIT;")
            .Where(x => x.Length > 0)
            .ToList();

        await Assert.That(lines.Count).IsGreaterThan(5);
        await Assert
            .That(lines.Where(x => !x.StartsWith("--", StringComparison.Ordinal)))
            .IsEmpty();
    }

    [Test]
    public async Task What_create_writes_makes_the_policy()
    {
        await using var database = await TableOfTheApplicationAsync();
        var written = Created([External], Managed);

        var report = await ApplyAsync(database, External, written);

        await Assert.That(report.Refusal?.Message).IsNull();

        // That of the application is still there, and widens it: it is named, and nothing else is said to be missing.
        await Assert.That(string.Join('\n', report.Notes)).Contains("\"tenant_isolation\"");
        await Assert.That(string.Join('\n', report.Notes)).DoesNotContain("is not held");

        var status = await StatusAsync(database, External, written);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(string.Join('\n', status.Warnings)).Contains("\"tenant_isolation\"");

        await database.ExecuteAsync(DropOld);
        await IsHeldAsync(database);

        var silent = await ApplyAsync(database, External, written);

        await Assert.That(silent.Notes).IsEmpty();
        await Assert.That(Created([External, written], Managed)).IsEmpty();
    }

    // As the guide has it: the policy of before goes in the same migration.
    [Test]
    public async Task The_policy_of_before_goes_in_the_migration_that_makes_the_new_one()
    {
        await using var database = await TableOfTheApplicationAsync();

        var written = Created([External], Managed) + "\npostgres::sql { " + DropOld + " }\n";

        var report = await ApplyAsync(database, External, written);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes).IsEmpty();
        await IsHeldAsync(database);
    }

    // The table may have been made by another project of Goodb. Its policy is not made twice, and nothing is lost.
    [Test]
    public async Task A_policy_of_Goodb_that_is_there_is_adopted_as_it_is()
    {
        await using var database = await TableOfTheApplicationAsync();
        await ApplyAsync(database, External, Created([External], Managed));
        await database.ExecuteAsync(DropOld + "DROP SCHEMA goodb CASCADE");

        var twice = await ApplyAsync(database, External, Created([External], Managed));

        await Assert.That(twice.Refusal).IsNotNull();
        await Assert.That(twice.Applied.Count).IsEqualTo(1);

        var adopted = await ApplyAsync(database, External, Adopted);

        await Assert.That(adopted.Refusal?.Message).IsNull();
        await Assert.That(adopted.Notes).IsEmpty();
        await IsHeldAsync(database);
    }

    // A restrictive policy narrows, and one of a role widens for it alone.
    [Test]
    public async Task What_widens_the_policy_is_named_with_its_roles_and_nothing_else_is()
    {
        await using var database = await TableOfTheApplicationAsync();

        await database.ExecuteAsync(
            DropOld
                + "CREATE POLICY narrows ON app.brand AS RESTRICTIVE USING (true); "
                + "CREATE POLICY readers ON app.brand FOR SELECT TO pg_monitor, pg_read_all_stats USING (true);"
        );

        var report = await ApplyAsync(database, External, Created([External], Managed));
        var note = report.Notes.Single();

        await Assert
            .That(note)
            .Contains(
                "does not have: \"readers\" for \"pg_monitor\", \"pg_read_all_stats\". PostgreSQL joins"
            );

        await Assert.That(note).DoesNotContain("narrows");
        await Assert.That(await RefusalOfTheProgramAsync(database)).Contains("readers");
    }

    // A '@policy' is for every database, and SQLite has none: it was adopted without a word.
    [Test]
    public async Task Sqlite_says_that_it_cannot_hold_the_policy_of_every_database()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.ExecuteAsync(SqliteTable);

        var report = await database.ApplyAsync(
            External,
            Adopted.Replace("postgres::policy", "policy", StringComparison.Ordinal)
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes.Single()).Contains("SQLite cannot hold");
    }

    [Test]
    public async Task Sqlite_adopts_the_table_with_nothing_to_say()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(SqliteTable);

        foreach (var second in new[] { Created([External], Managed), Adopted })
        {
            var script = MigrationScript
                .Write(SqliteDirectory(External, second).Sequence, "1")
                .Script!;

            await Assert.That(script).DoesNotContain("CREATE POLICY");
        }

        var report = await database.ApplyAsync(External, Created([External], Managed));

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes).IsEmpty();

        var status = await new MigrationStatusReader(
            SqliteDirectory(External, Created([External], Managed)).Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
    }

    private static async Task SaysWhatIsMissing(string said)
    {
        await Assert
            .That(said)
            .Contains("\"app\".\"brand\" is not held by the policy \"brand_policy\" of the schema");

        await Assert
            .That(said)
            .Contains("'goodb migration script --provider postgres --from 2 --to 2'");

        await Assert.That(said).Contains("\"tenant_isolation\" for PUBLIC").And.Contains("OR");
    }

    // A role of its own sees the rows of the value that its session gives, and no others, and the program lets it in.
    private static async Task IsHeldAsync(AppliedDatabase database)
    {
        await ReadsItsOwnRowsAsync(database);
        await Assert.That(await RefusalOfTheProgramAsync(database)).IsNull();
    }

    private static async Task ReadsItsOwnRowsAsync(AppliedDatabase database)
    {
        await database.ExecuteAsync(Grants);

        var seen = await database.RunWithPsqlAsync(
            $"SET ROLE {Role}; SET app.tenant_id = '{Mine}'; "
                + "DO $$ BEGIN RAISE NOTICE 'sees %', (SELECT string_agg(color, ',') FROM app.brand); END $$;",
            stopsAtAnError: true
        );

        await Assert.That(seen).Contains("sees red").And.DoesNotContain("blue");
    }

    // What the first unit of a program of this schema is told, as that role.
    private static async Task<string?> RefusalOfTheProgramAsync(AppliedDatabase database)
    {
        await database.ExecuteAsync(Grants);
        var prepared = Directory(External, Adopted);
        var names = prepared.Sequence.Migrations.Select(x => x.File.Name).ToList();
        var policy = prepared
            .TablesAfter(names)
            .Single(x => x.Declared.Policies.Count > 0)
            .Declared.Policies.Single();

        var table = new PolicedTable(
            "\"app\".\"brand\"",
            "app.Brand",
            policy.Name,
            policy.HoldsEverywhere,
            typeof(object),
            PostgreSqlRenderer.PolicyComment(policy)
        );

        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var role = new NpgsqlCommand($"SET ROLE {Role}", connection);
        await role.ExecuteNonQueryAsync();

        try
        {
            await new PolicyCheck(allowsRoleThatBypasses: false).EnsureHeldAsync(
                connection,
                transaction: null,
                [table],
                CancellationToken.None
            );

            return null;
        }
        catch (InvalidOperationException refusal)
        {
            return refusal.Message;
        }
    }

    private static async Task<AppliedDatabase> TableOfTheApplicationAsync()
    {
        var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync(Table);

        return database;
    }

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    ) => await new MigrationApplier(database.DataSource, "1").ApplyAsync(Directory(texts));

    private static async Task<MigrationStatus> StatusAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationStatusReader(
            Directory(texts).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

    private static string Created(string[] migrations, string project)
    {
        var declared = DeclaredSchema.Read(
            [new SchemaSource("schema/app.goql", project, "snake_case")],
            NamingConvention.SnakeCase
        );

        return MigrationPlanner
            .Plan(
                Directory(migrations).Directory.Replayed.Final,
                SchemaShape.Of(declared.Modules, NamingConvention.SnakeCase),
                NamingConvention.SnakeCase,
                []
            )
            .Text;
    }
}
