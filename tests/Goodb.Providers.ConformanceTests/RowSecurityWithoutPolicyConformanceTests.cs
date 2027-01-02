using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// #465: a table of the schema with row level security and no policy, neither in the schema nor in the database, hides its rows
/// from every role that is held to it, and nothing fails. <c>status</c>, <c>baseline</c> and <c>apply</c> tell of it.
/// </summary>
public sealed class RowSecurityWithoutPolicyConformanceTests
{
    private const string Open = """
        create module app
        create session tenant_id: Uuid
        create entity Note { id: Int @primary; tenant_id: Uuid; tags: Set<String>(table: "note_tags") }
        """;

    private const string EnabledOnBoth =
        "ALTER TABLE app.note ENABLE ROW LEVEL SECURITY; ALTER TABLE app.note_tags ENABLE ROW LEVEL SECURITY;";

    private static readonly string[] BothTold =
    [
        Told("note", "its entity"),
        Told("note_tags", "the entity that owns the collection"),
    ];

    [Test]
    public async Task Status_tells_of_an_entity_and_of_the_table_of_a_collection_until_the_statement_ran()
    {
        await using var database = await AppliedAsync(Open);
        await database.ExecuteAsync(EnabledOnBoth);

        var status = await StatusAsync(database, Open);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Warnings).IsEquivalentTo(BothTold);

        var opening = status.Warnings.Select(x =>
            x.Split('`').Single(y => y.StartsWith("ALTER TABLE", StringComparison.Ordinal))
        );

        await database.ExecuteAsync(string.Join(';', opening));

        await Assert.That((await StatusAsync(database, Open)).Warnings).IsEmpty();
    }

    // The message says that with FORCE the owner reads nothing either.
    [Test]
    [Arguments("", "1")]
    [Arguments("ALTER TABLE app.note FORCE ROW LEVEL SECURITY;", "0")]
    public async Task A_table_is_told_of_with_FORCE_too_where_its_owner_reads_no_row_either(
        string force,
        string rowsOfTheOwner
    )
    {
        await using var database = await AppliedAsync(Open);

        await database.ExecuteAsync(
            $"""
            INSERT INTO app.note (id, tenant_id) VALUES (1, '11111111-1111-1111-1111-111111111111');
            GRANT USAGE ON SCHEMA app TO PUBLIC;
            ALTER TABLE app.note OWNER TO pg_monitor;
            ALTER TABLE app.note ENABLE ROW LEVEL SECURITY;
            {force}
            """
        );

        var seen = await database.RunWithPsqlAsync(
            """
            SET ROLE pg_monitor;
            DO $$ BEGIN RAISE NOTICE 'rows %', (SELECT count(*) FROM app.note); END $$;
            """,
            stopsAtAnError: true
        );

        await Assert.That(seen).Contains($"rows {rowsOfTheOwner}\n");

        await Assert
            .That((await StatusAsync(database, Open)).Warnings)
            .IsEquivalentTo([Told("note", "its entity")]);
    }

    // What needs 'apply' needs no declaration, and the state says that a migration is pending.
    [Test]
    [Arguments("alter entity Note { add body: String? }", "note note_tags")]
    [Arguments("alter entity Note { add postgres::policy(tenant_id == session.tenant_id) }", "")]
    [Arguments(
        "rename entity app.Note to app.Memo; "
            + "alter entity Memo { add postgres::policy(tenant_id == session.tenant_id) }",
        ""
    )]
    [Arguments(
        """
            create session tag: String
            declare {
              alter entity Note { drop tags }
              create @table("note_tags") entity Tag {
                note: Note @when_deleted(delete); value: String
                rules { primary(note, value) }
              }
            } run {}
            alter entity Tag { add postgres::policy(value == session.tag) }
            """,
        "note"
    )]
    [Arguments(
        """
            create session tag: String
            declare {
              alter entity Note { drop tags }
              create entity NoteTags {
                note: Note @when_deleted(delete); value: String
                rules { primary(note, value) }
              }
            } run {}
            alter entity NoteTags { add postgres::policy(value == session.tag) }
            """,
        "note"
    )]
    public async Task A_table_that_a_pending_migration_gives_a_policy_is_not_told(
        string pending,
        string told
    )
    {
        var second = $"module app\n{pending}";
        await using var database = await AppliedAsync(Open);
        await database.ExecuteAsync(EnabledOnBoth);

        var before = await StatusAsync(database, Open, second);

        await Assert.That(before.Standing).IsEqualTo(Standing.Pending);
        await Assert.That(before.Warnings).IsEquivalentTo(Expected());

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(Open, second),
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        var after = await StatusAsync(database, Open, second);

        await Assert.That(after.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(after.Warnings).IsEquivalentTo(Expected());

        string[] Expected() =>
            [.. BothTold.Where(x => told.Split(' ').Any(y => x.Contains($".\"{y}\" has")))];
    }

    // The policy is of another table then, which only takes the name.
    [Test]
    public async Task A_table_whose_name_a_pending_migration_gives_to_one_with_a_policy_is_told()
    {
        const string swapped = """
            module app
            rename entity app.Note to app.Memo
            create entity Note { id: Int @primary; tenant_id: Uuid; rules { postgres::policy(tenant_id == session.tenant_id) } }
            """;

        await using var database = await AppliedAsync(Open);
        await database.ExecuteAsync("ALTER TABLE app.note ENABLE ROW LEVEL SECURITY");

        await Assert
            .That((await StatusAsync(database, Open, swapped)).Warnings)
            .IsEquivalentTo([Told("note", "its entity")]);
    }

    // A database where no table has it keeps its number of round trips.
    [Test]
    public async Task The_policies_are_asked_only_of_a_table_with_row_level_security()
    {
        await using var database = await AppliedAsync(Open);
        var usual = await QueriesAsync();

        await database.ExecuteAsync("ALTER TABLE app.note ENABLE ROW LEVEL SECURITY");

        await Assert.That(await QueriesAsync()).IsEqualTo(usual + 1);

        async Task<int> QueriesAsync()
        {
            await using var inner = await database.DataSource.OpenAsync();
            await using var counting = new CountingSession(inner);

            var directory = Directory(Open);

            await SchemaReview.OfAsync(
                counting,
                directory,
                [.. directory.Sequence.Migrations.Select(x => x.File.Name)],
                new ScriptCommand("postgres", HistorySchema.Default, null),
                default
            );

            return counting.QueryCount;
        }
    }

    [Test]
    public async Task Baseline_tells_of_it_and_records()
    {
        await using var database = await AppliedAsync(Open);
        await database.ExecuteAsync($"DROP SCHEMA goodb CASCADE; {EnabledOnBoth}");

        var report = await new MigrationRecorder(
            Directory(Open),
            database.DataSource,
            "1"
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).Count().IsEqualTo(1);
        await Assert.That(report.Notes).IsEquivalentTo(BothTold);
    }

    [Test]
    public async Task Apply_tells_of_it_and_changes_nothing()
    {
        await using var database = await AppliedAsync(Open);
        await database.ExecuteAsync(EnabledOnBoth);

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(Open, "module app; alter entity Note { add body: String? }")
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes).IsEquivalentTo(BothTold);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT relname FROM pg_class WHERE relrowsecurity ORDER BY relname"
                )
            )
            .IsEquivalentTo(["note", "note_tags"]);
    }

    // Somebody else isolates it on purpose, by a policy that gives rows or by one that only takes them.
    [Test]
    [Arguments("PERMISSIVE")]
    [Arguments("RESTRICTIVE")]
    public async Task A_policy_that_the_schema_does_not_know_keeps_the_table_from_being_told(
        string kind
    )
    {
        await using var database = await AppliedAsync(Open);

        await database.ExecuteAsync(
            "ALTER TABLE app.note ENABLE ROW LEVEL SECURITY; "
                + $"CREATE POLICY own ON app.note AS {kind} TO pg_monitor USING (false)"
        );

        await Assert.That((await StatusAsync(database, Open)).Warnings).IsEmpty();
    }

    // One of the schema is ORM554, as before.
    [Test]
    public async Task A_policy_of_the_schema_that_is_missing_is_told_as_that_alone()
    {
        const string policed = """
            create module app
            create session tenant_id: Uuid
            create entity Note { id: Int @primary; tenant_id: Uuid; rules { postgres::policy(tenant_id == session.tenant_id) } }
            """;

        await using var database = await AppliedAsync(policed);
        await database.ExecuteAsync("DROP POLICY note_policy ON app.note");

        var status = await StatusAsync(database, policed);

        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM554"]);
        await Assert.That(status.Warnings).IsEmpty();
    }

    [Test]
    public async Task What_is_not_a_table_of_the_schema_is_not_told()
    {
        const string external = """
            create module app
            external @table("brand") entity Brand { id: Int @primary }
            create entity Note { id: Int @primary }
            """;

        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA app; CREATE TABLE app.brand (id integer NOT NULL PRIMARY KEY); "
                + "CREATE TABLE app.stranger (id integer NOT NULL PRIMARY KEY); "
                + "ALTER TABLE app.brand ENABLE ROW LEVEL SECURITY; "
                + "ALTER TABLE app.stranger ENABLE ROW LEVEL SECURITY;"
        );

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(external)
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes).IsEmpty();
        await Assert.That((await StatusAsync(database, external)).Warnings).IsEmpty();
    }

    [Test]
    [Arguments("postgres::policy(tenant_id == session.tenant_id)")]
    [Arguments("postgres::policy(tenant_id == session.tenant_id, force: true)")]
    [Arguments("policy(tenant_id == session.tenant_id)")]
    [Arguments(
        "postgres::policy(tenant_id == session.tenant_id); postgres::policy(true, to: \"pg_monitor\")"
    )]
    public async Task A_database_that_Goodb_made_is_told_nothing_with_the_policy_and_once_it_is_removed(
        string policies
    )
    {
        var policed = $$"""
            create module app
            create session tenant_id: Uuid
            create
            entity Note { id: Int @primary; tenant_id: Uuid; tags: Set<String>(table: "note_tags"); rules { {{policies}} } }
            """;

        var removals = policies.Split("; ").Select(x => $"remove {x}");
        var removed = $"module app; alter entity Note {{ {string.Join("; ", removals)} }}";

        await using var database = await AppliedAsync(policed);

        await Assert.That((await StatusAsync(database, policed)).Warnings).IsEmpty();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(policed, removed),
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes).IsEmpty();
        await Assert.That((await StatusAsync(database, policed, removed)).Warnings).IsEmpty();
    }

    private static string Told(string table, string declaring) =>
        $"Table \"app\".\"{table}\" has row level security enabled and no policy, so a role that is held to it (the owner "
        + "too, with FORCE) reads none of its rows. Declare a `postgres::policy(…)` on "
        + $"{declaring} if its rows are to be kept apart, or create a policy with `USING (false)` by hand if the table is "
        + $"closed on purpose. `ALTER TABLE \"app\".\"{table}\" DISABLE ROW LEVEL SECURITY` shows all of its rows to every "
        + "role with a grant.";

    private static async Task<AppliedDatabase> AppliedAsync(string text)
    {
        var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(text)
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes).IsEmpty();

        return database;
    }

    private static async Task<MigrationStatus> StatusAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationStatusReader(
            Directory(texts).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);
}
