using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Recording;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

// Features 048 and 041: migrations that bring, change and take away the policy of the tables of the collections of an
// entity, with the entity that has them.
public sealed class CollectionTablePolicyMigrationConformanceTests
{
    private const string North = "11111111-1111-1111-1111-111111111111";

    private const string South = "22222222-2222-2222-2222-222222222222";

    private const string Open = """
        create module app;
        create session tenant_id: Uuid;
        create entity Note { id: Int @primary; tenant_id: Uuid; tags: Set<String>(table: "note_tags"); }
        """;

    private const string Rows =
        "sql { INSERT INTO app.note (id, tenant_id) VALUES (1, '"
        + North
        + "'), (2, '"
        + South
        + "'); INSERT INTO app.note_tags (note_id, value) VALUES (1, 'north'), (2, 'south'); }";

    private const string Isolate =
        "module app; alter entity Note { add postgres::policy(tenant_id == session::tenant_id); }";

    private const string Policies = "note.note_policy,note_tags.note_tags_policy";

    [Test]
    public async Task A_policy_that_is_added_holds_the_tables_of_the_collections()
    {
        await using var database = await AppliedAsync(Open, Rows, Isolate);

        await Assert.That(await PoliciesAsync(database)).IsEqualTo(Policies);
        await Assert.That(await SeenAsync(database, "app.note_tags", North)).IsEqualTo("north");
        await Assert.That(await SeenAsync(database, "app.note_tags", tenant: null)).IsEmpty();
    }

    [Test]
    public async Task A_policy_that_is_removed_leaves_the_tables_of_the_collections_too()
    {
        await using var database = await AppliedAsync(
            Open,
            Rows,
            Isolate,
            "module app; alter entity Note { remove postgres::policy(tenant_id == session::tenant_id); }"
        );

        await Assert.That(await PoliciesAsync(database)).IsEmpty();
        await Assert.That(await RestrictedAsync(database)).IsEmpty();
    }

    [Test]
    public async Task A_collection_that_is_added_to_a_policed_entity_is_held()
    {
        await using var database = await AppliedAsync(
            Open,
            Rows,
            Isolate,
            "module app; alter entity Note { add marks: List<Int>(table: \"note_marks\"); }",
            "sql { INSERT INTO app.note_marks (note_id, position, value) VALUES (1, 0, 10), (2, 0, 20); }"
        );

        await Assert.That(await SeenAsync(database, "app.note_marks", South)).IsEqualTo("20");
    }

    // The policy of the table of a collection reads the table of the owner, which has to be free of it to go.
    [Test]
    [Arguments("module app; alter entity Note { drop tags; }")]
    [Arguments("drop entity app.Note;")]
    public async Task What_is_dropped_takes_its_policies_with_it(string change)
    {
        await using var database = await AppliedAsync(Open, Rows, Isolate, change);

        await Assert.That(await PoliciesAsync(database)).DoesNotContain("note_tags");
        await Assert
            .That(await database.RowsAsync("SELECT to_regclass('app.note_tags') IS NULL"))
            .IsEquivalentTo(["True"]);
    }

    [Test]
    public async Task Renames_keep_the_tables_of_the_collections_apart()
    {
        await using var database = await AppliedAsync(
            Open,
            Rows,
            Isolate,
            "module app; alter entity Note { rename tenant_id to owner_id; }",
            "rename entity app.Note to app.Memo;",
            "rename module app to school;"
        );

        await Assert
            .That(await SeenAsync(database, "school.note_tags", North, "school"))
            .IsEqualTo("north");
    }

    // PostgreSQL does not change the type of a column that a policy reads, the policy of another table included.
    [Test]
    public async Task A_widened_key_of_the_owner_keeps_the_policies()
    {
        await using var database = await AppliedAsync(
            Open,
            Rows,
            Isolate,
            "module app; alter entity Note { alter id: Long @primary; }"
        );

        await Assert.That(await SeenAsync(database, "app.note_tags", South)).IsEqualTo("south");
    }

    // The policy reads the row of the owner by a name of its own, which no name of a schema may take over.
    [Test]
    [Arguments("goodb_owner")]
    [Arguments("note")]
    public async Task A_table_of_items_of_any_name_is_held(string table)
    {
        await using var database = await AppliedAsync(
            $$"""
            create module app;
            create session tenant_id: Uuid;
            create
            entity Note { id: Int @primary; tenant_id: Uuid; tags: Set<String>(schema: "items", table: "{{table}}", owner: "id"); rules { postgres::policy(tenant_id == session::tenant_id); } }
            """,
            "sql { INSERT INTO app.note (id, tenant_id) VALUES (1, '"
                + North
                + "'), (2, '"
                + South
                + "'); INSERT INTO items."
                + table
                + " (id, value) VALUES (1, 'north'), (2, 'south'); }"
        );

        await Assert.That(await SeenAsync(database, "items." + table, North)).IsEqualTo("north");
    }

    // Two owners that differ in one column of their key alone, one of each tenant.
    [Test]
    public async Task The_items_of_an_owner_with_a_key_of_several_columns_are_held_by_all_of_it()
    {
        await using var database = await AppliedAsync(
            """
            create module app;
            create session tenant_id: Uuid;
            create
            entity Bay { shop: Int; code: Int; tenant_id: Uuid; labels: Set<String>(table: "bay_labels"); rules { postgres::policy(tenant_id == session::tenant_id); primary(shop, code); } }
            """,
            "sql { INSERT INTO app.bay (shop, code, tenant_id) VALUES (1, 1, '"
                + North
                + "'), (1, 2, '"
                + South
                + "'); INSERT INTO app.bay_labels (bay_shop, bay_code, value) VALUES (1, 1, 'north'), (1, 2, 'south'); }"
        );

        await Assert.That(await SeenAsync(database, "app.bay_labels", North)).IsEqualTo("north");
        await Assert.That(await SeenAsync(database, "app.bay_labels", South)).IsEqualTo("south");
    }

    private const string PolicedNote = """
        create module app;
        create session tenant_id: Uuid;
        create
        entity Note { id: Int @primary; tenant_id: Uuid; tags: Set<String>(table: "note_tags"); rules { postgres::policy(tenant_id == session::tenant_id); } }
        """;

    // A database that exists, with the tables of the owner and of its items and no policy: the baseline runs nothing
    // and says that both are not held, and the script that it names makes both.
    [Test]
    public async Task A_baseline_says_that_the_tables_of_the_collections_lack_their_policy()
    {
        await using var database = await TakenOverAsync();

        var report = await new MigrationRecorder(
            Directory(PolicedNote),
            database.DataSource,
            "1"
        ).BaselineAsync();

        var notes = string.Join('\n', report.Notes);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(notes).Contains("\"note_policy\"");
        await Assert.That(notes).Contains("\"note_tags_policy\"");
        await Assert.That(await PoliciesAsync(database)).IsEmpty();

        var script = MigrationScript
            .Write(Directory(PolicedNote).Sequence, "1", from: 1, to: 1)
            .Script!;

        // The statements that follow the row of the history, which holds them all as a text too.
        var statements = script[script.IndexOf("');\n", StringComparison.Ordinal)..].Split('\n');

        await database.ExecuteAsync(
            string.Join(
                '\n',
                statements.Where(x =>
                    x.StartsWith("CREATE POLICY", StringComparison.Ordinal)
                    || x.StartsWith("COMMENT ON POLICY", StringComparison.Ordinal)
                    || x.EndsWith("ENABLE ROW LEVEL SECURITY;", StringComparison.Ordinal)
                )
            )
        );

        await Assert.That(await PoliciesAsync(database)).IsEqualTo(Policies);
    }

    [Test]
    public async Task Removing_a_policy_that_the_items_never_had_is_no_failure()
    {
        await using var database = await TakenOverAsync();
        await new MigrationRecorder(
            Directory(PolicedNote),
            database.DataSource,
            "1"
        ).BaselineAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(
                PolicedNote,
                "module app; alter entity Note { remove postgres::policy(tenant_id == session::tenant_id); }"
            ),
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(await RestrictedAsync(database)).IsEmpty();
    }

    private static async Task<AppliedDatabase> TakenOverAsync()
    {
        var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA app; "
                + "CREATE TABLE app.note (id integer NOT NULL CONSTRAINT note_pkey PRIMARY KEY, "
                + "tenant_id uuid NOT NULL); "
                + "CREATE TABLE app.note_tags (value text NOT NULL, note_id integer NOT NULL, "
                + "CONSTRAINT note_tags_pkey PRIMARY KEY (note_id, value), "
                + "CONSTRAINT note_tags_note_id_fkey FOREIGN KEY (note_id) REFERENCES app.note (id) "
                + "ON DELETE CASCADE)"
        );

        return database;
    }

    private static async Task<AppliedDatabase> AppliedAsync(params string[] texts)
    {
        var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(texts),
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        return database;
    }

    private static async Task<string> PoliciesAsync(AppliedDatabase database) =>
        string.Join(
            ",",
            await database.RowsAsync(
                "SELECT c.relname || '.' || p.polname FROM pg_policy p JOIN pg_class c ON c.oid = p.polrelid "
                    + "WHERE c.relrowsecurity ORDER BY 1"
            )
        );

    private static Task<List<string>> RestrictedAsync(AppliedDatabase database) =>
        database.RowsAsync("SELECT relname FROM pg_class WHERE relrowsecurity");

    // What a role without rights of its own on the rows reads of the items, in a session of that tenant.
    private static async Task<string> SeenAsync(
        AppliedDatabase database,
        string table,
        string? tenant,
        string module = "app"
    )
    {
        var role = $"reader_{Guid.NewGuid():N}";
        var schema = table.Split('.')[0];

        // The policy of the items reads the table of the owner, which the role needs the right to read.
        var schemas = schema == "items" ? "items, " + module : schema;

        await database.ExecuteAsync(
            $"CREATE ROLE {role} NOSUPERUSER NOBYPASSRLS; GRANT USAGE ON SCHEMA {schemas} TO {role}; "
                + $"GRANT SELECT ON ALL TABLES IN SCHEMA {schemas} TO {role}"
        );

        var setting = tenant is null ? string.Empty : $"SET {module}.tenant_id = '{tenant}'; ";

        var rows = await database.RowsAsync(
            $"SET ROLE {role}; {setting}SELECT coalesce(string_agg(value::text, ',' ORDER BY value), '') FROM {table}"
        );

        return rows[0];
    }
}
