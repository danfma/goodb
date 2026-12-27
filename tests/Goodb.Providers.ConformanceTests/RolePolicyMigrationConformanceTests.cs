using Goodb.Migrations.Applying;
using Goodb.Migrations.Recording;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 065: migrations that bring, change and remove the policies of roles.</summary>
public sealed class RolePolicyMigrationConformanceTests
{
    private const string North = "11111111-1111-1111-1111-111111111111";

    private const string General = "@postgres::policy(tenant_id == session::tenant_id)";

    private const string Dispatcher = "@postgres::policy(true, to: \"outbox_dispatcher\")";

    private const string Created = $$"""
        create module app;
        create session tenant_id: Uuid;
        create {{General}}
        {{Dispatcher}}
        entity Note { id: Int @primary; tenant_id: Uuid @default(session::tenant_id); level: Int; }
        """;

    private const string Rows =
        "sql { INSERT INTO app.note (id, tenant_id, level) VALUES "
        + "(1, '11111111-1111-1111-1111-111111111111', 1), (2, '22222222-2222-2222-2222-222222222222', 5); }";

    private const string Catalog =
        "SELECT p.polname || ' ' || coalesce((SELECT string_agg(r.rolname::text, ',' ORDER BY r.rolname) "
        + "FROM pg_roles r WHERE r.oid = ANY (p.polroles)), 'public') || ' ' || pg_get_expr(p.polqual, p.polrelid) "
        + "FROM pg_policy p JOIN pg_class c ON c.oid = p.polrelid WHERE c.relrowsecurity ORDER BY 1";

    [Test]
    public async Task A_first_migration_creates_both_policies()
    {
        await using var database = await AppliedAsync(allowDestructive: false, Created, Rows);
        var policies = await database.RowsAsync(Catalog);

        await Assert.That(policies.Count).IsEqualTo(2);

        await Assert
            .That(policies[0])
            .Contains("note_outbox_dispatcher_policy outbox_dispatcher true");

        await Assert.That(policies[1]).StartsWith("note_policy public ");
        await Assert.That(await SeenAsync(database, "outbox_dispatcher")).IsEqualTo("1,2");
    }

    [Test]
    public async Task A_policy_of_a_role_is_added_changed_and_removed()
    {
        await using var database = await AppliedAsync(
            allowDestructive: false,
            Created.Replace(Dispatcher, ""),
            Rows,
            $"module app; alter entity Note {{ add {Dispatcher}; }}"
        );

        await Assert.That((await database.RowsAsync(Catalog)).Count).IsEqualTo(2);

        await using var changed = await AppliedAsync(
            allowDestructive: true,
            Created,
            Rows,
            $"module app; alter entity Note {{ remove {Dispatcher}; "
                + "add @postgres::policy(level > 2, to: (\"outbox_relay\", \"outbox_dispatcher\"), name: \"relay\"); }"
        );

        var policies = await changed.RowsAsync(Catalog);

        await Assert.That(policies[1]).Contains("relay outbox_dispatcher,outbox_relay (level > 2)");
        await Assert.That(await SeenAsync(changed, "outbox_relay")).IsEqualTo("2");

        await using var removed = await AppliedAsync(
            allowDestructive: true,
            Created,
            $"module app; alter entity Note {{ remove {Dispatcher}; }}"
        );

        await Assert.That((await removed.RowsAsync(Catalog)).Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_renamed_member_and_table_keep_the_policies()
    {
        await using var database = await AppliedAsync(
            allowDestructive: false,
            Created.Replace(Dispatcher, "@postgres::policy(level > 2, to: \"outbox_dispatcher\")"),
            Rows,
            "module app; alter entity Note { rename level to rank; }",
            "module app; alter @table(\"memo\") entity Note;"
        );

        var policies = await database.RowsAsync(Catalog);

        await Assert.That(policies.Count).IsEqualTo(2);

        await Assert
            .That(policies[0])
            .Contains("memo_outbox_dispatcher_policy outbox_dispatcher (rank > 2)");
    }

    [Test]
    [Arguments("module app; alter entity Note { remove " + General + "; }")]
    [Arguments(
        "module app; alter entity Note { add @postgres::policy(true, to: \"outbox_dispatcher\"); }"
    )]
    public async Task A_statement_that_would_leave_the_policies_wrong_is_refused(string change)
    {
        await Assert.That(() => Directory(Created, change)).Throws<InvalidOperationException>();
    }

    // Looked at before the first file runs, as an extension is.
    [Test]
    public async Task A_role_that_is_not_there_refuses_before_anything_runs()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(
                Created.Replace(Dispatcher, ""),
                "module app; alter entity Note { add @postgres::policy(true, to: \"nobody_at_all\"); }"
            ),
            allowDestructive: false
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM523");
        await Assert.That(report.Refusal?.Message).Contains("\"nobody_at_all\"");

        await Assert
            .That(await database.RowsAsync("SELECT 1 FROM pg_tables WHERE tablename = 'note'"))
            .IsEmpty();
    }

    [Test]
    public async Task A_baseline_accepts_a_database_that_has_both_policies()
    {
        await using var database = await AppliedAsync(allowDestructive: false, Created);
        await database.ExecuteAsync("DROP SCHEMA goodb CASCADE");

        var report = await new MigrationRecorder(
            Directory(Created),
            database.DataSource,
            "1"
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes).IsEmpty();
    }

    [Test]
    [Arguments("ALTER POLICY note_outbox_dispatcher_policy ON app.note TO PUBLIC")]
    [Arguments("DROP POLICY note_outbox_dispatcher_policy ON app.note")]
    public async Task A_baseline_says_that_a_policy_of_a_role_is_not_as_written(string change)
    {
        await using var database = await AppliedAsync(allowDestructive: false, Created);
        await database.ExecuteAsync("DROP SCHEMA goodb CASCADE; " + change);

        var report = await new MigrationRecorder(
            Directory(Created),
            database.DataSource,
            "1"
        ).BaselineAsync();

        await Assert
            .That(string.Join('\n', report.Notes))
            .Contains("note_outbox_dispatcher_policy");
    }

    [Test]
    public async Task SQLite_runs_the_migration_without_the_isolation()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.AppliesAsync(Created);

        await Assert.That(await database.TableSqlAsync("app.note")).Contains("app.note");
    }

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

    // The ids that a role which has the role of a policy reads, without a setting.
    private static async Task<string> SeenAsync(AppliedDatabase database, string granted)
    {
        var role = $"reader_{Guid.NewGuid():N}";

        await database.ExecuteAsync(
            $"CREATE ROLE {role} NOSUPERUSER NOBYPASSRLS IN ROLE {granted}; "
                + $"GRANT USAGE ON SCHEMA app TO {role}; GRANT SELECT ON app.note TO {role};"
        );

        var rows = await database.RowsAsync(
            $"SET ROLE {role}; SELECT coalesce(string_agg(id::text, ',' ORDER BY id), '') FROM app.note"
        );

        return rows[0];
    }
}
