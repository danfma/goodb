using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 041: migrations that bring, change and remove policies, applied to PostgreSQL and read by a role that they
/// hold.
/// </summary>
public sealed class PolicyMigrationConformanceTests
{
    private const string North = "11111111-1111-1111-1111-111111111111";

    private const string South = "22222222-2222-2222-2222-222222222222";

    private const string Created = """
        create module app;
        create session tenant_id: Uuid;
        create @postgres::policy(tenant_id == session::tenant_id)
        entity Note { id: Int @primary; tenant_id: Uuid @default(session::tenant_id); level: Int; }
        """;

    private const string Rows =
        "sql { INSERT INTO app.note (id, tenant_id, level) VALUES "
        + "(1, '"
        + North
        + "', 1), (2, '"
        + North
        + "', 5), (3, '"
        + South
        + "', 1); }";

    [Test]
    public async Task A_first_migration_keeps_the_tenants_apart()
    {
        await using var database = await AppliedAsync(allowDestructive: false, Created, Rows);

        await Assert.That(await SeenAsync(database, "app.note", "app", North)).IsEqualTo("1,2");
        await Assert.That(await SeenAsync(database, "app.note", "app", South)).IsEqualTo("3");
        await Assert.That(await SeenAsync(database, "app.note", "app", tenant: null)).IsEmpty();
    }

    // SQLite would run the same migration and keep nobody apart.
    [Test]
    [Arguments(
        """
            create module app;
            create session tenant_id: Uuid;
            create @policy(tenant_id == session::tenant_id)
            entity Note { id: Int @primary; tenant_id: Uuid; }
            """
    )]
    [Arguments(
        """
            create module app;
            create session tenant_id: Uuid;
            create entity Note { id: Int @primary; tenant_id: Uuid; }
            alter entity Note { add @policy(tenant_id == session::tenant_id); }
            """
    )]
    public async Task A_policy_that_has_to_hold_everywhere_is_not_migrated_to_SQLite(string created)
    {
        await using var database = SqliteAppliedDatabase.Create();

        var report = await database.ApplyAsync(created);

        await Assert.That(report.Refusal?.Message).Contains("has a '@policy'");

        await Assert
            .That(await database.RowsAsync("SELECT sql FROM sqlite_schema WHERE name = 'app.note'"))
            .IsEmpty();
    }

    [Test]
    public async Task A_policy_of_PostgreSQL_alone_is_migrated_to_SQLite()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.AppliesAsync(Created);

        await Assert.That(await database.TableSqlAsync("app.note")).Contains("app.note");
    }

    // The SQL of a person would be trusted to have written the policy, and the database would keep the wider one.
    [Test]
    [Arguments(
        "alter entity Note { add @postgres::policy(level <= 3 && tenant_id == session::tenant_id); }"
    )]
    [Arguments("alter entity Note { remove @postgres::policy(tenant_id == session::tenant_id); }")]
    [Arguments("alter session tenant_id: Uuid @setting(\"app.other\");")]
    public async Task A_declare_that_changes_a_policy_is_refused(string change)
    {
        var directory = LanguageMigrations.Directory(
            Created,
            "module app; declare { " + change + " } run { sql { SELECT 1; } }"
        );

        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");

        var report = await applier.ApplyAsync(directory, allowDestructive: true);

        await Assert
            .That(report.Refusal?.Message ?? string.Empty)
            .Contains("'declare' writes no policy");
    }

    [Test]
    public async Task A_policy_that_is_added_narrows()
    {
        await using var database = await AppliedAsync(
            allowDestructive: false,
            Created,
            Rows,
            "module app; alter entity Note { add @postgres::policy(level <= 3 && tenant_id == session::tenant_id); }"
        );

        await Assert.That(await SeenAsync(database, "app.note", "app", North)).IsEqualTo("1");
        await Assert.That(await PoliciesAsync(database)).IsEqualTo("note.note_policy");
    }

    [Test]
    public async Task A_renamed_member_table_and_module_keep_their_policy()
    {
        await using var database = await AppliedAsync(
            allowDestructive: false,
            Created,
            Rows,
            "module app; alter entity Note { rename tenant_id to owner_id; }",
            "module app; alter @table(\"memo\") entity Note;",
            "rename module app to school;"
        );

        await Assert
            .That(await SeenAsync(database, "school.memo", "school", North))
            .IsEqualTo("1,2");

        await Assert.That(await SeenAsync(database, "school.memo", "school", South)).IsEqualTo("3");

        await Assert.That(await PoliciesAsync(database)).IsEqualTo("memo.memo_policy");
    }

    [Test]
    public async Task A_column_that_a_policy_reads_is_widened()
    {
        await using var database = await AppliedAsync(
            allowDestructive: false,
            "create module app; create session level: Int; "
                + "create @postgres::policy(rank <= session::level) entity Note { id: Int @primary; rank: Int; }",
            "sql { INSERT INTO app.note VALUES (1, 1), (2, 5); }",
            "module app; alter entity Note { alter rank: Long; }"
        );

        await Assert.That(await PoliciesAsync(database)).IsEqualTo("note.note_policy");
    }

    // PostgreSQL retypes no column that a policy reads or whose default does not follow it: both make way and come back.
    [Test]
    [Arguments("", " @postgres::column_type(\"text\")")]
    [Arguments(" @postgres::column_type(\"text\")", "")]
    public async Task The_tenant_goes_to_a_column_of_another_type(string from, string to)
    {
        await using var database = await AppliedAsync(
            allowDestructive: true,
            Created.Replace("Uuid @default", $"Uuid{from} @default"),
            Rows,
            $"module app; alter entity Note {{ alter tenant_id: Uuid{to} @default(session::tenant_id); }}"
        );

        await database.ExecuteAsync(
            $"BEGIN; SELECT set_config('app.tenant_id', '{South}', true); INSERT INTO app.note (id, level) VALUES (4, 1); COMMIT;"
        );

        await Assert.That(await PoliciesAsync(database)).IsEqualTo("note.note_policy");
        await Assert.That(await SeenAsync(database, "app.note", "app", North)).IsEqualTo("1,2");
        await Assert.That(await SeenAsync(database, "app.note", "app", South)).IsEqualTo("3,4");
    }

    // The way that the guide gives: a type that Goodb does not convert to, on the column that keeps the tenants apart.
    [Test]
    public async Task A_declared_change_of_the_column_of_the_tenant_keeps_the_tenants_apart()
    {
        const string North = "10.0.0.1";
        const string South = "10.0.0.2";
        const string Policy = "@postgres::policy(tenant_id == session::tenant_id)";

        await using var database = await AppliedAsync(
            allowDestructive: true,
            $"create module app; create session tenant_id: String; create {Policy} entity Note {{ id: Int @primary; tenant_id: String @default(session::tenant_id); }}",
            $"sql {{ INSERT INTO app.note (id, tenant_id) VALUES (1, '{North}'), (2, '{South}'); }}",
            $$"""
            module app;
            alter entity Note { remove {{Policy}}; }
            declare {
              alter entity Note { alter tenant_id: String @postgres::column_type("inet") @default(session::tenant_id); }
            }
            run {
              postgres::sql {
                ALTER TABLE app.note ALTER COLUMN tenant_id DROP DEFAULT;
                ALTER TABLE app.note ALTER COLUMN tenant_id TYPE inet USING tenant_id::inet;
                ALTER TABLE app.note ALTER COLUMN tenant_id
                  SET DEFAULT (NULLIF(current_setting('app.tenant_id', true), '')::text)::inet;
              }
            }
            alter entity Note { add {{Policy}}; }
            """
        );

        await database.ExecuteAsync(
            $"BEGIN; SELECT set_config('app.tenant_id', '{South}', true); INSERT INTO app.note (id) VALUES (3); COMMIT;"
        );

        await Assert.That(await PoliciesAsync(database)).IsEqualTo("note.note_policy");
        await Assert.That(await SeenAsync(database, "app.note", "app", North)).IsEqualTo("1");
        await Assert.That(await SeenAsync(database, "app.note", "app", South)).IsEqualTo("2,3");
    }

    // The default that the column had is of the session, and does not follow the column to its new type.
    [Test]
    [Arguments("", "")]
    [Arguments(
        "@default(\"0a000000-0000-4000-8000-00000000000a\")",
        "0a000000-0000-4000-8000-00000000000a"
    )]
    public async Task A_column_leaves_its_session_default_and_its_type_at_once(
        string standing,
        string filled
    )
    {
        await using var database = await AppliedAsync(
            allowDestructive: false,
            "create module app; create session tenant_id: Uuid; create entity Note { id: Int @primary; owner: Uuid? @postgres::column_type(\"text\") @default(session::tenant_id); }",
            $"module app; alter entity Note {{ alter owner: Uuid? {standing}; }}"
        );

        await database.ExecuteAsync("INSERT INTO app.note (id) VALUES (1);");

        await Assert
            .That(await database.RowsAsync("SELECT coalesce(owner::text, '') FROM app.note"))
            .IsEquivalentTo(Lines(filled));
    }

    [Test]
    public async Task A_session_default_is_given_to_a_column_and_taken_away()
    {
        await using var database = await AppliedAsync(
            allowDestructive: false,
            "create module app; create session tenant_id: Uuid; create entity Note { id: Int @primary; owner: Uuid?; }",
            "module app; alter entity Note { alter owner: Uuid? @default(session::tenant_id); }"
        );

        await database.ExecuteAsync(
            $"BEGIN; SELECT set_config('app.tenant_id', '{North}', true); INSERT INTO app.note (id) VALUES (1); COMMIT;"
        );

        await Assert
            .That(await database.RowsAsync("SELECT owner FROM app.note"))
            .IsEquivalentTo(Lines(North));
    }

    [Test]
    public async Task A_removed_policy_has_to_be_allowed_and_leaves_the_table_open()
    {
        string[] texts =
        [
            Created,
            Rows,
            "module app; alter entity Note { remove @postgres::policy(tenant_id == session::tenant_id); }",
        ];

        await using var refused = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(refused.DataSource, "1").ApplyAsync(
            Directory(texts),
            allowDestructive: false
        );

        await Assert.That(report.Refusal?.Message).Contains("a policy of entity app.Note");

        await using var database = await AppliedAsync(allowDestructive: true, texts);

        await Assert.That(await PoliciesAsync(database)).IsEmpty();
        await Assert.That(await SeenAsync(database, "app.note", "app", North)).IsEqualTo("1,2,3");
    }

    // Two statements that exchange two tables are taken as one change, with whatever stands between them.
    [Test]
    public async Task A_policy_that_is_removed_among_statements_taken_as_one_has_to_be_allowed()
    {
        string[] texts =
        [
            Created
                + " create @table(\"first\") entity First { id: Int @primary; }"
                + " create @table(\"second\") entity Second { id: Int @primary; }",
            "module app; alter @table(\"second\") entity First; "
                + "alter entity Note { remove @postgres::policy(tenant_id == session::tenant_id); } "
                + "alter @table(\"first\") entity Second;",
        ];

        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(texts),
            allowDestructive: false
        );

        await Assert
            .That(report.Refusal?.Message ?? string.Empty)
            .Contains("a policy of entity app.Note");
    }

    // The policy follows the member and its column, not the name: here another member takes the name.
    [Test]
    public async Task A_policy_stays_on_its_column_when_two_members_exchange_their_names()
    {
        await using var database = await AppliedAsync(
            allowDestructive: false,
            "create module app; create session tenant_id: Uuid; "
                + "create @postgres::policy(tenant_id == session::tenant_id) "
                + "entity Note { id: Int @primary; tenant_id: Uuid; author: Uuid; }",
            $"sql {{ INSERT INTO app.note VALUES (1, '{North}', '{South}'), (2, '{South}', '{North}'); }}",
            "module app; alter entity Note { "
                + "rename tenant_id to aside; rename author to tenant_id; rename aside to author; }"
        );

        await Assert.That(await SeenAsync(database, "app.note", "app", North)).IsEqualTo("1");
        await Assert.That(await SeenAsync(database, "app.note", "app", South)).IsEqualTo("2");
    }

    [Test]
    [Arguments("keep entity Note;")]
    [Arguments("keep entity Note;", "restore entity Note;")]
    public async Task A_kept_and_a_restored_entity_keep_their_policy(params string[] changes)
    {
        await using var database = await AppliedAsync(
            allowDestructive: true,
            [Created, Rows, .. changes.Select(x => "module app; " + x)]
        );

        await Assert.That(await PoliciesAsync(database)).IsEqualTo("note.note_policy");
        await Assert.That(await SeenAsync(database, "app.note", "app", North)).IsEqualTo("1,2");
        await Assert.That(await SeenAsync(database, "app.note", "app", South)).IsEqualTo("3");
    }

    [Test]
    [Arguments("alter entity Note { keep tenant_id; }")]
    [Arguments("alter entity Note { drop tenant_id; }")]
    public async Task The_member_that_a_policy_reads_cannot_be_taken_away(string change)
    {
        await Assert
            .That(() => Directory(Created, "module app; " + change))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("tenant_id");
    }

    private static string[] Lines(params string[] values) => values;

    private static async Task<AppliedDatabase> AppliedAsync(
        bool allowDestructive,
        params string[] texts
    )
    {
        var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(texts),
            allowDestructive: allowDestructive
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

    // The ids that a role without rights of its own on the rows reads, in a session of that tenant.
    private static async Task<string> SeenAsync(
        AppliedDatabase database,
        string table,
        string module,
        string? tenant
    )
    {
        var role = $"reader_{Guid.NewGuid():N}";
        var schema = table.Split('.')[0];

        await database.ExecuteAsync(
            $"CREATE ROLE {role} NOSUPERUSER NOBYPASSRLS; GRANT USAGE ON SCHEMA {schema} TO {role}; "
                + $"GRANT SELECT ON {table} TO {role};"
        );

        var setting = tenant is null ? string.Empty : $"SET {module}.tenant_id = '{tenant}'; ";

        var rows = await database.RowsAsync(
            $"SET ROLE {role}; {setting}SELECT coalesce(string_agg(id::text, ',' ORDER BY id), '') FROM {table}"
        );

        return rows[0];
    }
}
